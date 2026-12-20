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

    public static async Task<string> ExportHtmlAsync(string filePath, PcInspectionReport report, CancellationToken ct = default, string languageCode = "en")
    {
        EnsureParentDir(filePath);
        bool bn = languageCode.StartsWith("bn", StringComparison.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        sb.AppendLine($"<!DOCTYPE html><html lang=\"{(bn ? "bn" : "en")}\"><head><meta charset=\"utf-8\"/><title>{(bn ? "SystemPulse Pro পিসি ইনস্পেকশন রিপোর্ট" : "SystemPulse Pro Inspection Report")}</title>");
        sb.AppendLine("<style>@page{size:A4;margin:14mm;}body{font-family:'Nirmala UI','Segoe UI',sans-serif;max-width:920px;margin:0 auto;color:#111827;line-height:1.45;font-size:12px;}h1{font-size:18px;margin:0 0 4px 0;}h2{font-size:13.5px;margin:14px 0 6px 0;border-bottom:1px solid #d1d5db;padding-bottom:3px;}.meta{color:#374151;font-size:11.5px;margin-bottom:8px;}.verdict{padding:8px 10px;border:1px solid #d1d5db;border-radius:4px;background:#f9fafb;margin:8px 0 12px 0;}table{width:100%;border-collapse:collapse;margin:8px 0 12px 0;page-break-inside:auto;}tr{page-break-inside:avoid;}th,td{border:1px solid #d1d5db;padding:6px 8px;text-align:left;font-size:11.5px;vertical-align:top;}th{background:#f3f4f6;font-weight:600;}.crit{color:#b91c1c;font-weight:700;}.warn{color:#b45309;font-weight:700;}.pass{color:#15803d;font-weight:700;}.footer{font-size:10.5px;color:#4b5563;margin-top:14px;border-top:1px solid #e5e7eb;padding-top:6px;}</style></head><body>");
        sb.AppendLine(bn
            ? $"<h1>SystemPulse Pro v{WebUtility.HtmlEncode(report.AppVersion)} — ব্যবহৃত পিসি ও ল্যাপটপ ইনস্পেকশন রিপোর্ট</h1>"
            : $"<h1>SystemPulse Pro v{WebUtility.HtmlEncode(report.AppVersion)} — Used PC &amp; Laptop Inspection Report</h1>");
        sb.AppendLine(bn
            ? $"<div class=\"meta\"><strong>ইনস্পেকশন আইডি:</strong> {WebUtility.HtmlEncode(report.InspectionId)} · <strong>তারিখ (UTC):</strong> {report.GeneratedUtc:yyyy-MM-dd HH:mm} · <strong>সিস্টেম:</strong> {WebUtility.HtmlEncode(report.SystemIdentitySummary)}</div>"
            : $"<div class=\"meta\"><strong>Inspection ID:</strong> {WebUtility.HtmlEncode(report.InspectionId)} · <strong>Date (UTC):</strong> {report.GeneratedUtc:yyyy-MM-dd HH:mm} · <strong>System:</strong> {WebUtility.HtmlEncode(report.SystemIdentitySummary)}</div>");
        string verdictLabel = bn ? "সামগ্রিক ফলাফল" : "Overall Verdict";
        string coverageLine = bn
            ? $"সম্পন্ন: {report.ChecksCompleted} · অনুপলব্ধ: {report.ChecksUnavailable} · ম্যানুয়াল নিশ্চিতকরণ বাকি: {report.ChecksRequiringManualConfirmation}"
            : $"Completed: {report.ChecksCompleted} · Unavailable: {report.ChecksUnavailable} · Manual Pending: {report.ChecksRequiringManualConfirmation}";
        sb.AppendLine($"<div class=\"verdict\"><strong>{verdictLabel}: {report.OverallStatus.ToString().ToUpperInvariant()}</strong> — {WebUtility.HtmlEncode(report.OverallSummary)}<br/><span>{coverageLine}</span></div>");

        if (report.CriticalProblems.Count > 0)
        {
            sb.AppendLine($"<h2>{(bn ? "গুরুতর সমস্যা" : "Critical Problems")}</h2><ul>");
            foreach (var cp in report.CriticalProblems)
                sb.AppendLine($"<li class=\"crit\">{WebUtility.HtmlEncode(cp)}</li>");
            sb.AppendLine("</ul>");
        }

        sb.AppendLine($"<h2>{(bn ? "কম্পোনেন্ট ইনস্পেকশন ফলাফল" : "Component Inspection Results")}</h2>");
        sb.AppendLine(bn
            ? "<table><thead><tr><th>বিভাগ</th><th>কম্পোনেন্ট</th><th>অবস্থা</th><th>সারাংশ</th><th>পরামর্শ</th></tr></thead><tbody>"
            : "<table><thead><tr><th>Category</th><th>Component</th><th>Status</th><th>Summary</th><th>Recommendation</th></tr></thead><tbody>");
        foreach (var c in report.Components)
        {
            string cls = c.Status == InspectionComponentStatus.Critical ? "crit" : (c.Status == InspectionComponentStatus.Warning ? "warn" : (c.Status == InspectionComponentStatus.Pass ? "pass" : ""));
            sb.AppendLine($"<tr><td>{WebUtility.HtmlEncode(c.Category)}</td><td>{WebUtility.HtmlEncode(c.ComponentName)}</td><td class=\"{cls}\">{c.Status}</td><td>{WebUtility.HtmlEncode(c.Summary)}</td><td>{WebUtility.HtmlEncode(c.Recommendation)}</td></tr>");
        }
        sb.AppendLine("</tbody></table>");

        if (report.RecommendedNextActions.Count > 0)
        {
            sb.AppendLine($"<h2>{(bn ? "প্রস্তাবিত পরবর্তী পদক্ষেপ" : "Recommended Next Actions")}</h2><ul>");
            foreach (var a in report.RecommendedNextActions)
                sb.AppendLine($"<li>{WebUtility.HtmlEncode(a)}</li>");
            sb.AppendLine("</ul>");
        }

        sb.AppendLine($"<h2>{(bn ? "সীমাবদ্ধতা ও গোপনীয়তা তথ্য" : "Disclosures &amp; Privacy")}</h2><ul>");
        foreach (var cav in report.Caveats)
            sb.AppendLine($"<li>{WebUtility.HtmlEncode(cav)}</li>");
        if (bn)
            sb.AppendLine("<li>গোপনীয়তা সুরক্ষা: সিরিয়াল নম্বর, কম্পিউটারের নাম ও ব্যক্তিগত ফাইল পাথ ডিফল্টভাবে গোপন রাখা হয়েছে।</li>");
        sb.AppendLine("</ul>");

        sb.AppendLine($"<div class=\"footer\">{WebUtility.HtmlEncode(AppIdentity.DeveloperDescription)} · {WebUtility.HtmlEncode(AppIdentity.Copyright)}</div></body></html>");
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
