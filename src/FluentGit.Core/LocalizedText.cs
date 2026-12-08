using System.Globalization;
using System.Text.Json;

namespace FluentGit.Core;

public static class LocalizedText
{
    private static bool english;
    private static readonly Lazy<Dictionary<string, string>> English = new(() =>
    {
        using var stream = typeof(LocalizedText).Assembly.GetManifestResourceStream("FluentGit.Core.Strings.en-US.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    });

    public static void SetLanguage(string language)
    {
        english = language == "en-US";
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo(english ? "en-US" : "zh-CN");
    }

    public static string Text(string source) => english && English.Value.TryGetValue(source, out var value) ? value : source;
    public static string Format(FormattableString source) => string.Format(CultureInfo.CurrentCulture, Text(source.Format), source.GetArguments());
}