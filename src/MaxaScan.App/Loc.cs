using System.Globalization;
using System.IO;
using System.Text.Json;

namespace MaxaScan.App;

/// <summary>
/// The texts in 21 languages: i18n/&lt;language&gt;.json, built into the program. A text missing in a language is shown
/// in English. The language chosen in the installer becomes the program's; without it – the language of Windows.
/// </summary>
public static class Loc
{
    private static readonly Dictionary<string, string> English = Load("en");
    private static Dictionary<string, string> _texts = English;

    /// <summary>Code → the language's own name, in the order of the menu.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Languages { get; } = Load("langs").ToList();

    public static string Language { get; private set; } = "en";
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en-GB");

    public static void Set(string? language)
    {
        Language = Languages.Any(l => l.Key == language) ? language! : "en";
        _texts = Language == "en" ? English : Load(Language);
        Culture = CultureInfo.GetCultureInfo(Language == "en" ? "en-GB" : Language);
    }

    /// <summary>The nearest of our languages to a Windows language; English when there is none.</summary>
    public static string Nearest(CultureInfo windows)
    {
        for (var c = windows; c.Name.Length > 0; c = c.Parent)
        {
            if (c.Name is "zh-Hans") return "zh-CN";
            if (Languages.FirstOrDefault(l => l.Key.Equals(c.Name, StringComparison.OrdinalIgnoreCase)).Key is { } found) return found;
        }
        return "en";
    }

    private static Dictionary<string, string> Load(string name)
    {
        using var s = typeof(Loc).Assembly.GetManifestResourceStream($"i18n.{name}.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(s)!;
    }

    public static string T(string key) => _texts.TryGetValue(key, out var t) || English.TryGetValue(key, out t) ? t : key;
    public static string F(string key, params object[] args) => string.Format(Culture, T(key), args);

    /// <summary>The name of a file category.</summary>
    public static string Cat(int category) => T("Cat_" + Core.Analysis.Categories.Key(category));

    public static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double v = Math.Abs(bytes);
        var u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        var sign = bytes < 0 ? "-" : "";
        return sign + (u == 0 ? v.ToString("0", Culture) : v.ToString(v >= 100 ? "0" : v >= 10 ? "0.#" : "0.##", Culture)) + " " + units[u];
    }

    private static string DayPattern => Language switch { "en" => "dd MMM yyyy", "bg" => "dd.MM.yyyy", _ => Culture.DateTimeFormat.ShortDatePattern };
    public static string Day(DateTime local) => local.ToString(DayPattern, Culture);
    public static string Date(DateTime utc) => utc == DateTime.MinValue ? "" : utc.ToLocalTime().ToString(DayPattern + " HH:mm", Culture);

    public static string Ago(DateTime utc)
    {
        var d = DateTime.UtcNow - utc;
        if (d.TotalMinutes < 1) return T("JustNow");
        if (d.TotalMinutes < 60) return F("MinAgo", (int)d.TotalMinutes);
        if (d.TotalHours < 24) return F("HoursAgo", (int)d.TotalHours);
        return F("DaysAgo", (int)d.TotalDays);
    }
}
