"""Repeat the report's three SQLite comparisons and 10,000-row backup drill."""

import argparse
from contextlib import closing
from datetime import date, datetime, timedelta, timezone
import hashlib
import json
from pathlib import Path
import sqlite3
from statistics import median
from tempfile import TemporaryDirectory
from time import perf_counter, perf_counter_ns


TABLES = ("Officers", "Categories", "Residents", "BlotterRecords",
          "BlotterRecordDetails", "Announcements")
QUERIES = (
    ("Q-01", "Recent incidents by category",
     """SELECT RecordId, IncidentDate, Status FROM BlotterRecords
        WHERE CategoryId=3 AND IncidentDate >= '2026-11-01'
        ORDER BY IncidentDate DESC, RecordId DESC LIMIT 50""",
     "CategoryId, IncidentDate DESC, RecordId DESC"),
    ("Q-02", "Officer pending queue",
     """SELECT RecordId, IncidentDate FROM BlotterRecords
        WHERE DeskOfficerId=7 AND Status='Pending'
        ORDER BY IncidentDate DESC, RecordId DESC LIMIT 50""",
     "DeskOfficerId, Status, IncidentDate DESC, RecordId DESC"),
    ("Q-03", "Weekly counts by status",
     """SELECT Status, COUNT(*) AS Total FROM BlotterRecords
        WHERE IncidentDate >= '2026-09-01' AND IncidentDate < '2026-09-08'
        GROUP BY Status ORDER BY Status""",
     "IncidentDate, Status"),
)


def seed(schema_path, db):
    with closing(sqlite3.connect(schema_path.resolve(strict=True).as_uri() + "?mode=ro", uri=True)) as source:
        placeholders = ", ".join("?" for _ in TABLES)
        schema = source.execute(
            f"""SELECT type, tbl_name, sql FROM sqlite_schema
                WHERE tbl_name IN ({placeholders}) AND type IN ('table', 'index')
                  AND sql IS NOT NULL ORDER BY type DESC, rowid""",
            TABLES,
        ).fetchall()
    if {name for kind, name, _ in schema if kind == "table"} != set(TABLES):
        raise ValueError("Supply a Development demo SQLite database with the current schema.")
    db.execute("PRAGMA foreign_keys=ON")
    for _, _, ddl in schema:
        db.execute(ddl)
    db.executemany(
        """INSERT INTO Officers (OfficerId,BadgeNumber,FirstName,LastName,Username,PasswordHash)
           VALUES (?,?,?,?,?,?)""",
        ((i, f"SYN-{i}", f"Officer {i}", "Fixture", f"fixture{i}", "Fixture only")
         for i in range(1, 21)),
    )
    db.executemany(
        "INSERT INTO Categories (CategoryId,Name,SeverityLevel) VALUES (?,?,1)",
        enumerate(("Noise", "Safety", "Property", "Traffic", "Dispute", "Environment",
                   "Other", "Assistance"), 1),
    )
    start = date(2026, 1, 1)
    statuses = ("Pending", "Verified", "Resolved", "Archived")
    db.executemany(
        """INSERT INTO BlotterRecords
           (TrackingNumber,CategoryId,DeskOfficerId,IncidentDate,Location,Status,Narrative)
           VALUES (?,?,?,?,?,?,?)""",
        ((f"PERF-{i:06}", i % 8 + 1, (i // 8) % 20 + 1,
          f"{start + timedelta(days=i % 365)} 09:00:00", f"Fixture zone {i % 12 + 1}",
          statuses[(i // 160) % 4], "Synthetic workload fixture.")
         for i in range(10000)),
    )
    db.commit()


def measure(db, sql):
    plan = db.execute("EXPLAIN QUERY PLAN " + sql).fetchall()
    expected = db.execute(sql).fetchall()
    for _ in range(4):
        db.execute(sql).fetchall()
    samples = []
    for _ in range(15):
        started = perf_counter_ns()
        db.execute(sql).fetchall()
        samples.append(round((perf_counter_ns() - started) / 1e6, 5))
    return expected, {"plan": plan, "raw_ms": samples, "median_ms": median(samples)}


def record_hash(db):
    records = db.execute("SELECT * FROM BlotterRecords ORDER BY RecordId").fetchall()
    return hashlib.sha256(json.dumps(records).encode()).hexdigest()


def verify(source, folder):
    started = datetime.now(timezone.utc).isoformat(timespec="seconds")
    backup = folder / "backup.db"
    results = []
    with closing(sqlite3.connect(folder / "workload.db")) as db:
        seed(source, db)
        for number, (query_id, title, sql, columns) in enumerate(QUERIES, 1):
            index = f"ix_bench_{number}"
            ddl = f"CREATE INDEX {index} ON BlotterRecords ({columns})"
            before_rows, before = measure(db, sql)
            db.execute(ddl)
            after_rows, after = measure(db, sql)
            if not before_rows or before_rows != after_rows:
                raise AssertionError(f"{query_id} returned unequal or empty result sets.")
            db.execute(f"DROP INDEX {index}")
            results.append({
                "id": query_id, "title": title, "sql": sql, "index_ddl": ddl,
                "matched_rows": len(after_rows), "baseline": before, "indexed": after,
                "median_latency_reduction_pct": 100 * (
                    before["median_ms"] - after["median_ms"]
                ) / before["median_ms"],
            })
        expected_hash = record_hash(db)
        with closing(sqlite3.connect(backup)) as snapshot:
            db.backup(snapshot)
    timer = perf_counter()
    with closing(sqlite3.connect(backup)) as snapshot:
        with closing(sqlite3.connect(folder / "restored.db")) as restored:
            snapshot.backup(restored)
            count = restored.execute("SELECT count(*) FROM BlotterRecords").fetchone()[0]
            integrity = restored.execute("PRAGMA integrity_check").fetchone()[0]
            checksum = record_hash(restored)
    duration = perf_counter() - timer
    if count != 10000 or checksum != expected_hash or integrity != "ok":
        raise AssertionError("Restored database did not match the backup.")
    return {
        "result": "passed", "started_utc": started, "sqlite": sqlite3.sqlite_version,
        "record_count": 10000, "warm_ups": 4, "trials_per_configuration": 15,
        "queries": results,
        "restore": {
            "row_count": count, "integrity": integrity, "duration_seconds": round(duration, 4),
            "record_sha256": checksum, "backup_sha256": hashlib.sha256(backup.read_bytes()).hexdigest(),
        },
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("demo_schema", type=Path, help="Read only for application table and index definitions.")
    parser.add_argument("--evidence", type=Path, help="Write results as JSON.")
    args = parser.parse_args()
    with TemporaryDirectory(prefix="blottersync-sqlite-eval-") as temp:
        results = verify(args.demo_schema, Path(temp))
    output = json.dumps(results, indent=2) + "\n"
    if args.evidence:
        args.evidence.write_text(output, encoding="utf-8")
    print(output, end="")


if __name__ == "__main__":
    main()
