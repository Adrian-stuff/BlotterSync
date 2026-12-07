CREATE EXTENSION postgis;

SET jit = off;
SET max_parallel_workers_per_gather = 0;

CREATE TABLE incident_location (
    record_id integer PRIMARY KEY,
    point geometry(Point, 4326) NOT NULL
);

-- Synthetic grid centered on (120.98, 14.70). No operational coordinates.
INSERT INTO incident_location (record_id, point)
SELECT y * 200 + x + 1,
       ST_SetSRID(ST_MakePoint(120.98 + (x - 100) * 0.0025,
                              14.70 + (y - 62) * 0.0025), 4326)
FROM generate_series(0, 199) AS xs(x)
CROSS JOIN generate_series(0, 124) AS ys(y);

ANALYZE incident_location;
