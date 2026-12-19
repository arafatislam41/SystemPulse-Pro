using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Export;

/// <summary>
/// Pure native MIT-licensed A4 PDF 1.4, HTML, JSON, and CSV exporter for Used PC &amp; Laptop Inspection reports.
/// Zero external copyleft/commercial PDF libraries. Privacy redaction enabled by default.
/// </summary>
public static class InspectionPdfReportWriter
{
    private const int PageWidthPt = 595;  // A4 width
    private const int PageHeightPt = 842; // A4 height

    public static async Task<string> ExportPdfAsync(string filePath, PcInspectionReport report, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        EnsureParentDir(filePath);
        byte[] pdfBytes = BuildA4PdfBytes(report);
        await File.WriteAllBytesAsync(filePath, pdfBytes, ct).ConfigureAwait(false);
        return filePath;
    }

    public static byte[] BuildA4PdfBytes(PcInspectionReport report)
    {
        var lines = BuildReportLines(report);
        var pages = PaginateLines(lines, linesPerPage: 48);

        // PDF objects:
        // 1: Catalog, 2: Pages, 3: Font Helvetica, 4: Font Helvetica-Bold
        // For each page i: (5 + 2*i) = Page, (6 + 2*i) = Content stream
        var objects = new List<byte[]>();

        var pageObjNums = new List<int>();
        for (int i = 0; i < pages.Count; i++)
            pageObjNums.Add(5 + (2 * i));

        string kidsRef = string.Join(" ", pageObjNums.Select(n => $"{n} 0 R"));
        objects.Add(Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"));
        objects.Add(Encoding.ASCII.GetBytes($"<< /Type /Pages /Kids [{kidsRef}] /Count {pages.Count} >>"));
        objects.Add(Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"));
        objects.Add(Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>"));

        for (int p = 0; p < pages.Count; p++)
        {
            int contentObjNum = 6 + (2 * p);
            objects.Add(Encoding.ASCII.GetBytes(
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {PageWidthPt} {PageHeightPt}] " +
                $"/Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {contentObjNum} 0 R >>"));

            string streamText = BuildPageContentStream(pages[p], p + 1, pages.Count, report);
            byte[] streamBytes = Encoding.ASCII.GetBytes(streamText);
            var header = Encoding.ASCII.GetBytes($"<< /Length {streamBytes.Length} >>\nstream\n");
            var footer = Encoding.ASCII.GetBytes("\nendstream");
            var combined = new byte[header.Length + streamBytes.Length + footer.Length];
            Buffer.BlockCopy(header, 0, combined, 0, header.Length);
            Buffer.BlockCopy(streamBytes, 0, combined, header.Length, streamBytes.Length);
            Buffer.BlockCopy(footer, 0, combined, header.Length + streamBytes.Length, footer.Length);
            objects.Add(combined);
        }

        using var ms = new MemoryStream();
        void WriteAscii(string s)
        {
            var b = Encoding.ASCII.GetBytes(s);
            ms.Write(b, 0, b.Length);
        }

        WriteAscii("%PDF-1.4\n%\xE2\xE3\xCF\xD3\n");
        var offsets = new List<long> { 0 };
        for (int i = 0; i < objects.Count; i++)
        {
            offsets.Add(ms.Position);
            WriteAscii($"{i + 1} 0 obj\n");
            ms.Write(objects[i], 0, objects[i].Length);
            WriteAscii("\nendobj\n");
        }

        long xrefPos = ms.Position;
        WriteAscii($"xref\n0 {objects.Count + 1}\n");
        WriteAscii("0000000000 65535 f \n");
        for (int i = 1; i <= objects.Count; i++)
            WriteAscii($"{offsets[i]:D10} 00000 n \n");

        WriteAscii($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        return ms.ToArray();
    }

    public static async Task<string> ExportHtmlAsync(string filePath, PcInspectionReport report, CancellationToken ct = default)
    {
        EnsureParentDir(filePath);
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"/><title>SystemPulse Pro Inspection Report</title>");
        sb.AppendLine("<style>body{font-family:'Segoe UI',sans-serif;max-width:920px;margin:24px auto;color:#111827;line-height:1.5;}h1{margin-bottom:4px;}table{width:100%;border-collapse:collapse;margin:14px 0;}th,td{border:1px solid #d1d5db;padding:8px;text-align:left;font-size:13px;}th{background:#f3f4f6;}.crit{color:#b91c1c;font-weight:700;}.warn{color:#b45309;font-weight:700;}.pass{color:#15803d;font-weight:700;}</style></head><body>");
        sb.AppendLine($"<h1>SystemPulse Pro v{WebUtility.HtmlEncode(report.AppVersion)} — PC Inspection Report</h1>");
        sb.AppendLine($"<p><strong>ID:</strong> {WebUtility.HtmlEncode(report.InspectionId)} · <strong>Date (UTC):</strong> {report.GeneratedUtc:yyyy-MM-dd HH:mm} · <strong>Overall Status:</strong> {report.OverallStatus}</p>");
        sb.AppendLine($"<p>{WebUtility.HtmlEncode(report.OverallSummary)}</p>");
        sb.AppendLine("<table><thead><tr><th>Category</th><th>Component</th><th>Status</th><th>Summary</th></tr></thead><tbody>");
        foreach (var c in report.Components)
        {
            string cls = c.Status == InspectionComponentStatus.Critical ? "crit" : (c.Status == InspectionComponentStatus.Warning ? "warn" : (c.Status == InspectionComponentStatus.Pass ? "pass" : ""));
            sb.AppendLine($"<tr><td>{WebUtility.HtmlEncode(c.Category)}</td><td>{WebUtility.HtmlEncode(c.ComponentName)}</td><td class=\"{cls}\">{c.Status}</td><td>{WebUtility.HtmlEncode(c.Summary)}</td></tr>");
        }
        sb.AppendLine("</tbody></table>");
        sb.AppendLine($"<p style=\"font-size:11px;color:#6b7280;\">{WebUtility.HtmlEncode(AppIdentity.DeveloperDescription)} · {WebUtility.HtmlEncode(AppIdentity.Copyright)}</p></body></html>");
        await File.WriteAllTextAsync(filePath, sb.ToString(), Encoding.UTF8, ct).ConfigureAwait(false);
        return filePath;
    }

    public static async Task<string> ExportJsonAsync(string filePath, PcInspectionReport report, CancellationToken ct = default)
    {
        EnsureParentDir(filePath);
        string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(filePath, json, Encoding.UTF8, ct).ConfigureAwait(false);
        return filePath;
    }

    public static async Task<string> ExportCsvAsync(string filePath, PcInspectionReport report, CancellationToken ct = default)
    {
        EnsureParentDir(filePath);
        var sb = new StringBuilder();
        sb.AppendLine("Category,Component,Status,Summary,Recommendation");
        foreach (var c in report.Components)
        {
            sb.AppendLine($"{SafeCsv(c.Category)},{SafeCsv(c.ComponentName)},{SafeCsv(c.Status.ToString())},{SafeCsv(c.Summary)},{SafeCsv(c.Recommendation)}");
        }
        await File.WriteAllTextAsync(filePath, sb.ToString(), Encoding.UTF8, ct).ConfigureAwait(false);
        return filePath;
    }

    private static List<(bool Bold, string Text)> BuildReportLines(PcInspectionReport r)
    {
        var list = new List<(bool Bold, string Text)>
        {
            (true, $"SYSTEMPULSE PRO v{r.AppVersion} - USED PC & LAPTOP INSPECTION REPORT"),
            (false, $"Inspection ID: {r.InspectionId}   |   UTC: {r.GeneratedUtc:yyyy-MM-dd HH:mm}   |   Mode: {r.Mode}"),
            (false, $"System: {r.SystemIdentitySummary}"),
            (true, $"OVERALL VERDICT: {r.OverallStatus.ToString().ToUpperInvariant()}"),
            (false, r.OverallSummary),
            (false, $"Coverage: {r.ChecksCompleted} Completed | {r.ChecksUnavailable} Unavailable | {r.ChecksRequiringManualConfirmation} Manual Pending"),
            (false, new string('-', 88))
        };

        if (r.CriticalProblems.Count > 0)
        {
            list.Add((true, "CRITICAL PROBLEMS"));
            foreach (var cp in r.CriticalProblems)
                list.Add((false, $"  * {cp}"));
            list.Add((false, ""));
        }

        list.Add((true, "COMPONENT INSPECTION RESULTS"));
        foreach (var c in r.Components)
        {
            list.Add((true, $"[{c.Status.ToString().ToUpperInvariant()}] {c.Category} - {c.ComponentName}"));
            list.Add((false, $"    {c.Summary}"));
            foreach (var d in c.Details.Take(5))
                list.Add((false, $"    - {d.Property}: {d.Value}"));
        }

        list.Add((false, new string('-', 88)));
        list.Add((true, "RECOMMENDED NEXT ACTIONS"));
        foreach (var a in r.RecommendedNextActions)
            list.Add((false, $"  * {a}"));

        list.Add((true, "DISCLOSURES & LIMITATIONS"));
        foreach (var cav in r.Caveats)
            list.Add((false, $"  * {cav}"));

        list.Add((false, $"{AppIdentity.DeveloperDescription} | {AppIdentity.Copyright}"));
        return list;
    }

    private static List<List<(bool Bold, string Text)>> PaginateLines(List<(bool Bold, string Text)> lines, int linesPerPage)
    {
        var wrapped = new List<(bool Bold, string Text)>();
        foreach (var (bold, text) in lines)
        {
            string clean = SanitizePdfAscii(text);
            if (clean.Length <= 92)
            {
                wrapped.Add((bold, clean));
            }
            else
            {
                for (int i = 0; i < clean.Length; i += 92)
                    wrapped.Add((bold, clean.Substring(i, Math.Min(92, clean.Length - i))));
            }
        }

        var pages = new List<List<(bool Bold, string Text)>>();
        for (int i = 0; i < wrapped.Count; i += linesPerPage)
            pages.Add(wrapped.GetRange(i, Math.Min(linesPerPage, wrapped.Count - i)));

        if (pages.Count == 0)
            pages.Add([(true, "SystemPulse Pro Inspection Report")]);
        return pages;
    }

    private static string BuildPageContentStream(List<(bool Bold, string Text)> pageLines, int pageNum, int totalPages, PcInspectionReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine("BT");
        int y = 795;
        foreach (var (bold, text) in pageLines)
        {
            sb.AppendLine(bold ? "/F2 10 Tf" : "/F1 9 Tf");
            sb.AppendLine($"42 {y} Td ({EscapePdfString(text)}) Tj");
            sb.AppendLine($"-42 {-y} Td");
            y -= 15;
        }
        sb.AppendLine("/F1 8 Tf");
        sb.AppendLine($"42 28 Td ({EscapePdfString($"SystemPulse Pro v{r.AppVersion} | Inspection {r.InspectionId} | Page {pageNum}/{totalPages} | Privacy-Redacted: {r.PrivacyApplied.HideSerialNumbers}")}) Tj");
        sb.AppendLine("ET");
        return sb.ToString();
    }

    private static string SanitizePdfAscii(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        var sb = new StringBuilder(input.Length);
        foreach (char ch in input)
        {
            if (ch >= 32 && ch <= 126) sb.Append(ch);
            else if (ch == '°') sb.Append(" deg");
            else if (ch == '·' || ch == '•') sb.Append(" - ");
            else if (ch == '—' || ch == '–') sb.Append('-');
            else if (ch == '©') sb.Append("(c)");
            else sb.Append(' ');
        }
        return sb.ToString();
    }

    private static string EscapePdfString(string s) =>
        s.Replace("\\", "\\\\", StringComparison.Ordinal)
         .Replace("(", "\\(", StringComparison.Ordinal)
         .Replace(")", "\\)", StringComparison.Ordinal);

    private static string SafeCsv(string? value)
    {
        string v = value ?? string.Empty;
        if (v.Length > 0 && (v[0] == '=' || v[0] == '+' || v[0] == '-' || v[0] == '@' || v[0] == '\t' || v[0] == '\r'))
            v = "'" + v;
        return "\"" + v.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static void EnsureParentDir(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
    }
}
