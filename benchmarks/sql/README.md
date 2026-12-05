# E-PERF-01 BlotterSync SQL benchmark

Run date: December 4, 2026. PostgreSQL 16.16 and PostGIS 3.7.0 on a disposable Windows 11 loopback instance. This package contains only synthetic data and schema.

- `synthetic-blotter-records.csv.gz` contains 10,000 formal cases and their synthetic linked points. `seed.sql` also generates 400 resident directory rows, 20 officer fixtures, eight categories and 2,000 advisories.
- `Q-01.sql`, `Q-02.sql` and `Q-03.sql` preserve the exact query texts. The advisory query uses a fixed expiry cutoff so baseline and candidate results can be compared consistently.
- `*-all-plans.jsonl` records five warm-ups followed by 31 measured plans per condition. `*-median-plan.json` is the measured plan closest to the median. `*-plan.txt` is a separate readable capture for the report.
- `timings.csv` lists all 186 measured executions and their planning times. `results.json` contains medians, ranges, buffer counts, row counts, and matching row fingerprints.

## Reproduce on a fresh test database

Use an empty PostgreSQL instance with PostGIS available and permission to apply the migrations. The baseline script removes the spatial index solely for comparison. Do not run these scripts on any shared or deployed database.

1. Apply `migration-schema.sql`, then `seed.sql`.
2. Apply `before-indexes.sql`. For each query, run `SET jit=off; SET max_parallel_workers_per_gather=0;` and use `EXPLAIN (ANALYZE, BUFFERS, TIMING OFF, FORMAT JSON)` with the exact query. In each query session discard five warm-ups and record the next 31 execution and planning times.
3. Apply `after-indexes.sql` to the same test data and repeat the identical procedure. Compare ordered or sorted results and medians. PostgreSQL shared-buffer reads may be served by the operating system cache.

The two candidate partial B-tree indexes have not been applied to the deployed application. The spatial GiST index is already part of the tracked schema and is removed and restored only for this isolated comparison. These are server execution timings on the synthetic PostgreSQL test, not portal latency or measurements of production write overhead.
