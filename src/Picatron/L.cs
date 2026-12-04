using System.Globalization;
using System.Text.Json;
using Avalonia.Markup.Xaml;

namespace Picatron;

/// <summary>
/// UI language. Texts are written in English in the code and the views; other languages translate them with
/// Assets/i18n/&lt;code&gt;.json, keyed by the English text (for interpolated texts, by their format: "{0} images").
/// The language is chosen once at startup (Settings → Language restarts the app), so static texts are also right.
/// </summary>
public static class L
{
    public static IReadOnlyList<LanguageOption> Languages { get; } = new LanguageOption[]
    {
        new("en", "English"),
        new("es", "Español"),
    };

    private static Dictionary<string, string> _texts = new();

    /// <summary>Current language code ("en" or "es").</summary>
    public static string Code { get; private set; } = "en";

    /// <summary>Culture for dates and numbers in the current language.</summary>
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en-US");

    public static void Use(string? code)
    {
        Code = Languages.Any(l => l.Code == code) ? code! : "en";
        Culture = CultureInfo.GetCultureInfo(Code == "es" ? "es-ES" : "en-US");
        CultureInfo.DefaultThreadCurrentCulture = Culture;
        CultureInfo.DefaultThreadCurrentUICulture = Culture;
        CultureInfo.CurrentCulture = Culture;
        CultureInfo.CurrentUICulture = Culture;
        _texts = Code == "en" ? new() : Load(Code);
    }

    private static Dictionary<string, string> Load(string code)
    {
        try
        {
            using var stream = typeof(L).Assembly.GetManifestResourceStream($"Picatron.i18n.{code}.json");
            if (stream is not null)
                return JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? new();
        }
        catch (JsonException) { /* broken translation file: the UI stays in English */ }
        return new();
    }

    /// <summary>Translates a fixed text.</summary>
    public static string T(string english) => _texts.TryGetValue(english, out var text) ? text : english;

    /// <summary>Translates an interpolated text: <c>L.F($"{n} images")</c> looks up "{0} images".</summary>
    public static string F(FormattableString text) =>
        string.Format(Culture, T(text.Format), text.GetArguments());
}

public sealed record LanguageOption(string Code, string Name)
{
    public override string ToString() => Name;
}

/// <summary>Translated text in XAML: <c>Text="{l:Tr 'Clear filters'}"</c>.</summary>
public sealed class TrExtension : MarkupExtension
{
    public TrExtension() { }

    public TrExtension(string text) => Text = text;

    public string Text { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Text);
}
