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
        public AgentHarness Harness(HttpMessageHandler? handler = null, string? codexExecutable = null, bool useOllama = false)
        {
            var settings = new Dictionary<string, string?> { ["AI:ApiKey"] = handler is null ? "" : "test-key" };
            if (useOllama) settings["AI:Provider"] = "ollama";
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

    private sealed class OllamaResponses(params string[] responses) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("http://127.0.0.1:11434/api/chat", request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            Requests.Add(await request.Content!.ReadAsStringAsync(ct));
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(responses[Requests.Count - 1], Encoding.UTF8, "application/json")
            };
        }
    }

    private static string OllamaAnswer<T>(T answer) => JsonSerializer.Serialize(new
    {
        done = true,
        message = new { role = "assistant", content = JsonSerializer.Serialize(answer, AgentJson.Options) }
    });

    [Fact] public async Task Ollama_chat_replays_scoped_tool_results_and_validates_citations()
    {
        await using var f = new Fixture();
        using var provider = new OllamaResponses(
            """{"done":true,"message":{"tool_calls":[{"function":{"name":"read_incident","arguments":{"recordId":1}}}]}}""",
            OllamaAnswer(new ChatReply("The record is pending.", [1])));
        var result = await f.Harness(provider, useOllama: true)
            .ChatAsync(new() { Message = "Read TEST-1" }, 1, false, default);

        Assert.Equal("ollama", result.Mode);
        Assert.Equal("TEST-1", Assert.Single(result.Messages[^1].Citations!).TrackingNumber);
        Assert.Equal(2, provider.Requests.Count);
        using var body = JsonDocument.Parse(provider.Requests[1]);
        Assert.Equal("qwen3:8b", body.RootElement.GetProperty("model").GetString());
        Assert.True(body.RootElement.GetProperty("format").GetProperty("properties").TryGetProperty("citedRecordIds", out _));
        var tool = body.RootElement.GetProperty("messages")[3];
        Assert.Equal("tool", tool.GetProperty("role").GetString());
        Assert.Contains("TEST-1", tool.GetProperty("content").GetString());
    }

    [Fact] public async Task Ollama_cannot_read_another_officers_record()
    {
        await using var f = new Fixture();
        using var provider = new OllamaResponses(
            """{"done":true,"message":{"tool_calls":[{"function":{"name":"read_incident","arguments":{"recordId":1}}}]}}""");
        var result = await f.Harness(provider, useOllama: true)
            .ChatAsync(new() { Message = "Read TEST-1" }, 2, false, default);

        Assert.NotNull(result.Error);
        Assert.Contains("not available", result.Error);
        Assert.Single(result.Messages);
        Assert.Single(provider.Requests);
    }

    [Fact] public async Task Ollama_generates_structured_intake_drafts()
    {
        await using var f = new Fixture();
        using var provider = new OllamaResponses(OllamaAnswer(ValidResult() with { SourceRecordIds = [], Location = "" }));
        var result = await f.Harness(provider, useOllama: true)
            .RunAsync(new() { Workflow = "intake_draft", Notes = "A resident reported a missing bag." }, 1, false, default);

        Assert.Equal("ollama", result.Mode);
        Assert.Equal("needs_review", result.Status);
        Assert.Single(provider.Requests);
    }

    [Fact] public async Task Legacy_desk_chat_is_imported_once_with_visible_history()
    {
        await using var f = new Fixture();
        await f.Store.Database.ExecuteSqlRawAsync("""
            CREATE TABLE ChatThreads (Id TEXT, OfficerId INTEGER, RecordId INTEGER, Title TEXT,
                                      TurnsJson TEXT, UpdatedAt TEXT, Version INTEGER);
            """);
        const string turns =
            """[{"question":"What happened?","reply":"A bag went missing.","mode":"ollama","sourceRecordIds":[1],"steps":[{"tool":"read_incident","detail":"Read TEST-1.","at":"2026-11-25T00:00:00Z"}],"at":"2026-11-25T00:00:00Z"}]""";
        await f.Store.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ChatThreads VALUES ('legacy-1', 1, 1, 'Old chat',
              {turns}, '2026-11-25 00:00:00', 1);
            """);
        await f.Store.InitializeAsync();
        await f.Store.InitializeAsync();

        var run = await f.Store.Runs.SingleAsync();
        var chat = AgentHarness.ChatView(run);
        Assert.Equal("legacy-1", chat.Id);
        Assert.Equal(1, run.OfficerId);
        Assert.Equal(1, chat.RecordId);
        Assert.Equal("ollama", chat.Mode);
        Assert.Collection(chat.Messages,
            user => Assert.Equal("What happened?", user.Content),
            assistant =>
            {
                Assert.Equal("A bag went missing.", assistant.Content);
                Assert.Equal(1, Assert.Single(assistant.Citations!).RecordId);
            });
        Assert.Equal(1, Assert.Single(chat.Steps).Turn);
    }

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
    [Fact] public async Task Status_questions_list_matching_records_without_keyword_hits()
    {
        await using var f = new Fixture(); await AddOtherOfficersRecord(f);
        f.Data.BlotterRecords.Add(new BlotterRecord { RecordId = 3, DeskOfficerId = 1, CategoryId = 1, TrackingNumber = "TEST-3", Location = "Hall", Narrative = "Keys turned in.", Status = "Resolved", IncidentDate = DateTime.UtcNow });
        await f.Data.SaveChangesAsync();
        var chat = await f.Harness().ChatAsync(new() { Message = "Which incidents are still pending?" }, 1, false, default);
        Assert.Null(chat.Error);
        var answer = chat.Messages[1];
        Assert.Contains("1 record(s) within your access are Pending", answer.Content);
        Assert.Equal([1], answer.Citations!.Select(c => c.RecordId)); // Not the resolved record, not officer 2's.
        var register = await f.Tools.LookupRegisterAsync("open lost and found cases", ["Lost and Found"], 1, false, default);
        Assert.Equal("Pending · Lost and Found", register.Filter);
        Assert.Equal(2, register.Total); Assert.Equal(1, register.ByStatus["Resolved"]);
    }
    [Fact] public void Long_record_lists_pass_and_each_failure_names_its_rule()
    {
        var seen = Enumerable.Range(1, 30).ToDictionary(i => i, i => $"T-{i}");
        AgentChat.ValidateReply(new ChatReply("Fifteen pending records.", Enumerable.Range(1, 15).ToArray()), seen);
        Assert.Contains("cited 26 records", Assert.Throws<AgentValidationFailure>(() =>
            AgentChat.ValidateReply(new ChatReply("Too many.", Enumerable.Range(1, 26).ToArray()), seen)).Message);
        Assert.Contains("empty", Assert.Throws<AgentValidationFailure>(() =>
            AgentChat.ValidateReply(new ChatReply(" ", []), seen)).Message);
        Assert.Contains("99", Assert.Throws<AgentValidationFailure>(() =>
            AgentChat.ValidateReply(new ChatReply("Unknown.", [99]), seen)).Message);
    }
    [Fact] public async Task Only_offered_models_can_be_chosen()
    {
        await using var f = new Fixture();
        var local = f.Harness();
        Assert.Empty(await local.ModelsAsync(default));
        Assert.Null(await local.ResolveModelAsync("anything", default)); // Local mode ignores the choice.
        var options = AgentModels.Merge(new(null, "Default"), [new("m-1", "M1")], ["m-2", "m-1", " "]);
        Assert.Equal([null, "m-1", "m-2"], options.Select(o => o.Id));
    }
    [Fact] public async Task Codex_model_list_reads_a_large_catalog_and_survives_a_missing_cli()
    {
        await using var f = new Fixture();
        Assert.Equal([null], (await f.Harness(null, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).ModelsAsync(default)).Select(o => o.Id));
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("fake-codex-");
        var catalog = Path.Combine(dir.FullName, "models.json");
        var padding = new string('x', 250_000); // Real catalogs carry long per-model instructions.
        await File.WriteAllTextAsync(catalog, $$"""{"models":[{"slug":"listed-1","display_name":"Listed One","visibility":"list","base_instructions":"{{padding}}"},{"slug":"hidden-1","visibility":"hide"}]}""");
        var script = Path.Combine(dir.FullName, "codex");
        await File.WriteAllTextAsync(script, $"#!/bin/sh\ncat '{catalog}'\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var models = await f.Harness(null, script).ModelsAsync(default);
        Assert.Equal([null, "listed-1"], models.Select(o => o.Id));
        Assert.Equal("Listed One", models[1].Label);
        dir.Delete(true);
    }
    [Fact] public void Codex_events_become_live_steps_and_the_reply_is_kept()
    {
        var live = new List<AgentStep>();
        var trace = new AgentTrace(live.Add);
        var events = new CodexEvents(trace);
        foreach (var line in new[] {
            """{"type":"thread.started","thread_id":"t"}""",
            """{"type":"turn.started"}""",
            """{"type":"item.completed","item":{"id":"item_0","type":"error","message":"Skill descriptions were shortened."}}""",
            """{"type":"item.completed","item":{"id":"item_1","type":"reasoning","text":"**Filtering pending records** from the register."}}""",
            """{"type":"item.completed","item":{"id":"item_2","type":"agent_message","text":"{\"answer\":\"A, C\",\"citedRecordIds\":[]}"}}""",
            """{"type":"turn.completed","usage":{"input_tokens":14682,"output_tokens":17,"reasoning_output_tokens":5}}""",
            "not json" })
            events.Handle(line);
        Assert.Equal(["codex_started", "codex_thinking", "codex_reply", "codex_finished"], live.Select(s => s.Tool));
        Assert.Equal("Filtering pending records from the register.", live[1].Detail);
        Assert.Contains("14,682 input tokens", live[3].Detail);
        Assert.Equal("""{"answer":"A, C","citedRecordIds":[]}""", events.Answer);
        Assert.Null(events.Failure);
    }
    // A fake codex CLI that answers each exec with the next scripted decision, as JSON events.
    private static async Task<string> ScriptedCodex(params object[] decisions)
    {
        var dir = Directory.CreateTempSubdirectory("fake-codex-").FullName;
        for (var i = 0; i < decisions.Length; i++)
        {
            var text = JsonSerializer.Serialize(decisions[i]);
            await File.WriteAllTextAsync(Path.Combine(dir, $"step{i + 1}.jsonl"), string.Join("\n",
                """{"type":"turn.started"}""",
                JsonSerializer.Serialize(new { type = "item.completed", item = new { id = "item_1", type = "agent_message", text } }),
                """{"type":"turn.completed","usage":{"input_tokens":100,"output_tokens":10}}""") + "\n");
        }
        var script = Path.Combine(dir, "codex");
        await File.WriteAllTextAsync(script, $$"""
            #!/bin/sh
            case "$*" in
              *"login status"*) echo "Logged in using ChatGPT"; exit 0;;
              *"features list"*) exit 1;;
              *" exec "*|exec*|*"exec "*) cat > /dev/null; n=$(cat '{{dir}}/count' 2>/dev/null || echo 0); n=$((n+1)); echo $n > '{{dir}}/count'; cat '{{dir}}/step'$n'.jsonl';;
            esac
            """.Replace("\r", ""));
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return script;
    }
    private static object Step(string note, string action, string status = "", int[]? cited = null, string answer = "", int recordId = 0)
        => new { note, action, status, category = "", location = "", days = 0, limit = 10, query = "", recordId, answer, citedRecordIds = cited ?? [] };

    [Fact] public async Task Codex_agent_decides_its_own_lookups_and_cites_only_what_it_found()
    {
        if (OperatingSystem.IsWindows()) return;
        await using var f = new Fixture(); await AddOtherOfficersRecord(f);
        var codex = await ScriptedCodex(
            Step("Listing pending incidents.", "list_incidents", status: "Pending"),
            Step("Answering from the list.", "answer", cited: [1, 2], answer: "TEST-1 and TEST-2 are pending."),
            Step("Answering with only what I listed.", "answer", cited: [1], answer: "One incident is pending: TEST-1."));
        var steps = new List<AgentStep>();
        var chat = await f.Harness(null, codex).ChatAsync(new() { Message = "Which incidents are still pending?" }, 1, false, default, steps.Add);
        Assert.Null(chat.Error);
        Assert.Equal("One incident is pending: TEST-1.", chat.Messages[1].Content);
        Assert.Equal([1], chat.Messages[1].Citations!.Select(c => c.RecordId));
        var tools = steps.Select(s => s.Tool).ToList();
        Assert.Equal(["plan", "decide", "list_incidents", "decide", "check_citations", "decide", "compose_answer", "check_citations"], tools);
        Assert.Equal("Listing pending incidents.", steps[1].Detail);
        Assert.Contains("Listed 1 of 1 incident(s) matching Pending", steps[2].Detail); // Officer 2's pending record is out of scope.
        Assert.Equal("retry", steps[4].Outcome);
    }
    [Fact] public async Task Follow_ups_reuse_earlier_lookups_and_recheck_access()
    {
        if (OperatingSystem.IsWindows()) return;
        await using var f = new Fixture();
        var codex = await ScriptedCodex(
            Step("Listing pending incidents.", "list_incidents", status: "Pending"),
            Step("Answering.", "answer", cited: [1], answer: "TEST-1 is pending."),
            Step("Using the incident found earlier.", "answer", cited: [1], answer: "TEST-1 is at Malanday hall."),
            Step("Using the incident found earlier.", "answer", cited: [1], answer: "TEST-1 again."),
            Step("Using the incident found earlier.", "answer", cited: [1], answer: "TEST-1 again."));
        var harness = f.Harness(null, codex);
        var first = await harness.ChatAsync(new() { Message = "Which incidents are pending?" }, 1, false, default);
        Assert.Null(first.Error);

        var steps = new List<AgentStep>();
        var second = await harness.ChatAsync(new() { ConversationId = first.Id, Message = "Where did the first one happen?" }, 1, false, default, steps.Add);
        Assert.Null(second.Error);
        Assert.Equal([1], second.Messages[3].Citations!.Select(c => c.RecordId)); // Cited from memory, no new lookup.
        Assert.Contains(steps, s => s.Tool == "recall" && s.Detail.StartsWith("Recalled 1 record(s) and 1 lookup(s)"));
        Assert.DoesNotContain(steps, s => s.Tool == "list_incidents");

        // The record moves to another officer: memory no longer vouches for it.
        await f.Data.BlotterRecords.Where(r => r.RecordId == 1).ExecuteUpdateAsync(set => set.SetProperty(r => r.DeskOfficerId, 2));
        steps.Clear();
        var third = await harness.ChatAsync(new() { ConversationId = first.Id, Message = "And now?" }, 1, false, default, steps.Add);
        Assert.Contains("not read or retrieved", third.Error);
        Assert.Contains(steps, s => s.Tool == "recall" && s.Detail.Contains("1 no longer available were left out"));
    }
    // Opt-in: runs the loop against the real Codex CLI. Set BLOTTERSYNC_REAL_CODEX to its path to run it.
    [Fact] public async Task Real_codex_agent_answers_a_pending_question()
    {
        if (Environment.GetEnvironmentVariable("BLOTTERSYNC_REAL_CODEX") is not { Length: > 0 } codex) return;
        await using var f = new Fixture(); await AddOtherOfficersRecord(f);
        f.Data.BlotterRecords.Add(new BlotterRecord { RecordId = 3, DeskOfficerId = 1, CategoryId = 1, TrackingNumber = "TEST-3", Location = "Hall", Narrative = "Keys turned in.", Status = "Resolved", IncidentDate = DateTime.UtcNow });
        await f.Data.SaveChangesAsync();
        var steps = new List<AgentStep>();
        var chat = await f.Harness(null, codex).ChatAsync(new() { Message = "Which incidents are still pending?" }, 1, false, default, steps.Add);
        foreach (var step in steps) Console.WriteLine($"[{step.Phase}/{step.Tool}] {step.Detail} ({step.DurationMs} ms)");
        Console.WriteLine("ANSWER: " + chat.Messages.Last().Content);
        Assert.Null(chat.Error);
        Assert.Contains(steps, s => s.Tool is "list_incidents" or "search_similar_incidents" or "register_overview");
        Assert.Equal([1], chat.Messages[1].Citations!.Select(c => c.RecordId));

        steps.Clear();
        var follow = await f.Harness(null, codex).ChatAsync(new() { ConversationId = chat.Id, Message = "Where did it happen?" }, 1, false, default, steps.Add);
        foreach (var step in steps) Console.WriteLine($"[{step.Phase}/{step.Tool}] {step.Detail} ({step.DurationMs} ms)");
        Console.WriteLine("FOLLOW-UP: " + follow.Messages.Last().Content);
        Assert.Null(follow.Error);
        Assert.Contains("Malanday", follow.Messages.Last().Content);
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

public sealed class DatabaseConnectionTests
{
    [Theory]
    [InlineData("postgresql://postgres.ref:p?a=s,s-w@aws-1-ap-south-1.pooler.supabase.com:5432/postgres", "postgres.ref", "p?a=s,s-w", "aws-1-ap-south-1.pooler.supabase.com", 5432, "postgres")]
    [InlineData("postgres://user:p%40ss%3Fw@db.example.supabase.co:6543/app?sslmode=require", "user", "p@ss?w", "db.example.supabase.co", 6543, "app")]
    [InlineData("postgresql://user:has@at#hash@host.example/db", "user", "has@at#hash", "host.example", 5432, "db")]
    public void Postgres_urls_with_special_characters_keep_the_right_host(string url, string user, string password, string host, int port, string database)
    {
        Assert.Equal((user, password, host, port, database), BlotterSync.Sync.DatabaseConnection.ParsePostgresUrl(url));
    }
}
