#!/usr/bin/env python3
"""Exercise a running Development demo API; never touches a live cloud store."""
import argparse
import base64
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
advisory = 'Synthetic advisory for permission verification.'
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
request('/api/Announcements', 'POST', advisory, admin_token)
published = request('/api/Announcements/Active')
assert published['message'] == advisory and set(published) == {'message', 'datePosted'}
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
with sqlite3.connect(args.demo_db.resolve().as_uri() + '?mode=rw', uri=True) as db:
    for username, plaintext in ((name, password), (admin_name, admin_password)):
        stored = db.execute('SELECT PasswordHash FROM Officers WHERE Username = ?', (username,)).fetchone()
        assert stored and stored[0] and stored[0] != plaintext
        db.execute('UPDATE Officers SET ActiveStatus = 0 WHERE Username = ?', (username,))

request('/api/Auth/Login', 'POST', {'username': name, 'password': password}, expect=401)
request('/api/Auth/Login', 'POST', {'username': admin_name, 'password': admin_password}, expect=401)
request('/api/Auth/Me', token=other, expect=401)
request('/api/Auth/Register', 'POST', registration, admin['token'], expect=401)
print(f'Passed {checks} API smoke checks: staff provisioning, login, scope isolation, drafts, immutable reviews and explicit filing.')
