using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace BlotterSync.Agent;

public sealed class OpenAiAgent(HttpClient http, IConfiguration config)
{
    public bool Enabled => !string.IsNullOrWhiteSpace(config["AI:ApiKey"] ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY"));
    public string Model => config["AI:Model"] ?? "gpt-5.4-mini";

    /// <summary>The configured default plus any extra ids in AI:Models.</summary>
    public IReadOnlyList<AgentModelOption> Models()
        => AgentModels.Merge(new AgentModelOption(null, $"Default ({Model})"), [], config.GetSection("AI:Models").Get<string[]>());

    private static readonly object[] ToolDefinitions = [
        new { type = "function", name = "read_incident", description = "Read the incident selected by the officer. No other record is accessible in this task.", strict = true,
            parameters = new { type = "object", properties = new { recordId = new { type = "integer" } }, required = new[] { "recordId" }, additionalProperties = false } },
        new { type = "function", name = "list_categories", description = "Read the permitted category names.", strict = true,
            parameters = new { type = "object", properties = new { }, required = Array.Empty<string>(), additionalProperties = false } },
        new { type = "function", name = "search_similar_incidents", description = "Search earlier records within the officer's access for similar cases. Returns category, status and a short excerpt. Context only: never cite or copy them.", strict = true,
            parameters = new { type = "object", properties = new { query = new { type = "string" } }, required = new[] { "query" }, additionalProperties = false } }
    ];

    private static readonly object[] ChatToolDefinitions = [
        new { type = "function", name = "read_incident", description = "Read one incident's full record by recordId. Only records within the officer's access are available.", strict = true,
            parameters = new { type = "object", properties = new { recordId = new { type = "integer" } }, required = new[] { "recordId" }, additionalProperties = false } },
        new { type = "function", name = "search_similar_incidents", description = "Keyword search over records within the officer's access. Returns recordId, tracking number, category, status, score and a short excerpt.", strict = true,
            parameters = new { type = "object", properties = new { query = new { type = "string" } }, required = new[] { "query" }, additionalProperties = false } },
        new { type = "function", name = "list_incidents", description = "List the newest incidents and the total count, filtered by exact status (Pending, Ongoing, Resolved, Dismissed), exact category name, location text (street, purok or place) and days (only the last N days). Use \"\" or 0 for no filter. limit is 1-20.", strict = true,
            parameters = new { type = "object", properties = new { status = new { type = "string" }, category = new { type = "string" }, location = new { type = "string" }, days = new { type = "integer" }, limit = new { type = "integer" } }, required = new[] { "status", "category", "location", "days", "limit" }, additionalProperties = false } },
        new { type = "function", name = "register_overview", description = "Totals by status and by category for every record in the officer's access.", strict = true,
            parameters = new { type = "object", properties = new { }, required = Array.Empty<string>(), additionalProperties = false } },
        new { type = "function", name = "list_categories", description = "Read the permitted category names.", strict = true,
            parameters = new { type = "object", properties = new { }, required = Array.Empty<string>(), additionalProperties = false } }
    ];

    public async Task<AgentResult> RunAsync(AgentEvidence evidence, AgentTools tools, int officerId, bool isAdmin,
        AgentTrace trace, CancellationToken ct, string? model = null, ChatGptTarget? chatgpt = null)
    {
        var prompt = AgentDraft.SerializeEvidence(evidence);
        var text = await CompleteAsync(AgentDraft.Instructions, prompt, "incident_draft", AgentDraft.Schema, ToolDefinitions,
            (name, args) => tools.ExecuteAsync(name, args, officerId, isAdmin, evidence.Request.RecordId, trace, ct), model ?? Model, trace, ct,
            chatgpt: chatgpt);
        return AgentDraft.ParseDraft(text, model ?? Model, trace);
    }

    internal async Task<ChatReply> ChatAsync(string prompt, AgentTools tools, int officerId, bool isAdmin,
        AgentTrace trace, CancellationToken ct, string? model, ChatGptTarget? chatgpt, ChatIncidentTool? incident)
    {
        ChatReply? actionReply = null;
        async Task<string> ExecuteAsync(string name, string args)
        {
            if (name != ChatIncidentTool.Name || incident is null)
                return await tools.ExecuteAsync(name, args, officerId, isAdmin, null, trace, ct, anyRecordInScope: true);
            actionReply = await incident.InvokeAsync(args, ClassifyIntentAsync, trace, ct);
            return actionReply is null ? "No current officer request authorized an incident report. Continue answering their question."
                : JsonSerializer.Serialize(actionReply, AgentJson.Options);
        }

        async Task<string> ClassifyIntentAsync(string evidence)
        {
            var response = await CompleteAsync(ChatIncidentTool.IntentInstructions, evidence, "incident_intent", ChatIncidentTool.IntentSchema,
                [], (_, _) => throw new AgentFailure("Incident authorization cannot call tools."), model ?? Model, trace, ct,
                maxTurns: 1, chatgpt: chatgpt);
            return ChatIncidentTool.ReadIntent(response);
        }

        var instructions = incident is null ? AgentChat.Instructions : AgentChat.Instructions + "\n" + ChatIncidentTool.Instructions;
        var definitions = incident is null ? ChatToolDefinitions : [.. ChatToolDefinitions, ChatIncidentTool.Definition];
        var text = await CompleteAsync(instructions, prompt, "chat_reply", AgentChat.Schema, definitions, ExecuteAsync,
            model ?? Model, trace, ct, maxTurns: AgentChatLoop.MaxToolCalls + 2, chatgpt: chatgpt,
            stopAfterTool: () => actionReply is not null);
        return actionReply ?? AgentChat.ParseReply(text, model ?? Model, trace);
    }

    private async Task<string?> CompleteAsync(string instructions, string prompt, string schemaName, JsonElement schema,
        object[] toolDefinitions, Func<string, string, Task<string>> execute, string model, AgentTrace trace, CancellationToken ct,
        int maxTurns = 4, ChatGptTarget? chatgpt = null, Func<bool>? stopAfterTool = null)
    {
        trace.Log("user", "evidence", prompt);
        var input = new List<object> { new { role = "user", content = prompt } };
        var toolCalls = 0;
        for (var turn = 0; turn < maxTurns; turn++)
        {
            trace.Begin();
            using var payload = chatgpt is null
                ? await SendApiAsync(instructions, input, schemaName, schema, toolDefinitions, model, ct)
                : await SendChatGptAsync(chatgpt, instructions, input, schemaName, schema, toolDefinitions, model, ct);
            var root = payload.RootElement;
            if (!root.TryGetProperty("status", out var status) || status.GetString() != "completed")
                throw new AgentFailure("The model did not finish a complete answer. Retry with a shorter request.");
            if (!root.TryGetProperty("output", out var output)) throw new AgentFailure("The model response contained no output.");
            var hasCalls = false;
            string? resultText = null;
            foreach (var item in output.EnumerateArray())
            {
                input.Add(item.Clone());
                var type = item.GetProperty("type").GetString();
                if (type == "function_call")
                {
                    hasCalls = true;
                    if (++toolCalls > 6) throw new AgentFailure("The agent reached its tool-call limit.");
                    var name = item.GetProperty("name").GetString()!;
                    var arguments = item.GetProperty("arguments").GetString()!;
                    trace.Log("tool_call", name, arguments);
                    var result = await execute(name, arguments);
                    trace.Log("tool_result", name, result);
                    if (stopAfterTool?.Invoke() == true) return null;
                    input.Add(new { type = "function_call_output", call_id = item.GetProperty("call_id").GetString(), output = result });
                    trace.Begin();
                }
                if (type == "message" && item.TryGetProperty("content", out var content))
                {
                    foreach (var part in content.EnumerateArray())
                    {
                        if (part.GetProperty("type").GetString() == "refusal") throw new AgentFailure("The model could not assist with this request. Review the incident manually.");
                        if (part.GetProperty("type").GetString() == "output_text") resultText = part.GetProperty("text").GetString();
                    }
                }
            }
            if (hasCalls) continue;
            return resultText;
        }
        throw new AgentFailure("The agent reached its turn limit. Retry with a more focused request.");
    }

    private async Task<JsonDocument> SendApiAsync(string instructions, List<object> input, string schemaName, JsonElement schema,
        object[] toolDefinitions, string model, CancellationToken ct)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/responses");
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config["AI:ApiKey"] ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY"));
        message.Content = JsonContent.Create(new {
            model, store = false, instructions, input,
            include = new[] { "reasoning.encrypted_content" },
            tools = toolDefinitions, parallel_tool_calls = false, max_output_tokens = 1800,
            text = new { format = new { type = "json_schema", name = schemaName, strict = true, schema } }
        });
        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new AgentFailure($"AI provider returned HTTP {(int)response.StatusCode}. Check the server model configuration and retry.");
        // Bound provider payloads before parsing; model text is independently capped below.
        return JsonDocument.Parse(await ChatGptAuth.ReadBoundedAsync(response, 256000, ct));
    }

    /// <summary>
    /// Sends one turn to the ChatGPT Codex backend with the officer's own sign-in. That backend only streams,
    /// so the server-sent events are read to the end and folded into the same shape as a Responses API reply.
    /// </summary>
    private async Task<JsonDocument> SendChatGptAsync(ChatGptTarget target, string instructions, List<object> input,
        string schemaName, JsonElement schema, object[] toolDefinitions, string model, CancellationToken ct)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, $"{target.Auth.Backend}/responses");
        target.Auth.Authorize(message, target.Session);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        message.Content = JsonContent.Create(new {
            model, stream = true, store = false,
            input = input.Prepend(new { role = "developer", content = instructions }).ToArray(),
            tools = toolDefinitions, tool_choice = "auto", parallel_tool_calls = false,
            reasoning = new { effort = "low" },
            include = new[] { "reasoning.encrypted_content" },
            text = new { format = new { type = "json_schema", name = schemaName, strict = true, schema } }
        });
        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            var body = "";
            try { body = await ChatGptAuth.ReadBoundedAsync(response, 16000, ct); } catch (AgentFailure) { }
            throw new AgentFailure(ChatGptError((int)response.StatusCode, body));
        }
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await ReadChatGptStreamAsync(stream, ct);
    }

    internal static async Task<JsonDocument> ReadChatGptStreamAsync(Stream stream, CancellationToken ct)
    {
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
        var items = new List<JsonElement>();
        var data = new System.Text.StringBuilder();
        long total = 0;
        JsonElement? completed = null;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            total += line.Length + 1;
            if (total > 1_000_000) throw new AgentFailure("The model response exceeded the size limit.");
            if (line.StartsWith("data:", StringComparison.Ordinal)) { data.Append(line.AsSpan(5).TrimStart()); continue; }
            if (line.Length != 0 || data.Length == 0) continue;
            var json = data.ToString();
            data.Clear();
            if (json == "[DONE]") break;
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            switch (root.TryGetProperty("type", out var t) ? t.GetString() : null)
            {
                case "response.output_item.done" when root.TryGetProperty("item", out var item):
                    items.Add(item.Clone());
                    break;
                case "response.completed" when root.TryGetProperty("response", out var done):
                    completed = done.Clone();
                    break;
                case "response.incomplete":
                    throw new AgentFailure("The model did not finish a complete answer. Retry with a shorter request.");
                case "response.failed" or "error":
                    var error = root.TryGetProperty("response", out var failed) && failed.TryGetProperty("error", out var e) ? e
                        : root.TryGetProperty("error", out var direct) ? direct : default;
                    var code = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var c) ? c.GetString() : null;
                    throw new AgentFailure(ChatGptError(code is "usage_limit_reached" or "rate_limit_exceeded" ? 429 : 500, code ?? ""));
            }
            if (completed is not null) break;
        }
        if (completed is not { } response) throw new AgentFailure("The ChatGPT response ended early. Retry the request.");
        // The completed event may omit the output already sent item by item.
        var output = response.TryGetProperty("output", out var o) && o.ValueKind == JsonValueKind.Array && o.GetArrayLength() > 0
            ? o.EnumerateArray().Select(x => x.Clone()).ToList() : items;
        return JsonSerializer.SerializeToDocument(new { status = "completed", output });
    }

    internal static string ChatGptError(int status, string body)
    {
        if (status == 429 || body.Contains("usage_limit", StringComparison.OrdinalIgnoreCase))
            return "You have reached your ChatGPT usage limit for now. Wait for it to reset, or disconnect ChatGPT to use the server's assistant.";
        if (status is 401 or 403) return "Your ChatGPT sign-in was not accepted. Connect ChatGPT again in Connections.";
        if (status == 400 && body.Contains("model", StringComparison.OrdinalIgnoreCase))
            return "Your ChatGPT plan cannot use this model. Choose another model and retry.";
        return $"ChatGPT returned HTTP {status}. Try again in a moment.";
    }
}

/// <summary>Sends a model call to the ChatGPT Codex backend with an officer's own sign-in.</summary>
public sealed record ChatGptTarget(ChatGptAuth Auth, ChatGptSession Session);
