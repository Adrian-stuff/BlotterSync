using System.Net;
using System.Text;
using System.Text.Json;
using BlotterSync.Agent;
using BlotterSync.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BlotterSync.Tests;

public sealed class AgentHarnessTests
{
    private sealed class Fixture : IAsyncDisposable
    {
        private readonly SqliteConnection dataConnection = new("Data Source=:memory:");
        private readonly SqliteConnection auditConnection = new("Data Source=:memory:");
        public BlotterSyncContext Data { get; }
        public AgentStore Store { get; }
        public AgentTools Tools { get; }
        public Fixture()
        {
            dataConnection.Open(); auditConnection.Open();
            Data = new(new DbContextOptionsBuilder<BlotterSyncContext>().UseSqlite(dataConnection).Options);
            Store = new(new DbContextOptionsBuilder<AgentStore>().UseSqlite(auditConnection).Options);
            Data.Database.EnsureCreated(); Store.Database.EnsureCreated();
            Data.Categories.Add(new Category { CategoryId = 1, Name = "Lost and Found", SeverityLevel = 1 });
            Data.Officers.Add(new Officer { OfficerId = 1, Username = "one", BadgeNumber = "ONE", FirstName = "One", LastName = "Officer", PasswordHash = "hash", Role = "Officer" });
            Data.Officers.Add(new Officer { OfficerId = 2, Username = "two", BadgeNumber = "TWO", FirstName = "Two", LastName = "Officer", PasswordHash = "hash", Role = "Officer" });
            Data.BlotterRecords.Add(new BlotterRecord { RecordId = 1, DeskOfficerId = 1, CategoryId = 1, TrackingNumber = "TEST-1", Location = "Malanday hall", Narrative = "A bag was reported missing. Ownership is unverified.", Status = "Pending", IncidentDate = DateTime.UtcNow });
            Data.SaveChanges(); Tools = new(Data);
        }
        public AgentHarness Harness(HttpMessageHandler? handler = null, string? codexExecutable = null)
        {
            var settings = new Dictionary<string, string?> { ["AI:ApiKey"] = handler is null ? "" : "test-key" };
            if (codexExecutable is not null)
            {
                settings["AI:Provider"] = "codex";
                settings["AI:CodexExecutable"] = codexExecutable;
            }
            var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            return new(Store, Tools, new OpenAiAgent(new HttpClient(handler ?? new RejectNetwork()), config), new CodexAgent(config), NullLogger<AgentHarness>.Instance);
        }
        public async ValueTask DisposeAsync() { await Data.DisposeAsync(); await Store.DisposeAsync(); await dataConnection.DisposeAsync(); await auditConnection.DisposeAsync(); }
    }
    private sealed class RejectNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => throw new InvalidOperationException("Unexpected network call.");
    }
    private sealed class Responses(params string[] responses) : HttpMessageHandler
    {
        private int index;
        public List<string> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Assert.Equal("https://api.openai.com/v1/responses", r.RequestUri!.ToString());
            Requests.Add(await r.Content!.ReadAsStringAsync(ct));
            return new(HttpStatusCode.OK) { Content = new StringContent(responses[Math.Min(index++, responses.Length - 1)], Encoding.UTF8, "application/json") };
        }
    }
    private static AgentRequest Summary(int id = 1) => new() { Workflow = "incident_summary", RecordId = id };
    private static AgentResult ValidResult() => new("Incident brief", "The resident reported a missing bag. Ownership remains unverified.", "Lost and Found", "Malanday hall", ["Verify ownership."], ["Review the original account."], [1]);
    private static string Final(AgentResult? result = null) => JsonSerializer.Serialize(new { status = "completed", output = new[] { new { type = "message", content = new[] { new { type = "output_text", text = JsonSerializer.Serialize(result ?? ValidResult(), AgentJson.Options) } } } } });
    private static string Call(string name, string args) => JsonSerializer.Serialize(new { status = "completed", output = new[] { new { type = "function_call", name, arguments = args, call_id = "call_1" } } });

    [Fact] public async Task Existing_audit_stores_upgrade_without_losing_runs()
    {
        await using var f = new Fixture();
        f.Store.Runs.Add(new AgentRun { OfficerId = 1, Workflow = "intake_draft", Status = "accepted" });
        await f.Store.SaveChangesAsync();
        foreach (var column in new[] { "SourceNotes", "TranscriptJson", "Attempts", "CompletedAt" })
            await f.Store.Database.ExecuteSqlRawAsync($"ALTER TABLE \"Runs\" DROP COLUMN \"{column}\";");
        f.Store.ChangeTracker.Clear();
        await f.Store.InitializeAsync();
        var run = await f.Store.Runs.AsNoTracking().SingleAsync();
        Assert.Equal("accepted", run.Status); Assert.Null(run.SourceNotes); Assert.Null(run.TranscriptJson); Assert.Equal(0, run.Attempts);
        await f.Store.InitializeAsync(); // Repeated startup is idempotent.
    }
    [Fact] public void Explicit_sqlite_does_not_activate_cloud_sync_from_an_environment_url()
    {
        Assert.False(BlotterSync.Sync.DatabaseConnection.IsPostgreSql("SQLite", "postgres://example.invalid/database"));
    }
    [Fact] public async Task Local_mode_extracts_without_network_and_persists_sources()
    {
        await using var f = new Fixture();
        var run = await f.Harness().RunAsync(Summary(), 1, false, default);
        Assert.Equal("needs_review", run.Status); Assert.Equal("local", run.Mode);
        Assert.Equal((await f.Data.BlotterRecords.SingleAsync()).Narrative, run.Result!.Summary);
        Assert.Equal([1], run.Result.SourceRecordIds);
        Assert.Equal(["plan", "read", "read", "retrieve", "generate", "validate"], run.Steps.Select(s => s.Phase));
        Assert.All(run.Steps, s => Assert.NotNull(s.DurationMs));
        Assert.Single(await f.Store.Runs.ToListAsync());
    }
    [Fact] public async Task Other_officers_source_is_not_exposed_even_to_the_model()
    {
        await using var f = new Fixture(); var provider = new Responses(Final());
        var run = await f.Harness(provider).RunAsync(Summary(), 2, false, default);
        Assert.Equal("failed", run.Status); Assert.Null(run.Result); Assert.Empty(provider.Requests);
        Assert.DoesNotContain(run.Steps, s => s.Phase is "read" or "retrieve" or "generate");
    }

    [Fact] public async Task Codex_preserves_source_scope_and_fails_without_falling_back()
    {
        await using var f = new Fixture();
        var provider = new Responses(Final());
        var harness = f.Harness(provider, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));

        var forbidden = await harness.RunAsync(Summary(), 2, false, default);
        Assert.Equal("codex", forbidden.Mode);
        Assert.Equal("failed", forbidden.Status);
        Assert.Contains("not available to you", forbidden.Error);

        var unavailable = await harness.RunAsync(Summary(), 1, false, default);
        Assert.Equal("codex", unavailable.Mode);
        Assert.Equal("failed", unavailable.Status);
        Assert.Contains("Codex CLI could not start", unavailable.Error);
        Assert.Null(unavailable.Result);
        Assert.Empty(provider.Requests);
    }
    [Fact] public async Task Admin_can_summarize_an_officers_record()
    {
        await using var f = new Fixture();
        Assert.Equal("needs_review", (await f.Harness().RunAsync(Summary(), 2, true, default)).Status);
    }
    [Fact] public async Task Intake_uses_only_the_supplied_notes_and_no_record_references()
    {
        await using var f = new Fixture();
        var run = await f.Harness().RunAsync(new() { Workflow = "intake_draft", Notes = "  A bag is missing.  " }, 1, false, default);
        Assert.Equal("  A bag is missing.  ", run.SourceNotes);
        f.Store.ChangeTracker.Clear();
        Assert.Equal(run.SourceNotes, (await f.Store.Runs.AsNoTracking().SingleAsync()).SourceNotes);
        Assert.Equal("A bag is missing.", run.Result!.Summary); Assert.Empty(run.Result.SourceRecordIds);
        Assert.Equal("", run.Result.Location);
        // The category comes from a related record found by retrieval, never the record itself as a citation.
        Assert.Equal("Lost and Found", run.Result.SuggestedCategory);
        Assert.Equal(1, Assert.Single(run.Steps.Single(s => s.Phase == "retrieve").Hits!).RecordId);
        Assert.Equal(1, await f.Data.BlotterRecords.CountAsync());
    }
    [Fact] public async Task Tool_loop_executes_allowed_tool_and_sends_result_back()
    {
        await using var f = new Fixture(); var provider = new Responses(Call("read_incident", "{\"recordId\":1}"), Final());
        var run = await f.Harness(provider).RunAsync(Summary(), 1, false, default);
        Assert.Equal("needs_review", run.Status); Assert.Equal("openai", run.Mode); Assert.Equal(2, provider.Requests.Count);
        Assert.Contains("function_call_output", provider.Requests[1]);
        using var request = JsonDocument.Parse(provider.Requests[0]);
        Assert.False(request.RootElement.GetProperty("store").GetBoolean());
        Assert.Equal("gpt-5.4-mini", request.RootElement.GetProperty("model").GetString());
        Assert.Equal("reasoning.encrypted_content", request.RootElement.GetProperty("include")[0].GetString());
        Assert.True(request.RootElement.GetProperty("text").GetProperty("format").GetProperty("strict").GetBoolean());
    }
    [Theory]
    [InlineData("delete_incident", "{\"recordId\":1}")]
    [InlineData("read_incident", "{\"recordId\":2}")]
    [InlineData("list_categories", "{\"sql\":\"SELECT * FROM Officers\"}")]
    public async Task Unapproved_tool_calls_fail_closed(string tool, string args)
    {
        await using var f = new Fixture(); var provider = new Responses(Call(tool, args));
        var run = await f.Harness(provider).RunAsync(Summary(), 1, false, default);
        Assert.Equal("failed", run.Status); Assert.Null(run.Result); Assert.Single(provider.Requests);
    }
    [Fact] public async Task Endless_tool_loop_stops_after_four_model_turns()
    {
        await using var f = new Fixture(); var provider = new Responses(Call("list_categories", "{}"));
        var run = await f.Harness(provider).RunAsync(Summary(), 1, false, default);
        Assert.Equal("failed", run.Status); Assert.Equal(4, provider.Requests.Count); Assert.Contains("turn limit", run.Error);
    }
    [Fact] public async Task Invalid_provider_response_fails_without_falling_back_to_local()
    {
        await using var f = new Fixture(); var run = await f.Harness(new Responses("not-json")).RunAsync(Summary(), 1, false, default);
        Assert.Equal("failed", run.Status); Assert.Equal("openai", run.Mode); Assert.Null(run.Result);
    }
    [Fact] public async Task Forged_citations_are_not_saved_as_a_draft()
    {
        await using var f = new Fixture(); var run = await f.Harness(new Responses(Final(ValidResult() with { SourceRecordIds = [2] }))).RunAsync(Summary(), 1, false, default);
        Assert.Equal("failed", run.Status); Assert.Null(run.Result);
    }
    [Fact] public void Unknown_categories_and_invented_locations_are_rejected()
    {
        Assert.Throws<AgentValidationFailure>(() => AgentHarness.ValidateResult(ValidResult() with { SuggestedCategory = "Unknown" }, 1, ["Lost and Found"], "Malanday hall"));
        Assert.Throws<AgentValidationFailure>(() => AgentHarness.ValidateResult(ValidResult() with { Location = "Elsewhere" }, 1, ["Lost and Found"], "Malanday hall"));
    }
    [Fact] public async Task A_cancelled_run_remains_in_the_audit_store()
    {
        await using var f = new Fixture(); var provider = new CancellingResponse();
        var run = await f.Harness(provider).RunAsync(Summary(), 1, false, default);
        Assert.Equal("cancelled", run.Status); Assert.Equal("cancelled", (await f.Store.Runs.SingleAsync()).Status);
    }
    [Fact] public async Task Retrieval_stays_within_officer_scope_and_excludes_the_source()
    {
        await using var f = new Fixture();
        f.Data.BlotterRecords.Add(new BlotterRecord { RecordId = 2, DeskOfficerId = 2, CategoryId = 1, TrackingNumber = "TEST-2", Location = "Market", Narrative = "A bag was reported missing near the market.", Status = "Pending", IncidentDate = DateTime.UtcNow });
        f.Data.BlotterRecords.Add(new BlotterRecord { RecordId = 3, DeskOfficerId = 1, CategoryId = 1, TrackingNumber = "TEST-3", Location = "Hall", Narrative = "A missing bag was turned in.", Status = "Resolved", IncidentDate = DateTime.UtcNow });
        await f.Data.SaveChangesAsync();
        var hits = await f.Tools.SearchSimilarAsync("missing bag", 1, false, 1, 5, default);
        Assert.Equal([3], hits.Select(h => h.RecordId));
        var all = await f.Tools.SearchSimilarAsync("missing bag", 1, true, null, 5, default);
        Assert.Equal(3, all.Length);
        Assert.Empty(await f.Tools.SearchSimilarAsync("the and for", 1, true, null, 5, default));
    }
    [Fact] public async Task Invalid_draft_is_repaired_once_with_the_validation_error()
    {
        await using var f = new Fixture();
        var provider = new Responses(Final(ValidResult() with { SuggestedCategory = "Invented" }), Final());
        var run = await f.Harness(provider).RunAsync(Summary(), 1, false, default);
        Assert.Equal("needs_review", run.Status); Assert.Equal(2, run.Attempts); Assert.Equal(2, provider.Requests.Count);
        Assert.Contains("unknown incident category", provider.Requests[1]);
        Assert.Contains(run.Steps, s => s.Outcome == "retry");
    }
    [Fact] public async Task Prompt_log_is_stored_and_exported_with_the_process()
    {
        await using var f = new Fixture(); var provider = new Responses(Call("read_incident", "{\"recordId\":1}"), Final());
        var view = await f.Harness(provider).RunAsync(Summary(), 1, false, default);
        Assert.True(view.HasPromptLog); Assert.NotNull(view.CompletedAt);
        var export = AgentHarness.Export(await f.Store.Runs.AsNoTracking().SingleAsync());
        Assert.Equal(["system", "user", "tool_call", "tool_result", "assistant"], export.PromptLog.Select(e => e.Role));
        var markdown = AgentExport.Markdown([export], DateTime.UtcNow);
        Assert.Contains("### Process", markdown); Assert.Contains("### Prompt log", markdown); Assert.Contains("TEST-1", markdown);
        var line = Assert.Single(AgentExport.JsonLines([export]).Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(view.Id, JsonDocument.Parse(line).RootElement.GetProperty("run").GetProperty("id").GetString());
    }
    [Fact] public async Task Steps_are_published_live_in_order()
    {
        await using var f = new Fixture(); var seen = new List<string>();
        var run = await f.Harness().RunAsync(Summary(), 1, false, default, step => seen.Add(step.Tool));
        Assert.Equal(run.Steps.Select(s => s.Tool), seen);
    }
    private static string Reply(string answer, params int[] cited) => JsonSerializer.Serialize(new { status = "completed", output = new[] { new { type = "message", content = new[] { new { type = "output_text", text = JsonSerializer.Serialize(new ChatReply(answer, cited), AgentJson.Options) } } } } });
    private async Task AddOtherOfficersRecord(Fixture f)
    {
        f.Data.BlotterRecords.Add(new BlotterRecord { RecordId = 2, DeskOfficerId = 2, CategoryId = 1, TrackingNumber = "TEST-2", Location = "Market", Narrative = "A bag was reported missing near the market.", Status = "Pending", IncidentDate = DateTime.UtcNow });
        await f.Data.SaveChangesAsync();
    }

    [Fact] public async Task Local_chat_answers_with_retrieved_citations_and_keeps_turns()
    {
        await using var f = new Fixture(); await AddOtherOfficersRecord(f);
        var harness = f.Harness();
        var first = await harness.ChatAsync(new() { Message = "Any missing bag reports?" }, 1, false, default);
        Assert.Null(first.Error); Assert.Equal("open", first.Status);
        Assert.Equal(["user", "assistant"], first.Messages.Select(m => m.Role));
        Assert.Equal([1], first.Messages[1].Citations!.Select(c => c.RecordId)); // Officer 2's record stays out of scope.
        Assert.Contains("TEST-1", first.Messages[1].Content); Assert.DoesNotContain("TEST-2", first.Messages[1].Content);
        var second = await harness.ChatAsync(new() { ConversationId = first.Id, Message = "And noise complaints?" }, 1, false, default);
        Assert.Equal(first.Id, second.Id); Assert.Equal(4, second.Messages.Count);
        Assert.Equal([1, 2], second.Steps.Select(s => s.Turn!.Value).Distinct());
        Assert.Single(await f.Store.Runs.ToListAsync());
    }
    [Fact] public async Task Chat_reads_records_in_scope_and_cites_only_what_it_read()
    {
        await using var f = new Fixture();
        var provider = new Responses(Call("read_incident", "{\"recordId\":1}"), Reply("TEST-1 concerns a missing bag; ownership is unverified.", 1));
        var chat = await f.Harness(provider).ChatAsync(new() { Message = "Tell me about TEST-1" }, 1, false, default);
        Assert.Null(chat.Error); Assert.Equal("TEST-1", chat.Messages[1].Citations!.Single().TrackingNumber);
        Assert.Contains(chat.Steps, s => s.Tool == "read_incident" && s.Phase == "read");
        Assert.Contains("chat_reply", provider.Requests[0]);
    }
    [Fact] public async Task Chat_tool_calls_cannot_reach_another_officers_record()
    {
        await using var f = new Fixture(); await AddOtherOfficersRecord(f);
        var provider = new Responses(Call("read_incident", "{\"recordId\":2}"));
        var chat = await f.Harness(provider).ChatAsync(new() { Message = "Read record 2" }, 1, false, default);
        Assert.NotNull(chat.Error); Assert.Single(chat.Messages); Assert.Single(provider.Requests);
    }
    [Fact] public async Task Invented_chat_citations_are_repaired_then_rejected()
    {
        await using var f = new Fixture(); var provider = new Responses(Reply("See record 99.", 99));
        var chat = await f.Harness(provider).ChatAsync(new() { Message = "Anything else?" }, 1, false, default);
        Assert.Equal(2, provider.Requests.Count); Assert.Contains("not read or retrieved", provider.Requests[1]);
        Assert.NotNull(chat.Error); Assert.Equal(["user"], chat.Messages.Select(m => m.Role));
    }
    [Fact] public async Task Conversations_and_context_records_are_private_to_their_officer()
    {
        await using var f = new Fixture(); var harness = f.Harness();
        var chat = await harness.ChatAsync(new() { Message = "missing bag", RecordId = 1 }, 1, false, default);
        Assert.Equal(1, chat.RecordId);
        await Assert.ThrowsAsync<AgentNotFound>(() => harness.ChatAsync(new() { ConversationId = chat.Id, Message = "hi" }, 2, false, default));
        await Assert.ThrowsAsync<AgentFailure>(() => harness.ChatAsync(new() { Message = "hi", RecordId = 1 }, 2, false, default));
        var markdown = AgentExport.Markdown([AgentHarness.Export(await f.Store.Runs.AsNoTracking().SingleAsync())], DateTime.UtcNow);
        Assert.Contains("### Conversation", markdown); Assert.Contains("turn 1", markdown);
    }
    private sealed class CancellingResponse : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => throw new OperationCanceledException();
    }
}
