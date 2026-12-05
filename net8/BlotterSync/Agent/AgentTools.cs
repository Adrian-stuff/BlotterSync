using System.Text.Json;
using System.Text.RegularExpressions;
using BlotterSync.Models;
using Microsoft.EntityFrameworkCore;

namespace BlotterSync.Agent;

public sealed record IncidentSource(int RecordId, string TrackingNumber, string Category,
    DateTime IncidentDate, string Location, string Narrative, string Status);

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

        var documents = rows.Select(r => Tokenize($"{r.Category} {r.Location} {r.Narrative}")).ToList();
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

    /// <summary>Lists records within the officer's access by optional status and category. No narratives.</summary>
    public async Task<object[]> ListIncidentsAsync(string status, string category, int limit, int officerId, bool isAdmin, CancellationToken ct)
    {
        var query = db.BlotterRecords.AsNoTracking().Where(r => isAdmin || r.DeskOfficerId == officerId);
        if (status != "") query = query.Where(r => r.Status == status);
        if (category != "") query = query.Where(r => r.Category.Name == category);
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
            if (!root.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("category", out var category) || category.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("limit", out var limitValue) || !limitValue.TryGetInt32(out var limit)
                || root.EnumerateObject().Count() != 3 || status.GetString()!.Length > 40 || category.GetString()!.Length > 100)
                throw new AgentFailure("Invalid list tool arguments.");
            var listed = await ListIncidentsAsync(status.GetString()!, category.GetString()!, limit, officerId, isAdmin, ct);
            var json = JsonSerializer.Serialize(listed[0], AgentJson.Options);
            using (var parsed = JsonDocument.Parse(json))
                foreach (var row in parsed.RootElement.GetProperty("records").EnumerateArray())
                    trace.See(row.GetProperty("recordId").GetInt32(), row.GetProperty("trackingNumber").GetString()!);
            var filter = string.Join(", ", new[] { status.GetString(), category.GetString() }.Where(v => v != ""));
            trace.Step("read", name, $"Model listed incidents{(filter == "" ? "" : $" ({filter})")}.");
            return json;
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
