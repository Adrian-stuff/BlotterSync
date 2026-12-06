using System.Text.Json;
using BlotterSync.Controllers;
using BlotterSync.Models;
using BlotterSync.Sync;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BlotterSync.Tests;

public sealed class IncidentTrendsTests
{
    [Fact]
    public async Task Full_history_uses_the_configured_cloud_store_and_returns_counts_only()
    {
        await using var local = new BlotterSyncContext(
            new DbContextOptionsBuilder<BlotterSyncContext>().UseSqlite("Data Source=:memory:").Options);
        await using var cloudConnection = new SqliteConnection("Data Source=:memory:");
        await cloudConnection.OpenAsync();
        var factory = new FixtureCloudFactory(
            new DbContextOptionsBuilder<CloudBlotterSyncContext>().UseSqlite(cloudConnection).Options);

        await using (var cloud = factory.CreateDbContext())
        {
            await cloud.Database.EnsureCreatedAsync();
            cloud.Categories.Add(new Category { CategoryId = 41, Name = "Cloud fixture", SeverityLevel = 1 });
            cloud.Officers.Add(new Officer
            {
                OfficerId = 1, Username = "fixture", BadgeNumber = "FIXTURE",
                FirstName = "Synthetic", LastName = "Officer", PasswordHash = "fixture",
            });
            cloud.BlotterRecords.Add(new BlotterRecord
            {
                RecordId = 1, DeskOfficerId = 1, CategoryId = 41, TrackingNumber = "Private fixture ID",
                Location = "Private fixture location", Narrative = "Private fixture narrative",
                Status = "Pending", IncidentDate = DateTime.UtcNow.AddDays(-2),
            });
            await cloud.SaveChangesAsync();
        }

        var controller = new IncidentTrendsController(
            local, NullLogger<IncidentTrendsController>.Instance, factory);
        var response = Assert.IsType<OkObjectResult>(await controller.Get(CancellationToken.None, days: 0, categoryId: 41));
        var data = JsonSerializer.SerializeToElement(response.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal("cloud", data.GetProperty("dataSource").GetString());
        Assert.Equal(1, data.GetProperty("current").GetProperty("total").GetInt32());
        Assert.Equal(1, data.GetProperty("buckets").EnumerateArray().Sum(bucket => bucket.GetProperty("count").GetInt32()));
        Assert.Equal(41, data.GetProperty("availableCategories")[0].GetProperty("id").GetInt32());
        Assert.DoesNotContain("Private fixture", data.GetRawText());
    }

    private sealed class FixtureCloudFactory(DbContextOptions<CloudBlotterSyncContext> options)
        : IDbContextFactory<CloudBlotterSyncContext>
    {
        public CloudBlotterSyncContext CreateDbContext() => new(options);
    }
}
