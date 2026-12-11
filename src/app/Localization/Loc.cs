using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.UI.Xaml.Markup;

namespace Redline.Localization;

// String tables live in Strings.<lang>.json as embedded resources. English
// is the fallback for any missing key, so a partial translation still works.
public static class Loc
{
    public static readonly (string Tag, string Name)[] Languages =
    [
        ("en-US", "English"),
        ("pt-BR", "Português (Brasil)"),
    ];

    private static Dictionary<string, string> _strings = [];
    private static Dictionary<string, string> _fallback = [];

    public static string Current { get; private set; } = "en-US";

    // setting is "system" or a tag from Languages.
    public static void Initialize(string setting)
    {
        Current = Resolve(setting);
        _fallback = LoadTable("en-US");
        _strings = Current == "en-US" ? _fallback : LoadTable(Current);
        CultureInfo.CurrentUICulture = new CultureInfo(Current);
    }

    public static string Resolve(string setting)
    {
        if (Languages.Any(l => l.Tag == setting))
            return setting;
        // Follow Windows: any Portuguese variant gets pt-BR for now.
        string ui = CultureInfo.InstalledUICulture.Name;
        return ui.StartsWith("pt", StringComparison.OrdinalIgnoreCase) ? "pt-BR" : "en-US";
    }

    public static string Get(string key) =>
        _strings.TryGetValue(key, out var s) ? s : _fallback.TryGetValue(key, out var f) ? f : key;

    public static string Format(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);

    private static Dictionary<string, string> LoadTable(string tag)
    {
        var asm = Assembly.GetExecutingAssembly();
        string expected = $"Redline.Localization.Strings.{tag}.json";
        // Fall back to any embedded table for this language, in case the
        // build gave the resource a different name.
        string? name = asm.GetManifestResourceNames().FirstOrDefault(n => n == expected)
            ?? asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith($".{tag}.json", StringComparison.OrdinalIgnoreCase));
        if (name is null)
            return [];
        using var stream = asm.GetManifestResourceStream(name);
        if (stream is null)
            return [];
        return JsonSerializer.Deserialize(stream, LocJsonContext.Default.DictionaryStringString) ?? [];
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class LocJsonContext : System.Text.Json.Serialization.JsonSerializerContext;

// XAML usage: Text="{l:Str Key=dashboard.title}"
[MarkupExtensionReturnType(ReturnType = typeof(string))]
public sealed partial class Str : MarkupExtension
{
    public string Key { get; set; } = "";

    protected override object ProvideValue() => Loc.Get(Key);
}
