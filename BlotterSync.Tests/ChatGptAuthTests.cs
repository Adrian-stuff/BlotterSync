using System.Net;
using System.Text;
using System.Text.Json;
using BlotterSync.Agent;
using BlotterSync.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BlotterSync.Tests;

public sealed class ChatGptAuthTests
{
    private const string Auth = "https://auth.openai.com";
    private const string Backend = "https://chatgpt.com/backend-api/codex";

    private static string Jwt(object payload)
    {
        static string Part(object value) => Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"{Part(new { alg = "none" })}.{Part(payload)}.sig";
    }

    private static string Tag(string jwt)
    {
        var payload = jwt.Split('.')[1].Replace('-', '+').Replace('_', '/');
        using var doc = JsonDocument.Parse(Convert.FromBase64String(payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=')));
        return doc.RootElement.GetProperty("tag").GetString()!;
    }

    private static string Access(DateTimeOffset expires, string tag = "a") => Jwt(new { exp = expires.ToUnixTimeSeconds(), tag });
    private static string Id(string accountId = "acct-1") => Jwt(new Dictionary<string, object>
    {
        ["email"] = "officer@example.test",
        ["https://api.openai.com/auth"] = new Dictionary<string, string> { ["chatgpt_account_id"] = accountId, ["chatgpt_plan_type"] = "free" }
    });

    private static string Draft() => JsonSerializer.Serialize(new AgentResult("Incident brief", "The resident reported a missing bag. Ownership remains unverified.",
        "Lost and Found", "Malanday hall", ["Verify ownership."], ["Review the original account."], [1]), AgentJson.Options);

    private static string Sse(params object[] events) => string.Concat(events.Select(e => $"event: x\ndata: {JsonSerializer.Serialize(e)}\n\n"));

    private static string FinalStream() => Sse(
        new { type = "response.output_item.done", item = new { type = "message", content = new[] { new { type = "output_text", text = Draft() } } } },
        new { type = "response.completed", response = new { status = "completed", output = Array.Empty<object>() } });

    /// <summary>A fake auth.openai.com and ChatGPT backend. Each route can be replaced per test.</summary>
    private sealed class FakeOpenAi : HttpMessageHandler
    {
        public List<(string Url, string Body, HttpRequestMessage Request)> Calls { get; } = [];
        public Func<HttpResponseMessage> Approve = () => Json(new { authorization_code = "code-1", code_challenge = "c", code_verifier = "v" });
        public Func<string, HttpResponseMessage> Token = body => Json(new { id_token = Id(), access_token = Access(DateTimeOffset.UtcNow.AddHours(1)), refresh_token = "refresh-1" });
        public Func<HttpResponseMessage> Responses = () => new(HttpStatusCode.OK) { Content = new StringContent(FinalStream(), Encoding.UTF8, "text/event-stream") };

        public static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK)
            => new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var url = r.RequestUri!.ToString();
            var body = r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct);
            Calls.Add((url, body, r));
            return url switch
            {
                $"{Auth}/api/accounts/deviceauth/usercode" => Json(new { device_auth_id = "device-1", user_code = "ABCD-1234", interval = "5" }),
                $"{Auth}/api/accounts/deviceauth/token" => Approve(),
                $"{Auth}/oauth/token" => Token(body),
                _ when url.StartsWith($"{Backend}/models", StringComparison.Ordinal) => Json(new { models = new object[] {
                    new { slug = "hidden-model", visibility = "hide", priority = 0 },
                    new { slug = "gpt-test", display_name = "GPT Test", visibility = "list", priority = 1 } } }),
                $"{Backend}/responses" => Responses(),
                _ => throw new InvalidOperationException("Unexpected call to " + url)
            };
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly SqliteConnection dataConnection = new("Data Source=:memory:");
        private readonly SqliteConnection auditConnection = new("Data Source=:memory:");
        public BlotterSyncContext Data { get; }
        public AgentStore Store { get; }
        public FakeOpenAi OpenAi { get; } = new();
        public ChatGptAuth ChatGpt { get; }
        private readonly IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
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
            Data.SaveChanges();
            ChatGpt = new(new HttpClient(OpenAi), Store, new EphemeralDataProtectionProvider(), config, NullLogger<ChatGptAuth>.Instance);
        }
        public AgentHarness Harness() => new(Store, new AgentTools(Data), new OpenAiAgent(new HttpClient(OpenAi), config),
            new CodexAgent(config), NullLogger<AgentHarness>.Instance, config, ChatGpt);
        public async Task ConnectAsync(int officerId = 1)
        {
            await ChatGpt.StartAsync(officerId, default);
            var connection = await ChatGpt.PollAsync(officerId, default);
            Assert.True(connection.Connected);
        }
        public async ValueTask DisposeAsync() { await Data.DisposeAsync(); await Store.DisposeAsync(); await dataConnection.DisposeAsync(); await auditConnection.DisposeAsync(); }
    }

    [Fact] public void Claims_are_read_from_openai_tokens()
    {
        var claims = ChatGptAuth.ReadClaims(Id());
        Assert.Equal("acct-1", claims.AccountId); Assert.Equal("officer@example.test", claims.Email); Assert.Equal("free", claims.Plan);
        Assert.Equal(new ChatGptAuth.TokenClaims(null, null, null, null), ChatGptAuth.ReadClaims("not-a-jwt"));
    }

    [Fact] public async Task Device_sign_in_stores_encrypted_tokens_and_drafts_use_the_officers_account()
    {
        await using var f = new Fixture();
        var code = await f.ChatGpt.StartAsync(1, default);
        Assert.Equal("ABCD-1234", code.UserCode);
        Assert.Equal($"{Auth}/codex/device", code.VerificationUrl);

        var connection = await f.ChatGpt.PollAsync(1, default);
        Assert.True(connection.Connected);
        Assert.Equal("officer@example.test", connection.Email);
        var exchange = f.OpenAi.Calls.Single(c => c.Url == $"{Auth}/oauth/token").Body;
        Assert.Contains("grant_type=authorization_code", exchange);
        Assert.Contains("code_verifier=v", exchange);
        Assert.Contains(Uri.EscapeDataString($"{Auth}/deviceauth/callback"), exchange);

        var stored = await f.Store.ChatGptAccounts.AsNoTracking().SingleAsync();
        Assert.Equal("acct-1", stored.AccountId);
        Assert.DoesNotContain("refresh-1", stored.RefreshToken);

        var harness = f.Harness();
        var run = await harness.RunAsync(new AgentRequest { Workflow = "incident_summary", RecordId = 1 }, 1, false, default);
        Assert.Equal("needs_review", run.Status);
        Assert.Equal("chatgpt", run.Mode);
        var call = f.OpenAi.Calls.Single(c => c.Url == $"{Backend}/responses");
        Assert.Equal("acct-1", call.Request.Headers.GetValues("chatgpt-account-id").Single());
        Assert.Equal("Bearer", call.Request.Headers.Authorization!.Scheme);
        using var body = JsonDocument.Parse(call.Body);
        Assert.Equal("gpt-test", body.RootElement.GetProperty("model").GetString());
        Assert.True(body.RootElement.GetProperty("stream").GetBoolean());
        Assert.False(body.RootElement.TryGetProperty("max_output_tokens", out _));
        Assert.Equal("developer", body.RootElement.GetProperty("input")[0].GetProperty("role").GetString());
    }

    [Fact] public async Task Officers_without_a_connection_keep_the_server_provider()
    {
        await using var f = new Fixture();
        await f.ConnectAsync(officerId: 1);
        var harness = f.Harness();
        await harness.UseOfficerAsync(2, default);
        Assert.Equal("local", harness.Mode);
        var run = await harness.RunAsync(new AgentRequest { Workflow = "intake_draft", Notes = "Bag lost near Malanday hall." }, 2, false, default);
        Assert.Equal("local", run.Mode);
        Assert.DoesNotContain(f.OpenAi.Calls, c => c.Url.StartsWith(Backend, StringComparison.Ordinal));
    }

    [Fact] public async Task Desk_chat_uses_each_officers_own_chatgpt_credentials()
    {
        await using var f = new Fixture();
        var expires = DateTimeOffset.UtcNow.AddHours(1);
        var firstToken = Access(expires, "officer-one");
        var secondToken = Access(expires, "officer-two");
        f.OpenAi.Token = _ => FakeOpenAi.Json(new { id_token = Id(), access_token = firstToken, refresh_token = "refresh-1" });
        await f.ConnectAsync(officerId: 1);
        f.OpenAi.Token = _ => FakeOpenAi.Json(new { id_token = Id("acct-2"), access_token = secondToken, refresh_token = "refresh-2" });
        await f.ConnectAsync(officerId: 2);

        const string answer = "Confirm when and where the incident happened.";
        var reply = JsonSerializer.Serialize(new ChatReply(answer, []), AgentJson.Options);
        f.OpenAi.Responses = () => new(HttpStatusCode.OK)
        {
            Content = new StringContent(Sse(
                new { type = "response.output_item.done", item = new { type = "message", content = new[] { new { type = "output_text", text = reply } } } },
                new { type = "response.completed", response = new { status = "completed", output = Array.Empty<object>() } }),
                Encoding.UTF8, "text/event-stream")
        };

        var request = new AgentChatRequest { Message = "What details should I verify at intake?" };
        var first = await f.Harness().ChatAsync(request, 1, false, default);
        var second = await f.Harness().ChatAsync(request, 2, false, default);
        Assert.All(new[] { first, second }, chat =>
        {
            Assert.Equal("chatgpt", chat.Mode);
            Assert.Equal(answer, chat.Messages.Last().Content);
        });
        var requests = f.OpenAi.Calls.Where(c => c.Url == $"{Backend}/responses").Select(c => c.Request);
        Assert.Collection(requests,
            request => AssertCredentials(request, "acct-1", firstToken),
            request => AssertCredentials(request, "acct-2", secondToken));

        static void AssertCredentials(HttpRequestMessage request, string accountId, string token)
        {
            Assert.Equal(accountId, request.Headers.GetValues("chatgpt-account-id").Single());
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal(token, request.Headers.Authorization?.Parameter);
        }
    }

    [Theory]
    [InlineData("manual", "pending")]
    [InlineData("full", "filed")]
    public async Task Desk_chat_incident_actions_keep_the_officers_personal_routing(string mode, string status)
    {
        await using var f = new Fixture();
        await f.Data.Officers.Where(o => o.OfficerId == 1).ExecuteUpdateAsync(o => o.SetProperty(x => x.ActiveStatus, true));
        await f.ConnectAsync(1);
        const string source = "A visitor reported a missing bag at the synthetic library.";
        const string modelNarrative = "A missing bag was reported at the synthetic library.";
        var draft = JsonSerializer.Serialize(new AgentResult("Missing bag", modelNarrative, "Lost and Found",
            "synthetic library", [], [], []), AgentJson.Options);
        f.OpenAi.Responses = () => new(HttpStatusCode.OK)
        {
            Content = new StringContent(Sse(
                new { type = "response.output_item.done", item = new { type = "message", content = new[] { new { type = "output_text", text = draft } } } },
                new { type = "response.completed", response = new { status = "completed", output = Array.Empty<object>() } }),
                Encoding.UTF8, "text/event-stream")
        };
        var actions = new ChatIncidentActions(f.Store, f.Data, new BlotterRecordStorage(f.Data),
            f.Harness(), NullLogger<ChatIncidentActions>.Instance);
        await actions.SetModeAsync(1, mode, default);
        var result = await actions.ProposeAsync(new(Guid.NewGuid(), null, 1, DateTimeOffset.UtcNow,
            "synthetic library", source, null, mode), 1, default);
        Assert.Equal(status, result.Status);
        Assert.Equal(mode == "full" ? source : modelNarrative, result.Narrative);
        var call = Assert.Single(f.OpenAi.Calls, c => c.Url == $"{Backend}/responses");
        Assert.Equal("acct-1", call.Request.Headers.GetValues("chatgpt-account-id").Single());
    }

    private static HttpResponseMessage ChatOutput(object item) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(Sse(
            new { type = "response.output_item.done", item },
            new { type = "response.completed", response = new { status = "completed", output = Array.Empty<object>() } }),
            Encoding.UTF8, "text/event-stream")
    };

    private static HttpResponseMessage CreateIncidentCall(string date, string time, string location, string account)
        => ChatOutput(new
        {
            type = "function_call", name = "create_incident_report", call_id = "test_call",
            arguments = JsonSerializer.Serialize(new { category = "Lost and Found", date, time, location, account })
        });

    private static HttpResponseMessage StructuredChatOutput(object value) => ChatOutput(new
    {
        type = "message", content = new[] { new { type = "output_text", text = JsonSerializer.Serialize(value, AgentJson.Options) } }
    });

    [Theory]
    [InlineData("manual", "file", "pending")]
    [InlineData("full", "file", "filed")]
    [InlineData("full", "review", "pending")]
    public async Task ChatGPT_calls_incident_creation_and_clarifies_details_before_filing(string mode, string intent, string status)
    {
        await using var f = new Fixture();
        await f.Data.Officers.Where(o => o.OfficerId == 1).ExecuteUpdateAsync(o => o.SetProperty(x => x.ActiveStatus, true));
        await f.ConnectAsync(1);
        var harness = f.Harness();
        var actions = new ChatIncidentActions(f.Store, f.Data, new BlotterRecordStorage(f.Data),
            harness, NullLogger<ChatIncidentActions>.Instance);
        await actions.SetModeAsync(1, mode, default);

        const string location = "Synthetic library";
        const string account = "A visitor reported a missing umbrella.";
        var responses = new Queue<Func<HttpResponseMessage>>([
            () => CreateIncidentCall("", "", location, account),
            () => StructuredChatOutput(new { intent })
        ]);
        f.OpenAi.Responses = () => responses.Dequeue()();
        var request = new AgentChatRequest
        {
            MessageId = Guid.NewGuid(),
            Message = $"At {location}, {account} Could you {(intent == "review" ? "draft a report for me to review" : "log that in the blotter")}?"
        };
        var first = await harness.ChatAsync(request, 1, false, default, incidentActions: actions);
        Assert.Null(first.Error);
        Assert.Empty(first.Actions!);
        Assert.Contains("incident date", first.Messages.Last().Content);
        Assert.Contains("incident time", first.Messages.Last().Content);
        Assert.Single(await f.Data.BlotterRecords.ToListAsync()); // Existing fixture record only.

        var draft = JsonSerializer.Serialize(new AgentResult("Missing umbrella", "A missing umbrella was reported.",
            "Lost and Found", "", [], [], []), AgentJson.Options);
        responses.Enqueue(() => CreateIncidentCall("December 5, 2026", "3 PM", location, account));
        responses.Enqueue(() => StructuredChatOutput(new { intent = "file" }));
        responses.Enqueue(() => ChatOutput(new { type = "message", content = new[] { new { type = "output_text", text = draft } } }));
        var follow = new AgentChatRequest
        {
            MessageId = Guid.NewGuid(), ConversationId = first.Id, Message = "It happened on December 5, 2026 at 3 PM."
        };
        var second = await harness.ChatAsync(follow, 1, false, default, incidentActions: actions);
        Assert.Null(second.Error);
        var item = Assert.Single(second.Actions!);
        Assert.Equal(status, item.Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 7, 0, 0, TimeSpan.Zero), item.IncidentDate);
        Assert.Equal(status == "filed" ? account : "A missing umbrella was reported.", item.Narrative);
        var replay = await harness.ChatAsync(follow, 1, false, default, incidentActions: actions);
        Assert.Equal(item, Assert.Single(replay.Actions!));
        Assert.Equal(4, replay.Messages.Count);
        Assert.Equal(status == "filed" ? 2 : 1, await f.Data.BlotterRecords.CountAsync());
        if (status == "pending") Assert.Equal("filed", (await actions.DecideAsync(item.Id, 1, "approve", default)).Status);
        var calls = f.OpenAi.Calls.Where(c => c.Url == $"{Backend}/responses").ToArray();
        Assert.Equal(5, calls.Length);
        Assert.All(calls, call => Assert.Equal("acct-1", call.Request.Headers.GetValues("chatgpt-account-id").Single()));
        using var body = JsonDocument.Parse(calls[0].Body);
        var toolNames = body.RootElement.GetProperty("tools").EnumerateArray().Select(tool => tool.GetProperty("name").GetString());
        Assert.Contains("create_incident_report", toolNames);
        Assert.Contains("read_incident", toolNames);
    }

    [Fact]
    public async Task A_model_cannot_file_from_read_only_chat_or_invent_missing_incident_details()
    {
        await using var f = new Fixture();
        await f.Data.Officers.Where(o => o.OfficerId == 1).ExecuteUpdateAsync(o => o.SetProperty(x => x.ActiveStatus, true));
        await f.ConnectAsync(1);
        var harness = f.Harness();
        var actions = new ChatIncidentActions(f.Store, f.Data, new BlotterRecordStorage(f.Data),
            harness, NullLogger<ChatIncidentActions>.Instance);
        await actions.SetModeAsync(1, "full", default);
        var responses = new Queue<Func<HttpResponseMessage>>([
            () => CreateIncidentCall("today", "3 PM", "Synthetic library", "A visitor reported an umbrella."),
            () => StructuredChatOutput(new { intent = "none" }),
            () => StructuredChatOutput(new ChatReply("Here is the summary you asked for.", [])),
            () => CreateIncidentCall("today", "3 PM", "Synthetic library", "A visitor reported an umbrella."),
            () => StructuredChatOutput(new { intent = "file" })
        ]);
        f.OpenAi.Responses = () => responses.Dequeue()();

        var readOnly = await harness.ChatAsync(new() { RecordId = 1, Message = "Summarize this incident." },
            1, false, default, incidentActions: actions);
        Assert.Null(readOnly.Error);
        Assert.Empty(readOnly.Actions!);
        Assert.Equal("Here is the summary you asked for.", readOnly.Messages.Last().Content);
        var unavailable = await harness.ChatAsync(new() { Message = "File an incident report." },
            1, false, default, incidentActions: actions);
        Assert.Null(unavailable.Error);
        Assert.Empty(unavailable.Actions!);
        Assert.Contains("exact location", unavailable.Messages.Last().Content);
        Assert.Single(await f.Data.BlotterRecords.ToListAsync());
        var calls = f.OpenAi.Calls.Where(c => c.Url == $"{Backend}/responses").ToArray();
        using var intentCall = JsonDocument.Parse(calls[1].Body);
        Assert.Empty(intentCall.RootElement.GetProperty("tools").EnumerateArray());
        Assert.Contains("Summarize this incident.", calls[1].Body);
        Assert.DoesNotContain("Ownership is unverified", calls[1].Body);
        Assert.DoesNotContain("Synthetic library", calls[1].Body);
    }

    [Fact] public async Task Pending_sign_in_polls_openai_at_most_once_per_interval()
    {
        await using var f = new Fixture();
        f.OpenAi.Approve = () => new HttpResponseMessage(HttpStatusCode.Forbidden);
        await f.ChatGpt.StartAsync(1, default);
        Assert.False((await f.ChatGpt.PollAsync(1, default)).Connected);
        Assert.False((await f.ChatGpt.PollAsync(1, default)).Connected);
        Assert.Single(f.OpenAi.Calls, c => c.Url.EndsWith("/deviceauth/token", StringComparison.Ordinal));
        Assert.NotNull((await f.ChatGpt.StatusAsync(1, default)).Pending);
    }

    [Fact] public async Task Expiring_access_tokens_are_refreshed_once_and_revoked_sign_ins_are_removed()
    {
        await using var f = new Fixture();
        f.OpenAi.Token = _ => FakeOpenAi.Json(new { id_token = Id(), access_token = Access(DateTimeOffset.UtcNow.AddMinutes(1)), refresh_token = "refresh-1" });
        await f.ConnectAsync();
        f.OpenAi.Token = body =>
        {
            Assert.Contains("\"grant_type\":\"refresh_token\"", body);
            Assert.Contains("\"refresh_token\":\"refresh-1\"", body);
            return FakeOpenAi.Json(new { access_token = Access(DateTimeOffset.UtcNow.AddHours(1), "fresh"), refresh_token = "refresh-2" });
        };
        var session = await f.ChatGpt.SessionAsync(1, default);
        Assert.Equal("fresh", Tag(session.AccessToken));
        await f.ChatGpt.SessionAsync(1, default); // Still fresh: no second refresh.
        Assert.Equal(2, f.OpenAi.Calls.Count(c => c.Url == $"{Auth}/oauth/token"));

        await using var g = new Fixture();
        g.OpenAi.Token = _ => FakeOpenAi.Json(new { id_token = Id(), access_token = Access(DateTimeOffset.UtcNow), refresh_token = "refresh-1" });
        await g.ConnectAsync();
        g.OpenAi.Token = _ => FakeOpenAi.Json(new { error = new { code = "refresh_token_reused" } }, HttpStatusCode.BadRequest);
        var failure = await Assert.ThrowsAsync<AgentFailure>(() => g.ChatGpt.SessionAsync(1, default));
        Assert.Contains("Connect ChatGPT again", failure.Message);
        Assert.False(await g.ChatGpt.IsConnectedAsync(1, default));
    }

    [Fact] public async Task Usage_limits_are_reported_plainly()
    {
        await using var f = new Fixture();
        await f.ConnectAsync();
        f.OpenAi.Responses = () => FakeOpenAi.Json(new { error = new { type = "usage_limit_reached" } }, HttpStatusCode.TooManyRequests);
        var run = await f.Harness().RunAsync(new AgentRequest { Workflow = "incident_summary", RecordId = 1 }, 1, false, default);
        Assert.Equal("failed", run.Status);
        Assert.Contains("usage limit", run.Error);
    }

    [Fact] public async Task Stream_failures_and_early_ends_fail_closed()
    {
        static Stream Text(string s) => new MemoryStream(Encoding.UTF8.GetBytes(s));
        var limit = await Assert.ThrowsAsync<AgentFailure>(() => OpenAiAgent.ReadChatGptStreamAsync(
            Text(Sse(new { type = "response.failed", response = new { error = new { code = "usage_limit_reached" } } })), default));
        Assert.Contains("usage limit", limit.Message);
        await Assert.ThrowsAsync<AgentFailure>(() => OpenAiAgent.ReadChatGptStreamAsync(
            Text(Sse(new { type = "response.output_item.done", item = new { type = "message" } })), default));
        using var done = await OpenAiAgent.ReadChatGptStreamAsync(Text(FinalStream()), default);
        Assert.Equal("message", done.RootElement.GetProperty("output")[0].GetProperty("type").GetString());
    }
}
