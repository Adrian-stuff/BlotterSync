using System.Globalization;
using System.Text;

namespace BlotterSync.Reporting;

// A single A4 draft page with fixed labels and numeric statistics. No record text enters the PDF.
internal static class MonthlyIncidentPdf
{
    internal static byte[] Render(DateOnly month, int[] dailyCounts, int[]? mappedCounts = null)
    {
        var page = new StringBuilder();
        void Label(string value, int x, int y, int size = 10, bool bold = false)
        {
            var font = bold ? "F2" : "F1";
            var escaped = value.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
            page.Append(CultureInfo.InvariantCulture, $"BT /{font} {size} Tf {x} {y} Td ({escaped}) Tj ET\n");
        }

        void Rule(int y) => page.Append(CultureInfo.InvariantCulture, $"0.72 G 0.4 w 48 {y} m 547 {y} l S\n");
        string Count(int count) => count.ToString(CultureInfo.InvariantCulture);

        Label("BARANGAY MALANDAY", 48, 790, 11, true);
        Label("DRAFT FORMAT", 471, 790, 10, true);
        Label("Monthly incident statistics", 48, 757, 25, true);
        Label(month.ToString("MMMM yyyy", CultureInfo.InvariantCulture) + "  |  Asia/Manila", 48, 733, 11);
        Rule(718);
        Label(mappedCounts is null ? "Total verified incidents" : "Total incidents", 48, 691, 14, true);
        Label(Count(dailyCounts.Sum()), mappedCounts is null ? 470 : 292, 689, 18, true);
        if (mappedCounts is null)
            Label("Coverage: verified, unarchived blotters by local incident date.", 48, 669);
        else
        {
            Label("Mapped", 370, 691, 14, true);
            Label(Count(mappedCounts.Sum()), 470, 689, 18, true);
            Label("Source: Supabase PostGIS. Mapped counts include incidents with linked locations.", 48, 669);
        }
        if (dailyCounts.All(count => count == 0))
            Label(mappedCounts is null ? "No verified incidents for this month." : "No incidents for this month.", 48, 651);

        Label("Incident date", 48, 624, 10, true);
        var incidentsColumn = mappedCounts is null ? 470 : 292;
        Label("Incidents", incidentsColumn, 624, 10, true);
        if (mappedCounts is not null) Label("Mapped incidents", 470, 624, 10, true);
        Rule(615);
        for (var day = 0; day < dailyCounts.Length; day++)
        {
            var y = 600 - day * 16;
            Label(month.AddDays(day).ToString("dd MMM yyyy", CultureInfo.InvariantCulture), 48, y);
            Label(Count(dailyCounts[day]), incidentsColumn, y);
            if (mappedCounts is not null) Label(Count(mappedCounts[day]), 470, y);
        }
        Rule(81);
        Label("BlotterSync  |  Administrative use", 48, 61, 9);
        Label("Page 1 of 1", 495, 61, 9);

        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R /F2 5 0 R >> >> /Contents 6 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>",
            FormattableString.Invariant($"<< /Length {page.Length} >>\nstream\n{page}endstream")
        };
        // Content is ASCII, so string positions are also byte positions for the cross-reference table.
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        foreach (var body in objects)
        {
            offsets.Add(pdf.Length);
            pdf.Append(CultureInfo.InvariantCulture, $"{offsets.Count} 0 obj\n{body}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        pdf.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
