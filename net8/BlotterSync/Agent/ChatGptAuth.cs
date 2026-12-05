using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace BlotterSync.Agent;

/// <summary>
/// An officer's own ChatGPT sign-in. Tokens are encrypted with ASP.NET Data Protection and never leave the server.
/// </summary>
public sealed class ChatGptAccount
{
    public int OfficerId { get; set; }
    public string AccountId { get; set; } = "";
    public string? Email { get; set; }
    public string? Plan { get; set; }
    public string AccessToken { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public DateTime ExpiresAt { get; set; }
    public DateTime ConnectedAt { get; set; } = DateTime.UtcNow;
    public DateTime? RefreshedAt { get; set; }
}

/// <summary>What the browser may see about an officer's ChatGPT connection. Never carries tokens.</summary>
public sealed record ChatGptConnection(bool Available, bool Connected, string? Email = null, string? Plan = null,
    DateTime? ConnectedAt = null, ChatGptDeviceCode? Pending = null);

public sealed record ChatGptDeviceCode(string VerificationUrl, string UserCode, int Interval, DateTime ExpiresAt);

/// <summary>Credentials for one call to the ChatGPT Codex backend.</summary>
public sealed record ChatGptSession(string AccessToken, string AccountId);

/// <summary>
/// Signs officers in with their own ChatGPT account using the device-code flow of the Codex CLI
/// (the same OAuth client and endpoints as <c>codex login --device-auth</c>), so AI requests count
/// against each officer's ChatGPT plan instead of a server API key. The browser never handles a token:
/// the officer enters a short code at auth.openai.com and the server polls for the result.
/// </summary>
public sealed class ChatGptAuth(HttpClient http, AgentStore store, IDataProtectionProvider protection,
    IConfiguration config, ILogger<ChatGptAuth> logger)
{
    public const string DefaultIssuer = "https://auth.openai.com";
    public const string DefaultClientId = "app_EMoamEEZ73f0CkXaXp7hrann";
    public const string DefaultBackend = "https://chatgpt.com/backend-api/codex";

    private static readonly ConcurrentDictionary<int, Pending> PendingLogins = new();
    private static readonly ConcurrentDictionary<int, SemaphoreSlim> RefreshLocks = new();
    private static readonly ConcurrentDictionary<string, (DateTime At, AgentModelOption[] Models)> ModelCache = new();

    private sealed record Pending(string DeviceAuthId, ChatGptDeviceCode Code)
    {
        public DateTime LastPoll { get; set; } = DateTime.MinValue;
    }

    private readonly IDataProtector protector = protection.CreateProtector("BlotterSync.ChatGptTokens.v1");

    public bool Available => config.GetValue<bool?>("AI:ChatGptSignIn") ?? true;
    private string Issuer => (config["AI:ChatGptIssuer"] ?? DefaultIssuer).TrimEnd('/');
    private string ClientId => config["AI:ChatGptClientId"] ?? DefaultClientId;
    public string Backend => (config["AI:ChatGptBackend"] ?? DefaultBackend).TrimEnd('/');
    public string ClientVersion => config["AI:ChatGptClientVersion"] ?? "0.145.0";
    public string Originator => config["AI:ChatGptOriginator"] ?? "codex_cli_rs";

    public async Task<bool> IsConnectedAsync(int officerId, CancellationToken ct)
        => Available && await store.ChatGptAccounts.AsNoTracking().AnyAsync(a => a.OfficerId == officerId, ct);

    public async Task<ChatGptConnection> StatusAsync(int officerId, CancellationToken ct)
    {
        if (!Available) return new(false, false);
        var account = await store.ChatGptAccounts.AsNoTracking().SingleOrDefaultAsync(a => a.OfficerId == officerId, ct);
        var pending = PendingLogins.TryGetValue(officerId, out var p) && p.Code.ExpiresAt > DateTime.UtcNow ? p.Code : null;
        return account is null ? new(true, false, Pending: pending)
            : new(true, true, account.Email, account.Plan, account.ConnectedAt);
    }

    /// <summary>Asks OpenAI for a one-time code the officer enters at the verification page.</summary>
    public async Task<ChatGptDeviceCode> StartAsync(int officerId, CancellationToken ct)
    {
        EnsureAvailable();
        using var response = await http.PostAsJsonAsync($"{Issuer}/api/accounts/deviceauth/usercode", new { client_id = ClientId }, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new AgentFailure("OpenAI did not accept a device sign-in request. Try again later.");
        if (!response.IsSuccessStatusCode)
            throw new AgentFailure($"OpenAI sign-in returned HTTP {(int)response.StatusCode}. Try again in a moment.");
        using var doc = JsonDocument.Parse(await ReadBoundedAsync(response, 16_000, ct));
        var root = doc.RootElement;
        var userCode = (root.TryGetProperty("user_code", out var uc) ? uc : root.GetProperty("usercode")).GetString()!;
        var interval = root.TryGetProperty("interval", out var iv) && int.TryParse(iv.ToString(), out var seconds) ? Math.Clamp(seconds, 2, 30) : 5;
        var code = new ChatGptDeviceCode($"{Issuer}/codex/device", userCode, interval, DateTime.UtcNow.AddMinutes(15));
        PendingLogins[officerId] = new(root.GetProperty("device_auth_id").GetString()!, code);
        return code;
    }

    /// <summary>
    /// Checks once whether the officer finished signing in. Calls OpenAI at most once per polling interval
    /// and stores the tokens when the sign-in is complete.
    /// </summary>
    public async Task<ChatGptConnection> PollAsync(int officerId, CancellationToken ct)
    {
        EnsureAvailable();
        if (!PendingLogins.TryGetValue(officerId, out var pending)) return await StatusAsync(officerId, ct);
        if (pending.Code.ExpiresAt <= DateTime.UtcNow)
        {
            PendingLogins.TryRemove(officerId, out _);
            throw new AgentFailure("The sign-in code expired. Start again to get a new code.");
        }
        if (DateTime.UtcNow - pending.LastPoll < TimeSpan.FromSeconds(pending.Code.Interval)) return new(true, false, Pending: pending.Code);
        pending.LastPoll = DateTime.UtcNow;

        using var poll = await http.PostAsJsonAsync($"{Issuer}/api/accounts/deviceauth/token",
            new { device_auth_id = pending.DeviceAuthId, user_code = pending.Code.UserCode }, ct);
        // 403 and 404 mean the officer has not approved the code yet.
        if (poll.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound) return new(true, false, Pending: pending.Code);
        if (!poll.IsSuccessStatusCode)
        {
            PendingLogins.TryRemove(officerId, out _);
            throw new AgentFailure("OpenAI did not complete the sign-in. Start again to get a new code.");
        }
        string authorizationCode, verifier;
        using (var grant = JsonDocument.Parse(await ReadBoundedAsync(poll, 16_000, ct)))
        {
            authorizationCode = grant.RootElement.GetProperty("authorization_code").GetString()!;
            verifier = grant.RootElement.GetProperty("code_verifier").GetString()!;
        }
        PendingLogins.TryRemove(officerId, out _);

        using var exchange = await http.PostAsync($"{Issuer}/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = authorizationCode,
            ["redirect_uri"] = $"{Issuer}/deviceauth/callback", ["client_id"] = ClientId, ["code_verifier"] = verifier
        }), ct);
        if (!exchange.IsSuccessStatusCode)
            throw new AgentFailure("OpenAI did not issue a token for this sign-in. Start again to get a new code.");
        var tokens = Tokens.Parse(await ReadBoundedAsync(exchange, 64_000, ct));
        var claims = ReadClaims(tokens.IdToken);
        var accountId = claims.AccountId ?? ReadClaims(tokens.AccessToken).AccountId
            ?? throw new AgentFailure("This OpenAI account has no ChatGPT workspace. Sign in with a ChatGPT account.");

        var account = await store.ChatGptAccounts.SingleOrDefaultAsync(a => a.OfficerId == officerId, ct);
        if (account is null) store.ChatGptAccounts.Add(account = new ChatGptAccount { OfficerId = officerId });
        account.AccountId = accountId;
        account.Email = claims.Email;
        account.Plan = claims.Plan;
        account.ConnectedAt = DateTime.UtcNow;
        account.RefreshedAt = null;
        Apply(account, tokens);
        await store.SaveChangesAsync(ct);
        logger.LogInformation("Officer {OfficerId} connected a ChatGPT account.", officerId);
        return new(true, true, account.Email, account.Plan, account.ConnectedAt);
    }

    public async Task DisconnectAsync(int officerId, CancellationToken ct)
    {
        PendingLogins.TryRemove(officerId, out _);
        var account = await store.ChatGptAccounts.SingleOrDefaultAsync(a => a.OfficerId == officerId, ct);
        if (account is null) return;
        ModelCache.TryRemove(account.AccountId, out _);
        store.ChatGptAccounts.Remove(account);
        await store.SaveChangesAsync(ct);
    }

    /// <summary>Returns credentials for the officer, refreshing the access token when it is about to expire.</summary>
    public async Task<ChatGptSession> SessionAsync(int officerId, CancellationToken ct)
    {
        var gate = RefreshLocks.GetOrAdd(officerId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var account = await store.ChatGptAccounts.SingleOrDefaultAsync(a => a.OfficerId == officerId, ct)
                ?? throw new AgentFailure("Connect your ChatGPT account in Connections first.");
            string accessToken, refreshToken;
            try
            {
                accessToken = protector.Unprotect(account.AccessToken);
                refreshToken = protector.Unprotect(account.RefreshToken);
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                // The server's data-protection keys changed, so the stored sign-in can no longer be read.
                await ForgetAsync(account, ct);
                throw new AgentFailure("Your ChatGPT sign-in could not be read on this server. Connect ChatGPT again in Connections.");
            }
            if (account.ExpiresAt > DateTime.UtcNow.AddMinutes(5)) return new(accessToken, account.AccountId);

            // Refresh tokens rotate and can be used once, so this runs under a per-officer lock.
            using var response = await http.PostAsJsonAsync($"{Issuer}/oauth/token", new
            {
                client_id = ClientId, grant_type = "refresh_token", refresh_token = refreshToken
            }, ct);
            var body = await ReadBoundedAsync(response, 64_000, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized || (response.StatusCode == HttpStatusCode.BadRequest
                    && (body.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase) || body.Contains("refresh_token_", StringComparison.OrdinalIgnoreCase))))
            {
                await ForgetAsync(account, ct);
                throw new AgentFailure("Your ChatGPT sign-in has expired or was revoked. Connect ChatGPT again in Connections.");
            }
            if (!response.IsSuccessStatusCode)
                throw new AgentFailure("BlotterSync could not renew your ChatGPT sign-in. Try again in a moment.");
            var tokens = Tokens.Parse(body);
            Apply(account, tokens);
            if (tokens.IdToken is { Length: > 0 })
            {
                var claims = ReadClaims(tokens.IdToken);
                account.Email = claims.Email ?? account.Email;
                account.Plan = claims.Plan ?? account.Plan;
            }
            account.RefreshedAt = DateTime.UtcNow;
            await store.SaveChangesAsync(ct);
            return new(tokens.AccessToken, account.AccountId);
        }
        finally { gate.Release(); }
    }

    /// <summary>Adds the headers the ChatGPT Codex backend expects to a request.</summary>
    public void Authorize(HttpRequestMessage message, ChatGptSession session)
    {
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        message.Headers.TryAddWithoutValidation("chatgpt-account-id", session.AccountId);
        message.Headers.TryAddWithoutValidation("originator", Originator);
        message.Headers.TryAddWithoutValidation("User-Agent", $"{Originator}/{ClientVersion} (BlotterSync)");
    }

    /// <summary>The models this ChatGPT account may use with Codex, read from the backend and kept for 30 minutes.</summary>
    public async Task<IReadOnlyList<AgentModelOption>> ModelsAsync(int officerId, CancellationToken ct)
    {
        var session = await SessionAsync(officerId, ct);
        if (ModelCache.TryGetValue(session.AccountId, out var cached) && cached.At > DateTime.UtcNow.AddMinutes(-30))
            return cached.Models;
        AgentModelOption[] models = [];
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, $"{Backend}/models?client_version={Uri.EscapeDataString(ClientVersion)}");
            Authorize(message, session);
            using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await ReadBoundedAsync(response, 4_000_000, ct));
                models = doc.RootElement.GetProperty("models").EnumerateArray()
                    .Where(m => m.TryGetProperty("visibility", out var v) && v.GetString() == "list" && m.TryGetProperty("slug", out _))
                    .OrderBy(m => m.TryGetProperty("priority", out var p) && p.TryGetInt32(out var n) ? n : int.MaxValue)
                    .Select(m => new AgentModelOption(m.GetProperty("slug").GetString()!,
                        m.TryGetProperty("display_name", out var name) ? name.GetString() ?? m.GetProperty("slug").GetString()! : m.GetProperty("slug").GetString()!,
                        m.TryGetProperty("description", out var d) ? d.GetString() : null))
                    .ToArray();
                if (models.Length > 0) ModelCache[session.AccountId] = (DateTime.UtcNow, models);
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or HttpRequestException)
        {
            logger.LogWarning("Could not read the ChatGPT model list ({ErrorType}).", ex.GetType().Name);
        }
        if (models.Length == 0 && config["AI:ChatGptModel"] is { Length: > 0 } fallback) models = [new(fallback, fallback)];
        return models;
    }

    /// <summary>The model used when the officer has not chosen one: AI:ChatGptModel, else the account's first listed model.</summary>
    public async Task<string> DefaultModelAsync(int officerId, CancellationToken ct)
        => config["AI:ChatGptModel"] is { Length: > 0 } configured ? configured
            : (await ModelsAsync(officerId, ct)).FirstOrDefault()?.Id
              ?? throw new AgentFailure("ChatGPT did not list any models for your account. Try again later.");

    private void Apply(ChatGptAccount account, Tokens tokens)
    {
        account.AccessToken = protector.Protect(tokens.AccessToken);
        if (tokens.RefreshToken is { Length: > 0 } refresh) account.RefreshToken = protector.Protect(refresh);
        account.ExpiresAt = ReadClaims(tokens.AccessToken).ExpiresAt
            ?? DateTime.UtcNow.AddSeconds(tokens.ExpiresIn is > 0 ? tokens.ExpiresIn.Value : 3600);
    }

    private async Task ForgetAsync(ChatGptAccount account, CancellationToken ct)
    {
        ModelCache.TryRemove(account.AccountId, out _);
        store.ChatGptAccounts.Remove(account);
        await store.SaveChangesAsync(ct);
    }

    private void EnsureAvailable()
    {
        if (!Available) throw new AgentFailure("ChatGPT sign-in is turned off on this server.");
    }

    private sealed record Tokens(string AccessToken, string? RefreshToken, string? IdToken, int? ExpiresIn)
    {
        public static Tokens Parse(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string? Text(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            return new(Text("access_token") ?? throw new AgentFailure("OpenAI returned no access token."),
                Text("refresh_token"), Text("id_token"),
                r.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var s) ? s : null);
        }
    }

    public sealed record TokenClaims(string? AccountId, string? Email, string? Plan, DateTime? ExpiresAt);

    /// <summary>
    /// Reads claims from a JWT issued to this server over TLS by the token endpoint. The signature is not checked
    /// because the token is never accepted from a client; it is only used to label the account and schedule refreshes.
    /// </summary>
    public static TokenClaims ReadClaims(string? jwt)
    {
        var parts = jwt?.Split('.');
        if (parts is not { Length: 3 }) return new(null, null, null, null);
        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            using var doc = JsonDocument.Parse(Convert.FromBase64String(payload));
            var root = doc.RootElement;
            string? Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var auth = root.TryGetProperty("https://api.openai.com/auth", out var a) ? a : default;
            var profile = root.TryGetProperty("https://api.openai.com/profile", out var p) ? p : default;
            DateTime? expires = root.TryGetProperty("exp", out var exp) && exp.TryGetInt64(out var seconds)
                ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime : null;
            return new(Text(auth, "chatgpt_account_id"), Text(root, "email") ?? Text(profile, "email"),
                Text(auth, "chatgpt_plan_type"), expires);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException) { return new(null, null, null, null); }
    }

    internal static async Task<string> ReadBoundedAsync(HttpResponseMessage response, int limit, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > limit) throw new AgentFailure("The OpenAI response exceeded the size limit.");
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
