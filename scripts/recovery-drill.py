#!/usr/bin/env python3
"""Back up and recover disposable BlotterSync SQLite stores. Never connects to Supabase."""

import argparse
import base64
from contextlib import closing, contextmanager
import hashlib
import hmac
import json
import os
from pathlib import Path
import secrets
import sqlite3
import subprocess
import sys
import time
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("assembly", type=Path, help="Built BlotterSync.dll")
parser.add_argument("output", type=Path, help="New directory for the source, backup and restored instance")
args = parser.parse_args()
root = args.output.resolve()
assembly = args.assembly.resolve()
assert assembly.is_file(), assembly
root.mkdir()
key = secrets.token_hex(32)
issuer = "BlotterSyncRecoveryDrill"
app_data = "App_Data"
cases_db = "blottersync-demo.db"
resident_db = "resident-intake.db"
audit_db = "administrative-audit.db"


def request(origin, path, *, token=None, body=None, expected=200):
    headers = {"Content-Type": "application/json"}
    if token:
        headers["Authorization"] = "Bearer " + token
    req = Request(origin + "/api/" + path, headers=headers, data=None if body is None else json.dumps(body).encode())
    try:
        with urlopen(req, timeout=5) as response:
            status, raw = response.status, response.read()
    except HTTPError as error:
        status, raw = error.code, error.read()
    assert status == expected, (path, status, expected)
    return json.loads(raw) if raw and status < 400 else None


@contextmanager
def server(content, port):
    origin = f"http://127.0.0.1:{port}"
    env = {name: value for name, value in os.environ.items()
           if not name.upper().startswith(("ASPNETCORE_", "DOTNET_", "CONNECTIONSTRINGS__", "DATABASE", "JWT__",
                                          "DEMO__", "RESIDENTINTAKE__", "ADMINISTRATIVEAUDIT__", "PUBLICANALYTICS__"))}
    env.update(ASPNETCORE_ENVIRONMENT="Development", ASPNETCORE_URLS=origin, DatabaseProvider="SQLite",
               Database__EnsureCreated="true", Demo__Enabled="true", Jwt__Key=key, Jwt__Issuer=issuer,
               Jwt__Audience=issuer, ConnectionStrings__LocalConnection=f"Data Source={app_data}/{cases_db}")
    with (content / "api.log").open("w", encoding="utf-8") as log:
        process = subprocess.Popen(["dotnet", str(assembly)], cwd=content, env=env, stdout=log, stderr=subprocess.STDOUT)
        try:
            for _ in range(120):
                if process.poll() is not None:
                    break
                try:
                    assert request(origin, "emergency-hotlines")["demo"]
                except URLError:
                    time.sleep(.1)
                    continue
                yield origin
                return
            raise RuntimeError(f"Could not start demo API. See {log.name}")
        finally:
            process.terminate()
            process.wait(timeout=15)


def inspect_database(path):
    with closing(sqlite3.connect(path.resolve().as_uri() + "?mode=ro", uri=True)) as db:
        assert db.execute("PRAGMA integrity_check").fetchall() == [("ok",)], path
        assert not db.execute("PRAGMA foreign_key_check").fetchall(), path
        tables = db.execute("SELECT name FROM sqlite_schema WHERE type='table' AND name NOT LIKE 'sqlite_%'").fetchall()
        counts = {name: db.execute('SELECT COUNT(*) FROM "' + name.replace('"', '""') + '"').fetchone()[0]
                  for (name,) in sorted(tables)}
        digest = hashlib.sha256("\n".join(db.iterdump()).encode()).hexdigest()
        return {"tables": counts, "sha256SqlDump": digest}


def copy_database(source, target):
    with closing(sqlite3.connect(source.resolve().as_uri() + "?mode=ro", uri=True)) as previous:
        with closing(sqlite3.connect(target)) as next_db:
            previous.backup(next_db)


def auth(subject, **claims):
    def encode(data):
        return base64.urlsafe_b64encode(data).rstrip(b"=")

    parts = b".".join(encode(json.dumps(value).encode()) for value in
                      ({"alg": "HS256"}, {"iss": issuer, "aud": issuer, "sub": str(subject),
                                          "exp": int(time.time()) + 600, **claims}))
    return (parts + b"." + encode(hmac.digest(key.encode(), parts, "sha256"))).decode()


source, archive, recovery = (root / name for name in ("source", "backup", "recovery"))
for path in (source / app_data, archive, recovery / app_data):
    path.mkdir(parents=True)
with server(source, 5194) as origin:
    subprocess.run([sys.executable, str(Path(__file__).with_name("smoke-test.py")), origin,
                    *(str(source / app_data / name) for name in (cases_db, resident_db, audit_db))],
                   check=True)
databases = sorted((source / app_data).glob("*.db"))
assert {path.name for path in databases} == {cases_db, resident_db, audit_db, "agent-demo.db",
                                             "incident-warehouse.db", "public-analytics.db"}
coverage = {}
for db in databases:
    coverage[db.name] = inspect_database(db)
    copy_database(db, archive / db.name)

with closing(sqlite3.connect(archive / cases_db)) as db:
    staff = dict(db.execute("SELECT Role, MIN(OfficerId) FROM Officers WHERE ActiveStatus=1 GROUP BY Role"))
    owned_case = db.execute("SELECT RecordId FROM BlotterRecords WHERE DeskOfficerId=? LIMIT 1", (staff["Officer"],)).fetchone()[0]
    foreign_case = db.execute("SELECT RecordId FROM BlotterRecords WHERE DeskOfficerId!=? LIMIT 1", (staff["Officer"],)).fetchone()[0]
with closing(sqlite3.connect(archive / resident_db)) as db:
    resident = db.execute("SELECT Id FROM ResidentProfiles WHERE VerifiedAtUtc IS NOT NULL LIMIT 1").fetchone()[0]

start = time.perf_counter()
for name, expected in coverage.items():
    target = recovery / app_data / name
    copy_database(archive / name, target)
    assert inspect_database(target) == expected, name
copy_and_integrity = time.perf_counter() - start

with server(recovery, 5195) as origin:
    ready = time.perf_counter() - start
    results = {}
    assert isinstance(request(origin, "Announcements/Published"), list)
    request(origin, "BlotterRecords", expected=401)
    results["Visitor"] = "200 published advisory feed; 401 private case list"
    receipt = request(origin, "resident/incident-reports", token=auth(resident, blottersync_account_type="resident"),
                      body={"incidentDate": "2026-01-07T10:00:00+08:00", "location": "Synthetic recovery site",
                            "narrative": "Synthetic acceptance scenario after restore."}, expected=201)
    assert receipt["status"] == "Submitted" and receipt["reportId"]
    results["Verified resident"] = "201 intake receipt; Submitted"
    officer = auth(staff["Officer"], role="Officer")
    assert request(origin, f"BlotterRecords/{owned_case}", token=officer)["recordId"] == owned_case
    request(origin, f"BlotterRecords/{foreign_case}", token=officer, expected=404)
    results["Desk officer"] = "200 assigned case; 404 case assigned elsewhere"
    request(origin, f"BlotterRecords/{owned_case}/mediation", token=auth(staff["Lupon"], role="Lupon"), expected=403)
    results["Lupon member"] = "403 mediation history"
    request(origin, "BlotterRecords", token=auth(staff["Tanod"], role="Tanod"), expected=403)
    results["Tanod"] = "403 private case list"
    queue = request(origin, "staff/incident-intake", token=auth(staff["Admin"], role="Admin"))
    assert any(item["reportId"] == receipt["reportId"] for item in queue)
    results["Administrator"] = "200 intake queue contains the restored instance's new resident receipt"
    duration = time.perf_counter() - start

record = {"restoreCopyAndIntegritySeconds": round(copy_and_integrity, 3),
          "restoreToApiReadySeconds": round(ready, 3), "restoreThroughAcceptanceSeconds": round(duration, 3),
          "coverageBeforeAcceptanceWrites": coverage, "acceptance": results}
(root / "result.json").write_text(json.dumps(record, indent=2) + "\n", encoding="utf-8")
print(json.dumps(record, indent=2))
