using System.Text.Json;
using System.Text.RegularExpressions;
using BlotterSync.Models;
using Microsoft.EntityFrameworkCore;

namespace BlotterSync.Agent;

public sealed record IncidentSource(int RecordId, string TrackingNumber, string Category,
    DateTime IncidentDate, string Location, string Narrative, string Status);

public sealed record IncidentListing(int RecordId, string TrackingNumber, string Category, string Status,
    string Location, DateTime IncidentDate);
/// <summary>Structured register context for a chat question: totals plus records matching detected filters.</summary>
public sealed record RegisterLookup(int Total, IReadOnlyDictionary<string, int> ByStatus,
    IReadOnlyDictionary<string, int> ByCategory, string? Filter, int MatchCount, IReadOnlyList<IncidentListing> Matches);

public sealed partial class AgentTools(BlotterSyncContext db)
{
    public const int MaxHits = 5;
    private const int Corpus = 500;
    private const int ExcerptLength = 240;

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "was", "were", "with", "that", "this", "from", "have", "has", "had", "not", "but",
        "are", "been", "their", "they", "them", "his", "her", "she", "him", "its", "into", "after", "before",
        "about", "near", "who", "what", "when", "where", "which", "there", "then", "than", "also", "yet",
        "resident", "reported", "reporting", "stated", "incident", "barangay", "officer", "desk",
        "ang", "mga", "nang", "kay", "ito", "iyon", "siya", "sila", "para", "may", "pero"
    };

    public async Task<IncidentSource?> ReadIncidentAsync(int id, int officerId, bool isAdmin, CancellationToken ct)
        => await db.BlotterRecords.AsNoTracking()
            .Where(r => r.RecordId == id && (isAdmin || r.DeskOfficerId == officerId))
            .Select(r => new IncidentSource(r.RecordId, r.TrackingNumber, r.Category.Name,
                r.IncidentDate, r.Location, r.Narrative, r.Status)).SingleOrDefaultAsync(ct);

    /// <summary>Current details of records found earlier, keeping only those still in the officer's access.</summary>
    public async Task<IReadOnlyList<IncidentListing>> KnownRecordsAsync(IReadOnlyCollection<int> ids, int officerId, bool isAdmin, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var rows = await db.BlotterRecords.AsNoTracking()
            .Where(r => ids.Contains(r.RecordId) && (isAdmin || r.DeskOfficerId == officerId))
            .Select(r => new IncidentListing(r.RecordId, r.TrackingNumber, r.Category.Name, r.Status, r.Location, r.IncidentDate))
            .ToListAsync(ct);
        var order = ids.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
        return rows.OrderBy(r => order[r.RecordId]).ToArray();
    }

    internal Task<int?> CategoryIdAsync(string name, CancellationToken ct)
        => db.Categories.Where(c => c.Name == name).OrderBy(c => c.CategoryId).Select(c => (int?)c.CategoryId).FirstOrDefaultAsync(ct);

    public async Task<string[]> CategoriesAsync(CancellationToken ct)
        => await db.Categories.AsNoTracking().OrderBy(c => c.Name).Select(c => c.Name).Take(100).ToArrayAsync(ct);

    /// <summary>
    /// BM25 lexical retrieval over the most recent records the officer may read. The selected record is
    /// excluded so retrieval adds context rather than repeating the source. No record leaves the officer's scope.
    /// </summary>
    public async Task<RetrievedPassage[]> SearchSimilarAsync(string query, int officerId, bool isAdmin,
        int? excludeRecordId, int limit, CancellationToken ct)
    {
        limit = Math.Clamp(limit, 0, MaxHits);
        var terms = Tokenize(query).Distinct().ToArray();
        if (limit == 0 || terms.Length == 0) return [];
        var rows = await db.BlotterRecords.AsNoTracking()
            .Where(r => (isAdmin || r.DeskOfficerId == officerId) && r.RecordId != excludeRecordId)
            .OrderByDescending(r => r.ReportedDate).Take(Corpus)
            .Select(r => new { r.RecordId, r.TrackingNumber, Category = r.Category.Name, r.Status, r.Location, r.Narrative })
            .ToListAsync(ct);
        if (rows.Count == 0) return [];

        var documents = rows.Select(r => Tokenize($"{r.Category} {r.Status} {r.Location} {r.Narrative}")).ToList();
        var averageLength = documents.Average(d => (double)d.Count);
        var frequency = terms.ToDictionary(t => t, t => documents.Count(d => d.Contains(t)));
        const double k1 = 1.2, b = 0.75;
        return rows.Select((row, i) =>
            {
                var document = documents[i];
                var score = 0.0;
                foreach (var term in terms)
                {
                    var count = document.Count(t => t == term);
                    if (count == 0) continue;
                    var idf = Math.Log(1 + (rows.Count - frequency[term] + 0.5) / (frequency[term] + 0.5));
                    score += idf * count * (k1 + 1) / (count + k1 * (1 - b + b * document.Count / averageLength));
                }
                return new RetrievedPassage(row.RecordId, row.TrackingNumber, row.Category, row.Status,
                    Math.Round(score, 2), Excerpt(row.Narrative));
            })
            .Where(p => p.Score > 0).OrderByDescending(p => p.Score).ThenByDescending(p => p.RecordId)
            .Take(limit).ToArray();
    }

    private static readonly (string Status, string[] Words)[] StatusWords =
    [
        ("Pending", ["pending", "open", "unresolved", "waiting", "awaiting", "new"]),
        ("Ongoing", ["ongoing", "progress", "active", "investigating", "investigation"]),
        ("Resolved", ["resolved", "closed", "settled", "finished", "done"]),
        ("Dismissed", ["dismissed", "withdrawn", "cancelled", "canceled", "dropped"])
    ];

    /// <summary>
    /// Finds statuses and categories named in a question and lists matching records in the officer's access,
    /// with register totals. Gives a model without tools (Codex, local) the structured view keyword search lacks.
    /// </summary>
    public async Task<RegisterLookup> LookupRegisterAsync(string question, string[] categories, int officerId, bool isAdmin,
        CancellationToken ct, int limit = 15)
    {
        var words = Tokenize(question).ToHashSet(StringComparer.Ordinal);
        var stems = words.Select(w => w.TrimEnd('s')).ToHashSet(StringComparer.Ordinal);
        var statuses = StatusWords.Where(s => s.Words.Any(words.Contains)).Select(s => s.Status).ToArray();
        var named = categories.Where(c => Tokenize(c).Any(t => t.Length > 3 && (words.Contains(t) || stems.Contains(t.TrimEnd('s'))))).ToArray();

        var scope = db.BlotterRecords.AsNoTracking().Where(r => isAdmin || r.DeskOfficerId == officerId);
        var byStatus = await scope.GroupBy(r => r.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var byCategory = await scope.GroupBy(r => r.Category.Name).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);

        var filtered = scope;
        if (statuses.Length > 0) filtered = filtered.Where(r => statuses.Contains(r.Status));
        if (named.Length > 0) filtered = filtered.Where(r => named.Contains(r.Category.Name));
        var filter = string.Join(" · ", new[] { string.Join(" or ", statuses), string.Join(" or ", named) }.Where(v => v != ""));
        var matchCount = filter == "" ? 0 : await filtered.CountAsync(ct);
        var matches = filter == "" ? [] : await filtered.OrderByDescending(r => r.IncidentDate).Take(limit)
            .Select(r => new IncidentListing(r.RecordId, r.TrackingNumber, r.Category.Name, r.Status, r.Location, r.IncidentDate))
            .ToArrayAsync(ct);
        return new(byStatus.Sum(s => s.Count), byStatus.OrderByDescending(s => s.Count).ToDictionary(s => s.Key, s => s.Count),
            byCategory.OrderByDescending(c => c.Count).ToDictionary(c => c.Key, c => c.Count),
            filter == "" ? null : filter, matchCount, matches);
    }

    /// <summary>Lists records within the officer's access by optional status and category. No narratives.</summary>
    public async Task<object[]> ListIncidentsAsync(string status, string category, int limit, int officerId, bool isAdmin, CancellationToken ct,
        string location = "", int days = 0)
    {
        var query = db.BlotterRecords.AsNoTracking().Where(r => isAdmin || r.DeskOfficerId == officerId);
        if (status != "") query = query.Where(r => r.Status == status);
        if (category != "") query = query.Where(r => r.Category.Name == category);
        if (location != "") query = query.Where(r => EF.Functions.Like(r.Location, "%" + location.Replace("%", "").Replace("_", "") + "%"));
        if (days > 0) { var from = DateTime.UtcNow.Date.AddDays(-Math.Min(days, 3660)); query = query.Where(r => r.IncidentDate >= from); }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(r => r.IncidentDate).Take(Math.Clamp(limit, 1, 20))
            .Select(r => new { r.RecordId, r.TrackingNumber, Category = r.Category.Name, r.Status, r.Location, r.IncidentDate })
            .ToArrayAsync(ct);
        return [new { total, records = rows }];
    }

    /// <summary>
    /// Executes a model tool call. Drafts may read only their source record; chat may read any record in the
    /// officer's access (<paramref name="anyRecordInScope"/>). Every call repeats the access check.
    /// </summary>
    public async Task<string> ExecuteAsync(string name, string arguments, int officerId, bool isAdmin,
        int? allowedRecordId, AgentTrace trace, CancellationToken ct, bool anyRecordInScope = false)
    {
        using var args = JsonDocument.Parse(arguments);
        var root = args.RootElement;
        trace.Begin();
        if (name == "list_categories")
        {
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Any())
                throw new AgentFailure("Invalid category tool arguments.");
            var categories = await CategoriesAsync(ct);
            trace.Step("read", name, $"Model read the category directory ({categories.Length} entries).");
            return JsonSerializer.Serialize(categories, AgentJson.Options);
        }
        if (name == "read_incident")
        {
            if (!root.TryGetProperty("recordId", out var property) || !property.TryGetInt32(out var id)
                || root.EnumerateObject().Count() != 1 || (!anyRecordInScope && id != allowedRecordId))
                throw new AgentFailure("The agent requested a record outside this task.");
            var record = await ReadIncidentAsync(id, officerId, isAdmin, ct)
                ?? throw new AgentFailure("The requested record is not available.");
            if (record.Narrative.Length > 12000)
                throw new AgentFailure("This narrative exceeds the agent context limit. Use a shorter intake excerpt.");
            trace.See(record.RecordId, record.TrackingNumber);
            trace.Step("read", name, $"Model read {record.TrackingNumber} within your record access.");
            return JsonSerializer.Serialize(record, AgentJson.Options);
        }
        if (name == "search_similar_incidents")
        {
            if (!root.TryGetProperty("query", out var query) || query.ValueKind != JsonValueKind.String
                || root.EnumerateObject().Count() != 1 || query.GetString()!.Length is 0 or > 300)
                throw new AgentFailure("Invalid search tool arguments.");
            var hits = await SearchSimilarAsync(query.GetString()!, officerId, isAdmin, anyRecordInScope ? null : allowedRecordId, anyRecordInScope ? MaxHits : 3, ct);
            foreach (var hit in hits) trace.See(hit.RecordId, hit.TrackingNumber);
            trace.Step("retrieve", name, $"Model searched \"{query.GetString()}\" and found {hits.Length} related record(s).", hits);
            return JsonSerializer.Serialize(hits, AgentJson.Options);
        }
        if (name == "list_incidents" && anyRecordInScope)
        {
            string Text(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
            int Number(string key) => root.TryGetProperty(key, out var v) && v.TryGetInt32(out var n) ? n : 0;
            var allowed = new HashSet<string> { "status", "category", "limit", "location", "days" };
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Any(p => !allowed.Contains(p.Name))
                || Text("status").Length > 40 || Text("category").Length > 100 || Text("location").Length > 100)
                throw new AgentFailure("Invalid list tool arguments.");
            var (status, category, location, days) = (Text("status"), Text("category"), Text("location"), Number("days"));
            var listed = await ListIncidentsAsync(status, category, Number("limit") is > 0 and var l ? l : 10, officerId, isAdmin, ct, location, days);
            var json = JsonSerializer.Serialize(listed[0], AgentJson.Options);
            var rows = new List<RetrievedPassage>();
            int total;
            using (var parsed = JsonDocument.Parse(json))
            {
                total = parsed.RootElement.GetProperty("total").GetInt32();
                foreach (var row in parsed.RootElement.GetProperty("records").EnumerateArray())
                {
                    var (rid, tn) = (row.GetProperty("recordId").GetInt32(), row.GetProperty("trackingNumber").GetString()!);
                    trace.See(rid, tn);
                    rows.Add(new(rid, tn, row.GetProperty("category").GetString()!, row.GetProperty("status").GetString()!, 0,
                        $"{row.GetProperty("location").GetString()} · {row.GetProperty("incidentDate").GetDateTime():yyyy-MM-dd}"));
                }
            }
            var filter = string.Join(", ", new[] { status, category, location == "" ? "" : $"at \"{location}\"", days > 0 ? $"last {days} days" : "" }.Where(v => v != ""));
            trace.Step("retrieve", name, $"Listed {rows.Count} of {total:N0} incident(s){(filter == "" ? "" : $" matching {filter}")}.", rows);
            return json;
        }
        if (name == "register_overview" && anyRecordInScope)
        {
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Any())
                throw new AgentFailure("Invalid overview tool arguments.");
            var register = await LookupRegisterAsync("", [], officerId, isAdmin, ct);
            trace.Step("retrieve", name, $"Read register totals: {register.Total:N0} incident(s), "
                + string.Join(", ", register.ByStatus.Select(s => $"{s.Value:N0} {s.Key.ToLowerInvariant()}")) + ".");
            return JsonSerializer.Serialize(new { total = register.Total, byStatus = register.ByStatus, byCategory = register.ByCategory }, AgentJson.Options);
        }
        throw new AgentFailure("The agent requested an unsupported tool.");
    }

    internal static List<string> Tokenize(string text)
        => Word().Matches(text.ToLowerInvariant()).Select(m => m.Value)
            .Where(w => w.Length > 2 && !StopWords.Contains(w) && !w.All(char.IsDigit)).ToList();

    private static string Excerpt(string narrative)
    {
        var text = narrative.ReplaceLineEndings(" ").Trim();
        return text.Length <= ExcerptLength ? text : text[..ExcerptLength].TrimEnd() + "…";
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();
}
