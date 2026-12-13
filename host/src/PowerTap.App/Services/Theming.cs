using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace PowerTap.App.Services;

/// <summary>Light theme with a sky-blue accent, as in Fantec (same author, MIT).</summary>
public static class Theming
{
    private static bool recolored;

    public static void Apply(FrameworkElement root, AppWindow window)
    {
        if (root.RequestedTheme != ElementTheme.Light) root.RequestedTheme = ElementTheme.Light;
        var bar = window.TitleBar;
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        if (recolored) return;
        recolored = true;
        var sky = Color.FromArgb(255, 0x0E, 0xA5, 0xE9);
        Recolor(Application.Current.Resources, new Dictionary<string, Color>
        {
            ["AccentFillColorDefaultBrush"] = sky,
            ["AccentFillColorSecondaryBrush"] = Color.FromArgb(0xE6, sky.R, sky.G, sky.B),
            ["AccentFillColorTertiaryBrush"] = Color.FromArgb(0xCC, sky.R, sky.G, sky.B),
            ["TextOnAccentFillColorPrimaryBrush"] = Colors.White,
        });
    }

    // The stock control styles alias the accent brushes, so overriding the keys is not enough: the brush objects are recoloured in place.
    private static void Recolor(ResourceDictionary dictionary, Dictionary<string, Color> values)
    {
        foreach (var key in new[] { "Light", "Default" })
            if (dictionary.ThemeDictionaries.TryGetValue(key, out var found) && found is ResourceDictionary themed)
                foreach (var (name, color) in values)
                    if (themed.TryGetValue(name, out var value) && value is SolidColorBrush brush) brush.Color = color;
        foreach (var merged in dictionary.MergedDictionaries) Recolor(merged, values);
    }
}
