\set ON_ERROR_STOP on
BEGIN;
SET LOCAL search_path = public, extensions, pg_catalog;

SET LOCAL ROLE blottersync_sync;

INSERT INTO public."Officers" ("OfficerId", "BadgeNumber", "FirstName", "LastName", "Username", "PasswordHash")
VALUES (900001, 'TEST-900001', 'Synthetic', 'Officer', 'postgres-fixture', 'not-a-login-credential');
INSERT INTO public."Categories" ("CategoryId", "Name", "SeverityLevel")
VALUES (900001, 'Synthetic category', 1);
INSERT INTO public."Residents" ("ResidentId", "FirstName", "LastName", "Address", "Zone")
VALUES (900001, 'Synthetic', 'Resident', 'Synthetic address', 'Test zone');
INSERT INTO public."BlotterRecords"
    ("RecordId", "TrackingNumber", "CategoryId", "DeskOfficerId", "ComplainantId", "IncidentDate", "Location", "Narrative", "Status")
VALUES
    (900001, 'PG-FIXTURE-900001', 900001, 900001, 900001, TIMESTAMP '2026-01-01', 'Synthetic location', 'Synthetic confidential narrative', 'Pending'),
    (900002, 'PG-FIXTURE-900002', 900001, 900001, NULL, TIMESTAMP '2026-01-01', 'Synthetic location', 'Synthetic confidential narrative', 'Archived');
INSERT INTO public."Announcements" ("Id", "Message", "DatePosted", "PostedByOfficerId", "IsActive")
VALUES
    (900001, 'Synthetic active advisory', TIMESTAMP '2026-01-01', 900001, true),
    (900002, 'Synthetic inactive advisory', TIMESTAMP '2026-01-01', 900001, false);
INSERT INTO public."Announcements"
    ("Id", "Message", "DatePosted", "PostedByOfficerId", "IsActive", "Stage", "Severity", "ExpiresAtUtc")
VALUES
    (900003, 'Synthetic draft advisory', TIMESTAMP '2026-01-01', 900001, true, 'Draft', 'Info', (CURRENT_TIMESTAMP AT TIME ZONE 'UTC') + INTERVAL '1 hour'),
    (900004, 'Synthetic reviewed advisory', TIMESTAMP '2026-01-01', 900001, true, 'Reviewed', 'Warning', (CURRENT_TIMESTAMP AT TIME ZONE 'UTC') + INTERVAL '1 hour'),
    (900005, 'Synthetic expired advisory', TIMESTAMP '2026-01-01', 900001, true, 'Published', 'Critical', (CURRENT_TIMESTAMP AT TIME ZONE 'UTC') - INTERVAL '1 hour'),
    (900006, 'Synthetic published advisory', TIMESTAMP '2026-01-01', 900001, true, 'Published', 'Critical', (CURRENT_TIMESTAMP AT TIME ZONE 'UTC') + INTERVAL '1 hour');
DO $constraints$
BEGIN
    IF (SELECT count(*) FROM public."BlotterRecords" WHERE "RecordId" IN (900001, 900002)) <> 2 THEN
        RAISE EXCEPTION 'Sync role could not read both fixture records';
    END IF;

    IF NOT has_sequence_privilege(current_user, 'public."BlotterRecords_RecordId_seq"', 'UPDATE') THEN
        RAISE EXCEPTION 'Sync role cannot advance record identity';
    END IF;

    BEGIN
        PERFORM 1 FROM blottersync_private."SpatialCoordinates";
        RAISE EXCEPTION 'Sync role can read exact coordinates';
    EXCEPTION WHEN insufficient_privilege THEN NULL;
    END;

    BEGIN
        UPDATE public."BlotterRecords" SET "CategoryId" = -1 WHERE "RecordId" = 900001;
        RAISE EXCEPTION 'Expected record/category foreign key';
    EXCEPTION WHEN foreign_key_violation THEN NULL;
    END;

    BEGIN
        UPDATE public."Announcements" SET "PostedByOfficerId" = -1 WHERE "Id" = 900001;
        RAISE EXCEPTION 'Expected advisory/author foreign key';
    EXCEPTION WHEN foreign_key_violation THEN NULL;
    END;

    BEGIN
        UPDATE public."BlotterRecords" SET "TrackingNumber" = 'PG-FIXTURE-900001' WHERE "RecordId" = 900002;
        RAISE EXCEPTION 'Expected unique tracking number';
    EXCEPTION WHEN unique_violation THEN NULL;
    END;
END
$constraints$;

SET LOCAL ROLE blottersync_spatial_writer;
INSERT INTO blottersync_private."SpatialCoordinates" ("RecordId", "Point")
VALUES (900001, ST_SetSRID(ST_MakePoint(120.97, 14.71), 4326));

SET LOCAL enable_seqscan = off;
DO $spatial$
DECLARE
    plan_line text;
    uses_spatial_index boolean := false;
BEGIN
    BEGIN
        PERFORM 1 FROM public."Officers";
        RAISE EXCEPTION 'Spatial role can read staff credentials';
    EXCEPTION WHEN insufficient_privilege THEN NULL;
    END;

    IF NOT EXISTS (
        SELECT FROM blottersync_private."SpatialCoordinates"
        WHERE "RecordId" = 900001 AND "Point" && ST_MakeEnvelope(120.9, 14.7, 121.0, 14.8, 4326)
    ) THEN
        RAISE EXCEPTION 'PostGIS bounding-box query did not find the fixture';
    END IF;

    FOR plan_line IN EXECUTE $query$
        EXPLAIN SELECT * FROM blottersync_private."SpatialCoordinates"
        WHERE "Point" && ST_MakeEnvelope(120.9, 14.7, 121.0, 14.8, 4326)
    $query$
    LOOP
        uses_spatial_index := uses_spatial_index OR plan_line LIKE '%IX_SpatialCoordinates_Point%';
    END LOOP;
    IF NOT uses_spatial_index THEN
        RAISE EXCEPTION 'Expected the PostGIS GiST index in the bounding-box plan';
    END IF;

    BEGIN
        INSERT INTO blottersync_private."SpatialCoordinates" ("RecordId", "Point")
        VALUES (-1, ST_SetSRID(ST_MakePoint(120.97, 14.71), 4326));
        RAISE EXCEPTION 'Expected coordinate/record foreign key';
    EXCEPTION WHEN foreign_key_violation THEN NULL;
    END;

    BEGIN
        INSERT INTO blottersync_private."SpatialCoordinates" ("RecordId", "Point")
        VALUES (900002, ST_SetSRID(ST_MakePoint(200, 14.71), 4326));
        RAISE EXCEPTION 'Expected longitude validation';
    EXCEPTION WHEN check_violation THEN NULL;
    END;
END
$spatial$;

RESET ROLE;
DO $rls_flags$
DECLARE
    relation regclass;
BEGIN
    FOREACH relation IN ARRAY ARRAY[
        'public."Officers"'::regclass, 'public."Residents"'::regclass,
        'public."BlotterRecords"'::regclass, 'public."Announcements"'::regclass,
        'public."Categories"'::regclass, 'blottersync_private."SpatialCoordinates"'::regclass
    ]
    LOOP
        IF NOT EXISTS (SELECT FROM pg_class WHERE oid = relation AND relrowsecurity AND relforcerowsecurity) THEN
            RAISE EXCEPTION 'Expected forced RLS on %', relation;
        END IF;
    END LOOP;
END
$rls_flags$;

SET LOCAL ROLE blottersync_public_reader;
DO $public_access$
DECLARE
    relation text;
BEGIN
    IF NOT EXISTS (SELECT FROM blottersync_public.active_advisories WHERE message = 'Synthetic active advisory')
        OR NOT EXISTS (SELECT FROM blottersync_public.active_advisories WHERE message = 'Synthetic published advisory')
        OR EXISTS (SELECT FROM blottersync_public.active_advisories WHERE message IN
            ('Synthetic inactive advisory', 'Synthetic draft advisory', 'Synthetic reviewed advisory', 'Synthetic expired advisory')) THEN
        RAISE EXCEPTION 'Public advisory visibility is wrong';
    END IF;

    FOREACH relation IN ARRAY ARRAY['public."Officers"', 'public."Residents"', 'public."BlotterRecords"',
        'public."Categories"', 'public."Announcements"', 'public."__EFMigrationsHistory"',
        'blottersync_private."SpatialCoordinates"']
    LOOP
        BEGIN
            EXECUTE format('SELECT 1 FROM %s LIMIT 1', relation);
            RAISE EXCEPTION 'Public role could query %', relation;
        EXCEPTION WHEN insufficient_privilege THEN NULL;
        END;
    END LOOP;
END
$public_access$;

RESET ROLE;
GRANT SELECT ON public."BlotterRecords" TO blottersync_public_reader;
SET LOCAL ROLE blottersync_public_reader;
DO $rls_fallback$
BEGIN
    IF EXISTS (SELECT FROM public."BlotterRecords") THEN
        RAISE EXCEPTION 'RLS exposed confidential rows after a temporary SELECT grant';
    END IF;
END
$rls_fallback$;

ROLLBACK;
\echo PostgreSQL verification passed: constraints, PostGIS GiST, public view, denied base-table reads and RLS fallback.
