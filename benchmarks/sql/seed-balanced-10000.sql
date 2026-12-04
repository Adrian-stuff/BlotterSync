\set ON_ERROR_STOP on
-- Run with psql on a fresh, migrated PostgreSQL/PostGIS test database as its
-- local administrator. The six fixture tables must be empty. Total: 10,000.
BEGIN;
LOCK TABLE public."Officers", public."Categories", public."Residents",
    public."BlotterRecords", public."Announcements",
    blottersync_private."SpatialCoordinates" IN ACCESS EXCLUSIVE MODE;

DO $empty$
BEGIN
    IF EXISTS (SELECT FROM public."Officers") OR EXISTS (SELECT FROM public."Categories")
        OR EXISTS (SELECT FROM public."Residents") OR EXISTS (SELECT FROM public."BlotterRecords")
        OR EXISTS (SELECT FROM public."Announcements")
        OR EXISTS (SELECT FROM blottersync_private."SpatialCoordinates") THEN
        RAISE EXCEPTION 'Use an empty, migrated test database for this fixture';
    END IF;
END
$empty$;

INSERT INTO public."Officers" ("BadgeNumber", "FirstName", "LastName", "Username", "PasswordHash")
SELECT 'BAL-' || i, 'Synthetic', 'Staff ' || i, 'balanced-staff-' || i, 'fixture-no-login'
FROM generate_series(1, 100) AS g(i);

INSERT INTO public."Residents" ("FirstName", "LastName", "Address", "Zone")
SELECT 'Synthetic', 'Citizen ' || i, 'Synthetic address ' || i, 'Zone ' || (1 + (i - 1) % 5)
FROM generate_series(1, 100) AS g(i);

INSERT INTO public."Categories" ("Name", "SeverityLevel")
SELECT 'Balanced fixture category ' || i, 1 + (i - 1) % 4
FROM generate_series(1, 8) AS g(i);

INSERT INTO public."BlotterRecords"
    ("TrackingNumber", "CategoryId", "DeskOfficerId", "IncidentDate", "ReportedDate",
     "Location", "Narrative", "Status", "ComplainantId")
SELECT 'BAL-' || lpad((cycle * 100 + staff_no + 1)::text, 5, '0'),
       category."CategoryId", staff."OfficerId", incident.at_utc, incident.at_utc + interval '1 hour',
       'Synthetic zone ' || (1 + staff_no % 5), 'Synthetic incident for database testing.',
       CASE WHEN cycle % 10 = 0 THEN 'Archived' WHEN cycle % 3 = 0 THEN 'Resolved' ELSE 'Pending' END,
       citizen."ResidentId"
FROM generate_series(0, 79) AS rounds(cycle)
CROSS JOIN generate_series(0, 99) AS roster(staff_no)
CROSS JOIN LATERAL (SELECT timestamp '2025-01-01' + (cycle * 100 + staff_no) * interval '1 hour' AS at_utc) AS incident
JOIN public."Officers" staff ON staff."Username" = 'balanced-staff-' || (staff_no + 1)
JOIN public."Residents" citizen ON citizen."LastName" = 'Citizen ' || (1 + (staff_no + cycle) % 100)
JOIN public."Categories" category ON category."Name" = 'Balanced fixture category ' || (1 + (staff_no + cycle) % 8);

-- First ten rounds give every staff account and citizen ten linked points.
INSERT INTO blottersync_private."SpatialCoordinates" ("RecordId", "Point")
SELECT cases."RecordId", ST_SetSRID(ST_MakePoint(
    120.95 + ((i - 1) % 100) * 0.0004, 14.68 + ((i - 1) / 100) * 0.0004), 4326)
FROM generate_series(1, 1000) AS g(i)
JOIN public."BlotterRecords" cases ON cases."TrackingNumber" = 'BAL-' || lpad(i::text, 5, '0');

INSERT INTO public."Announcements"
    ("Message", "DatePosted", "PostedByOfficerId", "IsActive", "Stage", "Severity", "ExpiresAtUtc")
SELECT 'Synthetic advisory ' || i, timestamp '2025-01-01' + i * interval '6 hours', staff."OfficerId",
       i % 4 <> 0, (ARRAY['Draft', 'Reviewed', 'Published'])[1 + (i - 1) % 3],
       (ARRAY['Info', 'Warning', 'Critical'])[1 + (i - 1) % 3],
       timestamp '2025-01-01' + i * interval '6 hours' + interval '7 days'
FROM generate_series(1, 792) AS g(i)
JOIN public."Officers" staff ON staff."Username" = 'balanced-staff-' || (1 + (i - 1) % 100);

DO $verify$
BEGIN
    IF (SELECT count(*) FROM public."BlotterRecords") <> 8000
        OR (SELECT count(*) FROM public."Officers") <> 100
        OR (SELECT count(*) FROM public."Residents") <> 100
        OR (SELECT count(*) FROM public."Categories") <> 8
        OR (SELECT count(*) FROM public."Announcements") <> 792
        OR (SELECT count(*) FROM blottersync_private."SpatialCoordinates") <> 1000
        OR (SELECT count(*) FROM (SELECT "DeskOfficerId" FROM public."BlotterRecords"
            GROUP BY "DeskOfficerId" HAVING count(*) = 80) AS staff_balanced) <> 100
        OR (SELECT count(*) FROM (SELECT "ComplainantId" FROM public."BlotterRecords"
            WHERE "ComplainantId" IS NOT NULL GROUP BY "ComplainantId" HAVING count(*) = 80) AS citizens_balanced) <> 100
    THEN
        RAISE EXCEPTION 'Fixture row counts or assignments are incorrect';
    END IF;
END
$verify$;
COMMIT;
ANALYZE;

WITH counts(table_name, row_count) AS (
    SELECT 'Cases', count(*) FROM public."BlotterRecords"
    UNION ALL SELECT 'Staff accounts', count(*) FROM public."Officers"
    UNION ALL SELECT 'Citizens', count(*) FROM public."Residents"
    UNION ALL SELECT 'Categories', count(*) FROM public."Categories"
    UNION ALL SELECT 'Advisories', count(*) FROM public."Announcements"
    UNION ALL SELECT 'Spatial points', count(*) FROM blottersync_private."SpatialCoordinates"
)
SELECT table_name, row_count FROM counts
UNION ALL SELECT 'Total', sum(row_count) FROM counts;

SELECT 'Staff' AS assignment, count(*) AS people, min(cases) AS min_cases, max(cases) AS max_cases
FROM (SELECT count(*) AS cases FROM public."BlotterRecords" GROUP BY "DeskOfficerId") AS staff_counts
UNION ALL
SELECT 'Citizen', count(*), min(cases), max(cases)
FROM (SELECT count(*) AS cases FROM public."BlotterRecords" GROUP BY "ComplainantId") AS citizen_counts;
