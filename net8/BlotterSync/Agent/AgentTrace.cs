using System.Diagnostics;

namespace BlotterSync.Agent;

/// <summary>
/// Collects a run's visible steps and its prompt log. Each step is published as soon as it is
/// recorded so the workspace can show the process live. Hidden model reasoning is never captured.
/// </summary>
public sealed class AgentTrace(Action<AgentStep>? onStep = null, bool keepPromptLog = true)
{
    private const int EntryLimit = 24000;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private long phaseStarted;

    public List<AgentStep> Steps { get; } = [];
    public List<TranscriptEntry> PromptLog { get; } = [];
    public int Attempts { get; set; }
    /// <summary>Chat turn the next steps belong to, when the run is a conversation.</summary>
    public int? Turn { get; set; }
    /// <summary>Records the agent actually read, listed or retrieved. Chat answers may cite only these.</summary>
    public Dictionary<int, string> Seen { get; } = [];
    public void See(int recordId, string trackingNumber) => Seen[recordId] = trackingNumber;

    /// <summary>Marks the start of timed work; the next <see cref="Step"/> reports the elapsed time.</summary>
    public void Begin() => phaseStarted = clock.ElapsedMilliseconds;

    public AgentStep Step(string phase, string tool, string detail,
        IReadOnlyList<RetrievedPassage>? hits = null, string outcome = "ok")
    {
        var elapsed = (int)(clock.ElapsedMilliseconds - phaseStarted);
        var step = new AgentStep(tool, detail, DateTime.UtcNow, phase, elapsed, hits, outcome, Turn);
        Steps.Add(step);
        phaseStarted = clock.ElapsedMilliseconds;
        try { onStep?.Invoke(step); }
        catch (InvalidOperationException) { } // A closed live stream never stops the run itself.
        return step;
    }

    public void Log(string role, string name, string content)
    {
        if (!keepPromptLog) return;
        var text = content.Length > EntryLimit ? content[..EntryLimit] + "\n…[truncated]" : content;
        PromptLog.Add(new(role, name, text, DateTime.UtcNow));
    }
}
