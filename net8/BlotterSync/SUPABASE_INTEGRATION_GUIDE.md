# BlotterSync PostgreSQL setup

The existing Npgsql EF Core baseline creates the core incident tables. A follow-up migration adds PostGIS, a private coordinate table, row-level security (RLS), database access roles, and a public view for active advisories. Use an empty, dedicated PostgreSQL database for a new setup. PostgreSQL is the cloud store and the web API continues to operate from its local SQLite store and outbox. The SQL Server provider remains available for existing deployments.

## Apply the migration chain

1. Create a PostgreSQL database with PostGIS available. On Supabase, enable PostGIS through the project administrator if the deployment role cannot create it. The migration uses the namespace where the extension is installed.
2. Set `BLOTTERSYNC_MIGRATION_CONNECTION` to a connection for a deployment account that can create or own the application objects and create the three group roles. Use the direct database connection for migrations. Keep this credential separate from the sync login.
3. From the repository root, with the EF Core 8 CLI installed, run:

   ```sh
   dotnet ef database update --project net8/BlotterSync --context BlotterSyncContext
   ```

   To review the forward SQL first, run `dotnet ef migrations script --idempotent --project net8/BlotterSync --context BlotterSyncContext`. Set the migration connection even for offline script generation. For a populated database already managed by the tracked EF baseline, take a verified backup and check for orphaned announcement authors before applying the follow-up. The migration rejects invalid foreign keys and does not drop rows. A database created by the historical SQL file or `EnsureCreated` needs a separate schema reconciliation or export/import plan before this migration chain can be adopted.

4. Have the database operator create an ordinary inheriting login and grant it only `blottersync_sync`. Set `DatabaseProvider=PostgreSQL`, `Demo__Enabled=false`, and `ConnectionStrings__DefaultConnection` (or `DATABASE_URL`) to that login's connection string. In Development, also point `ConnectionStrings__LocalConnection` at the intended local SQLite file. Keep runtime sign-in configuration and initial administrator provisioning as described in the repository README.

## Database access

| Group role | Access |
| --- | --- |
| `blottersync_sync` | Read and synchronize the five operational tables and advance their identity sequences. The ASP.NET API still enforces staff and per-record authorization. |
| `blottersync_public_reader` | Read only `blottersync_public.active_advisories`, which contains active advisory messages and publication times. No direct operational or coordinate table access. |
| `blottersync_spatial_writer` | Read, insert, and update private WGS 84 point rows keyed to a formal blotter. The GiST index supports geographic bounding-box queries. Assign this role only to the authorized geospatial data process when that process exists. |

These roles are NOLOGIN groups. Assign each purpose to its own non-owner login without elevated or unrelated memberships. The migration revokes application table and sequence grants from PostgreSQL PUBLIC and Supabase's default API roles. The public role receives no incident locations or aggregates. Approval criteria for geographic and time buckets and small-count suppression are pending. The spatial table does not geocode existing incidents or sync coordinates out of SQLite.

For a fresh disposable database, the integration check uses synthetic data and rolls back its inserts:

```sh
psql "$BLOTTERSYNC_TEST_DATABASE_URL" -X -v ON_ERROR_STOP=1 -f scripts/verify-postgres.sql
```

Run the check as the deployment owner with permission to switch to the three group roles. Use a PostgreSQL connection URI for psql. The rollback procedure for the security migration is restoring a verified backup into an isolated database. The migration rejects an automatic downgrade so privileges are not reopened silently.

## Existing data

A fresh deployment does not require a SQL Server data migration. If an operator identifies an authoritative populated store, inventory its tables, row counts and keys, reconcile any schema drift and invalid foreign keys, and test an authorized import on a separate database before cutover. Preserve record and officer identifiers, tracking numbers, existing Identity password hashes, and nullable resident relationships. Reconcile identity sequences after explicit ID imports and verify row counts and references before switching the runtime connection. Keep the legacy data store intact until the import is validated.
