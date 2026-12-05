SELECT "RecordId", "TrackingNumber", "IncidentDate", "Status"
FROM public."BlotterRecords"
WHERE "DeskOfficerId" = 3 AND "Status" <> 'Archived'
  AND "IncidentDate" >= TIMESTAMP '2025-09-01'
  AND "IncidentDate" < TIMESTAMP '2025-10-01'
ORDER BY "IncidentDate" DESC, "RecordId" DESC;
