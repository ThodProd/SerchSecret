using System.Collections.ObjectModel;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Media;
using SecretSearch.Models;
using SecretSearch.Services;

namespace SecretSearch;

public partial class MainWindow : Window
{
    /// <summary>Один активный предпросмотр за раз — снимает подвисания Word COM при быстром листании .doc.</summary>
    private static readonly SemaphoreSlim PreviewLoadExclusive = new(1, 1);
    private readonly ObservableCollection<FoundFileEntry> _hits = new();
    private readonly ObservableCollection<string> _roots = new();
    private readonly ObservableCollection<string> _customWords = new();
    private readonly Dictionary<string, string> _previewCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<FoundFileEntry> _pendingHits = new();
    private readonly HashSet<string> _hitPaths = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _cts;

    private DispatcherTimer? _hitFlushTimer;
    private DateTime _lastUiProgressUpdateUtc = DateTime.MinValue;

    private string? _activeSessionId;
    private SearchOptionsSnapshot _activeOptionsSnapshot = new();
    private ScanCheckpoint? _activeCheckpoint;
    private bool _scanCompleted;
    private bool _backupSavedThisRun;

    private CancellationTokenSource? _previewCts;
    private readonly DispatcherTimer _previewDebounceTimer;
    private FoundFileEntry? _previewPendingRow;

    public MainWindow()
    {
        InitializeComponent();
        ResultGrid.ItemsSource = _hits;
        RootsList.ItemsSource = _roots;
        CustomWordsList.ItemsSource = _customWords;
        Loaded += OnLoaded;

        _previewDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
        _previewDebounceTimer.Tick += (_, _) =>
        {
            _previewDebounceTimer.Stop();
            var row = _previewPendingRow;
            if (row == null)
                return;
            _ = LoadPreviewDebouncedAsync(row);
        };

        PreviewBox.Loaded += (_, _) => DisablePreviewScrollFocus();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        foreach (var d in new[] { @"C:\", @"D:\", @"E:\", @"F:\" })
        {
            if (Directory.Exists(d))
                _roots.Add(d);
        }
    }

    private void BtnAddRoot_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Выберите папку или диск для поиска",
            Multiselect = false
        };
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.FolderName))
            return;
        var p = Path.GetFullPath(dlg.FolderName);
        if (!_roots.Contains(p, StringComparer.OrdinalIgnoreCase))
            _roots.Add(p);
    }

    private void BtnRemoveRoot_Click(object sender, RoutedEventArgs e)
    {
        if (RootsList.SelectedItem is string s)
            _roots.Remove(s);
    }

    private void TxtCustomWord_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        var w = TxtCustomWord.Text?.Trim();
        if (string.IsNullOrEmpty(w))
            return;
        if (!_customWords.Contains(w, StringComparer.OrdinalIgnoreCase))
            _customWords.Add(w);
        TxtCustomWord.Clear();
    }

    private void BtnRemoveCustom_Click(object sender, RoutedEventArgs e)
    {
        if (CustomWordsList.SelectedItem is string s)
            _customWords.Remove(s);
    }

    private SearchOptions BuildOptions()
    {
        var o = new SearchOptions
        {
            SearchPdf = ChkPdf.IsChecked == true,
            SearchWord = ChkWord.IsChecked == true,
            SearchExcel = ChkExcel.IsChecked == true,
            CheckArchives = ChkCheckArchives.IsChecked == true,
            SearchDst = ChkDst.IsChecked == true,
            SearchCer = ChkCer.IsChecked == true,
            PresetDsp = ChkPresetDsp.IsChecked == true,
            PresetDspUsage = ChkPresetUsage.IsChecked == true,
            PresetSecret = ChkPresetSecret.IsChecked == true,
            PresetTopSecret = ChkPresetTopSecret.IsChecked == true,
            PresetSovSecret = ChkPresetSov.IsChecked == true,
            PresetSpacedSecret = ChkPresetSpaced.IsChecked == true
        };
        foreach (var w in _customWords)
            o.CustomKeywords.Add(w);
        foreach (string r in _roots)
            o.RootPaths.Add(r);
        return o;
    }

    private async void BtnSearch_Click(object sender, RoutedEventArgs e)
    {
        var opt = BuildOptions();
        var keywordsCount = opt.GetActiveKeywords().Count;
        var hasWordSearch = (opt.SearchPdf || opt.SearchWord || opt.SearchExcel) && keywordsCount > 0;
        var hasListing = opt.SearchDst || opt.SearchCer;
        if (!hasWordSearch && !hasListing)
        {
            MessageBox.Show(
                this,
                "Нужно включить либо поиск по словам (выберите ключевые шаблоны/слова и типы PDF/Word/Excel), либо включить вывод .dst/.cer.",
                "Сканирование",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }
        if (opt.RootPaths.Count == 0)
        {
            MessageBox.Show(this, "Добавьте хотя бы одну папку или диск для поиска.", "Поиск", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!hasWordSearch && !hasListing)
            return;
        
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        var sessionId = Guid.NewGuid().ToString("N");
        _activeSessionId = sessionId;
        _scanCompleted = false;

        try
        {
            await StartScanAsync(opt, checkpoint: null, keepExistingHits: false, sessionId, token);
            _scanCompleted = true;
            SbDone.Text = $"Сканирование завершено. Найдено: {_hits.Count}";
            SbDone.Visibility = Visibility.Visible;
            SbStatus.Text = "Готово";
            TxtStatus.Text = _hits.Count == 0
                ? "Готово. Совпадений нет."
                : $"Готово. Найдено файлов: {_hits.Count}.";
        }
        catch (OperationCanceledException)
        {
            _scanCompleted = false;
            TxtStatus.Text = "Остановлено.";
            SbStatus.Text = "Остановлено";
            SbDone.Visibility = Visibility.Collapsed;
        }
        catch (Exception)
        {
            // Битые/недоступные файлы не должны ронять поиск и не показывают диалог.
            TxtStatus.Text = "Сканирование завершено (часть файлов могла быть пропущена).";
            SbStatus.Text = "Готово";
            SbDone.Visibility = Visibility.Visible;
        }
        finally
        {
            BtnSearch.IsEnabled = true;
            BtnStop.IsEnabled = false;
        }
    }

    private void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
    }

    private static SearchOptionsSnapshot ToSnapshot(SearchOptions opt)
    {
        var snap = new SearchOptionsSnapshot
        {
            SearchPdf = opt.SearchPdf,
            SearchWord = opt.SearchWord,
            SearchExcel = opt.SearchExcel,
            CheckArchives = opt.CheckArchives,
            SearchDst = opt.SearchDst,
            SearchCer = opt.SearchCer,

            PresetDsp = opt.PresetDsp,
            PresetDspUsage = opt.PresetDspUsage,
            PresetSecret = opt.PresetSecret,
            PresetTopSecret = opt.PresetTopSecret,
            PresetSovSecret = opt.PresetSovSecret,
            PresetSpacedSecret = opt.PresetSpacedSecret
        };
        snap.CustomKeywords.AddRange(opt.CustomKeywords);
        snap.RootPaths.AddRange(opt.RootPaths);
        return snap;
    }

    private SearchOptions FromSnapshot(SearchOptionsSnapshot snap)
    {
        var opt = new SearchOptions
        {
            SearchPdf = snap.SearchPdf,
            SearchWord = snap.SearchWord,
            SearchExcel = snap.SearchExcel,
            CheckArchives = snap.CheckArchives,
            SearchDst = snap.SearchDst,
            SearchCer = snap.SearchCer,

            PresetDsp = snap.PresetDsp,
            PresetDspUsage = snap.PresetDspUsage,
            PresetSecret = snap.PresetSecret,
            PresetTopSecret = snap.PresetTopSecret,
            PresetSovSecret = snap.PresetSovSecret,
            PresetSpacedSecret = snap.PresetSpacedSecret
        };
        opt.CustomKeywords.AddRange(snap.CustomKeywords);
        opt.RootPaths.AddRange(snap.RootPaths);
        return opt;
    }

    private void SaveBackup(bool completed)
    {
        if (string.IsNullOrWhiteSpace(_activeSessionId) || _activeOptionsSnapshot == null)
            return;
        if (_backupSavedThisRun)
            return;

        try
        {
            _activeCheckpoint ??= new ScanCheckpoint();
            _activeCheckpoint.SavedAt = DateTime.UtcNow;

            var session = new BackupSession
            {
                SessionId = _activeSessionId,
                SavedAt = DateTime.UtcNow,
                Completed = completed,
                Options = _activeOptionsSnapshot,
                Checkpoint = _activeCheckpoint,
                Hits = _hits.ToList()
            };

            BackupStorage.SaveBackup(session, isInterrupted: !completed, filePrefix: "scan");
            _backupSavedThisRun = true;
        }
        catch
        {
            // Не блокируем закрытие из-за проблем с сериализацией/файлами.
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_cts != null && !_scanCompleted)
        {
            // Сохранение снапшота прерывания (чекпоинт).
            SaveBackup(completed: false);
            try { _cts.Cancel(); } catch { /* ignore */ }
        }

        base.OnClosing(e);
    }

    private async Task StartScanAsync(SearchOptions options, ScanCheckpoint? checkpoint, bool keepExistingHits, string sessionId, CancellationToken token)
    {
        _activeSessionId = sessionId;
        _activeOptionsSnapshot = ToSnapshot(options);
        _activeCheckpoint = checkpoint ?? new ScanCheckpoint();
        _scanCompleted = false;
        _backupSavedThisRun = false;

        _hitPaths.Clear();
        if (!keepExistingHits)
        {
            _hits.Clear();
            _previewCache.Clear();
            Renumber();
            while (_pendingHits.TryDequeue(out _)) { }
        }
        else
        {
            foreach (var h in _hits)
                _hitPaths.Add(h.FilePath);
            _previewCache.Clear();
            while (_pendingHits.TryDequeue(out _)) { }
        }

        SbPathLine.Text = "";
        SbCounts.Text = $"Найдено: {_hits.Count}";
        SbStatus.Text = "Сканирование…";
        SbDone.Visibility = Visibility.Collapsed;
        PbScan.Visibility = Visibility.Visible;
        PbScan.IsIndeterminate = true;
        TxtStatus.Text = "Сканирование…";

        BtnSearch.IsEnabled = false;
        BtnStop.IsEnabled = true;

        _hitFlushTimer?.Stop();
        _hitFlushTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _hitFlushTimer.Tick += (_, _) =>
        {
            if (_pendingHits.IsEmpty)
                return;

            var batch = new List<FoundFileEntry>();
            while (_pendingHits.TryDequeue(out var item))
                batch.Add(item);

            if (batch.Count == 0)
                return;

            foreach (var e in batch)
            {
                e.Index = _hits.Count + 1;
                _hits.Add(e);
            }

            SbCounts.Text = $"Найдено: {_hits.Count}";
            TxtStatus.Text = $"Найдено: {_hits.Count}";
        };
        _hitFlushTimer.Start();

        var progressHit = new Progress<FoundFileEntry>(entry =>
        {
            try
            {
                if (!_hitPaths.Add(entry.FilePath))
                    return;
                _pendingHits.Enqueue(entry);
            }
            catch
            {
                /* не роняем Dispatcher из-за одного битого результата */
            }
        });

        var progressScan = new Progress<DocumentSearchService.ScanProgressInfo>(info =>
        {
            try
            {
            var now = DateTime.UtcNow;
            var doUi = (now - _lastUiProgressUpdateUtc) > TimeSpan.FromMilliseconds(250);
            if (doUi)
            {
                _lastUiProgressUpdateUtc = now;

                if (info.IsCountingPhase)
                {
                    SbStatus.Text = $"Подсчёт файлов: {info.CountingProgress}…";
                    SbPathLine.Text = "";
                    PbScan.IsIndeterminate = true;
                }
                else
                {
                    PbScan.IsIndeterminate = false;
                    var max = Math.Max(1, info.TotalCandidates);
                    PbScan.Maximum = max;
                    var val = info.ProcessedCount;
                    if (val > max) val = max;
                    if (val < 0) val = 0;
                    PbScan.Value = val;

                    SbStatus.Text = info.TotalCandidates > 0
                        ? $"Обработано: {info.ProcessedCount} из {info.TotalCandidates}"
                        : $"Обработано: {info.ProcessedCount}";

                    var root = string.IsNullOrWhiteSpace(info.CurrentRootPath) ? "—" : info.CurrentRootPath;
                    var file = string.IsNullOrWhiteSpace(info.CurrentFilePath) ? "—" : info.CurrentFilePath;
                    SbPathLine.Text = $"Папка: {root}\nФайл: {file}";
                }

                TxtStatus.Text = info.IsCountingPhase
                    ? $"Подсчёт кандидатов: {info.CountingProgress}…"
                    : (info.TotalCandidates > 0
                        ? $"Просмотрено: {info.ProcessedCount} из {info.TotalCandidates}"
                        : $"Просмотрено файлов: {info.ProcessedCount}");
            }

            if (_activeCheckpoint != null && !info.IsCountingPhase)
            {
                _activeCheckpoint.ProducedCount = info.ProducedCount;
                if (!string.IsNullOrWhiteSpace(info.LastEnqueuedFilePath))
                    _activeCheckpoint.LastEnqueuedFilePath = info.LastEnqueuedFilePath;
                if (!string.IsNullOrWhiteSpace(info.CurrentRootPath))
                    _activeCheckpoint.LastRootPath = info.CurrentRootPath;
            }
            }
            catch
            {
                /* прогресс не должен прерывать сканирование */
            }
        });

        try
        {
            await DocumentSearchService.RunSearchAsync(options, checkpoint, progressHit, progressScan, token);
            SaveBackup(completed: true);
            _scanCompleted = true;
        }
        catch (OperationCanceledException)
        {
            SaveBackup(completed: false);
            _scanCompleted = false;
            throw;
        }
        finally
        {
            PbScan.Visibility = Visibility.Collapsed;
            try { _hitFlushTimer?.Stop(); } catch { /* ignore */ }
            // Финальный flush оставшихся результатов.
            var batch = new List<FoundFileEntry>();
            while (_pendingHits.TryDequeue(out var item))
                batch.Add(item);
            foreach (var e in batch)
            {
                e.Index = _hits.Count + 1;
                _hits.Add(e);
            }
            SbCounts.Text = $"Найдено: {_hits.Count}";
            BtnSearch.IsEnabled = true;
            BtnStop.IsEnabled = false;
        }
    }

    private void Renumber()
    {
        for (var i = 0; i < _hits.Count; i++)
            _hits[i].Index = i + 1;
        ResultGrid.Items.Refresh();
    }

    private void ResultGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _previewCts?.Cancel();
        _previewDebounceTimer.Stop();

        if (ResultGrid.SelectedItem is not FoundFileEntry row)
        {
            _previewPendingRow = null;
            SetPreviewLoading(false);
            PreviewBox.Document = new FlowDocument();
            RestoreFocusToResultsGrid();
            return;
        }

        if (_previewCache.TryGetValue(row.FilePath, out var cached))
        {
            SetPreviewLoading(false);
            ApplyPreviewDocument(row, cached);
            return;
        }

        _previewPendingRow = row;
        _previewDebounceTimer.Interval = TimeSpan.FromMilliseconds(
            string.Equals(row.Extension, ".doc", StringComparison.OrdinalIgnoreCase) ? 280 : 80);
        PreviewBox.Document = new FlowDocument();
        SetPreviewLoading(true);
        RestoreFocusToResultsGrid();
        _previewDebounceTimer.Start();
    }

    private async Task LoadPreviewDebouncedAsync(FoundFileEntry row)
    {
        if (!ReferenceEquals(ResultGrid.SelectedItem, row))
            return;

        _previewCts?.Cancel();
        _previewCts = new CancellationTokenSource();
        var token = _previewCts.Token;

        SetPreviewLoading(true);

        await PreviewLoadExclusive.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(ResultGrid.SelectedItem, row))
                return;

            if (string.Equals(row.Extension, ".dst", StringComparison.OrdinalIgnoreCase))
            {
                if (token.IsCancellationRequested || !ReferenceEquals(ResultGrid.SelectedItem, row))
                    return;
                var msg = "Файл .dst — текст для предпросмотра не извлекается.";
                await Dispatcher.InvokeAsync(() =>
                {
                    if (!ReferenceEquals(ResultGrid.SelectedItem, row)) return;
                    PreviewBox.Document = new FlowDocument(new Paragraph(new Run(msg)));
                    SetPreviewLoading(false);
                    RestoreFocusToResultsGrid();
                });
                return;
            }

            if (string.Equals(row.Extension, ".cer", StringComparison.OrdinalIgnoreCase))
            {
                if (token.IsCancellationRequested || !ReferenceEquals(ResultGrid.SelectedItem, row))
                    return;
                var msg = "Файл .cer — поиск по имени; содержимое не показывается.";
                await Dispatcher.InvokeAsync(() =>
                {
                    if (!ReferenceEquals(ResultGrid.SelectedItem, row)) return;
                    PreviewBox.Document = new FlowDocument(new Paragraph(new Run(msg)));
                    SetPreviewLoading(false);
                    RestoreFocusToResultsGrid();
                });
                return;
            }

            token.ThrowIfCancellationRequested();
            var (full, err) = await DocumentTextExtractor.TryExtractForPreviewAsync(row, token).ConfigureAwait(false);

            if (token.IsCancellationRequested)
                return;

            await Dispatcher.InvokeAsync(() =>
            {
                if (!ReferenceEquals(ResultGrid.SelectedItem, row))
                    return;

                SetPreviewLoading(false);

                if (string.IsNullOrEmpty(full))
                {
                    PreviewBox.Document = new FlowDocument(new Paragraph(new Run(
                        string.IsNullOrEmpty(err) ? "Не удалось извлечь текст для предпросмотра." : err)));
                    RestoreFocusToResultsGrid();
                    return;
                }

                _previewCache[row.FilePath] = full;
                ApplyPreviewDocument(row, full);
            });
        }
        catch (OperationCanceledException)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (ReferenceEquals(ResultGrid.SelectedItem, row))
                {
                    SetPreviewLoading(false);
                    RestoreFocusToResultsGrid();
                }
            });
        }
        catch (Exception ex)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (!ReferenceEquals(ResultGrid.SelectedItem, row))
                    return;
                SetPreviewLoading(false);
                PreviewBox.Document = new FlowDocument(new Paragraph(new Run(ex.Message)));
                RestoreFocusToResultsGrid();
            });
        }
        finally
        {
            PreviewLoadExclusive.Release();
        }
    }

    private void ApplyPreviewDocument(FoundFileEntry row, string full)
    {
        var doc = DocumentTextExtractor.BuildHighlightedDocument(
            full,
            row.KeywordsMatched.ToList(),
            out _);
        PreviewBox.Document = doc;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            DisablePreviewScrollFocus();
            ScrollPreviewToFirstHighlight();
        });
        RestoreFocusToResultsGrid();
    }

    private static bool IsResultNavigationKey(Key key) =>
        key is Key.Up or Key.Down or Key.Left or Key.Right or Key.PageUp or Key.PageDown or Key.Home or Key.End;

    /// <summary>Стрелки при фокусе на DataGridRow не двигают выделение — задаём индекс явно и оставляем фокус на строке.</summary>
    private bool TryNavigateResults(Key key)
    {
        var count = ResultGrid.Items.Count;
        if (count == 0)
            return false;

        var current = ResultGrid.SelectedItem as FoundFileEntry;
        var idx = current != null ? ResultGrid.Items.IndexOf(current) : -1;

        var newIdx = idx;
        switch (key)
        {
            case Key.Up:
            case Key.Left:
                newIdx = idx <= 0 ? 0 : idx - 1;
                break;
            case Key.Down:
            case Key.Right:
                newIdx = idx < 0 ? 0 : Math.Min(count - 1, idx + 1);
                break;
            case Key.Home:
                newIdx = 0;
                break;
            case Key.End:
                newIdx = count - 1;
                break;
            case Key.PageUp:
                newIdx = idx < 0 ? 0 : Math.Max(0, idx - 10);
                break;
            case Key.PageDown:
                newIdx = idx < 0 ? 0 : Math.Min(count - 1, idx + 10);
                break;
            default:
                return false;
        }

        if (newIdx < 0 || newIdx >= count)
            return false;

        var item = ResultGrid.Items[newIdx];
        if (!ReferenceEquals(ResultGrid.SelectedItem, item))
            ResultGrid.SelectedItem = item;
        ResultGrid.ScrollIntoView(item);
        return true;
    }

    private bool ShouldIgnoreGlobalResultNavigation()
    {
        var fe = Keyboard.FocusedElement;
        if (fe is TextBoxBase || fe is PasswordBox)
            return true;
        if (fe is MenuItem || fe is ContextMenu)
            return true;
        if (fe is DependencyObject o)
        {
            if (IsDescendantOf(RootsList, o) || IsDescendantOf(CustomWordsList, o))
                return true;
        }

        return false;
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsResultNavigationKey(e.Key))
            return;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 && ResultGrid.SelectionMode == DataGridSelectionMode.Extended)
            return;
        if (ShouldIgnoreGlobalResultNavigation())
            return;
        if (ResultGrid.Items.Count == 0)
            return;

        var fe = Keyboard.FocusedElement as DependencyObject;
        if (fe != null && IsDescendantOf(ResultGrid, fe))
            return;

        if (!TryNavigateResults(e.Key))
            return;

        e.Handled = true;
        FocusSelectedResultRow();
    }

    private void PreviewHost_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is not DependencyObject newFocus)
            return;
        if (PreviewHostGrid == null || !IsDescendantOf(PreviewHostGrid, newFocus))
            return;

        RestoreFocusToResultsGrid();
    }

    /// <summary>Внутренности предпросмотра (ScrollViewer, полосы прокрутки) не участвуют в фокусе — стрелки остаются у таблицы.</summary>
    private void DisablePreviewScrollFocus()
    {
        try
        {
            static void Walk(DependencyObject o, int depth)
            {
                if (depth > 64)
                    return;
                switch (o)
                {
                    case ScrollViewer sv:
                        sv.Focusable = false;
                        sv.IsTabStop = false;
                        break;
                    case ScrollBar sb:
                        sb.Focusable = false;
                        sb.IsTabStop = false;
                        break;
                    case RepeatButton rb:
                        rb.Focusable = false;
                        rb.IsTabStop = false;
                        break;
                    case Thumb th:
                        th.Focusable = false;
                        th.IsTabStop = false;
                        break;
                }

                var n = VisualTreeHelper.GetChildrenCount(o);
                for (var i = 0; i < n; i++)
                    Walk(VisualTreeHelper.GetChild(o, i), depth + 1);
            }

            Walk(PreviewBox, 0);
        }
        catch
        {
            // ignore
        }
    }

    private static bool IsDescendantOf(DependencyObject ancestor, DependencyObject? node)
    {
        for (var cur = node; cur != null; cur = VisualTreeHelper.GetParent(cur))
        {
            if (ReferenceEquals(cur, ancestor))
                return true;
        }

        return false;
    }

    /// <summary>Клавиатурный фокус на выделенной строке результатов (не только на DataGrid).</summary>
    private void FocusSelectedResultRow()
    {
        try
        {
            if (!IsLoaded || ResultGrid.Items.Count == 0)
                return;

            if (ResultGrid.SelectedItem != null)
                ResultGrid.ScrollIntoView(ResultGrid.SelectedItem);

            ResultGrid.UpdateLayout();

            if (ResultGrid.SelectedItem != null &&
                ResultGrid.ItemContainerGenerator.ContainerFromItem(ResultGrid.SelectedItem) is DataGridRow dgr &&
                !dgr.IsNewItem)
            {
                dgr.Focusable = true;
                if (!dgr.Focus())
                    Keyboard.Focus(dgr);
            }
            else
            {
                if (!ResultGrid.Focus())
                    Keyboard.Focus(ResultGrid);
            }

            // Повтор после текущего кадра — если шаблон/скролл ещё перехватили фокус.
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                try
                {
                    if (!IsLoaded || ResultGrid.Items.Count == 0)
                        return;
                    if (ResultGrid.SelectedItem is not FoundFileEntry)
                        return;
                    if (ResultGrid.ItemContainerGenerator.ContainerFromItem(ResultGrid.SelectedItem) is DataGridRow row &&
                        !row.IsNewItem)
                    {
                        row.Focusable = true;
                        if (!row.Focus())
                            Keyboard.Focus(row);
                    }
                    else
                    {
                        if (!ResultGrid.Focus())
                            Keyboard.Focus(ResultGrid);
                    }
                }
                catch
                {
                    // ignore
                }
            });
        }
        catch
        {
            // ignore
        }
    }

    /// <summary>Возврат клавиатурного фокуса на выбранную строку — без таймера, чтобы стрелки срабатывали с первого нажатия.</summary>
    private void RestoreFocusToResultsGrid()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, FocusSelectedResultRow);
    }

    private void ScrollPreviewToFirstHighlight()
    {
        try
        {
            var fd = PreviewBox.Document;
            if (fd == null)
                return;

            foreach (var block in fd.Blocks)
            {
                if (block is not Paragraph p)
                    continue;
                foreach (var inline in p.Inlines)
                {
                    if (inline is not Run run || run.Background == null)
                        continue;

                    var tp = run.ContentStart;
                    // Не трогаем CaretPosition — иначе RichTextBox забирает фокус у списка результатов.
                    var rect = tp.GetCharacterRect(LogicalDirection.Forward);
                    if (rect.IsEmpty)
                        rect = tp.GetCharacterRect(LogicalDirection.Backward);

                    var sv = FindVisualChild<ScrollViewer>(PreviewBox);
                    if (sv != null && !rect.IsEmpty)
                    {
                        var y = sv.VerticalOffset + rect.Top - 48;
                        sv.ScrollToVerticalOffset(Math.Max(0, y));
                    }

                    return;
                }
            }
        }
        catch
        {
            // ignore
        }
        finally
        {
            RestoreFocusToResultsGrid();
        }
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var ch = VisualTreeHelper.GetChild(parent, i);
            if (ch is T match)
                return match;
            var nested = FindVisualChild<T>(ch);
            if (nested != null)
                return nested;
        }

        return null;
    }

    private void SetPreviewLoading(bool on)
    {
        PreviewLoadingOverlay.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        PreviewLoadBar.IsIndeterminate = on;
    }

    private void ResultGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        OpenSelectedExternal();
    }

    private void MenuOpen_Click(object sender, RoutedEventArgs e)
    {
        OpenSelectedExternal();
    }

    private void OpenSelectedExternal()
    {
        if (ResultGrid.SelectedItem is not FoundFileEntry row)
            return;
        try
        {
            var path = row.FilePath;
            var sepIdx = path.IndexOf("::", StringComparison.Ordinal);
            if (sepIdx >= 0)
                path = path[..sepIdx];
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Не удалось открыть", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ResultGrid_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Delete)
        {
            e.Handled = true;
            PromptDeleteSelected();
            return;
        }

        if (!IsResultNavigationKey(e.Key))
            return;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 && ResultGrid.SelectionMode == DataGridSelectionMode.Extended)
            return;

        if (TryNavigateResults(e.Key))
        {
            e.Handled = true;
            FocusSelectedResultRow();
        }
    }

    private void MenuDelete_Click(object sender, RoutedEventArgs e)
    {
        PromptDeleteSelected();
    }

    private void PromptDeleteSelected()
    {
        var selected = ResultGrid.SelectedItems
            .OfType<FoundFileEntry>()
            .DistinctBy(x => x.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (selected.Count == 0)
            return;

        var deletable = selected
            .Where(x => !x.IsInArchive)
            .ToList();

        if (deletable.Count == 0)
        {
            MessageBox.Show(this,
                "Удаление файлов внутри архива в текущей версии недоступно (без изменения архива).",
                "Удаление",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (deletable.Count != selected.Count)
        {
            MessageBox.Show(this,
                "Удаление: внутриархивные совпадения пропущены. Будут удалены только файлы вне архива.",
                "Удаление",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        var dlg = new DeleteWindow { Owner = this };
        dlg.SetSelectedCount(deletable.Count);
        if (dlg.ShowDialog() != true)
            return;

        switch (dlg.Result)
        {
            case DeleteWindow.DeleteMode.ListOnly:
                foreach (var row in deletable)
                {
                    _hits.Remove(row);
                    _previewCache.Remove(row.FilePath);
                }
                Renumber();
                break;
            case DeleteWindow.DeleteMode.Permanent:
                foreach (var row in deletable)
                {
                    try
                    {
                        if (File.Exists(row.FilePath))
                            File.Delete(row.FilePath);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(this, ex.Message, "Удаление", MessageBoxButton.OK, MessageBoxImage.Error);
                        return;
                    }

                    _hits.Remove(row);
                    _previewCache.Remove(row.FilePath);
                }
                Renumber();
                break;
            case DeleteWindow.DeleteMode.Secure:
                foreach (var row in deletable)
                {
                    try
                    {
                        if (File.Exists(row.FilePath))
                            SecureDelete.DeleteFile(row.FilePath);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(this, ex.Message, "Удаление", MessageBoxButton.OK, MessageBoxImage.Error);
                        return;
                    }

                    _hits.Remove(row);
                    _previewCache.Remove(row.FilePath);
                }
                Renumber();
                break;
        }
    }

    private async void MenuBackups_Click(object sender, RoutedEventArgs e)
    {
        var wnd = new BackupManagerWindow { Owner = this };
        if (wnd.ShowDialog() != true || string.IsNullOrWhiteSpace(wnd.SelectedBackupPath))
            return;

        BackupSession session;
        try
        {
            session = BackupStorage.LoadBackup(wnd.SelectedBackupPath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Бэкап", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        ApplyBackupToUi(session);

        if (wnd.ContinueRequested && !session.Completed && session.Checkpoint != null)
        {
            if (_cts != null)
                _cts.Cancel();

            var opt = FromSnapshot(session.Options);
            _cts = new CancellationTokenSource();
            var token = _cts.Token;

            try
            {
                await StartScanAsync(opt, session.Checkpoint, keepExistingHits: true, sessionId: Guid.NewGuid().ToString("N"), token);
                SbDone.Text = $"Сканирование завершено. Найдено: {_hits.Count}";
                SbDone.Visibility = Visibility.Visible;
            }
            catch (OperationCanceledException)
            {
                // Уже сохранён interrupted бэкап в StartScanAsync/OnClosing.
            }
        }
        else
        {
            SbDone.Text = session.Completed
                ? $"Сканирование завершено. Найдено: {_hits.Count}"
                : $"Бэкап прерван. Найдено: {_hits.Count}";
            SbDone.Visibility = Visibility.Visible;
            SbStatus.Text = "Бэкап загружен";
        }
    }

    private void ApplyBackupToUi(BackupSession session)
    {
        // Настройки
        ChkPdf.IsChecked = session.Options.SearchPdf;
        ChkWord.IsChecked = session.Options.SearchWord;
        ChkExcel.IsChecked = session.Options.SearchExcel;
        ChkCheckArchives.IsChecked = session.Options.CheckArchives;
        ChkDst.IsChecked = session.Options.SearchDst;
        ChkCer.IsChecked = session.Options.SearchCer;

        ChkPresetDsp.IsChecked = session.Options.PresetDsp;
        ChkPresetUsage.IsChecked = session.Options.PresetDspUsage;
        ChkPresetSecret.IsChecked = session.Options.PresetSecret;
        ChkPresetTopSecret.IsChecked = session.Options.PresetTopSecret;
        ChkPresetSov.IsChecked = session.Options.PresetSovSecret;
        ChkPresetSpaced.IsChecked = session.Options.PresetSpacedSecret;

        _roots.Clear();
        foreach (var r in session.Options.RootPaths)
            _roots.Add(r);

        _customWords.Clear();
        foreach (var w in session.Options.CustomKeywords)
            _customWords.Add(w);

        // Результаты
        _hits.Clear();
        _previewCache.Clear();
        _hitPaths.Clear();

        var i = 1;
        foreach (var h in session.Hits)
        {
            h.Index = i++;
            _hits.Add(h);
            _hitPaths.Add(h.FilePath);
        }

        ResultGrid.Items.Refresh();
        SbCounts.Text = $"Найдено: {_hits.Count}";
        SbPathLine.Text = "";
        TxtStatus.Text = $"Загружено: {_hits.Count} совпадений";
    }
}
