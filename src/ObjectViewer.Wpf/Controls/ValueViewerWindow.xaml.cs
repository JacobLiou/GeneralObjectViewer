using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using ObjectViewer.Core.Viewers;

namespace ObjectViewer.Wpf.Controls;

/// <summary>
/// Specialized value viewer (text/json/xml/hex/image/enum/exception/task).
/// All content arrives pre-built in the <see cref="ValueView"/>; the window only
/// renders it, so masked content can never leak back into the UI.
/// </summary>
public partial class ValueViewerWindow : Window
{
    public ValueViewerWindow(ValueView view)
    {
        InitializeComponent();
        DataContext = view;

        if (view.ImageBytes is { } bytes)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            image.Freeze();
            PartImage.Source = image;
        }
    }
}
