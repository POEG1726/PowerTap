using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PowerTap.App.Services;
using PowerTap.App.Views;
using Windows.Graphics;

namespace PowerTap.App;

public sealed partial class MainWindow : Window
{
    // Pages are created once and kept, so the home page keeps polling and the wizard keeps its state.
    private readonly HomePage home = new();
    private readonly ProvisionPage provision = new();
    private readonly AboutPage about = new();

    public MainWindow()
    {
        InitializeComponent();
        SystemBackdrop = new MicaBackdrop();
        Theming.Apply(Root, AppWindow);
        var dpi = GetDpiForWindow(Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id));
        var scale = dpi == 0 ? 1.0 : dpi / 96.0;
        AppWindow.Resize(new SizeInt32((int)(980 * scale), (int)(720 * scale)));
        Nav.SelectedItem = HomeItem;
        Closed += (_, _) =>
        {
            home.Dispose();
            _ = provision.CloseAsync();
        };
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        sender.Content = ((args.SelectedItem as NavigationViewItem)?.Tag as string) switch
        {
            "provision" => provision,
            "about" => about,
            _ => home,
        };
    }
}
