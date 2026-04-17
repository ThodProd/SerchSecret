using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SecretSearch.Models;
using SecretSearch.Services.Backup;
using SecretSearch.Services.Delete;
using SecretSearch.ViewModels;

namespace SecretSearch;

public partial class MainWindow : Window
{
    private MainViewModel? ViewModel => DataContext as MainViewModel;

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Closing += OnClosing;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is MainViewModel oldVm)
            oldVm.PropertyChanged -= ViewModelOnPropertyChanged;

        if (e.NewValue is MainViewModel newVm)
        {
            newVm.PropertyChanged += ViewModelOnPropertyChanged;
            ApplyPreviewDocument(newVm.PreviewDocument);
        }
    }

    private void ViewModelOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not MainViewModel vm)
            return;

        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(MainViewModel.PreviewDocument))
            ApplyPreviewDocument(vm.PreviewDocument ?? new FlowDocument());
    }

    private void ApplyPreviewDocument(FlowDocument document)
    {
        try
        {
            document.PagePadding = new Thickness(8);
            document.ColumnWidth = double.PositiveInfinity;
            document.PageWidth = 760;
            PreviewBox.Document = document;
        }
        catch (Exception ex)
        {
            try
            {
                PreviewBox.Document = new FlowDocument(new Paragraph(new Run($"Ошибка отображения: {ex.Message}")));
            }
            catch
            {
                // ignore
            }

            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var firstHighlightedRun = FindFirstHighlightedRun(document);
                if (firstHighlightedRun == null)
                    return;

                PreviewBox.Selection.Select(firstHighlightedRun.ContentStart, firstHighlightedRun.ContentStart);
                PreviewBox.CaretPosition = firstHighlightedRun.ContentStart;
                firstHighlightedRun.BringIntoView();
            }
            catch
            {
                // подсветка/скролл — необязательно; не должны ронять окно
            }
        }, DispatcherPriority.Background);
    }

    private static Run? FindFirstHighlightedRun(FlowDocument document)
    {
        try
        {
            var pointer = document.ContentStart;
            while (pointer != null && pointer.CompareTo(document.ContentEnd) < 0)
            {
                if (pointer.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.ElementStart &&
                    pointer.GetAdjacentElement(LogicalDirection.Forward) is Run run &&
                    run.Background is not null &&
                    run.Background != Brushes.Transparent)
                {
                    return run;
                }

                pointer = pointer.GetNextContextPosition(LogicalDirection.Forward);
            }
        }
        catch
        {
            return null;
        }

        return null;
    }

    private async void MenuBackups_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null)
            return;

        var window = new BackupManagerWindow { Owner = this };
        if (window.ShowDialog() != true || string.IsNullOrWhiteSpace(window.SelectedBackupPath))
            return;

        try
        {
            var backupService = new BackupService();
            var session = backupService.LoadBackup(window.SelectedBackupPath);
            await ViewModel.LoadBackupAsync(session, window.ContinueRequested);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Бэкап", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenSelectedFile_Click(object sender, RoutedEventArgs e)
    {
        ViewModel?.OpenFile(ContentResultGrid.SelectedItem as FoundFileEntry);
    }

    private void OpenSelectedFolder_Click(object sender, RoutedEventArgs e)
    {
        ViewModel?.OpenFolder(ContentResultGrid.SelectedItem as FoundFileEntry);
    }

    private async void DeleteSelected_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null)
            return;

        var selected = ContentResultGrid.SelectedItems.Cast<FoundFileEntry>().ToList();
        if (selected.Count == 0)
            return;

        await DeleteSelectedFilesAsync(selected);
    }

    private void CopySelectedPath_Click(object sender, RoutedEventArgs e)
    {
        var entry = ContentResultGrid.SelectedItem as FoundFileEntry;
        if (entry == null || string.IsNullOrWhiteSpace(entry.FilePath))
            return;

        Clipboard.SetText(entry.FilePath);
    }

    private async void ContentResultGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || ViewModel == null)
            return;

        var selected = ContentResultGrid.SelectedItems.Cast<FoundFileEntry>().ToList();
        if (selected.Count == 0)
            return;

        e.Handled = true;
        await DeleteSelectedFilesAsync(selected);
    }

    private async Task DeleteSelectedFilesAsync(IReadOnlyList<FoundFileEntry> selected)
    {
        if (ViewModel == null || selected.Count == 0)
            return;

        var dialog = new DeleteWindow { Owner = this };
        dialog.SetSelectedCount(selected.Count);
        if (dialog.ShowDialog() != true)
            return;

        var mode = dialog.Result switch
        {
            DeleteWindow.DeleteMode.ListOnly => FileDeleteMode.ListOnly,
            DeleteWindow.DeleteMode.Permanent => FileDeleteMode.Permanent,
            DeleteWindow.DeleteMode.Secure => FileDeleteMode.Secure,
            _ => FileDeleteMode.ListOnly
        };

        await ViewModel.DeleteFilesAsync(selected, mode);
    }

    private void SearchRootsList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || ViewModel == null)
            return;
        if (ViewModel.SelectedRoot == null)
            return;
        e.Handled = true;
        ViewModel.RemoveRootCommand.Execute(null);
    }

    private void CustomExtensionsList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || ViewModel == null)
            return;
        if (ViewModel.SelectedCustomExtension == null)
            return;
        e.Handled = true;
        ViewModel.RemoveExtensionCommand.Execute(null);
    }

    private void CustomKeywordsList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || ViewModel == null)
            return;
        if (ViewModel.SelectedKeyword == null)
            return;
        e.Handled = true;
        ViewModel.RemoveKeywordCommand.Execute(null);
    }

    private void PickRootFolder_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null)
            return;

        var dialog = new OpenFolderDialog
        {
            Title = "Выберите папку для сканирования"
        };

        if (dialog.ShowDialog(this) == true)
        {
            ViewModel.NewRootPath = dialog.FolderName;
            ViewModel.AddRootCommand.Execute(null);
        }
    }

    private void EverythingResultList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel?.FileSearch.OpenFileCommand.CanExecute(null) == true)
            ViewModel.FileSearch.OpenFileCommand.Execute(null);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        ViewModel?.PersistStateOnClosing();
    }
}
