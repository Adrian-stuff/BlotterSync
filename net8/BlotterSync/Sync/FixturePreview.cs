using BlotterSync.Models;
using BlotterSync.ResidentIntake;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BlotterSync.Sync;

internal static class FixturePreview
{
    internal const string Username = "fixture.preview";
    internal const int ExpectedCases = 8000;

    internal static void ValidateConnection(string? connectionString)
    {
        var connection = new NpgsqlConnectionStringBuilder(connectionString);
        const string project = "xpiofhhwvccihbahsght";
        const string reader = "blottersync_fixture_reader";
        var direct = connection.Host == $"db.{project}.supabase.co" && connection.Username == reader;
        var pooled = connection.Host?.EndsWith(".pooler.supabase.com", StringComparison.Ordinal) == true
            && connection.Username == $"{reader}.{project}";

        if (!(direct || pooled) || connection.SearchPath != "blottersync_fixture_10000"
            || connection.Port != 5432 || string.IsNullOrEmpty(connection.Password))
            throw new InvalidOperationException("The fixture preview requires the Shadow Garden fixture reader connection.");
    }

    internal static async Task InitializeAsync(WebApplication app)
    {
        var password = app.Configuration["FixturePreview:ViewerPassword"];
        if (string.IsNullOrWhiteSpace(password) || password.Length < 16)
            throw new InvalidOperationException("Set FixturePreview__ViewerPassword to at least 16 characters.");

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LocalBlotterSyncContext>();
        var status = app.Services.GetRequiredService<SyncStatus>();
        if (!status.Bootstrapped || await db.BlotterRecords.CountAsync() != ExpectedCases)
            throw new InvalidOperationException("The fixture preview requires all 8,000 cases before startup.");

        var viewer = await db.Officers.SingleOrDefaultAsync(o => o.Username == Username);
        if (viewer is null)
        {
            viewer = new Officer
            {
                Username = Username, BadgeNumber = "FIXTURE-PREVIEW",
                FirstName = "Fixture", LastName = "Viewer", Role = "Admin", ActiveStatus = true
            };
            db.Officers.Add(viewer);
        }

        db.SuppressOutbox = true;
        viewer.PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher<Officer>>()
            .HashPassword(viewer, password);
        await db.SaveChangesAsync();

        var residentPassword = app.Configuration["FixturePreview:ResidentPassword"];
        if (string.IsNullOrWhiteSpace(residentPassword)) return;
        if (residentPassword.Length < 16 || residentPassword == password)
            throw new InvalidOperationException("Set FixturePreview__ResidentPassword to a distinct password of at least 16 characters.");

        var intake = scope.ServiceProvider.GetRequiredService<ResidentIntakeDbContext>();
        const string residentUsername = "FIXTURE.RESIDENT";
        var resident = await intake.ResidentProfiles.SingleOrDefaultAsync(p => p.Username == residentUsername);
        if (resident is null)
        {
            resident = new ResidentProfile
            {
                Username = residentUsername,
                FirstName = "Synthetic",
                LastName = "Resident",
                Address = "Fictional test address",
                VerifiedAtUtc = DateTime.UtcNow
            };
            intake.ResidentProfiles.Add(resident);
        }

        resident.PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher<ResidentProfile>>()
            .HashPassword(resident, residentPassword);
        await intake.SaveChangesAsync();
    }
}
