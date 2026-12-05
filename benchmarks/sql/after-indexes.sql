CREATE INDEX benchmark_case_history
ON public."BlotterRecords" ("DeskOfficerId", "IncidentDate" DESC, "RecordId" DESC)
WHERE "Status" <> 'Archived';
CREATE INDEX benchmark_advisory_feed
ON public."Announcements" ("DatePosted" DESC, "Id" DESC)
WHERE "IsActive" AND ("Stage" IS NULL OR "Stage" = 'Published');
CREATE INDEX "IX_SpatialCoordinates_Point"
ON blottersync_private."SpatialCoordinates" USING gist ("Point");
ANALYZE;
