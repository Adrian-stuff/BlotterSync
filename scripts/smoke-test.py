#!/usr/bin/env python3
"""Exercise a running Development demo API; never touches a live cloud store."""
import argparse
import base64
from datetime import datetime, timedelta, timezone
import hashlib
import json
import os
from pathlib import Path
import sqlite3
import struct
import uuid
import urllib.error
import urllib.parse
import urllib.request

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('base_url')
parser.add_argument('demo_db', type=Path, help='Fresh, disposable Development SQLite database')
parser.add_argument('resident_db', type=Path, help='Disposable resident intake SQLite database')
parser.add_argument('audit_db', type=Path, help='Disposable administrative audit SQLite database')
args = parser.parse_args()
BASE = args.base_url
if urllib.parse.urlsplit(BASE).hostname not in ('127.0.0.1', '::1', 'localhost'):
    parser.error('Run the test against a local Development demo server.')
checks = 0

def request(path, method='GET', data=None, token=None, expect=200):
    global checks
    headers = {'Content-Type': 'application/json'}
    if token:
        headers['Authorization'] = 'Bearer ' + token
    req = urllib.request.Request(BASE + path, headers=headers, method=method,
                                 data=None if data is None else json.dumps(data).encode())
    try:
        with urllib.request.urlopen(req) as response:
            status, body = response.status, response.read()
            if response.headers.get_content_type() == 'text/csv':
                assert status == expect
                checks += 1
                return body.decode('utf-8-sig')
    except urllib.error.HTTPError as error:
        status, body = error.code, error.read()
    assert status == expect, f'{method} {path}: expected {expect}, got {status}: {body[:200]}'
    checks += 1
    return json.loads(body) if body and status < 400 else None

# The script refuses to continue unless the server confirms a Development demo.
demo = request('/api/Auth/Demo', 'POST')
token = demo['token']
assert request('/api/Auth/Me', token=token)['demo'] is True

# Demo contacts are intentionally out of order in the source.
directory = request('/api/emergency-hotlines')
assert directory['demo'] is True
contacts = directory['contacts']
assert [entry['category'] for entry in contacts] == ['Barangay', 'Police', 'Fire', 'Medical']
for entry in contacts:
    assert set(entry) == {'agency', 'category', 'availability', 'phoneNumber', 'dialUrl', 'sourceUrl'}
    assert entry['sourceUrl'] is None
    assert entry['agency'].startswith('Demo ') and entry['availability'].startswith('Demo availability:')
    assert entry['dialUrl'] == 'tel:' + entry['phoneNumber']
    assert entry['phoneNumber'].startswith('+120255501') and len(entry['phoneNumber']) == 12
request('/api/agent/runs', expect=401)
request('/api/agent/runs', 'POST', {'workflow': 'intake_draft', 'notes': 'test'}, expect=401)
records = request('/api/BlotterRecords', token=token)
assert records
source = records[0]
run = request('/api/agent/runs', 'POST', {'workflow': 'incident_summary', 'recordId': source['recordId']}, token)
assert run['status'] == 'needs_review' and run['result']['sourceRecordIds'] == [source['recordId']]
request('/api/agent/runs/' + run['id'] + '/review', 'POST', {'decision': 'accepted'}, token)
request('/api/agent/runs/' + run['id'] + '/review', 'POST', {'decision': 'rejected'}, token, expect=409)
assert request('/api/BlotterRecords/' + str(source['recordId']), token=token) == source
intake = request('/api/agent/runs', 'POST', {'workflow': 'intake_draft', 'notes': 'Synthetic intake. A resident reported a missing bag. The location is unverified.'}, token)
assert intake['status'] == 'needs_review' and intake['result']['sourceRecordIds'] == []
assert request('/api/agent/runs/' + intake['id'], token=token)['sourceNotes'] == 'Synthetic intake. A resident reported a missing bag. The location is unverified.'
request('/api/agent/runs/' + intake['id'] + '/review', 'POST', {'decision': 'accepted'}, token)
request('/api/agent/runs', 'POST', {'workflow': 'unsupported'}, token, expect=400)
request('/api/agent/runs', 'POST', {'workflow': 'intake_draft', 'notes': ''}, token, expect=400)
# A newly registered officer has neither access to the demo records nor its runs.
name = 'smoke.' + uuid.uuid4().hex[:10]
password = uuid.uuid4().hex + '!a1'
registration = {'username': name, 'password': password, 'badgeNumber': name,
                'firstName': 'Synthetic', 'lastName': 'Test', 'role': 'Officer'}
request('/api/Auth/Register', 'POST', registration, expect=401)
request('/api/Auth/Register', 'POST', {**registration, 'role': 'Admin'}, expect=401)
request('/api/Auth/Register', 'POST', registration, token, expect=403)
request('/api/Auth/Login', 'POST', {'username': name, 'password': password}, expect=401)

# Seed the admin with an ASP.NET Core Identity V3 hash in the disposable fixture.
admin_name = 'smoke.admin.' + uuid.uuid4().hex[:10]
admin_password = uuid.uuid4().hex + '!a1'
legacy_name = 'smoke.legacy.' + uuid.uuid4().hex[:10]
legacy_password = uuid.uuid4().hex + '!a1'
pending_roles = {role: 'smoke.' + role.lower() + '.' + uuid.uuid4().hex[:8]
                 for role in ('VerifiedResident', 'Lupon', 'Tanod')}
salt = os.urandom(16)
iterations = 100_000
subkey = hashlib.pbkdf2_hmac('sha512', admin_password.encode(), salt, iterations)
admin_hash = base64.b64encode(struct.pack('>BIII', 1, 2, iterations, len(salt)) + salt + subkey).decode()
with sqlite3.connect(args.demo_db.resolve().as_uri() + '?mode=rw', uri=True) as db:
    assert db.execute('SELECT OfficerId, Username FROM Officers').fetchall() == [
        (demo['officerId'], 'demo.officer')
    ], 'Expected a fresh Development demo database containing only its seeded officer.'
    db.executemany("""
        INSERT INTO Officers (BadgeNumber, FirstName, LastName, Username, PasswordHash, Role, ActiveStatus)
        VALUES (?, 'Synthetic', 'Staff', ?, ?, ?, 1)
        """, [(admin_name, admin_name, admin_hash, 'Admin'),
              (legacy_name, legacy_name, legacy_password, 'Officer'),
              *((username, username, admin_hash, role) for role, username in pending_roles.items())])

admin = request('/api/Auth/Login', 'POST', {'username': admin_name, 'password': admin_password})
assert admin['role'] == 'Admin'
request('/api/Auth/Login', 'POST', {'username': legacy_name, 'password': legacy_password}, expect=401)
request('/api/Auth/Register', 'POST', {**registration, 'role': 'Admin'}, admin['token'], expect=400)
request('/api/Auth/Register', 'POST', registration, admin['token'])
login = request('/api/Auth/Login', 'POST', {'username': name, 'password': password})
assert login['role'] == 'Officer'
other = login['token']
other_login_officer_id = login['officerId']
request('/api/Auth/Login', 'POST', {'username': name, 'password': 'WrongPassword!'}, expect=401)
assert request('/api/BlotterRecords', token=other) == []
assert request('/api/agent/runs', token=other) == []
request('/api/BlotterRecords/' + str(source['recordId']), token=other, expect=404)
request('/api/agent/runs/' + run['id'], token=other, expect=404)
request('/api/agent/runs/' + run['id'] + '/review', 'POST', {'decision': 'accepted'}, other, expect=404)
blocked = request('/api/agent/runs', 'POST', {'workflow': 'incident_summary', 'recordId': source['recordId']}, other)
assert blocked['status'] == 'failed' and blocked['result'] is None
request('/api/BlotterRecords', 'POST', {'categoryId': 1, 'location': 'Synthetic', 'narrative': 'Synthetic'}, other, expect=400)
created = request('/api/BlotterRecords', 'POST', {'categoryId': 1, 'location': 'Synthetic test location',
                  'narrative': 'Synthetic smoke test incident.', 'incidentDate': '2026-11-24T08:00:00Z'}, other, expect=201)
assert created['status'] == 'Pending'
assert len(request('/api/BlotterRecords', token=other)) == 1
assert request('/api/agent/runs/' + run['id'], token=token)['status'] == 'accepted'

# Formal blotters, exports, and publishing use explicit route and record scopes.
detail = '/api/BlotterRecords/' + str(created['recordId'])
foreign = '/api/BlotterRecords/' + str(source['recordId'])
archive = detail + '/Archive'
update = {'narrative': 'Updated synthetic incident.', 'status': 'Ongoing'}
advisory = {'message': 'Synthetic advisory for permission verification.', 'severity': 'Critical',
            'expiresAtUtc': (datetime.now(timezone.utc) + timedelta(hours=1)).isoformat()}
request('/api/BlotterRecords/Public', expect=410)
request('/api/BlotterRecords', expect=401)
request(detail, expect=401)
request(detail, 'PUT', update, expect=401)
request(archive, 'POST', expect=401)
request('/api/BlotterRecords/Export', expect=401)
request('/api/Announcements', 'POST', advisory, expect=401)

for role, username in pending_roles.items():
    pending_login = request('/api/Auth/Login', 'POST', {'username': username, 'password': admin_password})
    assert pending_login['role'] == role
    restricted = pending_login['token']
    request('/api/Categories', token=restricted)
    request('/api/BlotterRecords', token=restricted, expect=403)
    request(detail, token=restricted, expect=403)
    request(detail, 'PUT', update, restricted, expect=403)
    request(archive, 'POST', token=restricted, expect=403)
    request('/api/BlotterRecords/Export', token=restricted, expect=403)
    request('/api/Announcements', 'POST', advisory, restricted, expect=403)
    request('/api/Residents', token=restricted, expect=403)
    request('/api/agent/runs', token=restricted, expect=403)

request(foreign, 'PUT', update, other, expect=404)
request(foreign + '/Archive', 'POST', token=other, expect=404)
request(foreign, 'DELETE', token=other, expect=404)
request('/api/BlotterRecords/Export', token=other, expect=403)
request('/api/Announcements', 'POST', advisory, other, expect=403)
assert request(detail, token=other)['recordId'] == created['recordId']
request(detail, 'PUT', update, other, expect=204)
assert request(detail, token=other)['status'] == 'Ongoing'

admin_token = admin['token']
admin_records = request('/api/BlotterRecords', token=admin_token)
assert {source['recordId'], created['recordId']} <= {row['recordId'] for row in admin_records}
assert request(detail, token=admin_token)['recordId'] == created['recordId']
request(detail, 'PUT', update, admin_token, expect=204)
request('/api/Announcements/Manage', expect=401)
request('/api/Announcements/Manage', token=other, expect=403)
request('/api/Announcements', 'POST', {**advisory, 'severity': 'Plain'}, admin_token, expect=400)
request('/api/Announcements', 'POST', {**advisory, 'expiresAtUtc': '2000-01-01T00:00:00Z'}, admin_token, expect=400)
draft = request('/api/Announcements', 'POST', advisory, admin_token, expect=201)
assert draft['stage'] == 'Draft'
advisory_id = '/api/Announcements/' + str(draft['announcementId'])
assert request('/api/Announcements/Manage', token=admin_token)[0]['stage'] == 'Draft'
assert request('/api/Announcements/Published') == []
request('/api/Announcements/Active', expect=404)
request(advisory_id + '/Publish', 'POST', token=admin_token, expect=409)
request(advisory_id + '/Review', 'POST', token=other, expect=403)
request(advisory_id + '/Publish', 'POST', expect=401)
request(advisory_id + '/Publish', 'POST', token=other, expect=403)

advisory['message'] = 'Reviewed synthetic advisory'
request(advisory_id, 'PUT', advisory, admin_token, expect=204)
request(advisory_id + '/Review', 'POST', token=admin_token, expect=204)
request(advisory_id + '/Review', 'POST', token=admin_token, expect=204)
assert request('/api/Announcements/Manage', token=admin_token)[0]['stage'] == 'Reviewed'
request(advisory_id, 'PUT', advisory, admin_token, expect=409)
assert request('/api/Announcements/Published') == []
request('/api/Announcements/Active', expect=404)
request(advisory_id + '/Publish', 'POST', token=other, expect=403)
request(advisory_id + '/Publish', 'POST', token=admin_token, expect=204)
request(advisory_id + '/Publish', 'POST', token=admin_token, expect=204)
published = request('/api/Announcements/Active')
assert published['message'] == advisory['message'] and published['severity'] == 'Critical'
assert datetime.fromisoformat(published['expiresAtUtc']) == datetime.fromisoformat(advisory['expiresAtUtc'])
assert set(published) == {'message', 'datePosted', 'severity', 'expiresAtUtc'}
assert request('/api/Announcements/Published') == [published]
assert request('/api/Announcements/Manage', token=admin_token)[0]['stage'] == 'Published'

# Expiry is enforced on every read, even if the stored active flag is still true.
with sqlite3.connect(args.demo_db.resolve().as_uri() + '?mode=rw', uri=True) as db:
    db.execute('UPDATE Announcements SET ExpiresAtUtc = ? WHERE Id = ?',
               ('2000-01-01 00:00:00', draft['announcementId']))
    assert db.execute('SELECT IsActive FROM Announcements WHERE Id = ?', (draft['announcementId'],)).fetchone() == (1,)
assert request('/api/Announcements/Published') == []
request('/api/Announcements/Active', expect=404)
assert request('/api/Announcements/Manage', token=admin_token)[0]['isActive'] is False
assert created['trackingNumber'] in request('/api/BlotterRecords/Export', token=admin_token)

request(archive, 'POST', token=other, expect=204)
request(detail, 'DELETE', token=other, expect=204)
assert request(detail, token=other)['status'] == 'Archived'
assert request('/api/BlotterRecords', token=other) == []
assert request('/api/BlotterRecords?includeArchived=true', token=other)[0]['recordId'] == created['recordId']
request(detail, 'PUT', update, other, expect=409)
request(detail, 'PUT', update, admin_token, expect=409)
assert created['trackingNumber'] not in request('/api/BlotterRecords/Export', token=admin_token)
assert created['trackingNumber'] in request('/api/BlotterRecords/Export?includeArchived=true', token=admin_token)
request(foreign + '/Archive', 'POST', token=admin_token, expect=204)
assert request(foreign, token=admin_token)['status'] == 'Archived'
# Resident onboarding uses its own identities and creates pending profiles.
resident_username = 'resident.' + uuid.uuid4().hex[:10]
resident_password = uuid.uuid4().hex + '!a1'
resident_registration = {
    'username': resident_username, 'password': resident_password, 'firstName': 'Synthetic',
    'lastName': 'Resident', 'address': 'Synthetic address', 'verificationStatus': 'Approved',
    'verifiedAtUtc': '2026-01-01T00:00:00Z', 'role': 'Admin'
}
resident_credentials = {'username': resident_username, 'password': resident_password}
report = {'incidentDate': '2026-01-01T00:00:00Z', 'location': 'Synthetic location',
          'narrative': 'A synthetic incident for permission verification.'}
assert request('/api/resident/register', 'POST', resident_registration, expect=201) == {'verificationStatus': 'Pending'}
request('/api/resident/register', 'POST', {**resident_registration, 'username': resident_username.upper()}, expect=409)
request('/api/Auth/Login', 'POST', resident_credentials, expect=401)
request('/api/resident/login', 'POST', {'username': name, 'password': password}, expect=401)
request('/api/resident/login', 'POST', {**resident_credentials, 'password': 'incorrect'}, expect=401)
resident_token = request('/api/resident/login', 'POST', resident_credentials)['token']
request(advisory_id + '/Publish', 'POST', token=resident_token, expect=403)
request('/api/resident/profile', expect=401)
request('/api/resident/profile', token=token, expect=403)
request('/api/Auth/Me', token=resident_token, expect=403)
request('/api/BlotterRecords', token=resident_token, expect=403)
request('/api/Auth/Register', 'POST', registration, resident_token, expect=403)
profile = request('/api/resident/profile', token=resident_token)
assert profile['verificationStatus'] == 'Pending'
assert set(profile) == {'firstName', 'lastName', 'address', 'contactNumber', 'verificationStatus'}
request('/api/resident/incident-reports', 'POST', report, expect=401)
request('/api/resident/incident-reports', 'POST', report, token, expect=403)
request('/api/resident/incident-reports', 'POST', report, resident_token, expect=403)

# Approval is a test fixture only while the barangay's reviewer policy is pending.
with sqlite3.connect(args.resident_db.resolve().as_uri() + '?mode=rw', uri=True) as db:
    assert db.execute('SELECT count(*) FROM ResidentIncidentReports').fetchone() == (0,)
    stored = db.execute('SELECT Id, PasswordHash, VerifiedAtUtc FROM ResidentProfiles WHERE Username = ?',
                        (resident_username.upper(),)).fetchone()
    assert stored and stored[1] != resident_password and stored[2] is None
    db.execute('UPDATE ResidentProfiles SET VerifiedAtUtc = ? WHERE Id = ?', ('2026-01-01 00:00:00', stored[0]))

assert request('/api/resident/profile', token=resident_token)['verificationStatus'] == 'Approved'
request('/api/resident/incident-reports', 'POST', {'location': report['location'], 'narrative': report['narrative']},
        resident_token, expect=400)
receipt = request('/api/resident/incident-reports', 'POST', report, resident_token, expect=201)
assert receipt['status'] == 'Submitted'
with sqlite3.connect(args.resident_db.resolve().as_uri() + '?mode=rw', uri=True) as db:
    filed = db.execute('SELECT Id, ResidentProfileId FROM ResidentIncidentReports').fetchall()
    assert len(filed) == 1 and filed[0][0].lower() == receipt['reportId'] and filed[0][1] == stored[0]

assert request('/api/resident/incident-reports', 'POST', report, resident_token) == receipt
resident_detail = '/api/resident/incident-reports/' + receipt['reportId']
queue = '/api/staff/incident-intake'
item = queue + '/' + receipt['reportId']
category_review = {'decision': 'Approved', 'categoryId': 1}
request(queue, expect=401)
request(queue, token=token, expect=403)
request(queue, token=resident_token, expect=403)
request(item, token=token, expect=403)
request(item + '/review', 'POST', category_review, resident_token, expect=403)
request(item + '/convert', 'POST', token=token, expect=403)
request(resident_detail, token=admin_token, expect=403)
assert request(resident_detail, token=resident_token)['reportId'] == receipt['reportId']

second_username = 'resident.' + uuid.uuid4().hex[:10]
request('/api/resident/register', 'POST', {**resident_registration, 'username': second_username}, expect=201)
second_token = request('/api/resident/login', 'POST',
                       {'username': second_username, 'password': resident_password})['token']
request(resident_detail, token=second_token, expect=404)

assert [row['reportId'] for row in request(queue, token=admin_token)] == [receipt['reportId']]
before = request(item, token=admin_token)
assert before['status'] == 'Submitted' and before['formalRecordId'] is None
assert 'residentProfileId' not in before and 'address' not in before
request(item + '/convert', 'POST', token=admin_token, expect=409)
request(item + '/review', 'POST', {'decision': 'Approved'}, admin_token, expect=400)
request(item + '/review', 'POST', {'decision': 'Approved', 'categoryId': 2147483647}, admin_token, expect=400)
request(item + '/review', 'POST', {'decision': 'Other'}, admin_token, expect=400)
approved = request(item + '/review', 'POST', category_review, admin_token)
assert approved['decision'] == 'Approved' and approved['reviewerOfficerId'] == admin['officerId']
assert request(item + '/review', 'POST', category_review, admin_token) == approved
request(item + '/review', 'POST', {'decision': 'Rejected'}, admin_token, expect=409)
assert request(item, token=admin_token)['formalRecordId'] is None
assert request(queue, token=admin_token) == []
assert request(queue + '?includeReviewed=true', token=admin_token)[0]['status'] == 'Approved'

coordinates = {'latitude': 14.71, 'longitude': 120.97}
request(item + '/convert', 'POST', {'latitude': 14.71}, admin_token, expect=400)
request(item + '/convert', 'POST', {'latitude': 91, 'longitude': 120.97}, admin_token, expect=400)
# Fail the dependent INSERT inside the operational database, after the formal insert.
with sqlite3.connect(args.demo_db.resolve().as_uri() + '?mode=rw', uri=True) as db:
    db.execute("""
        CREATE TRIGGER smoke_fail_coordinate_insert
        BEFORE INSERT ON BlotterRecordDetails
        WHEN NEW.Latitude IS NOT NULL
        BEGIN SELECT RAISE(ABORT, 'Synthetic linked write failure'); END
        """)

try:
    request(item + '/convert', 'POST', coordinates, admin_token, expect=500)
    failed = request(item, token=admin_token)
    assert failed['status'] == 'Approved' and failed['formalRecordId'] is None
    expected_tracking = 'RI-' + uuid.UUID(receipt['reportId']).hex
    with sqlite3.connect(args.demo_db.resolve().as_uri() + '?mode=rw', uri=True) as db:
        assert db.execute('SELECT count(*) FROM BlotterRecords WHERE TrackingNumber = ?',
                          (expected_tracking,)).fetchone() == (0,)
        assert db.execute('SELECT count(*) FROM BlotterRecordDetails WHERE Latitude IS NOT NULL').fetchone() == (0,)
finally:
    with sqlite3.connect(args.demo_db.resolve().as_uri() + '?mode=rw', uri=True) as db:
        db.execute('DROP TRIGGER smoke_fail_coordinate_insert')

filed = request(item + '/convert', 'POST', coordinates, admin_token, expect=201)
assert request(item + '/convert', 'POST', coordinates, admin_token) == filed
assert request(item + '/convert', 'POST', token=admin_token) == filed
request(item + '/convert', 'POST', {**coordinates, 'latitude': 14.72}, admin_token, expect=409)
assert request(item, token=admin_token)['formalRecordId'] == filed['recordId']
assert request(item, token=admin_token)['status'] == 'Converted'
formal_path = '/api/BlotterRecords/' + str(filed['recordId'])
formal = request(formal_path, token=admin_token)
assert formal['narrative'] == report['narrative'] and formal['status'] == 'Pending'
assert formal['coordinates'] == coordinates and formal['verifiedAtUtc'] is None
request(formal_path, token=other, expect=404)
request(formal_path + '/Verify', 'POST', token=other, expect=404)
request(formal_path + '/Verify', 'POST', token=resident_token, expect=403)
assert request('/api/BlotterRecords?trackingNumber=' + filed['trackingNumber'], token=other) == []
request(formal_path + '/Verify', 'POST', token=admin_token, expect=204)
verified = request(formal_path, token=admin_token)
assert verified['verifiedAtUtc'] and verified['verifiedByOfficerId'] == admin['officerId']
request(formal_path + '/Verify', 'POST', token=admin_token, expect=204)
assert request(formal_path, token=admin_token)['verifiedAtUtc'] == verified['verifiedAtUtc']
history = ('/api/BlotterRecords?trackingNumber=' + filed['trackingNumber'] +
           '&categoryId=1&incidentFrom=2026-01-01T00:00:00Z&incidentBefore=2026-01-02T00:00:00Z&verified=true')
assert [row['recordId'] for row in request(history, token=admin_token)] == [filed['recordId']]
assert request(history, token=admin_token)[0]['coordinates'] is None
request('/api/BlotterRecords?incidentFrom=2026-01-02T00:00:00Z&incidentBefore=2026-01-01T00:00:00Z',
        token=admin_token, expect=400)
request(formal_path, 'PUT', {'narrative': 'Corrected synthetic narrative.', 'status': 'Ongoing'},
        admin_token, expect=204)
assert request(formal_path, token=admin_token)['verifiedAtUtc'] is None
request(formal_path + '/Verify', 'POST', token=admin_token, expect=204)
request(formal_path + '/Archive', 'POST', token=admin_token, expect=204)
archived = request(formal_path, token=admin_token)
assert archived['status'] == 'Archived' and archived['statusBeforeArchive'] == 'Ongoing'
assert archived['archivedAtUtc'] and archived['verifiedAtUtc'] and archived['coordinates'] == coordinates
request(formal_path, 'DELETE', token=admin_token, expect=204)
assert request(formal_path, token=admin_token)['archivedAtUtc'] == archived['archivedAtUtc']
request(formal_path + '/Verify', 'POST', token=admin_token, expect=409)
assert request(history, token=admin_token) == []
assert request(history + '&includeArchived=true', token=admin_token)[0]['recordId'] == filed['recordId']
with sqlite3.connect(args.demo_db.resolve().as_uri() + '?mode=rw', uri=True) as db:
    assert db.execute('SELECT count(*) FROM BlotterRecords WHERE TrackingNumber = ?',
                      (filed['trackingNumber'],)).fetchone() == (1,)
    assert db.execute('SELECT Latitude, Longitude FROM BlotterRecordDetails WHERE RecordId = ?',
                      (filed['recordId'],)).fetchone() == (coordinates['latitude'], coordinates['longitude'])
assert request(item + '/convert', 'POST', coordinates, admin_token) == filed

# An assigned officer may encode and verify a new formal blotter directly.
encoded = request('/api/BlotterRecords', 'POST', {
    'categoryId': 1, 'incidentDate': report['incidentDate'], 'location': report['location'],
    'narrative': 'An officer encoded this synthetic case.', 'coordinates': coordinates
}, other, expect=201)
encoded_path = '/api/BlotterRecords/' + str(encoded['recordId'])
request(encoded_path + '/Verify', 'POST', token=other, expect=204)
assert request(encoded_path, token=other)['coordinates'] == coordinates
request(encoded_path, token=token, expect=404)

# A second approved fixture may file identical details independently.
with sqlite3.connect(args.resident_db.resolve().as_uri() + '?mode=rw', uri=True) as db:
    db.execute('UPDATE ResidentProfiles SET VerifiedAtUtc = ? WHERE Username = ?',
               ('2026-01-01 00:00:00', second_username.upper()))
second = request('/api/resident/incident-reports', 'POST', report, second_token, expect=201)
assert second['reportId'] != receipt['reportId']
second_item = queue + '/' + second['reportId']
rejected = request(second_item + '/review', 'POST', {'decision': 'Rejected'}, admin_token)
assert rejected['decision'] == 'Rejected'
request(second_item + '/convert', 'POST', token=admin_token, expect=409)

with sqlite3.connect(args.resident_db.resolve().as_uri() + '?mode=rw', uri=True) as db:
    db.execute('UPDATE ResidentProfiles SET VerifiedAtUtc = NULL WHERE Id = ?', (stored[0],))
request('/api/resident/incident-reports', 'POST', report, resident_token, expect=403)

# A formal case has its own restricted mediation history and immutable change snapshots.
party = request('/api/Residents', 'POST', {
    'firstName': 'Synthetic', 'lastName': 'Complainant', 'address': 'Synthetic address', 'zone': 'Fixture'
}, admin_token, expect=201)
mediation_case = request('/api/BlotterRecords', 'POST', {
    'categoryId': 1, 'incidentDate': report['incidentDate'], 'location': report['location'],
    'narrative': 'Synthetic case for mediation.', 'complainantId': party['residentId']
}, other, expect=201)
case_base = '/api/BlotterRecords/' + str(mediation_case['recordId'])
mediation = case_base + '/mediation'
schedule = {'startsAt': '2026-12-10T10:00:00+08:00', 'venue': 'Synthetic Room A'}

request(mediation, expect=401)
request(mediation, token=other, expect=403)
request(mediation, token=resident_token, expect=403)
lupon_token = request('/api/Auth/Login', 'POST',
                      {'username': pending_roles['Lupon'], 'password': admin_password})['token']
request(mediation, token=lupon_token, expect=403)
request(mediation + '/hearings', 'POST', schedule, lupon_token, expect=403)
request(mediation + '/hearings', 'POST', {'venue': 'Synthetic Room A'}, admin_token, expect=400)
assert request(mediation, token=admin_token)['hearings'] == []

scheduled = request(mediation + '/hearings', 'POST', schedule, admin_token, expect=201)
hearing_id = scheduled['hearingId']
hearing_path = mediation + '/hearings/' + hearing_id
assert request(mediation, token=admin_token)['hearings'][0]['startsAtUtc'] == '2026-12-10T02:00:00Z'
request(formal_path + '/mediation/hearings/' + hearing_id + '/schedule', 'PUT', schedule, admin_token, expect=404)
request(hearing_path + '/summons', 'POST', {'party': 'Respondent'}, admin_token, expect=409)
summons = request(hearing_path + '/summons', 'POST', {'party': 'Complainant'}, admin_token, expect=201)
assert request(hearing_path + '/summons', 'POST', {'party': 'Complainant'}, admin_token) == summons

# Verify that the audit shows the actual second administrator who changed the hearing.
second_admin_name = 'smoke.admin.' + uuid.uuid4().hex[:10]
with sqlite3.connect(args.demo_db.resolve().as_uri() + '?mode=rw', uri=True) as db:
    db.execute("""
        INSERT INTO Officers (BadgeNumber, FirstName, LastName, Username, PasswordHash, Role, ActiveStatus)
        VALUES (?, 'Synthetic', 'Alternate Admin', ?, ?, 'Admin', 1)
        """, (second_admin_name, second_admin_name, admin_hash))
second_admin = request('/api/Auth/Login', 'POST', {'username': second_admin_name, 'password': admin_password})
second_admin_token = second_admin['token']
reschedule = {'startsAt': '2026-12-11T11:30:00+08:00', 'venue': 'Synthetic Room B'}
request(hearing_path + '/schedule', 'PUT', reschedule, second_admin_token, expect=204)
request(hearing_path + '/schedule', 'PUT', reschedule, second_admin_token, expect=204)
replacement = request(hearing_path + '/summons', 'POST', {'party': 'Complainant'}, second_admin_token, expect=201)
assert replacement['summonsId'] != summons['summonsId']
outcome = {'outcome': 'Synthetic settlement recorded by the reviewer.'}
request(hearing_path + '/outcome', 'PUT', outcome, admin_token, expect=204)
request(hearing_path + '/outcome', 'PUT', outcome, admin_token, expect=204)
request(hearing_path + '/outcome', 'PUT', {'outcome': 'Changed outcome'}, admin_token, expect=409)
request(hearing_path + '/schedule', 'PUT', schedule, admin_token, expect=409)

history = request(mediation, token=admin_token)
assert history['recordId'] == mediation_case['recordId']
hearing = history['hearings'][0]
assert hearing['startsAtUtc'] == '2026-12-11T03:30:00Z' and hearing['outcome'] == outcome['outcome']
assert [(row['id'], row['hearingStartsAtUtc'], row['venue']) for row in history['summons']] == [
    (summons['summonsId'], '2026-12-10T02:00:00Z', 'Synthetic Room A'),
    (replacement['summonsId'], '2026-12-11T03:30:00Z', 'Synthetic Room B')
]
assert [(change['action'], change['officerId']) for change in history['changes']] == [
    ('Scheduled', admin['officerId']), ('SummonsRecorded', admin['officerId']),
    ('Rescheduled', second_admin['officerId']), ('SummonsRecorded', second_admin['officerId']),
    ('OutcomeRecorded', admin['officerId'])
]
assert history['changes'][0]['startsAtUtc'] == '2026-12-10T02:00:00Z'
assert history['changes'][2]['startsAtUtc'] == '2026-12-11T03:30:00Z'
request(case_base + '/Archive', 'POST', token=admin_token, expect=204)
assert request(mediation, token=admin_token) == history
request(mediation + '/hearings', 'POST', schedule, admin_token, expect=409)

with sqlite3.connect(args.demo_db.resolve().as_uri() + '?mode=rw', uri=True) as db:
    for username, plaintext in ((name, password), (admin_name, admin_password)):
        stored = db.execute('SELECT PasswordHash FROM Officers WHERE Username = ?', (username,)).fetchone()
        assert stored and stored[0] and stored[0] != plaintext
        db.execute('UPDATE Officers SET ActiveStatus = 0 WHERE Username = ?', (username,))

request('/api/Auth/Login', 'POST', {'username': name, 'password': password}, expect=401)
request('/api/Auth/Login', 'POST', {'username': admin_name, 'password': admin_password}, expect=401)
request('/api/Auth/Me', token=other, expect=401)
request('/api/Auth/Register', 'POST', registration, admin['token'], expect=401)

# Application users have no audit mutation surface, even when signed in as an active admin.
for audit_token in (token, second_admin_token):
    for method in ('GET', 'POST', 'PUT', 'DELETE'):
        request('/api/AdministrativeAuditEvents', method, token=audit_token, expect=404)

with sqlite3.connect(args.audit_db.resolve().as_uri() + '?mode=rw', uri=True) as db:
    db.row_factory = sqlite3.Row
    rows = db.execute('SELECT * FROM AdministrativeAuditEvents').fetchall()
    allowed_columns = {'Id', 'OperationId', 'ActorOfficerId', 'Action', 'Resource', 'TargetId',
                       'TimestampUtc', 'Outcome', 'StatusCode'}
    assert rows and set(rows[0].keys()) == allowed_columns
    operations = {}
    for event in rows:
        operations.setdefault(event['OperationId'], []).append(event)
        assert datetime.fromisoformat(event['TimestampUtc']).utcoffset() == timezone.utc.utcoffset(None)
        assert event['TargetId'] in ('collection', 'unknown') or (
            event['TargetId'].isdigit() or str(uuid.UUID(event['TargetId'])) == event['TargetId'])
    assert all(len(events) == 2 and {event['Outcome'] for event in events} & {'Started'}
               for events in operations.values())

    def audited(actor, action, target, outcome='Succeeded', status=None, resource='BlotterRecord'):
        return any(event['ActorOfficerId'] == actor and event['Action'] == action and
                   event['Resource'] == resource and event['TargetId'] == target and
                   event['Outcome'] == outcome and (status is None or event['StatusCode'] == status)
                   for event in rows)

    assert audited(admin['officerId'], 'Read', str(filed['recordId']), status=200)
    assert audited(other_login_officer_id, 'Create', str(encoded['recordId']), status=201)
    assert audited(admin['officerId'], 'Update', str(filed['recordId']), status=204)
    assert audited(admin['officerId'], 'Archive', str(filed['recordId']), status=204)
    assert audited(admin['officerId'], 'Export', 'collection', status=200)
    assert audited(other_login_officer_id, 'Read', str(filed['recordId']), 'Rejected', 404)
    assert audited(admin['officerId'], 'Create', 'collection', 'Failed', 500)
    assert audited(second_admin['officerId'], 'Update', hearing_id, status=204, resource='MediationHearing')
    assert all(event['StatusCode'] not in (401, 403) for event in rows)
    serialized = json.dumps([dict(row) for row in rows])
    for secret in (password, admin_password, resident_password, token, admin_token, resident_token,
                   formal['narrative'], report['narrative'], outcome['outcome'], schedule['venue']):
        assert secret not in serialized

    first_event = rows[0]['Id']
    replacements = (
        ('UPDATE AdministrativeAuditEvents SET Outcome = ? WHERE Id = ?', ('Tampered', first_event)),
        ('DELETE FROM AdministrativeAuditEvents WHERE Id = ?', (first_event,)),
        ('INSERT OR REPLACE INTO AdministrativeAuditEvents SELECT * FROM AdministrativeAuditEvents WHERE Id = ?',
         (first_event,))
    )
    for statement, parameters in replacements:
        try:
            db.execute(statement, parameters)
        except sqlite3.IntegrityError as error:
            assert 'audit event' in str(error).lower()
        else:
            raise AssertionError('The audit store allowed a forbidden mutation')
    assert db.execute('SELECT * FROM AdministrativeAuditEvents').fetchall() == rows

print(f'Passed {checks} API smoke checks, including scoped verification, historical search, transactional filing, archival, mediation, append-only audit events, advisory publication, and the emergency hotline directory.')
