using System.ComponentModel;
using System.Windows;
using SecretSearch.ViewModels;
using SecretSearch.WebUi;

namespace SecretSearch;

public partial class MainWindow : Window
{
    private MainViewModel? ViewModel => DataContext as MainViewModel;
    private MainWebBridge? _bridge;

    public MainWindow()
    {
        InitializeComponent();
        Closing += OnClosing;
        Loaded += OnLoadedFirst;
    }

    private async void OnLoadedFirst(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoadedFirst;
        if (DataContext is MainViewModel vm)
        {
            _bridge = new MainWebBridge(this, WebHost, vm);
            try
            {
                await _bridge.InitializeAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    this,
                    $"Не удалось инициализировать WebView2: {ex.Message}\n\nУстановите компонент WebView2 Runtime.",
                    "СканСекретки",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        ViewModel?.PersistStateOnClosing();
        _bridge?.Dispose();
    }
}
