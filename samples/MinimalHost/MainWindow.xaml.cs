using System.Windows;
using ObjectViewer.Core.Graph;

namespace ObjectViewer.MinimalHost;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
        => await InspectAsync(EditPolicyMode.ReadOnly);

    private async void OnSafeClick(object sender, RoutedEventArgs e)
        => await InspectAsync(EditPolicyMode.ReadOnly);

    private async void OnEditableClick(object sender, RoutedEventArgs e)
        => await InspectAsync(EditPolicyMode.PublicSetters);

    private async Task InspectAsync(EditPolicyMode editPolicy)
    {
        var machine = DemoMachine.Create();
        await Viewer.SetRootAsync(new InspectionRequest
        {
            RootName = "machine",
            Value = machine,
            Options = InspectionOptions.SafeDefault with { EditPolicy = editPolicy },
        });

        StatusText.Text = editPolicy == EditPolicyMode.ReadOnly
            ? "Safe default — read-only, sensitive fields masked"
            : "EditPolicy=PublicSetters — double-click / F2 to edit";
    }
}

/// <summary>Self-contained sample graph — no Demo / TestModels dependency.</summary>
internal sealed class DemoMachine
{
    public string Name { get; set; } = "Line-A";
    public int Temperature { get; set; } = 42;
    public string Password { get; set; } = "do-not-leak";
    public DemoAxis[] Axes { get; set; } =
    [
        new() { Name = "X", Position = 1.2 },
        new() { Name = "Y", Position = 3.4 },
    ];

    public static DemoMachine Create() => new();
}

internal sealed class DemoAxis
{
    public string Name { get; set; } = "";
    public double Position { get; set; }
}
