using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace SecretSearch.Services;

/// <summary>
/// Безопасный предпросмотр .txt / .docx / .doc без падений UI.
/// </summary>
public static class DocumentPreviewReader
{
    private const int LibreOfficeTimeoutMs = 10_000;

    public readonly record struct PreviewResult(string Text, string? Error);

    public static async Task<PreviewResult> GetPreviewAsync(string filePath, CancellationToken cancellationToken = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return new PreviewResult("", "Файл не найден.");

            var fi = new FileInfo(filePath);
            const long maxPreviewBytes = 220L * 1024 * 1024;
            if (fi.Length == 0)
                return new PreviewResult("(пустой файл)", null);

            if (fi.Length > maxPreviewBytes)
                return new PreviewResult("", "Файл слишком большой для предпросмотра.");

            var ext = Path.GetExtension(filePath).ToLowerInvariant();

            return ext switch
            {
                ".txt" or ".log" or ".csv" or ".xml" or ".json" or ".md" =>
                    WrapText(await ReadTextSafeAsync(filePath, cancellationToken).ConfigureAwait(false)),
                ".docx" or ".docm" or ".dotx" or ".dotm" =>
                    WrapDocx(ReadDocxSafe(filePath)),
                _ => new PreviewResult("", $"Формат не поддерживается для предпросмотра ({ext}).")
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new PreviewResult("", $"Ошибка предпросмотра: {ex.Message}");
        }
    }

    private static PreviewResult WrapText(string t) =>
        t.StartsWith("Ошибка чтения текста:", StringComparison.Ordinal)
            ? new PreviewResult("", t)
            : new PreviewResult(t, null);

    private static PreviewResult WrapDocx(string t) =>
        t.StartsWith("Ошибка чтения DOCX:", StringComparison.Ordinal)
            ? new PreviewResult("", t)
            : new PreviewResult(t, null);

    private static string ReadDocxSafe(string path)
    {
        try
        {
            using var doc = WordprocessingDocument.Open(path, false);
            var body = doc.MainDocumentPart?.Document?.Body;
            if (body == null)
                return "";

            return string.Join("\n", body.Descendants<DocumentFormat.OpenXml.Wordprocessing.Text>().Select(t => t.Text ?? ""));
        }
        catch (Exception ex)
        {
            return $"Ошибка чтения DOCX: {ex.Message}";
        }
    }

    /// <summary>Конвертация .doc → .txt через LibreOffice (headless). Пустая строка = не вышло.</summary>
    public static async Task<string> TryReadDocViaLibreOfficeAsync(string path, CancellationToken cancellationToken = default)
    {
        var soffice = FindLibreOffice();
        if (soffice == null)
            return "";

        var tempDir = Path.Combine(Path.GetTempPath(), "doc_prev_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = soffice,
                Arguments = $"--headless --convert-to txt --outdir \"{tempDir}\" \"{path}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };

            using var proc = Process.Start(psi);
            if (proc == null)
                return "";

            var exited = await Task.Run(() => proc.WaitForExit(LibreOfficeTimeoutMs), cancellationToken)
                .ConfigureAwait(false);

            if (!exited)
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return "";
            }

            var baseName = Path.GetFileNameWithoutExtension(path);
            var txtFiles = Directory.GetFiles(tempDir, "*.txt", SearchOption.TopDirectoryOnly);
            var match = txtFiles.FirstOrDefault(f =>
                string.Equals(Path.GetFileNameWithoutExtension(f), baseName, StringComparison.OrdinalIgnoreCase))
                        ?? txtFiles.FirstOrDefault();

            if (match == null)
                return "";

            return await ReadTextSafeAsync(match, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            return "";
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* ignore */ }
        }
    }

    private static async Task<string> ReadTextSafeAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);

            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return Encoding.UTF8.GetString(bytes.AsSpan(3));

            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
                return Encoding.Unicode.GetString(bytes);

            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
                return Encoding.BigEndianUnicode.GetString(bytes);

            if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0 && bytes[3] == 0)
                return Encoding.UTF32.GetString(bytes);

            return Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex)
        {
            return $"Ошибка чтения текста: {ex.Message}";
        }
    }

    private static string? FindLibreOffice()
    {
        var paths = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LibreOffice", "program", "soffice.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "LibreOffice", "program", "soffice.exe"),
            @"C:\Program Files\LibreOffice\program\soffice.exe",
            @"C:\Program Files (x86)\LibreOffice\program\soffice.exe"
        };

        return paths.Distinct(StringComparer.OrdinalIgnoreCase).FirstOrDefault(File.Exists);
    }
}
