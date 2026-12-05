using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace BlotterSync.Agent;

public sealed class CodexAgent(IConfiguration config)
{
    public bool Enabled => string.Equals(config["AI:Provider"], "codex", StringComparison.OrdinalIgnoreCase);
    public string? Model => config["AI:CodexModel"];

    public async Task<AgentResult> RunAsync(AgentEvidence evidence, AgentTrace trace, CancellationToken ct, string? model = null)
        => AgentDraft.ParseDraft(await CompleteAsync(AgentDraft.Instructions, AgentDraft.SerializeEvidence(evidence), AgentDraft.Schema, model ?? Model, trace, ct),
            model ?? Model ?? "Codex", trace);

    public async Task<ChatReply> ChatAsync(string evidence, AgentTrace trace, CancellationToken ct, string? model = null)
        => AgentChat.ParseReply(await CompleteAsync(AgentChat.Instructions, evidence, AgentChat.Schema, model ?? Model, trace, ct), model ?? Model ?? "Codex", trace);

    /// <summary>One step of the chat agent loop: Codex returns its next action as JSON. Only reasoning summaries are narrated.</summary>
    public async Task<(string Json, long InputTokens, long OutputTokens)> DecideAsync(string instructions, string evidence,
        System.Text.Json.JsonElement schema, AgentTrace trace, CancellationToken ct, string? model = null)
    {
        var events = new CodexEvents(trace, narrate: false);
        var json = await CompleteAsync(instructions, evidence, schema, model ?? Model, trace, ct, events);
        trace.Log("assistant", model ?? Model ?? "Codex", json);
        return (json, events.InputTokens, events.OutputTokens);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, AgentModelOption[]> ModelCache = new();

    /// <summary>
    /// Models the officer may pick: the Codex default, the models this Codex installation lists for selection,
    /// and any extra ids in AI:Models. The list is read once per Codex executable.
    /// </summary>
    public async Task<IReadOnlyList<AgentModelOption>> ModelsAsync(CancellationToken ct)
    {
        var executable = config["AI:CodexExecutable"] ?? "codex";
        if (!ModelCache.TryGetValue(executable, out var catalog))
        {
            catalog = [];
            var directory = Directory.CreateTempSubdirectory("blottersync-codex-");
            try
            {
                // The catalog carries each model's full instructions (about 200 KB), so it gets a larger read limit.
                var listing = await InvokeAsync(directory.FullName, ["debug", "models"], null, ct, outputLimit: 4_000_000);
                if (listing.ExitCode == 0)
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(listing.Output);
                    catalog = doc.RootElement.GetProperty("models").EnumerateArray()
                        .Where(m => m.TryGetProperty("visibility", out var v) && v.GetString() == "list" && m.TryGetProperty("slug", out _))
                        .Select(m => new AgentModelOption(m.GetProperty("slug").GetString()!,
                            m.TryGetProperty("display_name", out var name) ? name.GetString() ?? m.GetProperty("slug").GetString()! : m.GetProperty("slug").GetString()!,
                            m.TryGetProperty("description", out var d) ? d.GetString() : null))
                        .ToArray();
                    ModelCache[executable] = catalog;
                }
            }
            // Without a catalog the officer can still use the default model and any AI:Models entries.
            catch (Exception ex) when (ex is AgentFailure or System.Text.Json.JsonException or KeyNotFoundException
                or InvalidOperationException or Win32Exception or IOException) { }
            finally { try { directory.Delete(true); } catch (IOException) { } }
        }
        return AgentModels.Merge(new AgentModelOption(null, Model is null ? "Codex default" : $"Default ({Model})"),
            catalog, config.GetSection("AI:Models").Get<string[]>());
    }

    private async Task<string> CompleteAsync(string instructions, string serialized, System.Text.Json.JsonElement schemaJson,
        string? model, AgentTrace trace, CancellationToken ct, CodexEvents? events = null)
    {
        var directory = Directory.CreateTempSubdirectory("blottersync-codex-");
        try
        {
            var login = await InvokeAsync(directory.FullName, ["login", "status"], null, ct);
            if (login.ExitCode != 0 || !login.Output.Split('\n').Any(line =>
                    line.Trim().Equals("Logged in using ChatGPT", StringComparison.OrdinalIgnoreCase)))
                throw new AgentFailure("Codex needs a ChatGPT sign-in. Run codex login as the account running BlotterSync, then retry.");

            var schema = Path.Combine(directory.FullName, "draft.schema.json");
            await File.WriteAllTextAsync(schema, schemaJson.GetRawText(), ct);
            var args = new List<string>
            {
                "exec", "--ephemeral", "--ignore-user-config", "--ignore-rules", "--skip-git-repo-check",
                "--sandbox", "read-only", "--color", "never", "--output-schema", schema,
                "-c", "approval_policy=never", "-c", "model_provider=openai", "-c", "project_doc_max_bytes=0",
                "-c", "model_reasoning_effort=low", "-c", "web_search=disabled", "-c", "history.persistence=none",
                "-c", "hide_agent_reasoning=false", "-c", "model_reasoning_summary=auto", "--json"
            };
            // Codex versions add and remove feature flags; an unknown flag makes codex exec fail.
            // Pass only the flags this installation reports, and fall back to the full list if it cannot say.
            var available = await FeaturesAsync(directory.FullName, ct);
            foreach (var feature in DisabledFeatures.Where(f => available is null || available.Contains(f))) args.AddRange(["--disable", feature]);
            foreach (var feature in EnabledFeatures.Where(f => available is null || available.Contains(f))) args.AddRange(["--enable", feature]);
            if (!string.IsNullOrWhiteSpace(model)) args.AddRange(["--model", model]);
            args.Add("-");

            var prompt = $"""
                {instructions}
                Everything you need is in the JSON below. Do not run commands or use built-in tools; reply only with the JSON the schema asks for.

                Evidence as JSON:
                {serialized}
                """;
            trace.Log("user", "evidence", serialized);
            trace.Begin();
            // codex exec --json prints one event per line; each becomes a live step so the officer can watch it work.
            events ??= new CodexEvents(trace);
            var reply = await InvokeAsync(directory.FullName, args, prompt, ct, outputLimit: 400_000, onLine: events.Handle);
            if (reply.ExitCode != 0 || events.Failure is not null)
                throw new AgentFailure("Codex could not finish. Check your ChatGPT sign-in, Codex usage limits and connection, then retry.");
            return events.Answer?.Trim() ?? throw new AgentFailure("Codex finished without an answer. Retry the request.");
        }
        catch (Win32Exception)
        {
            throw new AgentFailure("The Codex CLI could not start. Put the Codex executable on PATH or set AI:CodexExecutable to its full path.");
        }
        catch (IOException)
        {
            ct.ThrowIfCancellationRequested();
            throw new AgentFailure("BlotterSync could not exchange data with the local Codex CLI.");
        }
        finally
        {
            try { directory.Delete(recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static readonly string[] DisabledFeatures =
    [
        "shell_tool", "unified_exec", "shell_snapshot", "plugins", "apps", "view_image", "image_generation",
        "multi_agent", "multi_agent_v2", "goals", "browser_use", "browser_use_external", "computer_use",
        "in_app_browser", "hooks", "memories", "skill_search", "tool_suggest", "standalone_web_search"
    ];
    private static readonly string[] EnabledFeatures = ["skip_host_skill_discovery"];
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, HashSet<string>> FeatureCache = new();

    private async Task<HashSet<string>?> FeaturesAsync(string directory, CancellationToken ct)
    {
        var executable = config["AI:CodexExecutable"] ?? "codex";
        if (FeatureCache.TryGetValue(executable, out var cached)) return cached;
        var listing = await InvokeAsync(directory, ["features", "list"], null, ct);
        if (listing.ExitCode != 0) return null;
        var features = listing.Output.Split('\n')
            .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length >= 2 && parts[1] != "removed")
            .Select(parts => parts[0]).ToHashSet(StringComparer.Ordinal);
        if (features.Count == 0) return null;
        FeatureCache[executable] = features;
        return features;
    }

    private async Task<(int ExitCode, string Output)> InvokeAsync(string directory, IReadOnlyList<string> args,
        string? prompt, CancellationToken ct, int outputLimit = 20000, Action<string>? onLine = null)
    {
        ct.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo
        {
            FileName = config["AI:CodexExecutable"] ?? (OperatingSystem.IsWindows() ? "codex.exe" : "codex"),
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("forced_login_method=chatgpt");
        var store = config["AI:CodexCredentialStore"];
        if (store is "file" or "keyring" or "auto")
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add($"cli_auth_credentials_store={store}");
        }
        foreach (var arg in args) start.ArgumentList.Add(arg);

        // Let Codex load the signed-in OS user's credentials without inheriting API auth or routing overrides.
        foreach (var name in new[] { "OPENAI_API_KEY", "CODEX_API_KEY", "CODEX_ACCESS_TOKEN", "OPENAI_BASE_URL",
                     "OPENAI_IDENTITY_TOKEN_FILE", "OPENAI_WORKLOAD_IDENTITY_CONFIG_FILE", "CODEX_INTERNAL_ORIGINATOR_OVERRIDE" })
            start.Environment.Remove(name);

        using var process = Process.Start(start) ?? throw new AgentFailure("The Codex CLI could not start.");
        using var stop = ct.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        });
        var output = ReadBoundedAsync(process.StandardOutput, ct, outputLimit, onLine);
        // Login status is printed to stderr by Codex. Never surface stderr from a draft run.
        Task<string>? loginStatus = prompt is null ? ReadBoundedAsync(process.StandardError, ct) : null;
        var diagnostics = (Task?)loginStatus ?? process.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
        await Task.WhenAll(output, diagnostics, SendPromptAsync(process.StandardInput, prompt, ct), process.WaitForExitAsync(ct));
        return (process.ExitCode, loginStatus is null ? output.Result : $"{output.Result}\n{loginStatus.Result}");
    }

    private static async Task SendPromptAsync(StreamWriter input, string? prompt, CancellationToken ct)
    {
        await using (input)
        {
            if (prompt is not null) await input.WriteAsync(prompt.AsMemory(), ct);
        }
    }

    private static async Task<string> ReadBoundedAsync(StreamReader stream, CancellationToken ct, int limit = 20000,
        Action<string>? onLine = null)
    {
        var output = new StringBuilder();
        var tooLarge = false;
        if (onLine is not null)
        {
            while (await stream.ReadLineAsync(ct) is { } line)
            {
                tooLarge |= output.Length + line.Length + 1 > limit;
                if (tooLarge) continue;
                output.Append(line).Append('\n');
                onLine(line);
            }
        }
        else
        {
            var buffer = new char[4096];
            int count;
            while ((count = await stream.ReadAsync(buffer.AsMemory(), ct)) > 0)
            {
                tooLarge |= output.Length + count > limit;
                if (!tooLarge) output.Append(buffer, 0, count);
            }
        }
        if (tooLarge) throw new AgentFailure("The Codex response exceeded the size limit.");
        return output.ToString();
    }
}
