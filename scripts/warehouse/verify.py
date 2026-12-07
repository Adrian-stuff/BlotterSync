"""Run end-to-end warehouse tests with synthetic BlotterSync data."""

import argparse
from contextlib import closing
from datetime import datetime, timedelta
import hashlib
import json
from pathlib import Path
import sqlite3
from tempfile import TemporaryDirectory

from load import refresh


def require(condition, message):
    if not condition:
        raise AssertionError(message)


def seed(path):
    with closing(sqlite3.connect(path)) as source, source:
        source.executescript("""
            CREATE TABLE Categories (CategoryId INTEGER PRIMARY KEY, Name TEXT NOT NULL);
            CREATE TABLE BlotterRecords (
                RecordId INTEGER PRIMARY KEY, IncidentDate TEXT, CategoryId INTEGER, Status TEXT
            );
        """)
        source.executemany(
            "INSERT INTO Categories VALUES (?, ?)",
            enumerate(("Noise", "Safety", "Property", "Traffic", "Dispute", "Environment",
                       "Other", "Assistance"), 1),
        )
        start = datetime(2026, 1, 1)
        statuses = ("Pending", "Verified", "Resolved", "Archived")
        rows = (
            (i + 1, (start + timedelta(days=i % 365, hours=16 if i % 5 == 0 else 9)).isoformat(" "),
             i % 8 + 1, statuses[(i // 160) % 4])
            for i in range(10000)
        )
        source.executemany("INSERT INTO BlotterRecords VALUES (?, ?, ?, ?)", rows)
        source.executemany("INSERT INTO BlotterRecords VALUES (?, ?, ?, ?)", [
            (10001, "invalid", 1, "Pending"),
            (10002, "2026-01-01 09:00:00", 99, "Pending"),
            (10003, "2026-01-01 09:00:00", 1, " "),
        ])


def groups(source_path, target_path):
    with closing(sqlite3.connect(source_path)) as source:
        expected = source.execute("""
            SELECT date(b.IncidentDate, '+8 hours') AS day, b.CategoryId, b.Status, COUNT(*)
            FROM BlotterRecords b JOIN Categories c ON c.CategoryId = b.CategoryId
            WHERE b.Status <> 'Archived' AND trim(b.Status) <> ''
              AND date(b.IncidentDate) IS NOT NULL
            GROUP BY day, b.CategoryId, b.Status ORDER BY 1, 2, 3
        """).fetchall()
    with closing(sqlite3.connect(target_path)) as target:
        actual = target.execute("""
            SELECT d.DateKey, c.CategoryKey, s.StatusKey, SUM(f.IncidentCount)
            FROM FactIncident f
            JOIN DimDate d ON d.DateKey = f.DateKey
            JOIN DimCategory c ON c.CategoryKey = f.CategoryKey
            JOIN DimStatus s ON s.StatusKey = f.StatusKey
            GROUP BY d.DateKey, c.CategoryKey, s.StatusKey ORDER BY 1, 2, 3
        """).fetchall()
    return expected, actual


def verify(directory):
    source = directory / "source.db"
    warehouse = directory / "warehouse.db"
    seed(source)
    source_hash = hashlib.sha256(source.read_bytes()).hexdigest()

    first = refresh(source, warehouse)
    expected, actual = groups(source, warehouse)
    require(actual == expected, "Warehouse and independent source SQL aggregates differ.")
    require(first["source_rows"] == 10003, "Wrong source count.")
    require(first["loaded_rows"] == 7600 and first["excluded_archived"] == 2400,
            "Wrong eligible or archived counts.")
    require(first["rejected_by_reason"] == {
        "invalid_date": 1, "unknown_category": 1, "invalid_status": 1,
    }, "Wrong reject classifications.")
    with closing(sqlite3.connect(warehouse)) as target:
        require(target.execute("SELECT DateKey FROM FactIncident WHERE RecordId=1").fetchone()
                == ("2026-01-02",), "UTC timestamp did not roll over to the next Philippine day.")
        require(target.execute("PRAGMA integrity_check").fetchone() == ("ok",),
                "Warehouse integrity check failed.")

    repeat = refresh(source, warehouse)
    require(repeat["fact_sha256"] == first["fact_sha256"], "Repeat refresh changed the fact set.")
    require(hashlib.sha256(source.read_bytes()).hexdigest() == source_hash, "ETL changed the source.")

    with closing(sqlite3.connect(source)) as db, db:
        db.execute("DELETE FROM BlotterRecords WHERE RecordId = 1")
        db.execute("UPDATE BlotterRecords SET IncidentDate = '2026-12-30 09:00:00', "
                   "CategoryId = 1, Status = 'Resolved' WHERE RecordId = 2")
        db.execute("UPDATE Categories SET Name = 'Updated noise category' WHERE CategoryId = 1")
    changed = refresh(source, warehouse)
    expected, actual = groups(source, warehouse)
    require(changed["loaded_rows"] == first["loaded_rows"] - 1 and expected == actual,
            "Changed source did not reconcile.")
    with closing(sqlite3.connect(warehouse)) as db, db:
        require(db.execute(
            "SELECT f.DateKey, c.Name, f.StatusKey FROM FactIncident f "
            "JOIN DimCategory c ON c.CategoryKey = f.CategoryKey WHERE f.RecordId = 2"
        ).fetchone() == ("2026-12-30", "Updated noise category", "Resolved"),
            "Changed incident or category was not reflected.")
        db.execute("""
            CREATE TRIGGER force_failure BEFORE INSERT ON FactIncident
            BEGIN SELECT RAISE(ABORT, 'synthetic load failure'); END
        """)
    try:
        refresh(source, warehouse)
    except sqlite3.IntegrityError as error:
        require("synthetic load failure" in str(error), "Unexpected load failure.")
    else:
        raise AssertionError("Injected failure did not halt warehouse refresh.")
    _, after_failure = groups(source, warehouse)
    require(after_failure == actual, "Failed refresh changed the committed warehouse.")

    unrelated = directory / "unrelated.db"
    with closing(sqlite3.connect(unrelated)) as db, db:
        db.execute("CREATE TABLE ExistingData (Id INTEGER PRIMARY KEY)")
    try:
        refresh(source, unrelated)
    except ValueError as error:
        require("Target must be an empty database" in str(error), "Unexpected target rejection.")
    else:
        raise AssertionError("An unrelated target database was accepted.")

    return {
        "result": "passed",
        "first_refresh": first,
        "repeat_refresh": repeat,
        "changed_source_refresh": changed,
        "checks": {
            "independent_sql_group_comparison": "passed",
            "utc_to_philippine_day_rollover": "passed",
            "integrity_check": "passed",
            "source_unchanged": "passed",
            "unchanged_repeat_hash": "passed",
            "source_changes_reflected": "passed",
            "forced_load_error_rolled_back": "passed",
            "unrelated_target_rejected": "passed",
        },
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--evidence", type=Path, help="Save the synthetic verification results as JSON.")
    args = parser.parse_args()
    with TemporaryDirectory(prefix="blottersync-warehouse-") as work:
        result = verify(Path(work))
    output = json.dumps(result, indent=2) + "\n"
    if args.evidence:
        args.evidence.write_text(output, encoding="utf-8")
    print(output, end="")


if __name__ == "__main__":
    main()
