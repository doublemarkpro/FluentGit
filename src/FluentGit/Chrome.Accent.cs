using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace FluentGit;

internal static partial class Chrome
{
    private static readonly Color White = Microsoft.UI.Colors.White, Black = Microsoft.UI.Colors.Black;
    private static Color chosen = Color(Green), foreground = Color(Green), tint = Color(Tint);
    private static readonly SolidColorBrush accentFill = new(), secondaryFill = new(), tertiaryFill = new(), onAccent = new();
    private static readonly SolidColorBrush brandTip = new();

    internal static bool TryAccent(string? text, out Color result)
    {
        result = default;
        if (text is not { Length: 7 } || text[0] != '#' || !text[1..].All(Uri.IsHexDigit)) return false;
        result = Color(text);
        return true;
    }

    private static Color Mix(Color from, Color to, double t)
    {
        byte Channel(byte a, byte b) => (byte)Math.Round(a + (b - a) * t);
        return Windows.UI.Color.FromArgb(255, Channel(from.R,to.R), Channel(from.G,to.G), Channel(from.B,to.B));
    }
    private static double Luminance(Color c)
    {
        static double Linear(byte channel) { double v = channel / 255d; return v <= .04045 ? v / 12.92 : Math.Pow((v+.055)/1.055, 2.4); }
        return .2126 * Linear(c.R) + .7152 * Linear(c.G) + .0722 * Linear(c.B);
    }
    private static void SetAccent(Color color)
    {
        chosen = color;
        foreground = color;
        // Keep accent text legible against the neutral selection surface, even for black or white input.
        for (int i = 1; i <= 20 && (IsDark ? Luminance(foreground) < .42 : Luminance(foreground) > .135); i++)
            foreground = Mix(color, IsDark ? White : Black, i / 20d);
        tint = Mix(IsDark ? Color("#202124") : White, foreground, IsDark ? .20 : .13);
        var text = Luminance(color) > .179 ? Black : White;
        accentFill.Color = color;
        onAccent.Color = text;
        brandTip.Color = Mix(color, text, .75);
        secondaryFill.Color = Mix(color, text, .07);
        tertiaryFill.Color = Mix(color, text, .12);
    }
    private static Color ResolveColor(string key) => key switch
    {
        Green or "#16755D" or "#196B5B" => foreground,
        Tint or "#DFF0E8" => tint,
        Ink or "#233932" => Color(IsDark ? "#F1F1F2" : "#202124"),
        Muted or "#596D66" or "#5C7068" => Color(IsDark ? "#BDBEC2" : "#585B61"),
        Line or "#D8E1DC" => Color(IsDark ? "#424348" : "#DCDDE1"),
        Paper => IsDark ? Color("#252629") : White,
        CanvasColor or "#F7F9F7" or "#F8FAF8" or "#F2F5F3" => Color(IsDark ? "#1D1E20" : "#F6F6F7"),
        "#123F36" => Mix(chosen, Black, .68),
        "#285F50" or "#386153" => Mix(chosen, Black, .48),
        "#E4F3D8" => Mix(IsDark ? Color("#303135") : White, foreground, .18),
        "#FAFFFC" => onAccent.Color,
        _ => Color(IsDark ? DarkColors.GetValueOrDefault(key, key) : key)
    };

    internal static void InstallAccentResources()
    {
        var resources = Application.Current.Resources;
        void Set(SolidColorBrush brush, params string[] keys)
        {
            foreach (string key in keys) resources[key] = brush;
        }
        Set(Brush(Green), "AccentTextFillColorPrimaryBrush", "TextControlBorderBrushFocused");
        Set(accentFill, "AccentFillColorDefaultBrush", "SystemControlHighlightAccentBrush",
            "AccentButtonBackground", "ProgressBarForeground", "ListViewItemSelectionIndicatorBrush", "ToggleSwitchFillOn",
            "ToggleSwitchStrokeOn");
        Set(secondaryFill, "AccentFillColorSecondaryBrush", "AccentButtonBackgroundPointerOver", "ToggleSwitchFillOnPointerOver");
        Set(tertiaryFill, "AccentFillColorTertiaryBrush", "AccentButtonBackgroundPressed", "ToggleSwitchFillOnPressed");
        Set(onAccent, "TextOnAccentFillColorPrimaryBrush", "AccentButtonForeground", "AccentButtonForegroundPointerOver",
            "AccentButtonForegroundPressed", "ToggleSwitchKnobFillOn");
        var checkBoxBrushes = new ResourceDictionary();
        checkBoxBrushes["ListViewItemCheckBrush"] = onAccent;
        foreach (var (interaction, fill) in new[] { ("", accentFill), ("PointerOver", secondaryFill), ("Pressed", tertiaryFill) })
        {
            checkBoxBrushes["ListViewItemCheckBoxSelected" + interaction + "Brush"] = fill;
            foreach (string state in new[] { "Checked", "Indeterminate" })
            {
                string suffix = state + interaction;
                checkBoxBrushes["CheckBoxCheckBackgroundFill" + suffix] = fill;
                checkBoxBrushes["CheckBoxCheckBackgroundStroke" + suffix] = fill;
                checkBoxBrushes["CheckBoxCheckGlyphForeground" + suffix] = onAccent;
            }
        }
        // Let the native template use the Windows contrast palette in high-contrast themes.
        var checkBoxThemes = new ResourceDictionary();
        checkBoxThemes.ThemeDictionaries["Default"] = checkBoxBrushes;
        checkBoxThemes.ThemeDictionaries["HighContrast"] = new ResourceDictionary();
        resources.MergedDictionaries.Add(checkBoxThemes);
    }
}
