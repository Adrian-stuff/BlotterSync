\set ON_ERROR_STOP on
BEGIN;
INSERT INTO public."Officers" ("OfficerId","BadgeNumber","FirstName","LastName","Username","PasswordHash")
SELECT i, 'BENCH-' || i, 'Synthetic', 'Officer ' || i, 'bench-officer-' || i, 'fixture-no-login'
FROM generate_series(1,20) AS g(i);
INSERT INTO public."Categories" ("CategoryId","Name","SeverityLevel")
SELECT i, 'Synthetic category ' || i, 1+(i%4) FROM generate_series(1,8) AS g(i);
INSERT INTO public."Residents" ("ResidentId","FirstName","LastName","Address","Zone")
SELECT i, 'Synthetic', 'Resident ' || i, 'Fixture ' || i, 'Zone ' || (1+i%5)
FROM generate_series(1,400) AS g(i);
INSERT INTO public."BlotterRecords"
("RecordId","TrackingNumber","CategoryId","DeskOfficerId","IncidentDate","ReportedDate",
 "Location","Narrative","Status","ComplainantId","RespondentId")
SELECT i, 'SYN-' || lpad(i::text,5,'0'), 1+(i-1)%8, 1+(i-1)%20,
       timestamp '2025-01-01' + (i-1)*interval '1 hour',
       timestamp '2025-01-01' + i*interval '1 hour',
       'Synthetic zone ' || (1 + i%5), 'Synthetic benchmark narrative. ' || repeat('Fixture text. ',6+i%14),
       CASE WHEN i%11=0 THEN 'Archived' WHEN i%3=0 THEN 'Resolved' ELSE 'Pending' END,
       CASE WHEN i%5<>0 THEN 1+(i-1)%400 END,
       CASE WHEN i%7=0 THEN 1+(i+211)%400 END
FROM generate_series(1,10000) AS g(i);
INSERT INTO blottersync_private."SpatialCoordinates" ("RecordId","Point")
SELECT i, ST_SetSRID(ST_MakePoint(120.95 + ((i-1)%100)*0.0004, 14.68 + ((i-1)/100)*0.0004),4326)
FROM generate_series(1,10000) AS g(i);
INSERT INTO public."Announcements" ("Id","Message","DatePosted","PostedByOfficerId","IsActive","Stage","Severity","ExpiresAtUtc")
SELECT i, 'Synthetic advisory ' || i,
       timestamp '2025-01-01' + i*interval '6 hours', 1+i%20, i%5<>0,
       CASE WHEN i%20 IN (1,2,3) THEN 'Published' WHEN i%17=0 THEN NULL
            WHEN i%3=0 THEN 'Reviewed' ELSE 'Draft' END,
       CASE WHEN i%13=0 THEN 'Warning' ELSE 'Info' END,
       CASE WHEN i%7=0 THEN NULL WHEN i%4=0 THEN timestamp '2025-12-01'
            ELSE timestamp '2026-12-31' END
FROM generate_series(1,2000) AS g(i);
COMMIT;
ANALYZE;
