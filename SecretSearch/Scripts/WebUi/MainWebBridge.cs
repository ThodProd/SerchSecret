using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Threading;
using SecretSearch;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using SecretSearch.Models;
using SecretSearch.Services.Backup;
using SecretSearch.Services.Delete;
using SecretSearch.ViewModels;

namespace SecretSearch.WebUi;

/// <summary>Связка WebView2 ↔ ViewModel: JSON-состояние в React и команды из React.</summary>
public sealed class MainWebBridge : IDisposable
{
    private const int MaxContentRows = 12_000;
    private const int MaxIndexRows = 45_000;
    /// <summary>Ограничение размера текста в postMessage (WebView2 / JSON).</summary>
    private const int MaxWebPreviewChars = 350_000;

    private readonly MainWindow _window;
    private readonly WebView2 _webView;
    private readonly MainViewModel _vm;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _pushTimer;
    private readonly JsonSerializerOptions _json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private CoreWebView2? _core;
    private bool _attached;
    private int _stateRevision;

    public MainWebBridge(MainWindow window, WebView2 webView, MainViewModel vm)
    {
        _window = window;
        _webView = webView;
        _vm = vm;
        _dispatcher = window.Dispatcher;
        _pushTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(95) };
        _pushTimer.Tick += (_, _) =>
        {
            _pushTimer.Stop();
            TryPushState();
        };
    }

    public async Task InitializeAsync()
    {
        var userData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SecretSearch",
            "WebView2");

        Directory.CreateDirectory(userData);

        var env = await CoreWebView2Environment.CreateAsync(userDataFolder: userData).ConfigureAwait(true);
        await _webView.EnsureCoreWebView2Async(env).ConfigureAwait(true);

        _core = _webView.CoreWebView2;
        _core.Settings.IsStatusBarEnabled = false;
        _core.WebMessageReceived += OnWebMessageReceived;

        var htmlPath = WebUiHtmlLocator.ResolveIndexHtmlPath();
        if (string.IsNullOrEmpty(htmlPath))
        {
            var names = string.Join(", ", Assembly.GetExecutingAssembly().GetManifestResourceNames());
            _core.NavigateToString(
                "<html><body style=\"font-family:sans-serif;padding:24px\">" +
                "<p>Не найден UI (<b>index.html</b>): нет файла рядом с программой и нет встроенной копии в exe.</p>" +
                "<p>Соберите проект с UI: <code>cd web</code> затем <code>npm ci</code> и <code>npm run build</code>, " +
                "либо <code>dotnet build</code> <u>без</u> <code>-p:SkipWebBuild=true</code>, чтобы в exe попал интерфейс.</p>" +
                "<p style=\"color:#64748b;font-size:12px\">Ресурсы сборки: " + System.Net.WebUtility.HtmlEncode(names) + "</p>" +
                "</body></html>");
            return;
        }

        _core.Navigate(new Uri(htmlPath).AbsoluteUri);
        _core.NavigationCompleted += OnNavigationCompleted;
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!e.IsSuccess || _attached)
            return;

        _attached = true;
        AttachViewModel();
        SchedulePush();
    }

    private void AttachViewModel()
    {
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.ContentSearchFiles.CollectionChanged += OnContentSearchFilesChanged;
        _vm.FileSearch.PropertyChanged += OnFileSearchPropertyChanged;
        _vm.FileSearch.Roots.CollectionChanged += OnFileSearchRootsChanged;
        foreach (FileIndexRootItem root in _vm.FileSearch.Roots)
            root.PropertyChanged += OnFileIndexRootPropertyChanged;
    }

    private void DetachViewModel()
    {
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.ContentSearchFiles.CollectionChanged -= OnContentSearchFilesChanged;
        _vm.FileSearch.PropertyChanged -= OnFileSearchPropertyChanged;
        _vm.FileSearch.Roots.CollectionChanged -= OnFileSearchRootsChanged;
        foreach (FileIndexRootItem root in _vm.FileSearch.Roots)
            root.PropertyChanged -= OnFileIndexRootPropertyChanged;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e) => SchedulePush();

    private void OnContentSearchFilesChanged(object? sender, NotifyCollectionChangedEventArgs e) => SchedulePush();

    private void OnFileSearchPropertyChanged(object? sender, PropertyChangedEventArgs e) => SchedulePush();

    private void OnFileIndexRootPropertyChanged(object? sender, PropertyChangedEventArgs e) => SchedulePush();

    private void OnFileSearchRootsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
        {
            foreach (FileIndexRootItem o in e.OldItems)
                o.PropertyChanged -= OnFileIndexRootPropertyChanged;
        }

        if (e.NewItems != null)
        {
            foreach (FileIndexRootItem n in e.NewItems)
                n.PropertyChanged += OnFileIndexRootPropertyChanged;
        }

        SchedulePush();
    }

    private void SchedulePush()
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(SchedulePush);
            return;
        }

        _pushTimer.Stop();
        _pushTimer.Start();
    }

    private void TryPushState()
    {
        if (_core == null)
            return;

        try
        {
            var rev = Interlocked.Increment(ref _stateRevision);
            var json = JsonSerializer.Serialize(new { type = WebOutbound.State, stateRev = rev, payload = BuildPayload() }, _json);
            _core.PostWebMessageAsString(json);
        }
        catch (Exception ex)
        {
            try
            {
                var err = JsonSerializer.Serialize(new { type = WebOutbound.Error, payload = new { message = ex.Message } }, _json);
                _core.PostWebMessageAsString(err);
            }
            catch
            {
                // ignore
            }
        }
    }

    private WebUiPayload BuildPayload()
    {
        var contentRows = new List<WebContentFileRow>();
        var n = 0;
        foreach (var f in _vm.EnumerateVisibleContentFiles())
        {
            if (++n > MaxContentRows)
                break;

            contentRows.Add(new WebContentFileRow
            {
                Id = f.FilePath,
                Index = f.Index,
                FileName = f.FileName,
                Extension = f.Extension,
                KindLabel = f.KindLabel,
                FilePath = f.FilePath,
                Size = f.SizeBytes,
                LastModified = f.LastModifiedUtc?.ToUniversalTime().ToString("O") ?? "",
                Keyword = string.IsNullOrWhiteSpace(f.WordsFound)
                    ? (f.KeywordsMatched.Count > 0 ? string.Join(", ", f.KeywordsMatched) : "")
                    : f.WordsFound,
                StatusLabel = f.StatusLabel,
                ProcessingState = MapProcessingState(f.ProcessingState),
                MatchInTopRegion = f.MatchInTopRegion,
                IsInArchive = f.IsInArchive,
                IsArchiveSummary = f.IsArchiveSummary,
                IsCurrentFile = f.IsCurrentFile
            });
        }

        var indexRows = new List<WebIndexFileRow>();
        var totalIndex = 0;
        foreach (var item in _vm.FileSearch.EnumerateResultItems())
        {
            totalIndex++;
            if (indexRows.Count >= MaxIndexRows)
                continue;

            indexRows.Add(new WebIndexFileRow
            {
                Id = item.Path,
                Name = item.Name,
                Path = item.Path,
                Size = item.Size,
                DateModified = item.DateModified.ToUniversalTime().ToString("O"),
                Location = item.Location
            });
        }

        var presets = new Dictionary<string, bool>
        {
            ["dsp"] = _vm.PresetDsp,
            ["dspUsage"] = _vm.PresetDspUsage,
            ["secret"] = _vm.PresetSecret,
            ["topSecret"] = _vm.PresetTopSecret,
            ["sovSecret"] = _vm.PresetSovSecret,
            ["spacedSecret"] = _vm.PresetSpacedSecret,
            ["dou"] = _vm.PresetDou,
            ["memorandum"] = _vm.PresetMemorandum,
            ["grif"] = _vm.PresetGrif
        };

        var indexRoots = _vm.FileSearch.Roots.Select(r => new WebIndexRootRow
        {
            Id = r.FullPath,
            DisplayName = r.DisplayName,
            Prefix = ToWebPathPrefix(r.FullPath),
            IsChecked = r.IsChecked,
            IsCustom = r.IsCustom
        }).ToList();

        return new WebUiPayload
        {
            ActiveTab = _vm.SelectedTabIndex,
            Content = new WebContentPane
            {
                SearchRoots = _vm.SearchRoots.ToList(),
                NewRootPath = _vm.NewRootPath,
                CustomKeywords = _vm.CustomKeywords.ToList(),
                CustomExtensions = _vm.CustomExtensions.ToList(),
                NewKeyword = _vm.NewKeyword,
                NewExtension = _vm.NewExtension,
                ContentFilterDraft = _vm.ContentFilterDraft,
                AppliedContentFilter = _vm.ContentSearchText,
                SearchPdf = _vm.SearchPdf,
                SearchWord = _vm.SearchWord,
                SearchExcel = _vm.SearchExcel,
                SearchArchives = _vm.SearchArchives,
                Presets = presets,
                Files = contentRows,
                ContentFilesCapped = n > MaxContentRows,
                SelectedFilePath = _vm.SelectedFile?.FilePath,
                IsSearching = _vm.IsSearching,
                ProcessedFilesCount = _vm.ProcessedFilesCount,
                TotalFilesCount = _vm.TotalFilesCount,
                CurrentFilePath = _vm.CurrentFilePath,
                StatusText = _vm.StatusText,
                CurrentStageText = _vm.CurrentStageText,
                FoundFilesCount = _vm.FoundFilesCount,
                IsPreviewLoading = _vm.IsPreviewLoading,
                PreviewLoadingMessage = _vm.PreviewLoadingMessage,
                WebPreviewPlainText = TruncateWebPreview(_vm.WebPreviewPlainText),
                WebPreviewKeywords = _vm.WebPreviewKeywords.ToList(),
                IsDeleteOverlayVisible = _vm.IsDeleteOverlayVisible,
                DeleteProgressCurrent = _vm.DeleteProgressCurrent,
                DeleteProgressTotal = _vm.DeleteProgressTotal,
                DeleteProgressText = _vm.DeleteProgressText,
                CurrentDeletionStatus = _vm.CurrentDeletionStatus
            },
            Index = new WebIndexPane
            {
                Roots = indexRoots,
                SearchText = _vm.FileSearch.SearchText,
                IsBusy = _vm.FileSearch.IsBusy,
                VisibleResultsCount = _vm.FileSearch.VisibleResultsCount,
                TotalIndexedCount = totalIndex,
                ResultsCapped = totalIndex > MaxIndexRows,
                SelectedResultPath = _vm.FileSearch.SelectedResult?.Path,
                Results = indexRows
            }
        };
    }

    private static string ToWebPathPrefix(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return "";
        var t = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return t.Replace('\\', '/') + "/";
    }

    private static string TruncateWebPreview(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return "";

        if (text.Length <= MaxWebPreviewChars)
            return text;

        return text[..MaxWebPreviewChars] + "\n\n… [текст обрезан для интерфейса]";
    }

    private static string MapProcessingState(FileProcessingState s) => s switch
    {
        FileProcessingState.Pending => "pending",
        FileProcessingState.Processing => "processing",
        FileProcessingState.NoMatch => "noMatch",
        FileProcessingState.Match => "match",
        FileProcessingState.Skipped => "skipped",
        FileProcessingState.Error => "error",
        FileProcessingState.Timeout => "timeout",
        _ => "pending"
    };

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            var raw = args.TryGetWebMessageAsString() ?? args.WebMessageAsJson;
            if (string.IsNullOrWhiteSpace(raw))
                return;

            // Важно: JsonElement ссылается на JsonDocument — парсить и await'ить только внутри одной
            // области жизни документа. Раньше doc освобождался до выхода из OnWebMessageReceived, а
            // HandleInboundAsync выполнялся позже на UI-потоке → повреждённый payload (вкладки, выбор, пути).
            _ = _dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    using var doc = JsonDocument.Parse(raw);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var typeEl))
                        return;

                    var type = typeEl.GetString();
                    var payload = root.TryGetProperty("payload", out var p) ? p : default;

                    await HandleInboundAsync(type, payload).ConfigureAwait(true);
                }
                catch
                {
                    // malformed / сбой обработки сообщения
                }
            });
        }
        catch
        {
            // malformed
        }
    }

    private async Task HandleInboundAsync(string? type, JsonElement payload)
    {
        try
        {
            switch (type)
            {
                case WebInbound.Ready:
                    TryPushState();
                    return;
                case WebInbound.SetTab:
                {
                    var tab = ParseTabIndex(payload);
                    _vm.SelectedTabIndex = Math.Clamp(tab, 0, 1);
                    _vm.SaveConfigurationSnapshot();
                    SchedulePush();
                    return;
                }
                case WebInbound.ContentPickRoot:
                    PickContentRoot();
                    return;
                case WebInbound.ContentAddRoot:
                    if (payload.ValueKind == JsonValueKind.String)
                        _vm.NewRootPath = payload.GetString() ?? "";
                    else if (payload.TryGetProperty("path", out var pathEl))
                        _vm.NewRootPath = pathEl.GetString() ?? "";
                    if (_vm.AddRootCommand.CanExecute(null))
                        _vm.AddRootCommand.Execute(null);
                    SchedulePush();
                    return;
                case WebInbound.ContentRemoveRoot:
                {
                    var path = ReadPath(payload);
                    if (!string.IsNullOrWhiteSpace(path))
                        _vm.RemoveSearchRootByPath(path);
                    SchedulePush();
                    return;
                }
                case WebInbound.ContentSetFilterDraft:
                    _vm.ContentFilterDraft = ReadStringProp(payload, "draft") ?? "";
                    return;
                case WebInbound.ContentApplyFilter:
                    if (_vm.ApplyContentFilterCommand.CanExecute(null))
                        _vm.ApplyContentFilterCommand.Execute(null);
                    SchedulePush();
                    return;
                case WebInbound.ContentPatchSettings:
                    ApplyContentPatch(payload);
                    SchedulePush();
                    return;
                case WebInbound.ContentAddKeyword:
                {
                    var kw = ReadStringProp(payload, "text");
                    if (!string.IsNullOrWhiteSpace(kw))
                        _vm.NewKeyword = kw;
                    if (_vm.AddKeywordCommand.CanExecute(null))
                        _vm.AddKeywordCommand.Execute(null);
                    SchedulePush();
                    return;
                }
                case WebInbound.ContentRemoveKeyword:
                {
                    var kw = ReadStringProp(payload, "text");
                    if (!string.IsNullOrWhiteSpace(kw))
                        _vm.RemoveCustomKeywordByText(kw);
                    SchedulePush();
                    return;
                }
                case WebInbound.ContentAddExtension:
                {
                    var ext = ReadStringProp(payload, "text");
                    if (!string.IsNullOrWhiteSpace(ext))
                        _vm.NewExtension = ext;
                    if (_vm.AddExtensionCommand.CanExecute(null))
                        _vm.AddExtensionCommand.Execute(null);
                    SchedulePush();
                    return;
                }
                case WebInbound.ContentRemoveExtension:
                {
                    var ext = ReadStringProp(payload, "text");
                    if (!string.IsNullOrWhiteSpace(ext))
                        _vm.RemoveCustomExtensionByText(ext);
                    SchedulePush();
                    return;
                }
                case WebInbound.ContentSetSelected:
                {
                    var path = ReadPath(payload);
                    _vm.SelectedFile = string.IsNullOrWhiteSpace(path)
                        ? null
                        : _vm.ContentSearchFiles.FirstOrDefault(x =>
                            string.Equals(x.FilePath, path, StringComparison.OrdinalIgnoreCase));
                    SchedulePush();
                    return;
                }
                case WebInbound.ContentStartSearch:
                    if (_vm.StartSearchCommand.CanExecute(null))
                        _vm.StartSearchCommand.Execute(null);
                    SchedulePush();
                    return;
                case WebInbound.ContentStopSearch:
                    if (_vm.StopSearchCommand.CanExecute(null))
                        _vm.StopSearchCommand.Execute(null);
                    SchedulePush();
                    return;
                case WebInbound.ContentSkipFile:
                    if (_vm.SkipCurrentFileCommand.CanExecute(null))
                        _vm.SkipCurrentFileCommand.Execute(null);
                    SchedulePush();
                    return;
                case WebInbound.ContentOpenFile:
                    _vm.OpenFile(_vm.ContentSearchFiles.FirstOrDefault(x =>
                        string.Equals(x.FilePath, ReadPath(payload), StringComparison.OrdinalIgnoreCase)));
                    return;
                case WebInbound.ContentOpenFolder:
                    _vm.OpenFolder(_vm.ContentSearchFiles.FirstOrDefault(x =>
                        string.Equals(x.FilePath, ReadPath(payload), StringComparison.OrdinalIgnoreCase)));
                    return;
                case WebInbound.ContentCopyPath:
                {
                    var path = ReadPath(payload);
                    if (!string.IsNullOrWhiteSpace(path))
                        Clipboard.SetText(path);
                    return;
                }
                case WebInbound.ContentDelete:
                    await DeleteContentAsync(payload).ConfigureAwait(true);
                    SchedulePush();
                    return;
                case WebInbound.ContentCleanWordCache:
                    if (_vm.CleanWordCacheCommand.CanExecute(null))
                        _vm.CleanWordCacheCommand.Execute(null);
                    SchedulePush();
                    return;
                case WebInbound.ContentCleanExcelCache:
                    if (_vm.CleanExcelCacheCommand.CanExecute(null))
                        _vm.CleanExcelCacheCommand.Execute(null);
                    SchedulePush();
                    return;
                case WebInbound.BackupsOpen:
                    await OpenBackupsAsync().ConfigureAwait(true);
                    SchedulePush();
                    return;
                case WebInbound.IndexPickFolder:
                    if (_vm.FileSearch.PickPathCommand.CanExecute(null))
                        _vm.FileSearch.PickPathCommand.Execute(null);
                    SchedulePush();
                    return;
                case WebInbound.IndexSetRootChecked:
                {
                    var path = ReadStringProp(payload, "path");
                    var chk = ReadBoolProp(payload, "checked");
                    var root = _vm.FileSearch.Roots.FirstOrDefault(r =>
                        string.Equals(r.FullPath, path, StringComparison.OrdinalIgnoreCase));
                    if (root != null)
                        root.IsChecked = chk;
                    _vm.SaveConfigurationSnapshot();
                    SchedulePush();
                    return;
                }
                case WebInbound.IndexRemoveRoot:
                {
                    var path = ReadStringProp(payload, "path");
                    var root = _vm.FileSearch.Roots.FirstOrDefault(r =>
                        string.Equals(r.FullPath, path, StringComparison.OrdinalIgnoreCase));
                    if (root != null)
                        _vm.FileSearch.RemoveRootItem(root);
                    _vm.SaveConfigurationSnapshot();
                    SchedulePush();
                    return;
                }
                case WebInbound.IndexSetSearchText:
                    _vm.FileSearch.SearchText = ReadStringProp(payload, "text") ?? "";
                    return;
                case WebInbound.IndexLoadNtfs:
                    if (_vm.FileSearch.LoadNtfsDataCommand.CanExecute(null))
                        _vm.FileSearch.LoadNtfsDataCommand.Execute(null);
                    SchedulePush();
                    return;
                case WebInbound.IndexOpenFile:
                    _vm.FileSearch.OpenFile(FindIndexItem(ReadPath(payload)));
                    return;
                case WebInbound.IndexOpenFolder:
                    _vm.FileSearch.OpenFolder(FindIndexItem(ReadPath(payload)));
                    return;
                case WebInbound.IndexDelete:
                    _vm.FileSearch.DeleteResultFile(FindIndexItem(ReadPath(payload)));
                    SchedulePush();
                    return;
            }
        }
        catch (Exception ex)
        {
            _vm.StatusText = $"Команда UI: {ex.Message}";
            SchedulePush();
        }
    }

    private FileItem? FindIndexItem(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        return _vm.FileSearch.EnumerateResultItems().FirstOrDefault(x =>
            string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
    }

    private void PickContentRoot()
    {
        var dialog = new OpenFolderDialog { Title = "Выберите папку для сканирования" };
        if (dialog.ShowDialog(_window) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            _vm.NewRootPath = dialog.FolderName;
            if (_vm.AddRootCommand.CanExecute(null))
                _vm.AddRootCommand.Execute(null);
        }
    }

    private void ApplyContentPatch(JsonElement payload)
    {
        if (payload.TryGetProperty("newRootPath", out var nrp))
            _vm.NewRootPath = nrp.GetString() ?? "";
        if (payload.TryGetProperty("newKeyword", out var nkw))
            _vm.NewKeyword = nkw.GetString() ?? "";
        if (payload.TryGetProperty("newExtension", out var nex))
            _vm.NewExtension = nex.GetString() ?? "";
        if (payload.TryGetProperty("searchPdf", out var sp))
            _vm.SearchPdf = sp.GetBoolean();
        if (payload.TryGetProperty("searchWord", out var sw))
            _vm.SearchWord = sw.GetBoolean();
        if (payload.TryGetProperty("searchExcel", out var se))
            _vm.SearchExcel = se.GetBoolean();
        if (payload.TryGetProperty("searchArchives", out var sa))
            _vm.SearchArchives = sa.GetBoolean();
        if (payload.TryGetProperty("presets", out var pr) && pr.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in pr.EnumerateObject())
            {
                if (prop.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    continue;
                var bv = prop.Value.GetBoolean();
                switch (prop.Name)
                {
                    case "dsp": _vm.PresetDsp = bv; break;
                    case "dspUsage": _vm.PresetDspUsage = bv; break;
                    case "secret": _vm.PresetSecret = bv; break;
                    case "topSecret": _vm.PresetTopSecret = bv; break;
                    case "sovSecret": _vm.PresetSovSecret = bv; break;
                    case "spacedSecret": _vm.PresetSpacedSecret = bv; break;
                    case "dou": _vm.PresetDou = bv; break;
                    case "memorandum": _vm.PresetMemorandum = bv; break;
                    case "grif": _vm.PresetGrif = bv; break;
                }
            }
        }
    }

    private async Task DeleteContentAsync(JsonElement payload)
    {
        List<FoundFileEntry> list;
        if (payload.ValueKind == JsonValueKind.Array)
        {
            list = new List<FoundFileEntry>();
            foreach (var el in payload.EnumerateArray())
            {
                var p = el.GetString();
                var hit = _vm.ContentSearchFiles.FirstOrDefault(x =>
                    string.Equals(x.FilePath, p, StringComparison.OrdinalIgnoreCase));
                if (hit != null)
                    list.Add(hit);
            }
        }
        else if (payload.TryGetProperty("paths", out var paths) && paths.ValueKind == JsonValueKind.Array)
        {
            list = new List<FoundFileEntry>();
            foreach (var el in paths.EnumerateArray())
            {
                var p = el.GetString();
                var hit = _vm.ContentSearchFiles.FirstOrDefault(x =>
                    string.Equals(x.FilePath, p, StringComparison.OrdinalIgnoreCase));
                if (hit != null)
                    list.Add(hit);
            }
        }
        else
        {
            return;
        }

        if (list.Count == 0)
            return;

        var dialog = new DeleteWindow { Owner = _window };
        dialog.SetSelectedCount(list.Count);
        if (dialog.ShowDialog() != true)
            return;

        var mode = dialog.Result switch
        {
            DeleteWindow.DeleteMode.ListOnly => FileDeleteMode.ListOnly,
            DeleteWindow.DeleteMode.Permanent => FileDeleteMode.Permanent,
            DeleteWindow.DeleteMode.Secure => FileDeleteMode.Secure,
            _ => FileDeleteMode.ListOnly
        };

        await _vm.DeleteFilesAsync(list, mode).ConfigureAwait(true);
    }

    private async Task OpenBackupsAsync()
    {
        var win = new BackupManagerWindow { Owner = _window };
        if (win.ShowDialog() != true || string.IsNullOrWhiteSpace(win.SelectedBackupPath))
            return;

        try
        {
            var backupService = new BackupService();
            var session = backupService.LoadBackup(win.SelectedBackupPath);
            await _vm.LoadBackupAsync(session, win.ContinueRequested).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            MessageBox.Show(_window, ex.Message, "Бэкап", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string? ReadPath(JsonElement payload)
    {
        if (payload.ValueKind == JsonValueKind.String)
            return payload.GetString();
        return ReadStringProp(payload, "path");
    }

    private static string? ReadStringProp(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var el)
            ? el.GetString()
            : null;

    private static bool ReadBoolProp(JsonElement payload, string name)
    {
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty(name, out var el))
            return false;
        return el.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => false
        };
    }

    private static int ParseTabIndex(JsonElement payload)
    {
        switch (payload.ValueKind)
        {
            case JsonValueKind.Number:
                return payload.TryGetInt32(out var n) ? n : 0;
            case JsonValueKind.String:
                return int.TryParse(payload.GetString(), out var s) ? s : 0;
            case JsonValueKind.Object:
                if (payload.TryGetProperty("tab", out var t) && t.TryGetInt32(out n))
                    return n;
                if (payload.TryGetProperty("index", out t) && t.TryGetInt32(out n))
                    return n;
                return 0;
            default:
                return 0;
        }
    }

    public void Dispose()
    {
        _pushTimer.Stop();
        if (_attached)
            DetachViewModel();

        try
        {
            if (_core != null)
            {
                _core.NavigationCompleted -= OnNavigationCompleted;
                _core.WebMessageReceived -= OnWebMessageReceived;
            }
        }
        catch
        {
            // ignore
        }

        _core = null;
    }
}
