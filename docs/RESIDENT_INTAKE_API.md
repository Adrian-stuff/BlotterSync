# Resident incident intake API

Residents must sign in with a resident account. The review queue requires an active administrator. The proposal does not assign intake review to another staff role, so that delegation remains pending. Resident verification evidence and profile approval remain outside this workflow.

| Method and path | Input | Result |
| --- | --- | --- |
| POST /api/resident/incident-reports | `incidentDate` as an ISO 8601 date-time with offset, `location` up to 255 characters, and `narrative` up to 12,000 characters | 201 with `reportId` and `status` for a new submission. 200 with the same receipt for the same resident, normalized incident time, trimmed location and trimmed narrative. 403 if their profile is unverified. |
| GET /api/resident/incident-reports/{id} | Report UUID | 200 with the resident's own report and review status. 404 if it is missing or belongs to a different resident. |
| GET /api/staff/incident-intake | Optional `includeReviewed` (default false), `offset` (default 0), `limit` (default 25, maximum 100) | 200 with queue summaries and review decisions. |
| GET /api/staff/incident-intake/{id} | Report UUID | 200 with incident content, review metadata when present, and `formalRecordId` after conversion. 404 for an unknown report. The response omits the resident profile. |
| POST /api/staff/incident-intake/{id}/review | `decision` of `Approved` with an existing `categoryId`, or `Rejected` without a category | 200 with the recorded, immutable decision and reviewer. Repeating the decision returns the existing review. A different decision on an already reviewed report returns 409. |
| POST /api/staff/incident-intake/{id}/convert | Report UUID and optional JSON with both latitude and longitude | 201 with the formal record ID and tracking number after an approved review. A retry returns 200 with the same record. A pending or rejected submission or a retry with conflicting coordinates returns 409. |

Missing or invalid authentication returns 401. An authenticated caller outside the required role receives 403. Invalid payloads return 400. A review does not itself create a formal record. Conversion assigns the new blotter to the administrator who performs it, uses the approved category, and starts the blotter at Pending. Its unique tracking number links it durably to the intake report, so a retry after an interrupted response returns the existing record. No resident identity or verification details are copied into the formal blotter. Reassignment and reopening a final intake decision require separate policy.

## Formal blotter workflow

- `POST /api/BlotterRecords` accepts optional `coordinates: { latitude, longitude }` for authorized encoding. An intake conversion accepts the coordinate object directly as its optional body. Both coordinates are required when provided. Formal filing and the coordinate row commit together in the operational database.
- `POST /api/BlotterRecords/{id}/Verify` records the assigned officer or administrator and verification time. Repeat calls preserve the original verification. A narrative edit clears verification. Archived records cannot be edited or newly verified.
- `GET /api/BlotterRecords` supports exact `trackingNumber`, `categoryId`, inclusive `incidentFrom`, exclusive `incidentBefore`, and `verified` alongside existing filters. Set `includeArchived=true` to include archived records within the same record scope.
- `POST /api/BlotterRecords/{id}/Archive` and legacy `DELETE /api/BlotterRecords/{id}` retain the record. New archives remember the previous status and UTC archive time. Older archived rows can lack that metadata.
- Exact coordinates are visible only on scoped staff detail. The local detail table is private to the operational database and is not copied by the PostgreSQL sync worker. Back it up with the existing operational store.

## Mediation and case history

Use the base path `/api/BlotterRecords/{recordId}/mediation`. Mediation is administrator-only while the barangay decides which cases Lupon members can access and who can change hearings. Desk officer access to an assigned blotter does not grant mediation access.

| Method and relative path | Contract |
| --- | --- |
| GET the base path | Returns hearings, summons records, and change history for that formal case. Archived cases retain read access. |
| POST /hearings | Accepts `startsAt` as an ISO 8601 date-time with offset and a `venue`. Returns 201 with the hearing ID. |
| PUT /hearings/{hearingId}/schedule | Accepts the same fields. Records a reschedule with an actor and the new schedule. Repeating the same schedule returns 204 without a second history entry. |
| POST /hearings/{hearingId}/summons | Accepts `party` of `Complainant` or `Respondent`, which must already be linked to the formal case. Records the summons and schedule at the time of issuance. This endpoint does not send or confirm delivery. Repeating the request for the same hearing time and venue returns 200 with the existing ID. |
| PUT /hearings/{hearingId}/outcome | Accepts a nonempty `outcome` up to 4,000 characters. A recorded outcome closes that hearing to further scheduling or summons changes. |

Each history entry records the staff officer ID, UTC timestamp, action, and relevant schedule or outcome. Hearing changes and history are written in one operational database transaction. An unknown case or a hearing from another case returns 404. Writes to archived cases return 409. Mediation records remain in the private operational database.
