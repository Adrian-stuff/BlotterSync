using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlotterSync.Migrations;

public partial class PostgreSqlPrivacyAndSpatial : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Announcements_PostedByOfficerId",
            table: "Announcements",
            column: "PostedByOfficerId");

        migrationBuilder.AddForeignKey(
            name: "FK_Announcements_Officers_PostedByOfficerId",
            table: "Announcements",
            column: "PostedByOfficerId",
            principalTable: "Officers",
            principalColumn: "OfficerId");

        migrationBuilder.Sql("""
            CREATE EXTENSION IF NOT EXISTS postgis;
            CREATE SCHEMA blottersync_private;
            CREATE SCHEMA blottersync_public;
            REVOKE ALL ON SCHEMA blottersync_private, blottersync_public FROM PUBLIC;

            DO $setup$
            DECLARE
                role_name text;
                postgis_schema text;
            BEGIN
                FOREACH role_name IN ARRAY ARRAY['blottersync_sync', 'blottersync_public_reader', 'blottersync_spatial_writer']
                LOOP
                    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = role_name) THEN
                        EXECUTE format('CREATE ROLE %I NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS', role_name);
                    END IF;

                    IF EXISTS (
                        SELECT FROM pg_roles r
                        WHERE r.rolname = role_name AND
                            (r.rolcanlogin OR r.rolsuper OR r.rolcreatedb OR r.rolcreaterole OR
                             r.rolreplication OR r.rolbypassrls OR EXISTS (
                                 SELECT FROM pg_auth_members m WHERE m.member = r.oid))
                    ) THEN
                        RAISE EXCEPTION 'BlotterSync group role % must be a non-privileged NOLOGIN role without parent memberships', role_name;
                    END IF;
                END LOOP;

                SELECT n.nspname INTO STRICT postgis_schema
                FROM pg_extension e JOIN pg_namespace n ON n.oid = e.extnamespace
                WHERE e.extname = 'postgis';

                EXECUTE format($spatial$
                    CREATE TABLE blottersync_private."SpatialCoordinates" (
                        "RecordId" integer PRIMARY KEY REFERENCES public."BlotterRecords" ("RecordId"),
                        "Point" %1$I.geometry(Point, 4326) NOT NULL,
                        CONSTRAINT "CK_SpatialCoordinates_ValidPoint" CHECK (
                            NOT %1$I.ST_IsEmpty("Point")
                            AND %1$I.ST_X("Point") BETWEEN -180 AND 180
                            AND %1$I.ST_Y("Point") BETWEEN -90 AND 90
                        )
                    )
                $spatial$, postgis_schema);
                IF NOT has_schema_privilege('blottersync_spatial_writer', postgis_schema, 'USAGE') THEN
                    EXECUTE format('GRANT USAGE ON SCHEMA %I TO blottersync_spatial_writer', postgis_schema);
                    IF NOT has_schema_privilege('blottersync_spatial_writer', postgis_schema, 'USAGE') THEN
                        RAISE EXCEPTION 'PostGIS schema % must be usable by blottersync_spatial_writer', postgis_schema;
                    END IF;
                END IF;
            END
            $setup$;

            CREATE INDEX "IX_SpatialCoordinates_Point"
                ON blottersync_private."SpatialCoordinates" USING GIST ("Point");

            DO $permissions$
            DECLARE
                table_name text;
                role_name text;
                sequence_name text;
            BEGIN
                FOREACH table_name IN ARRAY ARRAY['Officers', 'Residents', 'BlotterRecords', 'Categories', 'Announcements']
                LOOP
                    EXECUTE format('REVOKE ALL ON TABLE public.%I FROM PUBLIC', table_name);
                    EXECUTE format('ALTER TABLE public.%I ENABLE ROW LEVEL SECURITY', table_name);
                    EXECUTE format('ALTER TABLE public.%I FORCE ROW LEVEL SECURITY', table_name);
                    EXECUTE format('CREATE POLICY sync_rows ON public.%I TO blottersync_sync USING (true) WITH CHECK (true)', table_name);
                    EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE public.%I TO blottersync_sync', table_name);
                END LOOP;

                FOREACH sequence_name IN ARRAY ARRAY['Officers_OfficerId_seq', 'Residents_ResidentId_seq',
                    'BlotterRecords_RecordId_seq', 'Categories_CategoryId_seq', 'Announcements_Id_seq']
                LOOP
                    EXECUTE format('REVOKE ALL ON SEQUENCE public.%I FROM PUBLIC', sequence_name);
                    EXECUTE format('GRANT USAGE, UPDATE ON SEQUENCE public.%I TO blottersync_sync', sequence_name);
                END LOOP;

                -- Supabase can grant table and sequence privileges by default.
                FOR role_name IN SELECT rolname FROM pg_roles WHERE rolname IN ('anon', 'authenticated', 'service_role', 'blottersync_public_reader', 'blottersync_spatial_writer')
                LOOP
                    EXECUTE format('REVOKE ALL ON TABLE public."Officers", public."Residents", public."BlotterRecords", public."Categories", public."Announcements", public."__EFMigrationsHistory", blottersync_private."SpatialCoordinates" FROM %I', role_name);
                    FOREACH sequence_name IN ARRAY ARRAY['Officers_OfficerId_seq', 'Residents_ResidentId_seq',
                        'BlotterRecords_RecordId_seq', 'Categories_CategoryId_seq', 'Announcements_Id_seq']
                    LOOP
                        EXECUTE format('REVOKE ALL ON SEQUENCE public.%I FROM %I', sequence_name, role_name);
                    END LOOP;
                END LOOP;
            END
            $permissions$;

            REVOKE ALL ON TABLE public."__EFMigrationsHistory", blottersync_private."SpatialCoordinates" FROM PUBLIC;
            REVOKE ALL ON TABLE blottersync_private."SpatialCoordinates" FROM blottersync_sync;
            GRANT USAGE ON SCHEMA public TO blottersync_sync;

            ALTER TABLE blottersync_private."SpatialCoordinates" ENABLE ROW LEVEL SECURITY;
            ALTER TABLE blottersync_private."SpatialCoordinates" FORCE ROW LEVEL SECURITY;
            CREATE POLICY spatial_writer_rows ON blottersync_private."SpatialCoordinates"
                TO blottersync_spatial_writer USING (true) WITH CHECK (true);
            GRANT USAGE ON SCHEMA blottersync_private TO blottersync_spatial_writer;
            GRANT SELECT, INSERT, UPDATE ON TABLE blottersync_private."SpatialCoordinates" TO blottersync_spatial_writer;

            CREATE POLICY public_view_owner_rows ON public."Announcements"
                FOR SELECT TO CURRENT_USER USING ("IsActive");
            CREATE VIEW blottersync_public.active_advisories WITH (security_barrier = true) AS
                SELECT "Message" AS message, "DatePosted" AS date_posted
                FROM public."Announcements"
                WHERE "IsActive";
            REVOKE ALL ON blottersync_public.active_advisories FROM PUBLIC;
            DO $view_grants$
            DECLARE
                role_name text;
            BEGIN
                FOR role_name IN SELECT rolname FROM pg_roles WHERE rolname IN ('anon', 'authenticated', 'service_role')
                LOOP
                    EXECUTE format('REVOKE ALL ON blottersync_public.active_advisories FROM %I', role_name);
                END LOOP;
            END
            $view_grants$;
            GRANT USAGE ON SCHEMA blottersync_public TO blottersync_public_reader;
            GRANT SELECT ON blottersync_public.active_advisories TO blottersync_public_reader;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("Restore a verified backup to roll back this database privacy migration.");
}
