# Warehouse and spatial evaluation

## Warehouse ETL

Run from the repository root with Python 3.11 or newer. The loader reads the operational SQLite database through a read-only connection. The target must be a separate empty SQLite database or an existing warehouse created by this loader.

```powershell
python scripts/warehouse/load.py net8/BlotterSync/App_Data/blottersync-demo.db net8/BlotterSync/App_Data/incident-warehouse.db
python -B scripts/warehouse/verify.py --evidence docs/evidence/warehouse-etl.json
```

The first command requires a pre-existing demo database. The second generates and removes its own synthetic databases and can run on a clean checkout. Use a different evidence path to preserve the report's recorded run.

The [warehouse schema](../scripts/warehouse/schema.sql) has one incident fact per operational record and dimensions for Philippine calendar date, category, and case status. A full refresh excludes archived incidents. Invalid timestamps, missing category references, and invalid statuses go into a reject table with the record ID and reason. The snapshot stores no narratives, resident identifiers, or coordinates. Each refresh atomically replaces the previous snapshot after reconciling its counts, groups, and foreign keys. Run it on demand after the operational data is ready. The existing staff dashboard continues to query the operational database.

The [verification results](evidence/warehouse-etl.json) include an independent SQL aggregate comparison, unchanged repeat, source changes, UTC-to-Philippine-day rollover, and a forced failure that verifies rollback.

## PostGIS distance query

Run with Node.js 22 or newer. The experiment embeds PostgreSQL and PostGIS through PGlite and creates an in-memory synthetic database. It requires no credentials or running database server.

```powershell
npm --prefix scripts/postgis ci --ignore-scripts
node scripts/postgis/experiment.mjs --evidence docs/evidence/postgis-experiment.json
```

The script loads 25,000 WGS 84 points and searches for locations within 1,500 m of a fixed point. It uses the same `ST_DWithin` geography predicate before and after adding a GiST expression index on `point::geography`. Each configuration uses four warm-up queries followed by 15 execution-time measurements from `EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)`. The script checks that both result sets contain the same record IDs and that the optimizer chose the GiST index. The [experiment record](evidence/postgis-experiment.json) contains the plans, SQL, raw timings, result fingerprint, and index size. These timings describe the local WebAssembly runtime and the generated point distribution.

References: [PostGIS ST_DWithin](https://postgis.net/docs/ST_DWithin.html) and [PGlite extensions](https://pglite.dev/extensions/).
