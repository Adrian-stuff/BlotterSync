"""Refresh the BlotterSync incident warehouse from a read-only SQLite snapshot."""

import argparse
from collections import Counter
from contextlib import closing
from datetime import datetime, timedelta, timezone
import hashlib
import json
from pathlib import Path
import sqlite3
import time


APPLICATION_ID = 1112758103
PHILIPPINE_TIME = timezone(timedelta(hours=8))
SCHEMA = Path(__file__).with_name("schema.sql")
EXTRACT = """
    SELECT b.RecordId, b.IncidentDate, b.CategoryId, c.Name, b.Status
    FROM BlotterRecords b
    LEFT JOIN Categories c ON c.CategoryId = b.CategoryId
    ORDER BY b.RecordId
"""


def prepare_warehouse(target):
    application_id = target.execute("PRAGMA application_id").fetchone()[0]
    version = target.execute("PRAGMA user_version").fetchone()[0]
    if application_id == APPLICATION_ID and version == 1:
        return
    has_schema = target.execute(
        "SELECT 1 FROM sqlite_schema WHERE name NOT LIKE 'sqlite_%' LIMIT 1"
    ).fetchone()
    if application_id or version or has_schema:
        raise ValueError("Target must be an empty database or a version 1 BlotterSync warehouse.")

    statement = ""
    for line in SCHEMA.read_text(encoding="utf-8").splitlines(keepends=True):
        statement += line
        if sqlite3.complete_statement(statement):
            target.execute(statement)
            statement = ""


def incident_day(value):
    if not isinstance(value, str) or "T" not in value and " " not in value:
        raise ValueError("An incident timestamp is required.")
    timestamp = datetime.fromisoformat(value)
    if timestamp.tzinfo is None:
        timestamp = timestamp.replace(tzinfo=timezone.utc)
    return timestamp.astimezone(PHILIPPINE_TIME).date()


def transform(rows):
    dates = {}
    categories = {}
    statuses = set()
    facts = []
    rejected = []
    archived = 0
    total = 0

    for record_id, timestamp, category_id, category, status in rows:
        total += 1
        if status == "Archived":
            archived += 1
            continue
        if not isinstance(status, str) or not status.strip() or status.strip() != status:
            rejected.append((record_id, "invalid_status"))
            continue
        if not isinstance(category, str) or not category.strip():
            rejected.append((record_id, "unknown_category"))
            continue
        try:
            day = incident_day(timestamp)
        except (ValueError, OverflowError):
            rejected.append((record_id, "invalid_date"))
            continue
        day_key = day.isoformat()
        dates[day_key] = (day.year, day.month, day.day)
        categories[category_id] = category
        statuses.add(status)
        facts.append((record_id, day_key, category_id, status))

    return total, archived, dates, categories, statuses, facts, rejected


def reconcile(target, total, archived, facts, rejected):
    loaded = target.execute(
        "SELECT RecordId, DateKey, CategoryKey, StatusKey FROM FactIncident ORDER BY RecordId"
    ).fetchall()
    recorded_rejects = target.execute(
        "SELECT RecordId, Reason FROM RejectedIncident ORDER BY RecordId"
    ).fetchall()
    report_totals = target.execute("""
        SELECT DateKey, CategoryKey, StatusKey, SUM(IncidentCount)
        FROM FactIncident GROUP BY DateKey, CategoryKey, StatusKey
        ORDER BY DateKey, CategoryKey, StatusKey
    """).fetchall()
    expected_totals = Counter(fact[1:] for fact in facts)
    actual_totals = {tuple(row[:3]): row[3] for row in report_totals}
    if (
        loaded != facts
        or recorded_rejects != rejected
        or actual_totals != expected_totals
        or total != len(loaded) + len(recorded_rejects) + archived
        or target.execute("PRAGMA foreign_key_check").fetchone() is not None
    ):
        raise RuntimeError("Reconciliation failed. The warehouse refresh was rolled back.")
    return {
        "source_rows": total,
        "eligible_rows": len(facts),
        "loaded_rows": len(loaded),
        "excluded_archived": archived,
        "rejected_rows": len(recorded_rejects),
        "rejected_by_reason": dict(Counter(reason for _, reason in rejected)),
        "reconciled_date_category_status_groups": len(actual_totals),
        "fact_sha256": hashlib.sha256(json.dumps(loaded, separators=(",", ":")).encode()).hexdigest(),
        "reconciliation": "passed",
    }


def refresh(source_path, target_path):
    source_path = Path(source_path).resolve(strict=True)
    target_path = Path(target_path).resolve()
    if source_path == target_path or target_path.exists() and source_path.samefile(target_path):
        raise ValueError("The source and warehouse must be separate database files.")

    started = datetime.now(timezone.utc)
    timer = time.perf_counter()
    with closing(sqlite3.connect(target_path, timeout=30)) as target:
        target.execute("PRAGMA foreign_keys = ON")
        with target:
            # Serialize refreshes before reading the source so an older snapshot
            # cannot overwrite a refresh which acquired the lock later.
            target.execute("BEGIN IMMEDIATE")
            prepare_warehouse(target)
            with closing(sqlite3.connect(source_path.as_uri() + "?mode=ro", uri=True)) as source:
                total, archived, dates, categories, statuses, facts, rejected = transform(
                    source.execute(EXTRACT)
                )
            for table in ("FactIncident", "RejectedIncident", "DimDate", "DimCategory", "DimStatus"):
                target.execute(f"DELETE FROM {table}")
            target.executemany(
                "INSERT INTO DimDate VALUES (?, ?, ?, ?)",
                ((key, *values) for key, values in dates.items()),
            )
            target.executemany("INSERT INTO DimCategory VALUES (?, ?)", categories.items())
            target.executemany("INSERT INTO DimStatus VALUES (?)", ((value,) for value in statuses))
            target.executemany(
                """INSERT INTO FactIncident (RecordId, DateKey, CategoryKey, StatusKey)
                   VALUES (?, ?, ?, ?)""",
                facts,
            )
            target.executemany("INSERT INTO RejectedIncident VALUES (?, ?)", rejected)
            result = reconcile(target, total, archived, facts, rejected)
    return {
        **result,
        "warehouse_schema_version": 1,
        "sqlite_version": sqlite3.sqlite_version,
        "dimension_rows": {"dates": len(dates), "categories": len(categories), "statuses": len(statuses)},
        "started_utc": started.isoformat(timespec="milliseconds"),
        "ended_utc": datetime.now(timezone.utc).isoformat(timespec="milliseconds"),
        "elapsed_seconds": round(time.perf_counter() - timer, 4),
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path, help="Operational BlotterSync SQLite database")
    parser.add_argument("warehouse", type=Path, help="Separate warehouse SQLite database")
    args = parser.parse_args()
    try:
        result = refresh(args.source, args.warehouse)
    except (OSError, ValueError, RuntimeError, sqlite3.Error) as error:
        parser.exit(1, f"Warehouse refresh failed: {error}\n")
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()
