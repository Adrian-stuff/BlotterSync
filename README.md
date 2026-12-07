# BlotterSync

An offline-capable barangay incident workspace built on ASP.NET Core 8. The AI extension adds reviewed incident briefs, intake drafts, source references, tool activity and personal agent history. The original dashboard and community kiosk remain available.

## Run the development demo

Requires the .NET 8 SDK and Node.js 22.12+ with npm. From PowerShell 7 at the repository root, generate a local signing key and start the app:

```powershell
$jwtSigningKey = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))
dotnet user-secrets set 'Jwt:Key' $jwtSigningKey --project net8/BlotterSync/BlotterSync.csproj
Remove-Variable jwtSigningKey
dotnet restore net8/BlotterSync/BlotterSync.csproj
dotnet run --project net8/BlotterSync/BlotterSync.csproj --launch-profile http
```

Open [the officer workspace](http://localhost:5180/workspace.html) and choose **Explore the demo workspace**. Development demo mode seeds eight synthetic incidents in `net8/BlotterSync/App_Data/blottersync-demo.db`. The demo login endpoint is unavailable outside Development or when `Demo:Enabled` is false. The app requires a signing key from Jwt__Key or the Development user secret Jwt:Key. The environment variable takes precedence. Use the same key across restarts or sign in again after rotation.

The React and Tailwind source is in `net8/BlotterSync/Frontend`. .NET builds and serves the Vite output from `wwwroot/react`. For frontend-only changes, run `npm run build --prefix net8/BlotterSync/Frontend` after the initial dependency restore. All browser API requests use the ASP.NET Core server's origin.

Staff can sign in at `/index.html`, work at `/dashboard.html`, and open spatial reports at `/staff-analytics.html`. The earlier `/workspace.html` address still opens the staff workspace. The public kiosk is at `/kiosk.html`. When the React portal is built, `/` opens `/portal/`; otherwise, it serves the staff dashboard.

Application pages live in `net8/BlotterSync/wwwroot`. The portal's Vite entry is `portal/index.html`, which GitHub Pages builds. Browser checks live with the frontend, .NET tests are in `BlotterSync.Tests`, and evaluation scripts are under `scripts`. See [warehouse and spatial evaluation](docs/DATABASE_EVALUATION.md) for the coursework checks.

## Enable AI

### Use your Codex sign-in on this laptop

Run BlotterSync under the same OS account you use for Codex. `codex login status` should report **Logged in using ChatGPT**. If needed, use `codex login` and choose ChatGPT. From the repository root, start the local app:

```powershell
$env:AI__Provider = 'codex'
$env:AI__CodexExecutable = (Get-Command codex.exe).Source
dotnet run --project net8/BlotterSync/BlotterSync.csproj --launch-profile http
```

**Connections** shows **Local Codex is configured**. Each draft uses a fresh, ephemeral `codex exec` session and counts toward the signed-in account's Codex usage. The CLI manages its own credentials. `AI__CodexExecutable` is optional if the native executable is on the server process's PATH. Set `AI__CodexModel` to select a model available to your account, or leave it unset to use the CLI default. If your sign-in uses the OS credential store, set `AI__CodexCredentialStore=keyring`.

Use this mode with the laptop server bound to localhost. Every authorized officer on that server uses the same Codex account. Codex runs locally and sends the selected incident details or intake notes and the category names to OpenAI for inference. The harness reads and authorizes the evidence before invoking Codex, then validates the returned JSON and requires officer review.

### Use the OpenAI API or local extraction

With `AI__Provider` unset, configure `OPENAI_API_KEY` or the .NET user secret `AI:ApiKey` and restart. `AI__Model` defaults to `gpt-5.4-mini`. The Responses API path uses `store: false`, a strict output schema and two allowlisted read-only tools.

With neither provider configured, **Local assistance** extracts supplied text and adds a verification checklist. A configured provider that fails leaves a failed run with an error in the workspace.

## How review works

1. Select an incident and prepare a brief, or enter an initial account in Intake assistant.
2. Compare the draft with the source, verify missing details, and accept or reject it.
3. An accepted brief records a review decision without changing the incident.
4. An accepted intake fills the filing form. You can restore it later from Agent history with **Use in filing form**, and compare it with its saved original notes. Check category, Philippine date/time, location and narrative; explicitly submit **File incident** to create a Pending record.

Agent runs have independent per-officer access checks. Administrators can summarize records they can already access; run histories remain personal. The server validates categories, location evidence and record references; officers must still check semantic accuracy. Model text is escaped before display.

## Storage and deployment

The default provider is SQLite. The [PostgreSQL deployment guide](net8/BlotterSync/SUPABASE_INTEGRATION_GUIDE.md) describes the EF migration chain, least-privilege sync login, PostGIS setup, and database verification. The API continues to use the local SQLite store and existing outbox sync service. Existing SQL Server configuration is also supported with `DatabaseProvider=SqlServer`.

See the [backup, recovery and demo checklist](docs/BACKUP_RECOVERY_DEMO.md) for the current environment, restore evidence and role acceptance steps.

For non-demo Development use, set `Demo__Enabled=false` and set `ConnectionStrings__LocalConnection` to your intended local database; the development configuration otherwise selects the demo file. Production uses the main configuration and has no demo login.

Production requires `Jwt__Key` (at least 32 bytes), plus `Jwt__Issuer` and `Jwt__Audience` if changing the defaults. Use a .NET-capable host, HTTPS, and a persistent private volume for `App_Data`. For a production process without a launch profile:

```sh
dotnet run --project net8/BlotterSync/BlotterSync.csproj --no-launch-profile --environment Production
```

Runs are stored separately in `agent-demo.db` or `agent-runs.db` in `App_Data`; they are not synchronized to Supabase. Both the incident and audit databases must be backed up and access-restricted. Audit outputs and saved original intake notes contain incident text. This first version retains runs until an operator applies a retention policy; it is designed for a single server process. Restart recovery marks unfinished runs as cancelled. A production rollout should define data retention and review existing staff and administrator accounts. An existing active administrator can provision Officer accounts through POST /api/Auth/Register with an admin bearer token and role Officer. Initial administrator provisioning is an operator task. The retained AutoMapper dependency also has its own production licensing requirements.

### Existing staff and demo credentials

Existing ASP.NET Core Identity password hashes continue to work and are upgraded when Identity requests a rehash. Records with plaintext or invalid password values require an operator-led password reset. A trusted operator should assign a new credential, store only the Identity hash generated by PasswordHasher<Officer>, and update the existing officer row so case and audit ownership stay intact. This change does not rewrite existing databases or provide a public reset endpoint.

The seeded demo officer signs in through the Development-only demo button. Existing demo rows and sample records can stay in place. For a clean demo reset, point a Development demo instance at a new, empty SQLite file and let the app reseed it. Use the existing database path again to return to the original demo data.

The retained backend cannot run in the Sites Cloudflare Worker runtime. This deliverable runs locally; production hosting must be configured separately.

## Resident onboarding and incident intake

Residents use POST /api/resident/register and POST /api/resident/login. New profiles start Pending and can read their own profile status at GET /api/resident/profile. Only an approved profile can submit through POST /api/resident/incident-reports. The API returns a submission receipt and stores the report separately from formal blotters. See [resident intake API contracts](docs/RESIDENT_INTAKE_API.md) for the resident receipt and administrator review and conversion endpoints. Staff continue to use their existing onboarding and login endpoints.

The proposal does not define acceptable proof of residency, who may review or reverse an approval, who may view verification evidence, or how long evidence may be retained. BlotterSync does not accept evidence uploads or expose an approval route until those decisions are made. The smoke test sets approval only in its disposable SQLite fixture.

Resident profiles and submissions are stored in the server's private App_Data/resident-intake.db file by default. Set ResidentIntake__DatabasePath to use a different private path. Include it in backup and restore procedures. This store is separate from the staff resident directory and the PostgreSQL sync outbox.

## Safety advisories

The dashboard's administrator-only Safety advisories panel saves drafts, marks them reviewed, and publishes them. The API is POST /api/Announcements for a draft and PUT /api/Announcements/{id} for edits. Supply a message, a severity of Info, Warning, or Critical, and a future expiresAtUtc. POST /api/Announcements/{id}/Review and POST /api/Announcements/{id}/Publish advance the workflow. GET /api/Announcements/Manage shows administrative status.

The public endpoints GET /api/Announcements/Active and GET /api/Announcements/Published return the message, publication time, severity, and expiry for active, published advisories only. Active returns the latest advisory or 404. Published returns up to 100 current advisories. Previously published active announcements keep their visibility, with Info severity and no automatic expiry when the legacy row has no expiry. Apply the AdvisoryPublicationWorkflow EF migration before running this version with PostgreSQL synchronization so the database advisory view enforces the same visibility rules.

## Emergency hotline directory

The public kiosk reads GET /api/emergency-hotlines. In Development demo mode, the API returns labeled fictional contacts in the reserved 555-0100 to 555-0199 range. The live directory starts empty. To publish a contact, provision it through server configuration after Barangay Malanday confirms the agency, category, availability, and dialable number.

Configure entries under EmergencyHotlines:Contacts. Environment variables use indexed names such as EmergencyHotlines__Contacts__0__Agency, with corresponding Category, Availability, PhoneNumber, SortOrder, and Approved fields. Set Approved to true only after barangay sign-off. PhoneNumber accepts an international number with a leading plus or a 3–6 digit short service code. SortOrder is ascending, with category and agency breaking ties. An invalid or unapproved entry never produces a public call link.

## Administrative audit

Authenticated administrative casework writes a start and outcome event to a private SQLite database at App_Data/administrative-audit.db. Set AdministrativeAudit__DatabasePath to use another private path, and include this file in the server's backups. The event pair is linked by an operation ID. It records the staff ID, operation, resource, target record ID or collection, UTC timestamp, and action outcome. CSV export outcomes refer to generating the response. No request body, query text, response body, credential, or case narrative is stored in these events.

This log covers authorized staff actions on blotters, the resident directory, intake, mediation, AI run records, and administrative publishing, provisioning and sync. Public and unauthenticated calls are excluded. The application exposes no audit mutation route. Database triggers reject updates, deletes, and ID replacement. The operator responsible for the database file still controls the file and its schema.

A start event is saved before the action is invoked. An outcome is appended afterward. The two databases do not share a transaction. If the process stops or the audit disk becomes unavailable after the operation starts, a start event without a matching outcome identifies an operation that needs reconciliation.

## Verification

```sh
dotnet test BlotterSync.Tests/BlotterSync.Tests.csproj
npm run build --prefix net8/BlotterSync/Frontend
# With the Development demo server on port 5180 and all three SQLite paths configured for a fresh test fixture:
python3 scripts/smoke-test.py http://127.0.0.1:5180 /path/to/disposable-smoke.db /path/to/disposable-resident-intake.db /path/to/disposable-administrative-audit.db
```

The HTTP smoke script first verifies demo mode, creates synthetic test accounts/records in that development database, and checks authentication, isolation, immutable reviews, drafts and explicit filing. Tests never require a cloud database or model key.

Run the browser layout checks with Node.js 22.13 or later from the repository root:

```powershell
dotnet build net8/BlotterSync/BlotterSync.csproj -c Release
npm exec --prefix net8/BlotterSync/Frontend -- playwright install chromium
npm run check:layout --prefix net8/BlotterSync/Frontend
```

The checker starts its own loopback .NET instance with a disposable demo database. It covers the signed-in workspace, admin dashboard, and public kiosk at five viewport sizes. Set `LAYOUT_BROWSER_PATH` to use an installed Chrome or Edge executable. Pass `-- --shots <directory>` to save screenshots or `-- --assembly <path>` to use a different .NET build.

See [the implementation plan](docs/AI_IMPLEMENTATION_PLAN.md) for architecture and acceptance criteria, and [the agent API](docs/AGENT_API.md) for endpoint contracts.

## Public incident analytics

The kiosk reads a frozen release from GET /api/public/incident-analytics. Demo mode uses labeled synthetic reporting areas and totals. Live mode stays unavailable until an approved PublicAnalytics policy is configured and an administrator publishes a closed period.

Configure PublicAnalytics:PolicyApproved, MinimumCount (at least 5), Areas, and Periods. Each area needs Id, Label, South, West, North, and East. Each period needs Id, Label, StartsAt, and EndsAt with explicit offsets. Areas and periods must not overlap. Use barangay-approved boundaries and time buckets only. POST /api/staff/incident-analytics/{periodId}/publish freezes a closed period. Existing publication boundaries and suppression thresholds cannot change within the series.

Counts include only verified, unarchived formal incidents whose private coordinates fall within an approved area and period. The API releases no totals that include suppressed cells. Zero and small counts share the same null representation. The Leaflet map and both Chart.js views use the same released cells. Exact incident coordinates, record IDs, staff details, and narratives are never released. Keep App_Data/public-analytics.db in backups so already-published periods cannot be recomputed after a restart or restore.

For synthetic verification run dotnet test BlotterSync.Tests/BlotterSync.Tests.csproj --filter FullyQualifiedName~PublicAnalyticsTests.

## Staff incident density

Open Incident analytics from the staff dashboard. Officers see assigned blotters and administrators see all assignments. The date filters are inclusive in Manila time and the hour chart includes verified, unarchived records with or without a map point. The density map groups already-linked private PostGIS points into 0.005-degree cells. It reports the mapped subset separately.

Administrators can also open Supabase-linked locations under Incident trends. It follows the selected period and category. With All dates selected, the charts cover the full history and the map shows the last 84 completed days. Install `scripts/admin-incident-density.sql` in Supabase and set `ConnectionStrings__AdminIncidentDensity` to a TLS-verified PostgreSQL login with schema USAGE and SELECT on the private aggregate view only. The linked-location map excludes archived records and uses a separate endpoint from verified staff analytics.

Administrators can download a draft monthly PDF from Incident analytics or call
`GET /api/staff/reports/monthly-incidents/{YYYY-MM}.pdf` with their bearer token.
The export uses the existing administrator-only export policy and records an audit event for the reporting month.
It shows daily counts and the monthly total for verified, unarchived blotters by incident date in Asia/Manila.
An empty month returns a printable zero-count PDF. The official LGU layout remains pending receipt of its template.

Set ConnectionStrings__StaffAnalytics to a PostgreSQL login for the same BlotterSync database that the operational store syncs with. Have the database operator grant the login USAGE on blottersync_private and the PostGIS extension schema, SELECT on blottersync_private."SpatialCoordinates", and a SELECT RLS policy on that table. Do not use an owner login. Existing coordinate links must be populated by the authorized spatial process. The dashboard does not copy private points from SQLite or infer locations from text.

## Incident warehouse batch job

Run POST /api/staff/incident-warehouse/{periodId}/load with an administrator token. It can be invoked manually or by an existing secured scheduler. The job uses the approved reporting configuration and refuses open periods and demo settings. It normalizes incident timestamps to the configured UTC interval and assigns private numeric coordinates to non-overlapping area bounds. Invalid, missing, or out-of-area locations do not produce facts.

The private App_Data/incident-warehouse.db file has AreaDimensions, PeriodDimensions, and IncidentFacts. Facts store only the area ID, period ID, and the permitted count. Null represents both zero and counts below the threshold. A batch replaces its period's facts in one transaction. Corrections to verification, dates, coordinates, or archive status are reflected on the next run. For a move between periods, rerun both periods. Existing area IDs and period IDs cannot redefine their boundaries or change their meaning. A failed load rolls back its partial writes and can be retried with the same period ID. Warehouse corrections do not replace public frozen releases.
# React portal

Build the portal with `npm --prefix portal ci` and `npm --prefix portal run build`.
The build outputs to the API's static files directory. Build it before `dotnet publish` to include
the assets, then open `/portal/` on the API host. The development frontend runs with
`npm --prefix portal run dev`; set `BLOTTERSYNC_API` to the local API origin if it uses a port other than 5180.

Advisories, emergency contacts, and released incident trends are public. Resident registration and
sign-in are separate from staff sign-in. Only an approved resident can submit an incident for review.
Officers work within their assigned blotters. Intake decisions, advisory publication, mediation, and
exports follow the administrator permissions enforced by the API. Portal sessions are held in memory
and require signing in again after a full reload. Resident profile approval remains an operator
workflow until the barangay defines the evidence and reviewer policy.
