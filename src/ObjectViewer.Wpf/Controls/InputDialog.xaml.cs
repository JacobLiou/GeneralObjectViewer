using System.Windows;

namespace ObjectViewer.Wpf.Controls;

/// <summary>Minimal modal text prompt (e.g. snapshot renaming). No logic beyond input.</summary>
public partial class InputDialog : Window
{
    private InputDialog(string title, string prompt, string initial)
    {
        InitializeComponent();
        Title = title;
        PromptText.Text = prompt;
        InputBox.Text = initial;
        Loaded += (_, _) => { InputBox.Focus(); InputBox.SelectAll(); };
    }

    /// <summary>Shows the prompt; returns null when cancelled or the input is empty.</summary>
    public static string? Show(Window? owner, string title, string prompt, string initial)
    {
        var dialog = new InputDialog(title, prompt, initial) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.InputBox.Text : null;
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(InputBox.Text))
            return;

        DialogResult = true;
    }
}
