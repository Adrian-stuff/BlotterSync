# BlotterSync backup, recovery and live demo

## Supabase settings

On December 4, 2026, the Shadow Garden dashboard showed that its Free plan includes no scheduled project backups and requires a paid plan for point-in-time recovery (PITR). The project was inspected read-only. Supabase's restore-to-new-project feature requires a paid source project with physical backups enabled. No managed restore point or managed recovery time was available for this project.

- [Shadow Garden backup settings](https://supabase.com/dashboard/project/xpiofhhwvccihbahsght/database/backups/scheduled)
- [Supabase database backup options](https://supabase.com/docs/guides/platform/backups)
- [Requirements for restoring to a new Supabase project](https://supabase.com/docs/guides/platform/clone-project)

## Backup and recovery procedure

1. Schedule a manual logical export for the hosted PostgreSQL database and protect the archive with encryption and restricted off-site storage. Record the UTC snapshot time, migration versions and checksum. Set an explicit schedule and retention window before go-live. Verify that the export covers the BlotterSync application schemas, role definitions, grants, RLS policies and required extensions. Store database login secrets in the environment's secret store and re-provision them on the target.
2. Pause application writers and the sync worker during a coordinated backup. Use the SQLite backup API for the operational database and the resident intake, administrative audit, agent, published analytics and incident warehouse stores. Record configured file paths, including any files outside `App_Data`. Back up deployment configuration and secrets separately. If Storage objects are used, export them separately.
3. Restore to a fresh PostgreSQL target with the matching extensions and to a separate application data directory. Restore group roles before a native `pg_restore` when the dump refers to them. Keep sync and external integrations disconnected while checking migration history, relations, file integrity, record counts and confidentiality.
4. Run acceptance against the isolated API and capture the start time, time to API readiness and time to complete acceptance. Re-enable external integrations only after reviewing their configuration and endpoints. Record production recovery targets separately from drill timings.

## Operational SQLite restore evidence

The drill seeded a fresh local Development instance through the existing 247-check synthetic API smoke test. After the source stopped, the script backed up six SQLite files and restored them into a second data directory behind a separate local API. SQLite integrity and foreign-key checks passed. Every table count and SQL-dump hash matched before acceptance added new rows.

| Measured phase | Elapsed |
| --- | ---: |
| Copy backup into recovery directory and verify integrity | 0.055 s |
| Restore start to recovered API responding | 1.740 s |
| Restore start through six role acceptance scenarios | 2.242 s |

| Store | Recovered coverage |
| --- | --- |
| Operational | 12 blotters, 5 detail records, 12 categories, 8 staff accounts, 1 resident directory record, 1 advisory, 1 hearing, 2 summons and 5 hearing changes |
| Resident intake | 2 profiles, 2 submissions and 2 reviews |
| Administrative audit | 242 events |
| Agent | 3 runs |
| Published analytics | Schema restored. No saved releases in this demo fixture. |
| Incident warehouse | Schema restored. No facts or dimension rows in this demo fixture. |

Reproduce the SQLite drill from the repository root with a new output directory.

```powershell
dotnet build net8/BlotterSync/BlotterSync.csproj
python scripts/recovery-drill.py net8/BlotterSync/bin/Debug/net8.0/BlotterSync.dll ../blottersync-recovery-run
```

## PostgreSQL and PostGIS restore evidence

A local PostgreSQL 16 source used all three tracked migrations and synthetic fixtures. A custom-format `pg_dump` archive was restored into a separately initialized PostgreSQL cluster on a different loopback port. The target had PostGIS available and the three required BlotterSync NOLOGIN group roles were created before running `pg_restore` with `--single-transaction --exit-on-error`. The archive restored database grants and RLS policies.

| Measured phase | Elapsed |
| --- | ---: |
| Ready target through role setup and archive restore | 0.976 s |
| Fresh cluster provisioning through restore and validation | 12.559 s |

Counts and row fingerprints matched for 6 advisories, 2 blotters, 1 category, 1 officer, 1 resident, 1 private spatial point, and 3 migration records. The recovered public reader saw 2 active advisories and was denied access to 7 restricted base tables. Forced RLS still filtered private records under a temporary SELECT grant in a rolled-back test transaction. The restored spatial schema retained its GiST index.

Use the [PostgreSQL deployment guide](../net8/BlotterSync/SUPABASE_INTEGRATION_GUIDE.md) to prepare the source and seed only synthetic records in a disposable database. Run `pg_dump --format=custom --file synthetic.dump <source-uri>`, then `pg_restore --exit-on-error --single-transaction --dbname <test-uri> synthetic.dump` after creating the group roles in the fresh target. Run the public-reader assertions in [the PostgreSQL verification script](../scripts/verify-postgres.sql) and compare source and target counts before admitting writers.

## Live demo checklist

Use a disposable rehearsal environment and synthetic accounts. Build and open the portal for the live walkthrough. Use API responses for permission checks that the portal deliberately hides. The automated drill runs those checks against the restored API using tokens scoped to the restored fixture accounts.

| Role | Demo action | Expected and observed on restored API |
| --- | --- | --- |
| Visitor | Open public advisories, then request the private blotter list anonymously. | Advisory feed `200`. Private list `401`. |
| Verified resident | Sign in, confirm approved status, and submit a synthetic incident. | Submission `201` with a receipt ID and status **Submitted**. |
| Desk officer | Open an assigned formal blotter and request a known blotter assigned to another officer. | Assigned blotter `200`. Other blotter `404`. |
| Lupon member | Request mediation history for a known formal blotter using the fixture Lupon account. | `403`. The current API permits mediation access for administrators. |
| Tanod | Request the private blotter list with the fixture Tanod account. | `403` under the current policy. |
| Administrator | Open Incident intake and locate the verified resident's new receipt. | Queue `200` and the new submission is present. |

**Known limitation:** The dashboard's Free plan has no managed restore point. Local drill timings measure a small synthetic dataset and do not establish a hosted production recovery-time target.
