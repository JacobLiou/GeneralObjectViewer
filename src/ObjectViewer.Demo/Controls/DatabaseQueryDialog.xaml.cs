using System.Windows;
using System.Windows.Controls;
using ObjectViewer.Extensions;

namespace ObjectViewer.Demo.Controls;

/// <summary>
/// Modal dialog collecting a database query import request (provider + connection string
/// + SQL). The connection string stays inside the request payload and is never shown
/// back in titles/status (FR-146).
/// </summary>
public partial class DatabaseQueryDialog : Window
{
    public DatabaseQueryDialog()
    {
        InitializeComponent();
        ProviderBox.ItemsSource = new[] { "sqlite" };
        ProviderBox.SelectedIndex = 0;
        QueryBox.Text = "select id, name, status, temperature, apiKey, lastSeenUtc from devices order by id";
    }

    /// <summary>Set when the user confirms; null when cancelled.</summary>
    public DatabaseQueryRequest? Request { get; private set; }

    private void OnInputChanged(object sender, TextChangedEventArgs e)
        => ImportButton.IsEnabled = !string.IsNullOrWhiteSpace(ConnectionStringBox.Text)
                                    && !string.IsNullOrWhiteSpace(QueryBox.Text);

    private void OnUseDemoDatabaseClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = DemoDatabase.EnsureCreated();
            ConnectionStringBox.Text = $"Data Source={path}";
            if (string.IsNullOrWhiteSpace(QueryBox.Text))
                QueryBox.Text = "select * from devices order by id";
            HintText.Text = $"演示库已就绪:{path}(devices / metrics / notes 三张表,含 apiKey / connectionString 敏感列)";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"创建演示库失败:\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnImportClick(object sender, RoutedEventArgs e)
    {
        Request = new DatabaseQueryRequest(
            ProviderName: (ProviderBox.SelectedItem as string) ?? "sqlite",
            ConnectionString: ConnectionStringBox.Text.Trim(),
            QueryText: QueryBox.Text.Trim(),
            RootName: "dbquery");
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
        => DialogResult = false;
}
