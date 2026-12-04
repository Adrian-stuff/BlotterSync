SELECT "Message", "DatePosted", "Severity", "ExpiresAtUtc"
FROM public."Announcements"
WHERE "IsActive" AND ("Stage" IS NULL OR "Stage" = 'Published')
  AND ("ExpiresAtUtc" IS NULL OR "ExpiresAtUtc" > TIMESTAMP '2025-12-15 00:00:00')
ORDER BY "DatePosted" DESC, "Id" DESC LIMIT 100;
