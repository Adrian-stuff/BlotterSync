SELECT "RecordId"
FROM blottersync_private."SpatialCoordinates"
WHERE "Point" && ST_MakeEnvelope(120.9617, 14.6917, 120.9641, 14.6941, 4326);
