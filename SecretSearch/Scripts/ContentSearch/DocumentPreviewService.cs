using System.Collections.Concurrent;
using SecretSearch.Models;
using SecretSearch.Services;

namespace SecretSearch.Services.Processing;

/// <summary>Результат загрузки текста для предпросмотра. <see cref="FlowDocument"/> собирать только в UI-потоке.</summary>
public sealed class PreviewResult
{
    public string? RawText { get; init; }
    public string? Error { get; init; }
    public bool FromCache { get; init; }
}

public sealed class DocumentPreviewService
{
    private readonly ConcurrentDictionary<string, string> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly int _previewTimeoutMs;

    public DocumentPreviewService(int previewTimeoutMs)
    {
        _previewTimeoutMs = Math.Max(500, previewTimeoutMs);
    }

    public void ClearCache() => _cache.Clear();

    public void RemoveFromCache(string path)
    {
        if (!string.IsNullOrWhiteSpace(path))
            _cache.TryRemove(path, out _);
    }

    public async Task<PreviewResult> LoadPreviewAsync(FoundFileEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            if (entry.IsArchiveSummary)
            {
                return new PreviewResult
                {
                    Error =
                        "Это строка архива. Выберите конкретный файл внутри архива для предпросмотра.\n\n" +
                        $"Архив содержит совпадения.\nАрхив: {entry.FilePath}\n\nВыберите строку конкретного файла внутри архива."
                };
            }

            if (_cache.TryGetValue(entry.FilePath, out var cached))
            {
                return new PreviewResult
                {
                    RawText = cached,
                    FromCache = true
                };
            }

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linkedCts.CancelAfter(_previewTimeoutMs);

            var (text, error) = await DocumentTextExtractor.TryExtractForPreviewAsync(entry, linkedCts.Token);
            if (string.IsNullOrWhiteSpace(text))
            {
                return new PreviewResult
                {
                    Error = error ?? "Не удалось загрузить предпросмотр."
                };
            }

            _cache[entry.FilePath] = text;

            return new PreviewResult
            {
                RawText = text
            };
        }
        catch (OperationCanceledException)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                return new PreviewResult
                {
                    Error = "Превышено время ожидания предпросмотра."
                };
            }

            throw;
        }
        catch (TimeoutException ex)
        {
            return new PreviewResult
            {
                Error = $"Таймаут предпросмотра: {ex.Message}"
            };
        }
        catch (Exception ex)
        {
            return new PreviewResult
            {
                Error = ex.Message
            };
        }
    }
}
