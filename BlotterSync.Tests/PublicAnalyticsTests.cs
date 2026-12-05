using System.Text.Json;
using BlotterSync.Models;
using BlotterSync.PublicAnalytics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BlotterSync.Tests;

public sealed class PublicAnalyticsTests
{
    [Fact]
    public async Task PublishesOnlyEligibleCountsAndNeverRecomputesAReleasedPeriod()
    {
        var policy = new PublicAnalyticsPolicy(false, 5,
            [new("alpha", "Alpha", 10, 100, 11, 101), new("beta", "Beta", 11, 100, 12, 101),
             new("zero", "Zero", 12, 100, 13, 101)],
            [new("january", "January", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero))]);
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            await using var db = new BlotterSyncContext(new DbContextOptionsBuilder<BlotterSyncContext>()
                .UseSqlite($"Data Source={Path.Combine(folder.FullName, "operational.db")};Foreign Keys=True;Pooling=False").Options);
            await using var store = new PublicAnalyticsStore(new DbContextOptionsBuilder<PublicAnalyticsStore>()
                .UseSqlite($"Data Source={Path.Combine(folder.FullName, "release.db")};Pooling=False").Options);
            await db.Database.EnsureCreatedAsync();
            await store.InitializeAsync();
            db.Categories.Add(new Category { CategoryId = 1, Name = "Synthetic", SeverityLevel = 1 });
            db.Officers.Add(new Officer { OfficerId = 1, BadgeNumber = "S1", Username = "synthetic",
                FirstName = "Test", LastName = "Staff", Role = "Admin", PasswordHash = "synthetic-only" });
            await db.SaveChangesAsync();

            var january = new DateTime(2026, 1, 1);
            var february = new DateTime(2026, 2, 1);
            var records = Enumerable.Range(0, 6).Select(_ => Record(10.234567, january))
                .Concat([Record(11.123456, january), Record(11.222222, january),
                    Record(10.234567, january, verified: false), Record(10.234567, january, archived: true),
                    Record(10.234567, february), Record(15.234567, january)]).ToArray();
            db.BlotterRecords.AddRange(records);
            await db.SaveChangesAsync();

            await using var services = new ServiceCollection().AddSingleton(policy).AddSingleton(store).BuildServiceProvider();
            var controller = new PublicAnalyticsController
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
            };
            Assert.IsType<NotFoundResult>(await controller.Get(default));
            Assert.Equal(201, Assert.IsType<ObjectResult>(await controller.Publish("january", db, default)).StatusCode);
            var json = JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(await controller.Get(default)).Value);
            using var document = JsonDocument.Parse(json);
            var period = Assert.Single(document.RootElement.GetProperty("Periods").EnumerateArray());
            var cells = period.GetProperty("Cells").EnumerateArray().ToDictionary(
                cell => cell.GetProperty("AreaId").GetString()!, cell => cell.GetProperty("Count"));
            Assert.Equal(6, cells["alpha"].GetInt32());
            Assert.Equal(JsonValueKind.Null, cells["beta"].ValueKind);
            Assert.Equal(JsonValueKind.Null, cells["zero"].ValueKind);
            Assert.Equal(6, cells.Values.Where(value => value.ValueKind == JsonValueKind.Number).Sum(value => value.GetInt32()));
            Assert.DoesNotContain("10.234567", json);
            Assert.DoesNotContain("100.123456", json);
            Assert.DoesNotContain("secret-narrative", json);
            Assert.DoesNotContain("SECRET-", json);
            await using var warehouse = new IncidentWarehouse(new DbContextOptionsBuilder<IncidentWarehouse>()
                .UseSqlite($"Data Source={Path.Combine(folder.FullName, "warehouse.db")};Foreign Keys=True;Pooling=False").Options);
            await warehouse.Database.EnsureCreatedAsync();
            var window = policy.Periods.Single();
            Assert.True(await warehouse.LoadAsync(db, policy, window, default));
            var firstBatch = await warehouse.IncidentFacts.AsNoTracking().OrderBy(fact => fact.AreaId).ToArrayAsync();
            Assert.Equal(new int?[] { 6, null, null }, firstBatch.Select(fact => fact.PublishedCount));
            Assert.True(await warehouse.LoadAsync(db, policy, window, default));
            Assert.Equal(firstBatch, await warehouse.IncidentFacts.AsNoTracking().OrderBy(fact => fact.AreaId).ToArrayAsync());
            Assert.Equal(3, await warehouse.AreaDimensions.CountAsync());
            Assert.Equal(1, await warehouse.PeriodDimensions.CountAsync());

            records[0].Details!.VerifiedAtUtc = null;
            await db.SaveChangesAsync();
            await warehouse.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER force_load_failure BEFORE INSERT ON IncidentFacts
                WHEN NEW.AreaId = 'beta' BEGIN SELECT RAISE(ABORT, 'synthetic load failure'); END;
                """);
            await Assert.ThrowsAsync<DbUpdateException>(() => warehouse.LoadAsync(db, policy, window, default));
            Assert.Equal(firstBatch, await warehouse.IncidentFacts.AsNoTracking().OrderBy(fact => fact.AreaId).ToArrayAsync());
            await warehouse.Database.ExecuteSqlRawAsync("DROP TRIGGER force_load_failure;");
            Assert.True(await warehouse.LoadAsync(db, policy, window, default));
            Assert.Equal(new int?[] { 5, null, null }, await warehouse.IncidentFacts.AsNoTracking()
                .OrderBy(fact => fact.AreaId).Select(fact => fact.PublishedCount).ToArrayAsync());
            foreach (var record in records) record.Details!.VerifiedAtUtc = null;
            await db.SaveChangesAsync();
            Assert.IsType<OkObjectResult>(await controller.Publish("january", db, default));
            Assert.Equal(json, JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(await controller.Get(default)).Value));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void UnapprovedOrOverlappingPolicyDoesNotEnableLiveAnalytics()
    {
        Assert.False(PublicAnalyticsPolicy.Load(new ConfigurationBuilder().Build(), false).Enabled);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PublicAnalytics:PolicyApproved"] = "true",
            ["PublicAnalytics:MinimumCount"] = "5",
            ["PublicAnalytics:Areas:0:Id"] = "alpha",
            ["PublicAnalytics:Areas:0:Label"] = "Alpha",
            ["PublicAnalytics:Areas:0:South"] = "10",
            ["PublicAnalytics:Areas:0:West"] = "100",
            ["PublicAnalytics:Areas:0:North"] = "11",
            ["PublicAnalytics:Areas:0:East"] = "101",
            ["PublicAnalytics:Periods:0:Id"] = "january",
            ["PublicAnalytics:Periods:0:Label"] = "January",
            ["PublicAnalytics:Periods:0:StartsAt"] = "2026-01-01T00:00:00+00:00",
            ["PublicAnalytics:Periods:0:EndsAt"] = "2026-02-01T00:00:00+00:00"
        }).Build();
        Assert.True(PublicAnalyticsPolicy.Load(configuration, false).Enabled);
        configuration["PublicAnalytics:MinimumCount"] = "4";
        Assert.False(PublicAnalyticsPolicy.Load(configuration, false).Enabled);
        configuration["PublicAnalytics:MinimumCount"] = "5";
        configuration["PublicAnalytics:Periods:1:Id"] = "overlap";
        configuration["PublicAnalytics:Periods:1:Label"] = "Overlap";
        configuration["PublicAnalytics:Periods:1:StartsAt"] = "2026-01-15T00:00:00+00:00";
        configuration["PublicAnalytics:Periods:1:EndsAt"] = "2026-02-15T00:00:00+00:00";
        Assert.False(PublicAnalyticsPolicy.Load(configuration, false).Enabled);
    }

    private static BlotterRecord Record(double latitude, DateTime date, bool verified = true, bool archived = false) =>
        new()
        {
            CategoryId = 1, DeskOfficerId = 1, TrackingNumber = $"SECRET-{Guid.NewGuid():N}",
            IncidentDate = date, Location = "private location", Narrative = "secret-narrative",
            Status = archived ? BlotterRecord.ArchivedStatus : "Pending",
            Details = new BlotterRecordDetails
            {
                Latitude = latitude, Longitude = 100.123456,
                VerifiedAtUtc = verified ? new DateTime(2026, 2, 2) : null
            }
        };
}
