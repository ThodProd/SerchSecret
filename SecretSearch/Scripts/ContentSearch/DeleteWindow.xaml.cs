using System.Windows;

namespace SecretSearch;

public partial class DeleteWindow : Window
{
    public enum DeleteMode
    {
        Cancel,
        ListOnly,
        Permanent,
        Secure
    }

    public DeleteMode Result { get; private set; } = DeleteMode.Cancel;

    public DeleteWindow()
    {
        InitializeComponent();
    }

    public void SetSelectedCount(int count)
    {
        if (count <= 1)
            TxtInfo.Text = "Выберите действие:";
        else
            TxtInfo.Text = $"Выберите действие (выбрано файлов: {count}):";
    }

    private void BtnListOnly_Click(object sender, RoutedEventArgs e)
    {
        Result = DeleteMode.ListOnly;
        DialogResult = true;
        Close();
    }

    private void BtnPermanent_Click(object sender, RoutedEventArgs e)
    {
        Result = DeleteMode.Permanent;
        DialogResult = true;
        Close();
    }

    private void BtnSecure_Click(object sender, RoutedEventArgs e)
    {
        Result = DeleteMode.Secure;
        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        Result = DeleteMode.Cancel;
        DialogResult = false;
        Close();
    }
}
