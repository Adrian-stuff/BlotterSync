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
        AgentTrace trace, CancellationToken ct, string? model = null)
    {
        var prompt = AgentDraft.SerializeEvidence(evidence);
        var text = await CompleteAsync(AgentDraft.Instructions, prompt, "incident_draft", AgentDraft.Schema, ToolDefinitions,
            (name, args) => tools.ExecuteAsync(name, args, officerId, isAdmin, evidence.Request.RecordId, trace, ct), model ?? Model, trace, ct);
        return AgentDraft.ParseDraft(text, model ?? Model, trace);
    }

    public async Task<ChatReply> ChatAsync(string prompt, AgentTools tools, int officerId, bool isAdmin,
        AgentTrace trace, CancellationToken ct, string? model = null)
    {
        var text = await CompleteAsync(AgentChat.Instructions, prompt, "chat_reply", AgentChat.Schema, ChatToolDefinitions,
            (name, args) => tools.ExecuteAsync(name, args, officerId, isAdmin, null, trace, ct, anyRecordInScope: true), model ?? Model, trace, ct,
            maxTurns: AgentChatLoop.MaxToolCalls + 2);
        return AgentChat.ParseReply(text, model ?? Model, trace);
    }

    private async Task<string?> CompleteAsync(string instructions, string prompt, string schemaName, JsonElement schema,
        object[] toolDefinitions, Func<string, string, Task<string>> execute, string model, AgentTrace trace, CancellationToken ct,
        int maxTurns = 4)
    {
        trace.Log("user", "evidence", prompt);
        var input = new List<object> { new { role = "user", content = prompt } };
        var toolCalls = 0;
        for (var turn = 0; turn < maxTurns; turn++)
        {
            trace.Begin();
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
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > 256000) throw new AgentFailure("The model response exceeded the size limit.");
                buffer.Write(chunk, 0, read);
            }
            using var payload = JsonDocument.Parse(buffer.ToArray());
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
}
