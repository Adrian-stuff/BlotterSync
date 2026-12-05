namespace BlotterSync.Agent;

/// <summary>Builds and checks the list of models an officer may choose for a run or chat.</summary>
public static class AgentModels
{
    public static IReadOnlyList<AgentModelOption> Merge(AgentModelOption defaultOption, IEnumerable<AgentModelOption> catalog,
        IEnumerable<string>? extra)
    {
        var options = new List<AgentModelOption> { defaultOption };
        foreach (var option in catalog.Concat((extra ?? []).Where(id => !string.IsNullOrWhiteSpace(id))
                     .Select(id => new AgentModelOption(id.Trim(), id.Trim()))))
            if (option.Id is { Length: > 0 and <= 100 } id && options.All(o => !string.Equals(o.Id, id, StringComparison.Ordinal)))
                options.Add(option);
        return options;
    }
}

public sealed partial class AgentHarness
{
    /// <summary>The models offered for the current provider. Local mode has none to choose.</summary>
    public async Task<IReadOnlyList<AgentModelOption>> ModelsAsync(CancellationToken ct) => Mode switch
    {
        "codex" => await codex.ModelsAsync(ct),
        "chatgpt" => await PersonalModelsAsync(ct),
        "openai" => model.Models(),
        "ollama" => AgentModels.Merge(new AgentModelOption(null, $"Default ({model.OllamaModel})"), [], config?.GetSection("AI:Models").Get<string[]>()),
        _ => []
    };

    private async Task<IReadOnlyList<AgentModelOption>> PersonalModelsAsync(CancellationToken ct)
    {
        var catalog = await chatgpt!.ModelsAsync(officer!.Value, ct);
        var preferred = await chatgpt.DefaultModelAsync(officer.Value, ct);
        return AgentModels.Merge(new AgentModelOption(null, $"Default ({catalog.FirstOrDefault(m => m.Id == preferred)?.Label ?? preferred})"),
            catalog, config?.GetSection("AI:Models").Get<string[]>());
    }

    /// <summary>Returns the requested model id when it is offered, null for the default, or fails.</summary>
    public async Task<string?> ResolveModelAsync(string? requested, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(requested) || Mode == "local") return null;
        var options = await ModelsAsync(ct);
        return options.Any(o => o.Id == requested)
            ? requested
            : throw new AgentFailure("That model is not available on this server. Choose another model and retry.");
    }
}
