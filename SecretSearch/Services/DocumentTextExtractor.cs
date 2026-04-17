using System.Collections;
using System.Linq;
using System.IO;
using System.IO.Compression;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using DocumentFormat.OpenXml.Packaging;
using NPOI.SS.UserModel;
using SecretSearch.Models;
using SharpCompress.Archives;
using UglyToad.PdfPig;

namespace SecretSearch.Services;

public static class DocumentTextExtractor
{
    private const long MaxBytes = 220 * 1024 * 1024;

    private static readonly FileShare ShareRead = FileShare.ReadWrite | FileShare.Delete;

    // Word COM часто "тормозит/ломается" в многопоточной обработке.
    // Делаем один STA-поток и обслуживаем запросы из очереди.
    private sealed class WordComJob
    {
        public required string Path { get; init; }
        public required TaskCompletionSource<WordComResult> Tcs { get; init; }
    }

    private sealed class WordComResult
    {
        public bool Ok { get; init; }
        public string FullText { get; init; } = "";
        public string TopText { get; init; } = "";
        public string? Error { get; init; }
    }

    private static readonly BlockingCollection<WordComJob> WordComQueueTop = new(new ConcurrentQueue<WordComJob>());
    private static readonly Thread WordComStaThread;

    static DocumentTextExtractor()
    {
        WordComStaThread = new Thread(WordComWorker)
        {
            IsBackground = true
        };
        WordComStaThread.SetApartmentState(ApartmentState.STA);
        WordComStaThread.Start();
    }

    private static void WordComWorker()
    {
        dynamic? wordApp = null;
        try
        {
            var wordType = Type.GetTypeFromProgID("Word.Application");
            if (wordType != null)
            {
                wordApp = Activator.CreateInstance(wordType);
                if (wordApp != null)
                {
                    wordApp.Visible = false;
                    wordApp.DisplayAlerts = 0;
                }
            }
        }
        catch
        {
            wordApp = null;
        }

        foreach (var job in WordComQueueTop.GetConsumingEnumerable())
        {
            WordComResult result;
            try
            {
                if (wordApp == null)
                {
                    result = new WordComResult
                    {
                        Ok = false,
                        Error = "Word.Application недоступен (Word не установлен или COM не инициализировался)."
                    };
                }
                else
                {
                    var ok = TryExtractDocViaWordCom_Sta_Top(
                        job.Path,
                        wordApp,
                        out string full,
                        out string top,
                        out string? err);
                    result = new WordComResult
                    {
                        Ok = ok,
                        FullText = full,
                        TopText = top,
                        Error = err
                    };
                }
            }
            catch (Exception ex)
            {
                result = new WordComResult { Ok = false, Error = ex.Message };
            }

            job.Tcs.TrySetResult(result);
        }
    }

    private static bool TryExtractDocViaWordCom_Sta_Top(string path, dynamic wordApp, out string fullText, out string topRegionText, out string? error)
    {
        fullText = "";
        topRegionText = "";
        error = null;

        dynamic? doc = null;
        try
        {
            object fileName = path;
            doc = wordApp.Documents.Open(ref fileName, ReadOnly: true, Visible: false);
            fullText = ExtractPlainTextFromOpenWordDocument(doc, out error);
            if (string.IsNullOrWhiteSpace(fullText))
                return false;
            topRegionText = GetTopSlice(fullText);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            if (doc != null)
            {
                try { doc.Close(false); } catch { /* ignore */ }
                try { Marshal.FinalReleaseComObject(doc); } catch { /* ignore */ }
            }
        }
    }

    /// <summary>
    /// Максимально полный текст из открытого Word-документа (как в сторонних «просмотрщиках» на базе Word).
    /// </summary>
    private static string ExtractPlainTextFromOpenWordDocument(dynamic doc, out string? lastError)
    {
        lastError = null;

        static string NormalizeFromWord(string raw)
        {
            var t = raw.Replace("\r\n", "\n").Replace("\r", "\n");
            return NormalizeWordText(t);
        }

        // 1) Main text story (часто совпадает с Content.Text, но надёжнее через StoryRanges / WholeStory).
        try
        {
            if (doc.StoryRanges is IEnumerable stories)
            {
                foreach (var o in stories)
                {
                    if (o == null) continue;
                    try
                    {
                        dynamic story = o;
                        var st = story.StoryType;
                        if (st is int wt && wt == 1) // wdMainTextStory
                        {
                            dynamic r = story;
                            try { r.WholeStory(); } catch { /* ignore */ }
                            var txt = r.Text as string;
                            if (!string.IsNullOrWhiteSpace(txt))
                            {
                                var n = NormalizeFromWord(txt);
                                if (n.Length > 0)
                                    return n;
                            }
                        }
                    }
                    catch
                    {
                        // следующий story
                    }
                }
            }
        }
        catch (Exception ex)
        {
            lastError = ex.Message;
        }

        // 2) Content + WholeStory
        try
        {
            dynamic range = doc.Content;
            try { range.WholeStory(); } catch { /* ignore */ }
            var t2 = range.Text as string ?? "";
            if (!string.IsNullOrWhiteSpace(t2))
            {
                var n2 = NormalizeFromWord(t2);
                if (n2.Length > 0)
                    return n2;
            }
        }
        catch (Exception ex)
        {
            lastError = ex.Message;
        }

        // 3) Явный диапазон 0 .. Characters.Count
        try
        {
            var end = (int)doc.Characters.Count;
            object s = 0;
            object e = end;
            dynamic rng = doc.Range(ref s, ref e);
            var t3 = rng.Text as string ?? "";
            if (!string.IsNullOrWhiteSpace(t3))
            {
                var n3 = NormalizeFromWord(t3);
                if (n3.Length > 0)
                    return n3;
            }
        }
        catch (Exception ex)
        {
            lastError = ex.Message;
        }

        // 4) Сохранение во временный Unicode-текст (лучше для «кривой» кириллицы в старых .doc)
        var tmp = Path.Combine(Path.GetTempPath(), "SecretSearch_word_" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            object fn = tmp;
            // wdFormatUnicodeText = 7
            doc.SaveAs2(ref fn, 7);
            var rawBytes = File.ReadAllBytes(tmp);
            string read;
            if (rawBytes.Length >= 2 && rawBytes[0] == 0xFF && rawBytes[1] == 0xFE)
                read = Encoding.Unicode.GetString(rawBytes, 2, rawBytes.Length - 2);
            else
                read = Encoding.UTF8.GetString(rawBytes);
            var n4 = NormalizeFromWord(read.Replace("\r\n", "\n").Replace("\r", "\n"));
            if (n4.Length > 0)
                return n4;
        }
        catch (Exception ex)
        {
            lastError = ex.Message;
        }
        finally
        {
            try { File.Delete(tmp); } catch { /* ignore */ }
        }

        // 5) Последний шанс — Content.Text
        try
        {
            var t5 = doc.Content?.Text as string ?? "";
            var n5 = NormalizeFromWord(t5.Replace("\r\n", "\n").Replace("\r", "\n"));
            if (n5.Length > 0)
                return n5;
        }
        catch (Exception ex)
        {
            lastError = ex.Message;
        }

        return "";
    }

    public static bool TryExtract(string path, out string fullText, out string topRegionText, out string? error)
    {
        fullText = "";
        topRegionText = "";
        error = null;

        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length > MaxBytes)
                return false;

            var ext = fi.Extension.ToLowerInvariant();
            return ext switch
            {
                ".pdf" => TryPdf(path, out fullText, out topRegionText, out error),
                ".doc" => TryDoc(path, out fullText, out topRegionText, out error),
                ".docx" or ".docm" or ".dotx" or ".dotm" => TryDocx(path, out fullText, out topRegionText, out error),
                ".xls" or ".xlsx" or ".xlsm" or ".xlsb" or ".xltx" or ".xltm" or ".xlt" => TryExcel(path, ext, out fullText, out topRegionText, out error),
                ".rtf" => TryRtf(path, out fullText, out topRegionText, out error),
                _ => false
            };
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool TryPdf(string path, out string fullText, out string topRegionText, out string? error)
    {
        fullText = "";
        topRegionText = "";
        error = null;
        try
        {
            using var doc = PdfDocument.Open(path);
            var sb = new StringBuilder();
            var pageIndex = 1;
            foreach (var page in doc.GetPages())
            {
                var t = page.Text;
                if (pageIndex == 1)
                {
                    topRegionText = t;
                }
                if (pageIndex > 1)
                    sb.AppendLine().AppendLine($"--- Страница {pageIndex} ---");
                sb.AppendLine(t);
                pageIndex++;
            }
            fullText = sb.ToString();
            if (string.IsNullOrWhiteSpace(fullText))
                return false;

            // PdfPig иногда отдаёт «кашу»; не подменяем бинарник PDF декодированием как текстом (это даёт иероглифы).
            if (LooksLikeGarbageText(fullText))
            {
                error = "Текст из PDF извлечён некорректно (шифрование, нетипичные шрифты или повреждённый файл). Откройте документ во внешней программе.";
                fullText = "";
                topRegionText = "";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Поиск по PDF без сборки всего текста: постранично, с ранним выходом когда все слова уже найдены.
    /// </summary>
    private static bool TryMatchKeywordsInPdfDocument(
        PdfDocument doc,
        IReadOnlyList<string> keywords,
        out List<string> matched,
        out bool matchInTopRegion,
        out string? error)
    {
        matched = new List<string>();
        matchInTopRegion = false;
        error = null;

        if (keywords.Count == 0)
            return false;

        var need = new HashSet<string>(
            keywords.Where(static k => !string.IsNullOrWhiteSpace(k)).Select(static k => k.Trim()),
            StringComparer.OrdinalIgnoreCase);
        if (need.Count == 0)
            return false;

        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var topAcc = new StringBuilder();
        const int topAccCap = 16_000;
        var topChars = 0;

        try
        {
            foreach (var page in doc.GetPages())
            {
                var t = page.Text ?? "";
                foreach (var key in need)
                {
                    if (found.Contains(key))
                        continue;
                    if (t.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
                        found.Add(key);
                }

                if (topChars < topAccCap && t.Length > 0)
                {
                    var n = Math.Min(t.Length, topAccCap - topChars);
                    topAcc.Append(t, 0, n);
                    topChars += n;
                }

                if (found.Count == need.Count)
                    break;
            }

            if (found.Count == 0)
                return false;

            var seenOut = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kw in keywords)
            {
                if (string.IsNullOrWhiteSpace(kw))
                    continue;
                var key = kw.Trim();
                if (!found.Contains(key) || !seenOut.Add(key))
                    continue;
                matched.Add(key);
            }

            if (matched.Count == 0)
                return false;

            var sample = topAcc.ToString();
            if (sample.Length > 400 && LooksLikeGarbageText(sample))
            {
                error = "Текст из PDF извлечён некорректно.";
                matched = new List<string>();
                return false;
            }

            matchInTopRegion = sample.Length > 0 &&
                               FindMatchedKeywordsInText(GetTopSlice(sample), keywords).Count > 0;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool TryDoc(string path, out string fullText, out string topRegionText, out string? error)
    {
        fullText = "";
        topRegionText = "";
        error = null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, ShareRead);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            var bytes = ms.ToArray();

            // Быстрый вариант.
            var heuristic = ExtractLegacyDocText(bytes);

            // Если эвристика выглядит как “иероглифы”, пробуем извлечение через Word (медленнее, но точнее).
            if (LooksLikeGarbageText(heuristic))
            {
                var ok = TryExtractDocViaWordCom(path, out var comFull, out var comTop, out var comErr);
                if (ok && !string.IsNullOrWhiteSpace(comFull))
                {
                    fullText = comFull;
                    topRegionText = comTop;
                    return fullText.Length > 32;
                }

                // Если COM не сработал — возвращаем эвристику, но ошибку не поднимаем.
                error = comErr;
            }

            fullText = heuristic;
            fullText = fullText.Replace('\0', ' ');
            topRegionText = GetTopSlice(fullText);
            return fullText.Length > 32;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Старый .doc — бинарный OLE; без отдельной DLL HWPF извлекаем печатные UTF‑16LE и ANSI фрагменты.
    /// </summary>
    private static string ExtractLegacyDocText(byte[] bytes)
    {
        var u16 = ExtractUtf16LeReadable(bytes);

        // .doc (OLE) часто содержит текст в разных “слоях”. Иногда нормальнее декодируется
        // не только как UTF-16LE, но и как Windows-1251/866 (зависит от файла/локали).
        var cp1251 = TryDecodeBytes(bytes, 1251);
        var cp866 = TryDecodeBytes(bytes, 866);

        var pick = BestByQuality(u16, cp1251, cp866);

        while (pick.Contains("  "))
            pick = pick.Replace("  ", " ");
        return pick;
    }

    private static string ExtractUtf16LeReadable(byte[] bytes)
    {
        var sb = new StringBuilder(bytes.Length / 2);
        for (var i = 0; i + 1 < bytes.Length; i += 2)
        {
            var code = BitConverter.ToUInt16(bytes, i);
            if (code is >= 0x20 and < 0xD800)
                sb.Append((char)code);
            else if (code is '\r' or '\n' or '\t')
                sb.Append((char)code);
            else
                sb.Append(' ');
        }
        return sb.ToString();
    }

    private static string TryDecodeBytes(byte[] bytes, int codePage)
    {
        try
        {
            return Encoding.GetEncoding(codePage).GetString(bytes);
        }
        catch
        {
            return "";
        }
    }

    private static string BestByQuality(params string[] candidates)
    {
        string? best = null;
        var bestScore = double.NegativeInfinity;

        foreach (var c in candidates)
        {
            if (string.IsNullOrEmpty(c))
                continue;

            // Если в тексте много заменителей/прочего — он вероятнее “мусор”.
            var score = TextQualityScore(c);
            if (score > bestScore)
            {
                bestScore = score;
                best = c;
            }
        }

        return best ?? candidates.FirstOrDefault() ?? "";
    }

    private static double TextQualityScore(string text)
    {
        if (string.IsNullOrEmpty(text))
            return double.NegativeInfinity;

        var length = text.Length;
        if (length < 10)
            return 0;

        var letters = 0;
        var digits = 0;
        var spaces = 0;
        var replacement = 0;
        var other = 0;

        for (var i = 0; i < length; i++)
        {
            var ch = text[i];

            if (ch is '�' or '\uFFFD')
            {
                replacement++;
                continue;
            }

            if (char.IsLetter(ch)) letters++;
            else if (char.IsDigit(ch)) digits++;
            else if (char.IsWhiteSpace(ch)) spaces++;
            else other++;
        }

        var lettersRatio = letters / (double)length;
        var spacesRatio = spaces / (double)length;
        var replacementRatio = replacement / (double)length;
        var otherRatio = other / (double)length;

        // Чем больше “нормального текста” и меньше замен/прочего — тем выше оценка.
        return lettersRatio * 3.0 + spacesRatio * 0.8 - otherRatio * 1.1 - replacementRatio * 10.0 - digits / (double)length * 0.05;
    }

    private static bool TryDocx(string path, out string fullText, out string topRegionText, out string? error)
    {
        fullText = "";
        topRegionText = "";
        error = null;
        try
        {
            using var doc = WordprocessingDocument.Open(path, false);

            var body = doc.MainDocumentPart?.Document?.Body;
            if (body == null)
                return false;

            // Собираем абзацы, чтобы предпросмотр был “структурнее”, а поиск оставался точным.
            var paragraphs = body
                .Descendants<DocumentFormat.OpenXml.Wordprocessing.Paragraph>()
                .Select(p => p.InnerText)
                .Select(s => s?.Trim() ?? string.Empty)
                .Where(s => s.Length > 0);

            fullText = string.Join("\n", paragraphs);
            topRegionText = GetTopSlice(fullText);
            return fullText.Length > 0;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool TryExcel(string path, string ext, out string fullText, out string topRegionText, out string? error)
    {
        fullText = "";
        topRegionText = "";
        error = null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, ShareRead);
            IWorkbook wb = WorkbookFactory.Create(fs);
            var sb = new StringBuilder();
            var firstSheetChars = 0;
            const int topCap = 4000;
            for (var i = 0; i < wb.NumberOfSheets; i++)
            {
                var sheet = wb.GetSheetAt(i);
                if (sheet == null) continue;
                foreach (IRow row in sheet)
                {
                    if (row == null) continue;
                    var last = row.LastCellNum;
                    for (var c = 0; c < last; c++)
                    {
                        var cell = row.GetCell(c);
                        if (cell == null) continue;
                        var s = CellToString(cell);
                        if (s.Length == 0) continue;
                        sb.Append(s).Append(' ');
                        if (i == 0 && firstSheetChars < topCap)
                        {
                            firstSheetChars += s.Length + 1;
                            if (firstSheetChars <= topCap)
                                topRegionText += s + " ";
                        }
                    }
                    sb.AppendLine();
                }
            }
            fullText = sb.ToString();
            if (string.IsNullOrWhiteSpace(topRegionText))
                topRegionText = GetTopSlice(fullText);
            else
                topRegionText = topRegionText.Trim();
            return fullText.Length > 0;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string CellToString(ICell cell)
    {
        try
        {
            return cell.CellType switch
            {
                CellType.String => cell.StringCellValue ?? "",
                CellType.Numeric => cell.NumericCellValue.ToString(System.Globalization.CultureInfo.InvariantCulture),
                CellType.Boolean => cell.BooleanCellValue ? "true" : "false",
                CellType.Formula => cell.ToString() ?? "",
                _ => cell.ToString() ?? ""
            };
        }
        catch
        {
            return "";
        }
    }

    private static bool TryRtf(string path, out string fullText, out string topRegionText, out string? error)
    {
        fullText = "";
        topRegionText = "";
        error = null;
        try
        {
            var flow = new FlowDocument();
            using var fs = File.OpenRead(path);
            var range = new TextRange(flow.ContentStart, flow.ContentEnd);
            range.Load(fs, DataFormats.Rtf);
            fullText = new TextRange(flow.ContentStart, flow.ContentEnd).Text;
            topRegionText = GetTopSlice(fullText);
            return fullText.Length > 0;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string GetTopSlice(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var n = text.Length;
        var cap = Math.Min(2800, Math.Max(400, (int)(n * 0.12)));
        return n <= cap ? text : text[..cap];
    }

    /// <summary>
    /// Быстрая проверка «есть ли ключевые слова в файле» без сохранения текста в результатах поиска.
    /// Для .doc без Word COM (только эвристика) — максимальная скорость; полный текст — в предпросмотре.
    /// </summary>
    public static bool TryMatchKeywordsInFile(
        string path,
        IReadOnlyList<string> keywords,
        out List<string> matched,
        out bool matchInTopRegion,
        out string? error)
    {
        matched = new List<string>();
        matchInTopRegion = false;
        error = null;

        if (keywords.Count == 0)
            return false;

        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length > MaxBytes)
                return false;

            var ext = fi.Extension.ToLowerInvariant();

            if (ext == ".doc")
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, ShareRead);
                using var ms = new MemoryStream();
                fs.CopyTo(ms);
                var bytes = ms.ToArray();
                var h = ExtractLegacyDocText(bytes).Replace('\0', ' ');
                matched = FindMatchedKeywordsInText(h, keywords);
                if (matched.Count == 0)
                    return false;
                var topSlice = GetTopSlice(h);
                matchInTopRegion = FindMatchedKeywordsInText(topSlice, keywords).Count > 0;
                return true;
            }

            if (ext == ".pdf")
            {
                try
                {
                    using var doc = PdfDocument.Open(path);
                    return TryMatchKeywordsInPdfDocument(doc, keywords, out matched, out matchInTopRegion, out error);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    return false;
                }
            }

            if (!TryExtract(path, out var full, out var topRegion, out error))
                return false;

            matched = FindMatchedKeywordsInText(full, keywords);
            if (matched.Count == 0)
                return false;

            matchInTopRegion = FindMatchedKeywordsInText(topRegion, keywords).Count > 0;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool TryMatchKeywordsInBytes(
        string fileName,
        byte[] bytes,
        IReadOnlyList<string> keywords,
        out List<string> matched,
        out bool matchInTopRegion,
        out string? error)
    {
        matched = new List<string>();
        matchInTopRegion = false;
        error = null;

        if (keywords.Count == 0 || bytes.Length == 0)
            return false;

        try
        {
            var ext = Path.GetExtension(fileName).ToLowerInvariant();
            string full;
            string top;

            switch (ext)
            {
                case ".pdf":
                    try
                    {
                        using var ms = new MemoryStream(bytes, writable: false);
                        using var doc = PdfDocument.Open(ms);
                        return TryMatchKeywordsInPdfDocument(doc, keywords, out matched, out matchInTopRegion, out error);
                    }
                    catch
                    {
                        return false;
                    }

                case ".doc":
                    full = ExtractLegacyDocText(bytes).Replace('\0', ' ');
                    top = GetTopSlice(full);
                    break;

                case ".docx":
                    using (var ms = new MemoryStream(bytes, writable: false))
                    using (var docx = WordprocessingDocument.Open(ms, false))
                    {
                        var body = docx.MainDocumentPart?.Document?.Body;
                        if (body == null)
                            return false;

                        var paragraphs = body
                            .Descendants<DocumentFormat.OpenXml.Wordprocessing.Paragraph>()
                            .Select(p => p.InnerText)
                            .Select(s => s?.Trim() ?? string.Empty)
                            .Where(s => s.Length > 0);

                        full = string.Join("\n", paragraphs);
                        top = GetTopSlice(full);
                    }
                    break;

                case ".xls":
                case ".xlsx":
                    using (var ms = new MemoryStream(bytes, writable: false))
                    {
                        var workbook = WorkbookFactory.Create(ms);
                        var sb = new StringBuilder();
                        var topBuilder = new StringBuilder();
                        var firstSheetChars = 0;
                        const int topCap = 4000;

                        for (var i = 0; i < workbook.NumberOfSheets; i++)
                        {
                            var sheet = workbook.GetSheetAt(i);
                            if (sheet == null) continue;
                            foreach (IRow row in sheet)
                            {
                                if (row == null) continue;
                                var last = row.LastCellNum;
                                for (var c = 0; c < last; c++)
                                {
                                    var cell = row.GetCell(c);
                                    if (cell == null) continue;
                                    var text = CellToString(cell);
                                    if (text.Length == 0) continue;
                                    sb.Append(text).Append(' ');

                                    if (i == 0 && firstSheetChars < topCap)
                                    {
                                        firstSheetChars += text.Length + 1;
                                        if (firstSheetChars <= topCap)
                                            topBuilder.Append(text).Append(' ');
                                    }
                                }

                                sb.AppendLine();
                            }
                        }

                        full = sb.ToString();
                        top = topBuilder.Length > 0 ? topBuilder.ToString().Trim() : GetTopSlice(full);
                    }
                    break;

                default:
                    return false;
            }

            matched = FindMatchedKeywordsInText(full, keywords);
            if (matched.Count == 0)
                return false;

            matchInTopRegion = FindMatchedKeywordsInText(top, keywords).Count > 0;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static List<string> FindMatchedKeywordsInText(string text, IReadOnlyList<string> keywords)
    {
        var list = new List<string>();
        foreach (var kw in keywords)
        {
            if (string.IsNullOrEmpty(kw)) continue;
            if (text.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                list.Add(kw);
        }

        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool IsPreviewReaderExtension(string ext) =>
        ext is ".txt" or ".log" or ".csv" or ".xml" or ".json" or ".md"
            or ".docx" or ".docm" or ".dotx" or ".dotm";

    /// <summary>
    /// Предпросмотр .doc: LibreOffice → Word COM (таймаут) → эвристика по байтам (не ReadAllText).
    /// </summary>
    private static async Task<(string fullText, string? error)> ReadDocPreviewAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var lo = await DocumentPreviewReader.TryReadDocViaLibreOfficeAsync(path, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(lo))
                return (lo, null);

            var wordTask = Task.Run(() =>
            {
                var ok = TryExtractDocViaWordCom(path, out var full, out _, out _);
                return ok ? full : "";
            }, cancellationToken);

            var delayTask = Task.Delay(10_000, cancellationToken);
            var finished = await Task.WhenAny(wordTask, delayTask).ConfigureAwait(false);
            if (finished == delayTask)
                return ("", "Файл слишком долго обрабатывается.");

            string fromWord;
            try
            {
                fromWord = await wordTask.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return ("", $"Не удалось прочитать .doc: {ex.Message}");
            }

            if (!string.IsNullOrWhiteSpace(fromWord))
                return (fromWord, null);

            try
            {
                await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, ShareRead);
                using var ms = new MemoryStream();
                await fs.CopyToAsync(ms, cancellationToken).ConfigureAwait(false);
                var h = ExtractLegacyDocText(ms.ToArray()).Replace('\0', ' ');
                if (h.Length > 32)
                    return (h, null);
            }
            catch
            {
                // ignore
            }

            return ("", "Не удалось прочитать .doc (LibreOffice / Word недоступны или файл повреждён).");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ("", $"Ошибка чтения .doc: {ex.Message}");
        }
    }

    private static void TryDeletePreviewTemp(string tempFile, string tempRoot)
    {
        try
        {
            if (!string.IsNullOrEmpty(tempFile) && File.Exists(tempFile))
                File.Delete(tempFile);
        }
        catch { /* ignore */ }

        try
        {
            if (!string.IsNullOrEmpty(tempRoot) && Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, true);
        }
        catch { /* ignore */ }
    }

    private static bool TryUnpackArchiveEntryToTemp(string archivePath, string innerPath, string extension, out string tempFile, out string tempRoot)
    {
        tempFile = "";
        tempRoot = Path.Combine(Path.GetTempPath(), "SecretSearch_preview_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempRoot);
            tempFile = Path.Combine(tempRoot, Guid.NewGuid().ToString("N") + extension);

            var norm = ArchivePathUtil.NormalizeInnerPath(innerPath.Replace('\\', '/'));

            if (Path.GetExtension(archivePath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var fsZip = new FileStream(archivePath, FileMode.Open, FileAccess.Read, ShareRead);
                    using var zip = new ZipArchive(fsZip, ZipArchiveMode.Read, leaveOpen: false);
                    foreach (var ent in zip.Entries)
                    {
                        if (string.IsNullOrEmpty(ent.Name))
                            continue;
                        if (ent.FullName.EndsWith('/') || ent.FullName.EndsWith('\\'))
                            continue;
                        var key = ArchivePathUtil.NormalizeInnerPath(ent.FullName);
                        if (!string.Equals(key, norm, StringComparison.OrdinalIgnoreCase))
                            continue;

                        using (var es = ent.Open())
                        using (var outFs = File.Create(tempFile))
                        {
                            es.CopyTo(outFs);
                        }

                        return true;
                    }
                }
                catch
                {
                    /* SharpCompress ниже */
                }
            }

            using var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, ShareRead);
            using var archive = ArchiveFactory.OpenArchive(fs);

            foreach (var archEntry in archive.Entries)
            {
                if (archEntry.IsDirectory)
                    continue;
                var key = ArchivePathUtil.NormalizeInnerPath(archEntry.Key ?? "");
                if (!string.Equals(key, norm, StringComparison.OrdinalIgnoreCase))
                    continue;

                using (var entryStream = archEntry.OpenEntryStream())
                using (var outFs = File.Create(tempFile))
                {
                    entryStream.CopyTo(outFs);
                }

                return true;
            }

            TryDeletePreviewTemp(tempFile, tempRoot);
            tempFile = "";
            tempRoot = "";
            return false;
        }
        catch
        {
            TryDeletePreviewTemp(tempFile, tempRoot);
            tempFile = "";
            tempRoot = "";
            return false;
        }
    }

    /// <summary>
    /// Предпросмотр: .txt/.doc/.docx через LibreOffice/NPOI/OpenXML; остальные типы — существующий парсер.
    /// </summary>
    public static async Task<(string fullText, string? error)> TryExtractForPreviewAsync(
        FoundFileEntry entry,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (entry.IsArchiveSummary)
                return ("", "Строка — сам архив. Для предпросмотра текста выберите файл внутри архива (строка с сиреневым фоном).");

            if (entry.IsInArchive)
            {
                if (string.IsNullOrWhiteSpace(entry.ArchivePath) || string.IsNullOrWhiteSpace(entry.InnerPath))
                    return ("", "Нет данных архива для предпросмотра.");

                if (!TryUnpackArchiveEntryToTemp(entry.ArchivePath!, entry.InnerPath!, entry.Extension, out var tempFile, out var tempRoot))
                    return ("", "Запись в архиве не найдена.");

                try
                {
                    var ext = entry.Extension.ToLowerInvariant();
                    if (string.Equals(ext, ".doc", StringComparison.OrdinalIgnoreCase))
                        return await ReadDocPreviewAsync(tempFile, cancellationToken).ConfigureAwait(false);

                    if (IsPreviewReaderExtension(ext))
                    {
                        var pr = await DocumentPreviewReader.GetPreviewAsync(tempFile, cancellationToken).ConfigureAwait(false);
                        return string.IsNullOrEmpty(pr.Error) ? (pr.Text, null) : ("", pr.Error);
                    }

                    return await Task.Run(() =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!TryExtract(tempFile, out var full, out _, out var err) || string.IsNullOrEmpty(full))
                            return ("", err ?? "Не удалось извлечь текст.");
                        return (full, err);
                    }, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    TryDeletePreviewTemp(tempFile, tempRoot);
                }
            }

            var path = entry.FilePath;
            var ext2 = Path.GetExtension(path).ToLowerInvariant();
            if (string.Equals(ext2, ".doc", StringComparison.OrdinalIgnoreCase))
                return await ReadDocPreviewAsync(path, cancellationToken).ConfigureAwait(false);

            if (IsPreviewReaderExtension(ext2))
            {
                var pr = await DocumentPreviewReader.GetPreviewAsync(path, cancellationToken).ConfigureAwait(false);
                return string.IsNullOrEmpty(pr.Error) ? (pr.Text, null) : ("", pr.Error);
            }

            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryExtract(path, out var full, out _, out var err) || string.IsNullOrEmpty(full))
                    return ("", err ?? "Не удалось извлечь текст.");
                return (full, err);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ("", $"Ошибка предпросмотра: {ex.Message}");
        }
    }

    /// <summary>Синхронная оболочка (выполняется в пуле потоков; не вызывать с UI при возможности).</summary>
    public static bool TryExtractForPreview(FoundFileEntry entry, out string fullText, out string? error)
    {
        fullText = "";
        error = null;
        try
        {
            var pair = Task.Run(() => TryExtractForPreviewAsync(entry, CancellationToken.None).GetAwaiter().GetResult())
                .GetAwaiter()
                .GetResult();
            fullText = pair.fullText;
            error = pair.error;
            return string.IsNullOrEmpty(error) && !string.IsNullOrEmpty(fullText);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static IEnumerable<(int start, int end)> FindMatchRanges(string text, IReadOnlyList<string> keywords)
    {
        var list = new List<(int, int)>();
        foreach (var kw in keywords)
        {
            if (string.IsNullOrWhiteSpace(kw)) continue;
            var k = kw.Trim();
            if (k.Length == 0) continue;
            var idx = 0;
            while (idx < text.Length)
            {
                var found = text.IndexOf(k, idx, StringComparison.OrdinalIgnoreCase);
                if (found < 0) break;
                list.Add((found, found + k.Length));
                idx = found + Math.Max(1, k.Length);
            }
        }
        list.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        return MergeRanges(list);
    }

    private static IEnumerable<(int start, int end)> MergeRanges(List<(int start, int end)> ranges)
    {
        if (ranges.Count == 0) yield break;
        var cur = ranges[0];
        for (var i = 1; i < ranges.Count; i++)
        {
            var r = ranges[i];
            if (r.start <= cur.end)
                cur = (cur.start, Math.Max(cur.end, r.end));
            else
            {
                yield return cur;
                cur = r;
            }
        }
        yield return cur;
    }

    public static FlowDocument BuildHighlightedDocument(string text, IReadOnlyList<string> keywords, out int? firstMatchStartIndex)
    {
        firstMatchStartIndex = null;

        var doc = new FlowDocument
        {
            PagePadding = new Thickness(8),
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            FontSize = 13,
            Background = Brushes.White,
            Foreground = Brushes.Black,
            TextAlignment = System.Windows.TextAlignment.Left
        };
        if (string.IsNullOrEmpty(text))
        {
            doc.Blocks.Add(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("(пусто)")));
            return doc;
        }

        var ranges = FindMatchRanges(text, keywords).ToList();
        if (ranges.Count > 0)
            firstMatchStartIndex = ranges[0].start;

        var p = new System.Windows.Documents.Paragraph { LineHeight = 1.25 };
        var pos = 0;
        foreach (var (start, end) in ranges)
        {
            if (start > pos)
                AddTextWithLineBreaks(p, text[pos..start], background: null, foreground: null);

            AddTextWithLineBreaks(
                p,
                text[start..end],
                background: new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 80, 80)),
                foreground: Brushes.White);
            pos = end;
        }
        if (pos < text.Length)
            AddTextWithLineBreaks(p, text[pos..], background: null, foreground: null);
        doc.Blocks.Add(p);
        return doc;
    }

    private static void AddTextWithLineBreaks(System.Windows.Documents.Paragraph p, string segment, Brush? background, Brush? foreground)
    {
        if (segment.Length == 0)
            return;

        // В FlowDocument перенос строки делаем через LineBreak, иначе '\n' обычно “съедается”.
        var normalized = segment.Replace("\r\n", "\n").Replace("\r", "\n");
        var parts = normalized.Split('\n');

        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length > 0)
            {
                p.Inlines.Add(new System.Windows.Documents.Run(parts[i])
                {
                    Background = background,
                    Foreground = foreground ?? Brushes.Black
                });
            }

            if (i < parts.Length - 1)
                p.Inlines.Add(new LineBreak());
        }
    }

    public static bool LooksLikeGarbageText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return true;

        // Расширенный эвристический фильтр “мусора” для .doc:
        // если текст содержит много заменителей/непонятных символов, слишком мало пробелов
        // или много “прочего”, то пробуем Word COM (точнее, но медленнее).
        var length = text.Length;
        var letters = 0;
        var digits = 0;
        var spaces = 0;
        var replacement = 0; // � (U+FFFD)
        var other = 0;

        for (var i = 0; i < length; i++)
        {
            var ch = text[i];
            if (ch == '\0') return true;
            if (ch == '�') replacement++;

            if (char.IsLetter(ch)) letters++;
            else if (char.IsDigit(ch)) digits++;
            else if (char.IsWhiteSpace(ch)) spaces++;
            else
            {
                // допускаем базовую пунктуацию
                if (!char.IsPunctuation(ch))
                    other++;
            }
        }

        var lettersRatio = letters / (double)Math.Max(1, length);
        var spacesRatio = spaces / (double)Math.Max(1, length);
        var replacementRatio = replacement / (double)Math.Max(1, length);
        var otherRatio = other / (double)Math.Max(1, length);

        if (replacementRatio > 0.01)
            return true;
        if (spacesRatio < 0.002 && length > 80)
            return true;
        if (lettersRatio < 0.01)
            return true;
        if (otherRatio > 0.12 && length > 120)
            return true;

        return false;
    }

    private sealed class WordComRequest
    {
        public required string Path { get; init; }
        public required TaskCompletionSource<WordComResponse> Tcs { get; init; }
    }

    private sealed class WordComResponse
    {
        public bool Ok { get; init; }
        public string FullText { get; init; } = "";
        public string TopText { get; init; } = "";
        public string? Error { get; init; }
    }

    private static readonly BlockingCollection<WordComRequest> WordComQueue = new(new ConcurrentQueue<WordComRequest>());

    private static readonly Thread WordComThread = CreateStaThread();

    private static Thread CreateStaThread()
    {
        var t = new Thread(() =>
        {
            dynamic? wordApp = null;

            try
            {
                var wordType = Type.GetTypeFromProgID("Word.Application");
                if (wordType != null)
                {
                    wordApp = Activator.CreateInstance(wordType);
                    if (wordApp != null)
                    {
                        wordApp.Visible = false;
                        wordApp.DisplayAlerts = 0;
                    }
                }
            }
            catch
            {
                wordApp = null;
            }

            foreach (var req in WordComQueue.GetConsumingEnumerable())
            {
                WordComResponse resp;
                try
                {
                    if (wordApp == null)
                    {
                        resp = new WordComResponse
                        {
                            Ok = false,
                            Error = "Word.Application недоступен (не установлен Word или COM не инициализировался)."
                        };
                    }
                    else
                    {
                        var ok = TryExtractDocViaWordCom_Sta(req.Path, wordApp, out string full, out string top, out string? err);
                        resp = new WordComResponse { Ok = ok, FullText = full, TopText = top, Error = err };
                    }
                }
                catch (Exception ex)
                {
                    resp = new WordComResponse { Ok = false, Error = ex.Message };
                }

                req.Tcs.TrySetResult(resp);
            }
        });

        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        return t;
    }

    private static bool TryExtractDocViaWordCom_Sta(string path, dynamic wordApp, out string fullText, out string topRegionText, out string? error)
    {
        fullText = "";
        topRegionText = "";
        error = null;

        dynamic? doc = null;
        try
        {
            object fileName = path;
            doc = wordApp.Documents.Open(ref fileName, ReadOnly: true, Visible: false);
            fullText = ExtractPlainTextFromOpenWordDocument(doc, out error);
            if (string.IsNullOrWhiteSpace(fullText))
                return false;
            topRegionText = GetTopSlice(fullText);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            if (doc != null)
            {
                try { doc.Close(false); } catch { /* ignore */ }
                try { Marshal.FinalReleaseComObject(doc); } catch { /* ignore */ }
            }
        }
    }

    public static bool TryExtractDocViaWordCom(string path, out string fullText, out string topRegionText, out string? error)
    {
        fullText = "";
        topRegionText = "";
        error = null;

        try
        {
            var tcs = new TaskCompletionSource<WordComResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            WordComQueue.Add(new WordComRequest { Path = path, Tcs = tcs });
            var resp = tcs.Task.GetAwaiter().GetResult();

            fullText = resp.FullText;
            topRegionText = resp.TopText;
            error = resp.Error;
            return resp.Ok;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool TryExtractDocHeuristic(string path, out string fullText, out string topRegionText, out string? error, out bool heuristicLooksGarbage)
    {
        fullText = "";
        topRegionText = "";
        error = null;
        heuristicLooksGarbage = false;

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, ShareRead);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            var bytes = ms.ToArray();

            fullText = ExtractLegacyDocText(bytes);
            fullText = fullText.Replace('\0', ' ');
            topRegionText = GetTopSlice(fullText);
            heuristicLooksGarbage = LooksLikeGarbageText(fullText);
            return fullText.Length > 32;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string NormalizeWordText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return "";

        // Часто Word добавляет служебные символы; чистим и нормализуем пробелы.
        text = text
            .Replace("\u0007", " ")
            .Replace("\u000b", "\n")
            .Replace("\u0000", " ")
            .Replace("\r\n", "\n")
            .Replace("\r", "\n");

        var sb = new StringBuilder(text.Length);
        var prevWs = false;

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];

            if (ch == '�' || ch == '\uFFFD')
            {
                // Замена символа на пробел, чтобы не портить вид текста.
                if (!prevWs) sb.Append(' ');
                prevWs = true;
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                if (ch == '\n')
                {
                    // Сохраняем переносы строк, но с минимальным количеством пустых.
                    sb.Append('\n');
                    prevWs = false;
                }
                else
                {
                    if (!prevWs) sb.Append(' ');
                    prevWs = true;
                }
                continue;
            }

            if (char.IsControl(ch))
            {
                if (!prevWs) sb.Append(' ');
                prevWs = true;
                continue;
            }

            sb.Append(ch);
            prevWs = false;
        }

        // Сжимаем тройные переносы.
        var normalized = sb.ToString();
        while (normalized.Contains("\n\n\n"))
            normalized = normalized.Replace("\n\n\n", "\n\n");

        return normalized.Trim();
    }
}
