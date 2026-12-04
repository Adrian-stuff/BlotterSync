using System.Text.RegularExpressions;

namespace BlotterSync.PublicAnalytics;

internal sealed record AnalyticsArea(string Id, string Label, double South, double West, double North, double East);
internal sealed record AnalyticsWindow(string Id, string Label, DateTimeOffset StartsAt, DateTimeOffset EndsAt);
internal sealed record PublicAnalyticsPolicy(bool Demo, int MinimumCount, AnalyticsArea[] Areas, AnalyticsWindow[] Periods)
{
    private const int MinimumPrivacyThreshold = 5;
    private static readonly Regex Identifier = new(@"\A[a-z0-9][a-z0-9-]{0,39}\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public bool Enabled => Areas.Length > 0 && Periods.Length > 0;

    public static PublicAnalyticsPolicy Load(IConfiguration configuration, bool demo)
    {
        if (demo)
        {
            return new PublicAnalyticsPolicy(true, MinimumPrivacyThreshold,
                [
                    new("demo-north", "Demo North", 14.715, 120.965, 14.724, 120.978),
                    new("demo-south", "Demo South", 14.706, 120.965, 14.715, 120.978)
                ],
                [
                    new("demo-july", "July 2026", new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero)),
                    new("demo-august", "August 2026", new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero)),
                    new("demo-september", "September 2026", new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero))
                ]);
        }

        var unavailable = new PublicAnalyticsPolicy(false, MinimumPrivacyThreshold, [], []);
        var section = configuration.GetSection("PublicAnalytics");
        if (!bool.TryParse(section["PolicyApproved"], out var approved) || !approved) return unavailable;

        try
        {
            var minimum = section.GetValue<int>("MinimumCount");
            var areas = section.GetSection("Areas").Get<AnalyticsArea[]>() ?? [];
            var periods = section.GetSection("Periods").Get<AnalyticsWindow[]>() ?? [];
            if (minimum < MinimumPrivacyThreshold || areas.Length is < 1 or > 12 ||
                periods.Length is < 1 or > 24 || !ValidAreas(areas) || !ValidPeriods(periods))
            {
                return unavailable;
            }

            return new PublicAnalyticsPolicy(false, minimum, areas.OrderBy(a => a.Id, StringComparer.Ordinal).ToArray(),
                periods.OrderBy(p => p.StartsAt).ToArray());
        }
        catch (InvalidOperationException)
        {
            return unavailable;
        }
    }

    private static bool ValidAreas(AnalyticsArea[] areas) =>
        areas.Select(a => a.Id).Distinct(StringComparer.Ordinal).Count() == areas.Length &&
        areas.All(a => ValidName(a.Id, a.Label) &&
            a.South is >= -90 and < 90 && a.North > a.South && a.North <= 90 &&
            a.West is >= -180 and < 180 && a.East > a.West && a.East <= 180 &&
            !areas.Any(b => b.Id != a.Id && a.South < b.North && b.South < a.North && a.West < b.East && b.West < a.East));

    private static bool ValidPeriods(AnalyticsWindow[] periods) =>
        periods.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() == periods.Length &&
        periods.All(p => ValidName(p.Id, p.Label) && p.StartsAt < p.EndsAt &&
            !periods.Any(other => other.Id != p.Id && p.StartsAt < other.EndsAt && other.StartsAt < p.EndsAt));

    private static bool ValidName(string id, string label) =>
        !string.IsNullOrWhiteSpace(id) && Identifier.IsMatch(id) &&
        !string.IsNullOrWhiteSpace(label) && label.Length <= 80;
}
