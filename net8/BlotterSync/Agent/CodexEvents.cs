using System.Text.Json;

namespace BlotterSync.Agent;

/// <summary>
/// Turns codex exec --json events into live process steps and keeps the final answer.
/// Only what Codex reports is shown: when it starts, the reasoning summaries it publishes, its reply and token use.
/// </summary>
internal sealed class CodexEvents(AgentTrace trace, bool narrate = true)
{
    private const int SummaryLimit = 400;
    public string? Answer { get; private set; }
    public string? Failure { get; private set; }
    public long InputTokens { get; private set; }
    public long OutputTokens { get; private set; }

    public void Handle(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || !line.TrimStart().StartsWith('{')) return;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            switch (Text(root, "type"))
            {
                case "turn.started":
                    if (narrate) trace.Step("generate", "codex_started", "Codex started reading the evidence.");
                    break;
                case "item.completed" when root.TryGetProperty("item", out var item):
                    Item(item);
                    break;
                case "turn.completed":
                    var usage = root.TryGetProperty("usage", out var u) ? u : default;
                    if (usage.ValueKind == JsonValueKind.Object) { InputTokens += Number(usage, "input_tokens"); OutputTokens += Number(usage, "output_tokens"); }
                    if (narrate) trace.Step("generate", "codex_finished", usage.ValueKind == JsonValueKind.Object
                        ? $"Codex finished · {Number(usage, "input_tokens"):N0} input tokens, {Number(usage, "output_tokens"):N0} output tokens"
                          + (Number(usage, "reasoning_output_tokens") > 0 ? $", {Number(usage, "reasoning_output_tokens"):N0} reasoning tokens." : ".")
                        : "Codex finished.");
                    break;
                case "turn.failed" or "error":
                    Failure = Text(root, "message") ?? (root.TryGetProperty("error", out var e) ? Text(e, "message") : null) ?? "failed";
                    trace.Log("harness", "codex_error", Failure);
                    trace.Step("generate", "codex_error", "Codex reported an error and stopped.", outcome: "failed");
                    break;
            }
        }
        catch (JsonException) { } // Non-event output is ignored; the answer only comes from agent_message events.
    }

    private void Item(JsonElement item)
    {
        switch (Text(item, "type"))
        {
            case "reasoning" when Text(item, "text") is { Length: > 0 } text:
                trace.Step("generate", "codex_thinking", Clip(Clean(text)));
                break;
            case "agent_message":
                Answer = Text(item, "text");
                if (narrate) trace.Step("generate", "codex_reply", $"Codex wrote its reply ({Answer?.Length ?? 0:N0} characters).");
                break;
            case "error":
                // Codex reports setup notices (such as shortened skill descriptions) as error items; they do not stop the run.
                trace.Log("harness", "codex_notice", Text(item, "message") ?? "");
                break;
            case { } other when other is not "reasoning":
                trace.Step("generate", "codex_" + other, $"Codex produced a {other.Replace('_', ' ')} item. Tools are turned off, so it was ignored.", outcome: "warning");
                break;
        }
    }

    private static string? Text(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static long Number(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.TryGetInt64(out var n) ? n : 0;
    private static string Clean(string text) => text.Replace("**", "").ReplaceLineEndings(" ").Trim();
    private static string Clip(string text) => text.Length > SummaryLimit ? text[..SummaryLimit].TrimEnd() + "…" : text;
}
