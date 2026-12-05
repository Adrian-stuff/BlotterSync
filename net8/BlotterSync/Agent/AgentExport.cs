using System.Globalization;
using System.Text;
using System.Text.Json;

namespace BlotterSync.Agent;

/// <summary>Formats runs and their prompt logs for offline review.</summary>
public static class AgentExport
{
    public static string JsonLines(IEnumerable<AgentRunExport> runs)
    {
        var output = new StringBuilder();
        foreach (var run in runs) output.Append(JsonSerializer.Serialize(run, AgentJson.Options)).Append('\n');
        return output.ToString();
    }

    public static string Markdown(IReadOnlyCollection<AgentRunExport> runs, DateTime exportedAt)
    {
        var md = new StringBuilder();
        md.AppendLine("# BlotterSync agent run log").AppendLine()
          .AppendLine($"Exported {Stamp(exportedAt)} UTC · {runs.Count} run(s) · instructions version {AgentDraft.Version}.")
          .AppendLine()
          .AppendLine("Contains incident narratives and intake notes. Handle as confidential barangay records.")
          .AppendLine();
        foreach (var export in runs)
        {
            var run = export.Run;
            md.AppendLine("---").AppendLine()
              .AppendLine($"## {Escape(run.Result?.Title ?? (run.Workflow switch { "intake_draft" => "Intake draft", "chat" => "Chat: " + (export.Messages?.FirstOrDefault()?.Content ?? "conversation"), _ => "Incident brief" }))}")
              .AppendLine()
              .AppendLine("| Field | Value |").AppendLine("| --- | --- |")
              .AppendLine($"| Run | `{run.Id}` |")
              .AppendLine($"| Officer | {export.OfficerId} |")
              .AppendLine($"| Workflow | {run.Workflow} |")
              .AppendLine($"| Record | {(run.RecordId?.ToString(CultureInfo.InvariantCulture) ?? "—")} |")
              .AppendLine($"| Mode | {run.Mode} |")
              .AppendLine($"| Status | {run.Status} |")
              .AppendLine($"| Created | {Stamp(run.CreatedAt)} |")
              .AppendLine($"| Completed | {(run.CompletedAt is { } done ? $"{Stamp(done)} ({(done - run.CreatedAt).TotalSeconds:0.0}s)" : "—")} |")
              .AppendLine($"| Model attempts | {run.Attempts} |")
              .AppendLine($"| Reviewed | {(run.ReviewedAt is { } reviewed ? Stamp(reviewed) : "—")} |");
            if (run.Error is not null) md.AppendLine($"| Error | {Escape(run.Error)} |");
            md.AppendLine();

            if (run.SourceNotes is not null) md.AppendLine("### Intake notes").AppendLine().AppendLine(Quote(run.SourceNotes)).AppendLine();

            if (export.Messages is { Count: > 0 } messages)
            {
                md.AppendLine("### Conversation").AppendLine();
                foreach (var message in messages)
                {
                    md.AppendLine($"**{(message.Role == "user" ? "Officer" : "Assistant")}** · {Stamp(message.At)}").AppendLine()
                      .AppendLine(Quote(message.Content));
                    if (message.Citations is { Count: > 0 } cited)
                        md.AppendLine(">").AppendLine($"> Cited: {string.Join(", ", cited.Select(c => c.TrackingNumber))}");
                    md.AppendLine();
                }
            }

            md.AppendLine("### Process").AppendLine();
            if (run.Steps.Count == 0) md.AppendLine("_No steps recorded._");
            foreach (var (step, i) in run.Steps.Select((s, i) => (s, i + 1)))
            {
                var timing = step.DurationMs is int ms ? $" · {ms} ms" : "";
                var outcome = step.Outcome is null or "ok" ? "" : $" · **{step.Outcome}**";
                var turn = step.Turn is int t ? $"turn {t} · " : "";
                md.AppendLine($"{i}. {turn}**{step.Phase ?? "step"} / {step.Tool}**{timing}{outcome} — {Escape(step.Detail)}");
                foreach (var hit in step.Hits ?? [])
                    md.AppendLine($"   - {hit.TrackingNumber} · {hit.Category} · {hit.Status} · score {hit.Score.ToString("0.00", CultureInfo.InvariantCulture)} — {Escape(hit.Excerpt)}");
            }
            md.AppendLine();

            if (run.Result is { } result)
            {
                md.AppendLine("### Draft").AppendLine()
                  .AppendLine(Quote(result.Summary)).AppendLine()
                  .AppendLine($"- Suggested category: {(result.SuggestedCategory == "" ? "—" : result.SuggestedCategory)}")
                  .AppendLine($"- Location: {(result.Location == "" ? "—" : result.Location)}")
                  .AppendLine($"- Source records: {(result.SourceRecordIds.Length == 0 ? "—" : string.Join(", ", result.SourceRecordIds))}");
                foreach (var line in result.MissingInformation) md.AppendLine($"- Verify: {line}");
                foreach (var line in result.NextSteps) md.AppendLine($"- Next: {line}");
                md.AppendLine();
            }

            md.AppendLine("### Prompt log").AppendLine();
            if (export.PromptLog.Count == 0) md.AppendLine("_No prompt log was stored for this run._").AppendLine();
            foreach (var entry in export.PromptLog)
            {
                md.AppendLine($"#### {entry.Role} · {entry.Name} · {Stamp(entry.At)}").AppendLine()
                  .AppendLine("````text").AppendLine(Pretty(entry.Content)).AppendLine("````").AppendLine();
            }
        }
        return md.ToString();
    }

    private static string Stamp(DateTime value) => value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    private static string Escape(string value) => value.ReplaceLineEndings(" ").Replace("|", "\\|");
    private static string Quote(string value) => string.Join('\n', value.ReplaceLineEndings("\n").Split('\n').Select(l => "> " + l));

    private static string Pretty(string content)
    {
        var text = content.TrimStart();
        if (!text.StartsWith('{') && !text.StartsWith('[')) return content;
        try
        {
            using var doc = JsonDocument.Parse(content);
            return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions
            {
                WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
        }
        catch (JsonException) { return content; }
    }
}
