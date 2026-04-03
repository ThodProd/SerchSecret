using System.Collections.ObjectModel;
using System.Windows;
using SecretSearch.Models;
using SecretSearch.Services;

namespace SecretSearch;

public partial class BackupManagerWindow : Window
{
    private readonly ObservableCollection<BackupEntryUi> _entries = new();

    public string? SelectedBackupPath { get; private set; }
    public bool ContinueRequested { get; private set; }

    public BackupManagerWindow()
    {
        InitializeComponent();
        BackupsGrid.ItemsSource = _entries;
        BtnContinue.IsEnabled = false;
        Loaded += (_, _) => LoadBackups();
    }

    private void LoadBackups()
    {
        _entries.Clear();
        var files = BackupStorage.ListBackups();
        foreach (var f in files)
        {
            try
            {
                var session = BackupStorage.LoadBackup(f);
                _entries.Add(new BackupEntryUi
                {
                    BackupPath = f,
                    FileName = System.IO.Path.GetFileName(f),
                    SavedAtLocal = session.SavedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss"),
                    StatusText = session.Completed ? "Завершен" : "Прерван",
                    HitsCount = session.Hits?.Count ?? 0,
                    Completed = session.Completed
                });
            }
            catch
            {
                // ignore corrupted
            }
        }
    }

    private void BackupsGrid_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var sel = BackupsGrid.SelectedItem as BackupEntryUi;
        if (sel == null)
            BtnContinue.IsEnabled = false;
        else
            BtnContinue.IsEnabled = !sel.Completed;
    }

    private void BtnOpen_Click(object sender, RoutedEventArgs e)
    {
        if (BackupsGrid.SelectedItem is not BackupEntryUi sel)
            return;
        SelectedBackupPath = sel.BackupPath;
        ContinueRequested = false;
        DialogResult = true;
    }

    private void BtnContinue_Click(object sender, RoutedEventArgs e)
    {
        if (BackupsGrid.SelectedItem is not BackupEntryUi sel)
            return;
        if (sel.Completed)
            return;
        SelectedBackupPath = sel.BackupPath;
        ContinueRequested = true;
        DialogResult = true;
    }

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (BackupsGrid.SelectedItem is not BackupEntryUi sel)
            return;

        var ok = MessageBox.Show(this, "Удалить выбранный бэкап?", "Бэкапы", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (ok != MessageBoxResult.Yes)
            return;

        try
        {
            BackupStorage.DeleteBackup(sel.BackupPath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Ошибка удаления", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        LoadBackups();
    }

    private sealed class BackupEntryUi
    {
        public string BackupPath { get; set; } = "";
        public string FileName { get; set; } = "";
        public string StatusText { get; set; } = "";
        public string SavedAtLocal { get; set; } = "";
        public int HitsCount { get; set; }
        public bool Completed { get; set; }
    }
}

