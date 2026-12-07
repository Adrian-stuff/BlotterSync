import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { readFile, writeFile } from "node:fs/promises";
import { parseArgs } from "node:util";
import { PGlite } from "@electric-sql/pglite";
import { postgis } from "@electric-sql/pglite-postgis";

const { values } = parseArgs({ options: { evidence: { type: "string" } } });
const workload = await readFile(new URL("./workload.sql", import.meta.url), "utf8");
const indexName = "incident_location_geography_gist";
const indexDdl = `CREATE INDEX ${indexName}
ON incident_location USING GiST ((point::geography))`;
const lookup = `
SELECT record_id
FROM incident_location
WHERE ST_DWithin(
    point::geography,
    ST_SetSRID(ST_MakePoint(120.98, 14.70), 4326)::geography,
    1500
)`.trim();
const warmUps = 4;
const trials = 15;

async function explain(db) {
  const response = await db.query(`EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) ${lookup}`);
  return response.rows[0]["QUERY PLAN"][0];
}

function planNodes(node) {
  return [node, ...(node.Plans ?? []).flatMap(planNodes)];
}

async function measure(db) {
  const ids = (await db.query(lookup)).rows.map((row) => row.record_id).sort((a, b) => a - b);
  for (let i = 0; i < warmUps; i++) await db.query(lookup);
  const runs = [];
  let plan;
  for (let i = 0; i < trials; i++) {
    plan = await explain(db);
    runs.push(plan["Execution Time"]);
  }
  const sorted = [...runs].sort((a, b) => a - b);
  return { ids, runs, median_ms: sorted[Math.floor(sorted.length / 2)], plan };
}

const started = new Date();
const db = await PGlite.create({ extensions: { postgis } });
try {
  await db.exec(workload);
  const version = (await db.query(`
    SELECT current_setting('server_version') AS postgres,
           postgis_lib_version() AS postgis,
           postgis_full_version() AS postgis_build
  `)).rows[0];
  const { count } = (await db.query("SELECT count(*)::integer AS count FROM incident_location"))
    .rows[0];
  assert.equal(count, 25000);

  const baseline = await measure(db);
  await db.exec(indexDdl + "; ANALYZE incident_location;");
  const indexed = await measure(db);
  assert.deepEqual(indexed.ids, baseline.ids, "The index changed the qualifying records.");
  assert(indexed.ids.includes(12501), "The center point should be within the radius.");
  assert(!indexed.ids.includes(1), "A distant corner should be outside the radius.");
  assert(planNodes(baseline.plan.Plan).some((node) => node["Node Type"] === "Seq Scan"),
    "Expected a sequential scan without the spatial index.");
  assert(planNodes(indexed.plan.Plan).some((node) => node["Index Name"] === indexName),
    "The query planner did not choose the geography GiST index.");

  const { bytes } = (await db.query(`SELECT pg_relation_size('${indexName}')::integer AS bytes`))
    .rows[0];
  const evidence = {
    result: "passed",
    started_utc: started.toISOString(),
    ended_utc: new Date().toISOString(),
    runtime: { node: process.version, pglite: "0.6.1", extension_package: "0.3.1", ...version },
    points: count,
    radius_meters: 1500,
    center_longitude_latitude: [120.98, 14.70],
    matching_rows: indexed.ids.length,
    matching_record_ids_sha256: createHash("sha256").update(JSON.stringify(indexed.ids)).digest("hex"),
    identical_results: true,
    warmups_per_configuration: warmUps,
    measured_trials_per_configuration: trials,
    query: lookup,
    index_ddl: indexDdl,
    index_bytes: bytes,
    baseline: { raw_ms: baseline.runs, median_ms: baseline.median_ms, plan: baseline.plan },
    indexed: { raw_ms: indexed.runs, median_ms: indexed.median_ms, plan: indexed.plan },
    median_latency_reduction_pct:
      (baseline.median_ms - indexed.median_ms) / baseline.median_ms * 100,
  };
  const output = JSON.stringify(evidence, null, 2) + "\n";
  if (values.evidence) await writeFile(values.evidence, output, "utf8");
  process.stdout.write(output);
} finally {
  await db.close();
}
