using System.Diagnostics;
using System.IO;
using SystemPulsePro.Core.Export;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.App.Services;

/// <summary>
/// Exports Unicode A4 PDF inspection reports (supporting full Bengali complex-script shaping via Nirmala UI + DirectWrite/HarfBuzz)
/// using the pre-installed Windows Edge headless PDF printer when available, falling back cleanly to the pure MIT PDF 1.4 writer.
/// Zero external copyleft/commercial NuGet dependencies; 100% offline.
/// </summary>
public static class UnicodeInspectionPdfExporter
{
    public static async Task<(string FilePath, bool UsedUnicodeShapedEngine)> ExportA4PdfAsync(
        string pdfPath,
        PcInspectionReport report,
        string languageCode = "en",
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        string? dir = Path.GetDirectoryName(pdfPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

        string? edgePath = FindEdgeExecutable();
        if (!string.IsNullOrWhiteSpace(edgePath))
        {
            string tempHtml = Path.Combine(Path.GetTempPath(), $"sp_insp_{Guid.NewGuid():N}.html");
            string tempUserData = Path.Combine(Path.GetTempPath(), $"sp_edge_{Guid.NewGuid():N}");
            try
            {
                await InspectionPdfReportWriter.ExportHtmlAsync(tempHtml, report, ct, languageCode).ConfigureAwait(false);
                var uri = new Uri(tempHtml).AbsoluteUri;
                var psi = new ProcessStartInfo
                {
                    FileName = edgePath,
                    Arguments = $"--headless=new --disable-gpu --no-pdf-header-footer --user-data-dir=\"{tempUserData}\" --print-to-pdf=\"{pdfPath}\" \"{uri}\"",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };

                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeoutCts.CancelAfter(TimeSpan.FromSeconds(25));
                    try { await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false); }
                    catch { try { proc.Kill(entireProcessTree: true); } catch { } }

                    if (File.Exists(pdfPath) && new FileInfo(pdfPath).Length > 1024)
                        return (pdfPath, true);
                }
            }
            catch
            {
                // Fall back to pure native MIT PDF 1.4 writer below
            }
            finally
            {
                try { if (File.Exists(tempHtml)) File.Delete(tempHtml); } catch { }
                try { if (Directory.Exists(tempUserData)) Directory.Delete(tempUserData, recursive: true); } catch { }
            }
        }

        await InspectionPdfReportWriter.ExportPdfAsync(pdfPath, report, ct).ConfigureAwait(false);
        return (pdfPath, false);
    }

    public static string? FindEdgeExecutable()
    {
        string[] candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Edge\Application\msedge.exe")
        ];
        return candidates.FirstOrDefault(File.Exists);
    }
}
