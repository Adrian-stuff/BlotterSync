using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace BlotterSync.Models;

internal sealed class AnnouncementStorage(BlotterSyncContext db)
{
    public async Task InitializeAsync()
    {
        if (db.Database.IsSqlServer())
        {
            await db.Database.ExecuteSqlRawAsync("""
                IF COL_LENGTH(N'dbo.Announcements', N'Stage') IS NULL
                    ALTER TABLE dbo.Announcements ADD Stage nvarchar(15) NULL;
                IF COL_LENGTH(N'dbo.Announcements', N'Severity') IS NULL
                    ALTER TABLE dbo.Announcements ADD Severity nvarchar(15) NULL;
                IF COL_LENGTH(N'dbo.Announcements', N'ExpiresAtUtc') IS NULL
                    ALTER TABLE dbo.Announcements ADD ExpiresAtUtc datetime2 NULL;
                """);
            return;
        }

        await using var transaction = await db.Database.BeginTransactionAsync();
        var existingColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var command = db.Database.GetDbConnection().CreateCommand())
        {
            command.Transaction = transaction.GetDbTransaction();
            command.CommandText = "PRAGMA table_info('Announcements')";
            await using var rows = await command.ExecuteReaderAsync();
            while (await rows.ReadAsync())
            {
                existingColumns.Add(rows.GetString(1));
            }
        }

        if (!existingColumns.Contains("Stage"))
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Announcements" ADD COLUMN "Stage" TEXT NULL;""");
        if (!existingColumns.Contains("Severity"))
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Announcements" ADD COLUMN "Severity" TEXT NULL;""");
        if (!existingColumns.Contains("ExpiresAtUtc"))
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Announcements" ADD COLUMN "ExpiresAtUtc" TEXT NULL;""");

        await transaction.CommitAsync();
    }
}
