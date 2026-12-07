-- Install as the cloud database owner. Grant only this aggregate view to the local map login.
CREATE OR REPLACE VIEW blottersync_private.admin_incident_density_daily
    WITH (security_barrier = true) AS
SELECT
    (records."IncidentDate" + INTERVAL '8 hours')::date AS incident_day,
    records."CategoryId" AS category_id,
    public.ST_Y(grid.cell) AS latitude,
    public.ST_X(grid.cell) AS longitude,
    COUNT(*)::integer AS incident_count
FROM public."BlotterRecords" AS records
LEFT JOIN blottersync_private."SpatialCoordinates" AS coordinates USING ("RecordId")
CROSS JOIN LATERAL (SELECT public.ST_SnapToGrid(coordinates."Point", 0.005) AS cell) AS grid
WHERE records."Status" <> 'Archived'
GROUP BY 1, 2, 3, 4;

REVOKE ALL ON blottersync_private.admin_incident_density_daily FROM PUBLIC, anon, authenticated, service_role;
