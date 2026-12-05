using BlotterSync.Agent;
using BlotterSync.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BlotterSync.Tests;

public sealed class ChatIncidentActionTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    [Fact]
    public async Task Manual_review_is_default_and_approval_files_once()
    {
        await using var f = await Fixture.CreateAsync();
        using var scope = f.Open();
        var request = Report();
        Assert.Equal("manual", await scope.Actions.ModeAsync(1, Ct));
        var proposal = await scope.Actions.ProposeAsync(request, 1, Ct);
        Assert.Equal("pending", proposal.Status);
        Assert.Equal(request.Notes, proposal.Narrative);
        Assert.Empty(await scope.Data.BlotterRecords.ToListAsync());
        Assert.Equal(proposal, Assert.Single(await scope.Actions.ListAsync(proposal.ConversationId, 1, Ct)));
        Assert.Equal(proposal, await scope.Actions.ProposeAsync(request, 1, Ct));

        var filed = await scope.Actions.DecideAsync(proposal.Id, 1, "approve", Ct);
        Assert.Equal("filed", filed.Status);
        Assert.Equal(filed, await scope.Actions.DecideAsync(proposal.Id, 1, "approve", Ct));
        Assert.Equal(filed, await scope.Actions.ProposeAsync(request, 1, Ct));
        await Assert.ThrowsAsync<ChatActionConflict>(() => scope.Actions.DecideAsync(proposal.Id, 1, "reject", Ct));
        var record = Assert.Single(await scope.Data.BlotterRecords.ToListAsync());
        Assert.Equal(filed.RecordId, record.RecordId);
        Assert.Equal(filed.TrackingNumber, record.TrackingNumber);
        Assert.Equal(1, record.DeskOfficerId);
        Assert.Equal("Pending", record.Status);
        var audit = await scope.Store.ChatActionEvents.ToListAsync();
        Assert.Equal(["proposed", "approved", "filed"], audit.Select(e => e.Outcome));
        Assert.All(audit, e =>
        {
            Assert.Equal(1, e.OfficerId);
            Assert.Equal("manual", e.Mode);
            Assert.Equal("create_incident_report", e.Action);
            Assert.Equal(proposal.Id, e.ActionId);
        });
    }

    [Fact]
    public async Task Rejected_reports_stay_rejected_and_full_access_is_per_officer()
    {
        await using var f = await Fixture.CreateAsync();
        using var scope = f.Open();
        var request = Report("full");
        // The request cannot grant itself permission to file.
        var proposal = await scope.Actions.ProposeAsync(request, 1, Ct);
        Assert.Equal("manual", proposal.Mode);
        Assert.Equal("pending", proposal.Status);
        var rejected = await scope.Actions.DecideAsync(proposal.Id, 1, "reject", Ct);
        await scope.Actions.SetModeAsync(1, "full", Ct);
        Assert.Equal(rejected, await scope.Actions.DecideAsync(proposal.Id, 1, "reject", Ct));
        Assert.Equal(rejected, await scope.Actions.ProposeAsync(request, 1, Ct));
        await Assert.ThrowsAsync<ChatActionConflict>(() => scope.Actions.DecideAsync(proposal.Id, 1, "approve", Ct));
        Assert.Empty(await scope.Data.BlotterRecords.ToListAsync());

        var full = Report("full") with { ConversationId = proposal.ConversationId };
        var filed = await scope.Actions.ProposeAsync(full, 1, Ct);
        Assert.Equal("filed", filed.Status);
        Assert.Equal("full", filed.Mode);
        Assert.Equal(full.Notes, filed.Narrative);
        Assert.Equal(filed, await scope.Actions.ProposeAsync(full, 1, Ct));
        Assert.Single(await scope.Data.BlotterRecords.ToListAsync());
        Assert.Equal("manual", await scope.Actions.ModeAsync(2, Ct));
        Assert.Equal("pending", (await scope.Actions.ProposeAsync(Report("full"), 2, Ct)).Status);
        Assert.Equal("pending", (await scope.Actions.ProposeAsync(Report(), 1, Ct)).Status);
        Assert.True(await scope.Store.ChatActionEvents.AnyAsync(e => e.ActionId == filed.Id && e.Mode == "full" && e.Outcome == "filed"));
        Assert.True(await scope.Store.ChatActionEvents.AnyAsync(e => e.ActionId == rejected.Id && e.Outcome == "rejected"));
    }

    [Fact]
    public async Task Ownership_and_request_content_are_bound_on_the_server()
    {
        await using var f = await Fixture.CreateAsync();
        using var scope = f.Open();
        var request = Report();
        var proposal = await scope.Actions.ProposeAsync(request, 1, Ct);
        // Officer 2 is an administrator and still cannot use Officer 1's personal action.
        await Assert.ThrowsAsync<AgentNotFound>(() => scope.Actions.ListAsync(proposal.ConversationId, 2, Ct));
        await Assert.ThrowsAsync<AgentNotFound>(() => scope.Actions.ProposeAsync(request, 2, Ct));
        await Assert.ThrowsAsync<AgentNotFound>(() => scope.Actions.ProposeAsync(Report() with { ConversationId = proposal.ConversationId }, 2, Ct));
        await Assert.ThrowsAsync<AgentNotFound>(() => scope.Actions.DecideAsync(proposal.Id, 2, "approve", Ct));
        await Assert.ThrowsAsync<AgentNotFound>(() => scope.Actions.DecideAsync(proposal.Id, 2, "reject", Ct));
        await Assert.ThrowsAsync<ChatActionConflict>(() => scope.Actions.ProposeAsync(request with { Location = "Other location" }, 1, Ct));
        Assert.Empty(await scope.Data.BlotterRecords.ToListAsync());
    }

    [Fact]
    public async Task Filing_requires_intake_fields_and_rechecks_category_and_staff()
    {
        await using var f = await Fixture.CreateAsync();
        using var scope = f.Open();
        var missing = await Assert.ThrowsAsync<AgentFailure>(() => scope.Actions.ProposeAsync(Report() with { IncidentDate = null }, 1, Ct));
        Assert.Contains("date and time", missing.Message);
        Assert.Empty(await scope.Store.ChatIncidentActions.ToListAsync());

        var proposal = await scope.Actions.ProposeAsync(Report(), 1, Ct);
        await scope.Data.Officers.Where(o => o.OfficerId == 1).ExecuteUpdateAsync(s => s.SetProperty(o => o.ActiveStatus, false));
        await Assert.ThrowsAsync<ChatActionForbidden>(() => scope.Actions.DecideAsync(proposal.Id, 1, "approve", Ct));
        await scope.Data.Officers.Where(o => o.OfficerId == 1).ExecuteUpdateAsync(s => s.SetProperty(o => o.ActiveStatus, true));
        await scope.Data.Categories.ExecuteDeleteAsync();
        var failed = await scope.Actions.DecideAsync(proposal.Id, 1, "approve", Ct);
        Assert.Equal("failed", failed.Status);
        Assert.Contains("category", failed.Error);
        Assert.Empty(await scope.Data.BlotterRecords.ToListAsync());
        Assert.True(await scope.Store.ChatActionEvents.AnyAsync(e => e.ActionId == proposal.Id && e.Outcome == "failed"));
    }

    [Theory]
    [InlineData("manual")]
    [InlineData("full")]
    public async Task Retry_recovers_an_existing_filing_when_the_action_commit_fails(string mode)
    {
        await using var f = await Fixture.CreateAsync();
        var request = Report(mode);
        using (var first = f.Open())
        {
            await first.Actions.SetModeAsync(1, mode, Ct);
            await first.Store.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER fail_receipt BEFORE UPDATE OF "Status" ON "ChatIncidentActions"
                WHEN NEW."Status" = 'filed' BEGIN SELECT RAISE(ABORT, 'synthetic receipt failure'); END;
                """);
            if (mode == "manual")
            {
                var proposal = await first.Actions.ProposeAsync(request, 1, Ct);
                await Assert.ThrowsAsync<DbUpdateException>(() => first.Actions.DecideAsync(proposal.Id, 1, "approve", Ct));
            }
            else await Assert.ThrowsAsync<DbUpdateException>(() => first.Actions.ProposeAsync(request, 1, Ct));
            Assert.Single(await first.Data.BlotterRecords.ToListAsync());
        }
        using var retry = f.Open();
        await retry.Store.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_receipt;");
        var filed = await retry.Actions.ProposeAsync(request, 1, Ct);
        Assert.Equal("filed", filed.Status);
        Assert.Equal(Assert.Single(await retry.Data.BlotterRecords.ToListAsync()).RecordId, filed.RecordId);
    }

    [Fact]
    public async Task Disabling_full_access_returns_an_unfiled_action_to_review()
    {
        await using var f = await Fixture.CreateAsync();
        var request = Report("full");
        using (var first = f.Open())
        {
            await first.Actions.SetModeAsync(1, "full", Ct);
            await first.Data.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER fail_insert BEFORE INSERT ON "BlotterRecords"
                BEGIN SELECT RAISE(ABORT, 'synthetic insert failure'); END;
                """);
            await Assert.ThrowsAsync<DbUpdateException>(() => first.Actions.ProposeAsync(request, 1, Ct));
        }
        using var retry = f.Open();
        await retry.Data.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_insert;");
        await retry.Actions.SetModeAsync(1, "manual", Ct);
        var proposal = await retry.Actions.ProposeAsync(request, 1, Ct);
        Assert.Equal("manual", proposal.Mode);
        Assert.Equal("pending", proposal.Status);
        Assert.Empty(await retry.Data.BlotterRecords.ToListAsync());
        Assert.Equal("filed", (await retry.Actions.DecideAsync(proposal.Id, 1, "approve", Ct)).Status);
    }

    [Fact]
    public async Task Concurrent_proposals_and_approvals_file_once()
    {
        await using var f = await Fixture.CreateAsync();
        var request = Report();
        Task<ChatIncidentActionView> Propose() => Task.Run(async () =>
        {
            using var scope = f.Open();
            return await scope.Actions.ProposeAsync(request, 1, Ct);
        });
        var proposals = await Task.WhenAll(Propose(), Propose());
        Assert.Equal(proposals[0], proposals[1]);

        Task<ChatIncidentActionView> Approve() => Task.Run(async () =>
        {
            using var scope = f.Open();
            return await scope.Actions.DecideAsync(request.RequestId, 1, "approve", Ct);
        });
        var files = await Task.WhenAll(Approve(), Approve());
        Assert.Equal(files[0], files[1]);
        using var check = f.Open();
        Assert.Single(await check.Data.BlotterRecords.ToListAsync());
        Assert.Single(await check.Store.Runs.Where(r => r.Workflow == "chat").ToListAsync());
    }

    [Fact]
    public async Task Existing_agent_database_gains_action_tables_on_startup()
    {
        await using var f = await Fixture.CreateAsync();
        using var scope = f.Open();
        await scope.Store.Database.ExecuteSqlRawAsync("DROP TABLE ChatIncidentActions; DROP TABLE ChatActionSettings; DROP TABLE ChatActionEvents;");
        await scope.Store.InitializeAsync();
        var proposal = await scope.Actions.ProposeAsync(Report(), 1, Ct);
        Assert.Equal("pending", proposal.Status);
    }

    private static ChatIncidentRequest Report(string? mode = null) => new(Guid.NewGuid(), null, 1,
        new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.FromHours(8)), "Synthetic library",
        "A visitor reported a missing umbrella at the synthetic library.", null, mode);

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string directory = Directory.CreateTempSubdirectory("blotter-chat-test-").FullName;

        public static async Task<Fixture> CreateAsync()
        {
            var fixture = new Fixture();
            using var scope = fixture.Open();
            await scope.Store.InitializeAsync();
            await scope.Data.Database.EnsureCreatedAsync();
            scope.Data.Categories.Add(new Category { CategoryId = 1, Name = "Lost and Found", SeverityLevel = 1 });
            scope.Data.Officers.AddRange(Officer(1, "Officer"), Officer(2, "Admin"));
            await scope.Data.SaveChangesAsync();
            return fixture;
        }

        private static Officer Officer(int id, string role) => new()
        {
            OfficerId = id, Username = $"synthetic-{id}", BadgeNumber = $"TEST-{id}", FirstName = "Synthetic",
            LastName = role, Role = role, PasswordHash = "test-only", ActiveStatus = true
        };

        public Scope Open() => new(
            new(new DbContextOptionsBuilder<AgentStore>().UseSqlite($"Data Source={Path.Combine(directory, "agent.db")};Pooling=False").Options),
            new(new DbContextOptionsBuilder<BlotterSyncContext>().UseSqlite($"Data Source={Path.Combine(directory, "register.db")};Pooling=False").Options));

        public ValueTask DisposeAsync()
        {
            Directory.Delete(directory, recursive: true);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Scope : IDisposable
    {
        public AgentStore Store { get; }
        public BlotterSyncContext Data { get; }
        public ChatIncidentActions Actions { get; }
        private readonly HttpClient http = new(new NoNetwork());

        public Scope(AgentStore store, BlotterSyncContext data)
        {
            Store = store;
            Data = data;
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AI:ApiKey"] = "" }).Build();
            var harness = new AgentHarness(store, new AgentTools(data), new OpenAiAgent(http, config),
                new CodexAgent(config), NullLogger<AgentHarness>.Instance, config);
            Actions = new(store, data, new BlotterRecordStorage(data), harness, NullLogger<ChatIncidentActions>.Instance);
        }

        public void Dispose()
        {
            http.Dispose();
            Store.Dispose();
            Data.Dispose();
        }

        private sealed class NoNetwork : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
                => throw new InvalidOperationException("A synthetic fixture attempted a network request.");
        }
    }
}
