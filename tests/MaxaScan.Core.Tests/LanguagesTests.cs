using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MaxaScan.Core.Tests;

public class LanguagesTests
{
    private static string Dir([CallerFilePath] string me = "") => Path.Combine(Path.GetDirectoryName(me)!, "..", "..", "src", "MaxaScan.App", "i18n");
    private static Dictionary<string, string> Read(string name) => JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Dir(), name + ".json")))!;
    public static TheoryData<string> Codes() => new(Read("langs").Keys);

    [Fact]
    public void There_are_21_languages_and_a_file_for_each()
    {
        var codes = Read("langs").Keys.ToHashSet();
        Assert.Equal(21, codes.Count);
        Assert.Equal(codes.Append("langs").Order(), Directory.GetFiles(Dir(), "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!).Order());
    }

    [Theory, MemberData(nameof(Codes))]
    public void Every_text_is_translated_with_the_same_places(string code)
    {
        var en = Read("en");
        var t = Read(code);
        Assert.Equal(en.Keys.Order(), t.Keys.Order());
        foreach (var (k, v) in t)
        {
            Assert.False(string.IsNullOrWhiteSpace(v), k);
            Assert.True(Places(en[k]).SequenceEqual(Places(v)), $"{code} {k}: {v}");
            if (!k.StartsWith("Setup_")) string.Format(v, 1, 2, 3, 4);
            if (code is not ("bg" or "ru")) Assert.DoesNotMatch("[\u0400-\u04FF]", v);
        }
    }

    private static IEnumerable<string> Places(string s) => Regex.Matches(s, @"\{\d[^}]*\}|%\d").Select(m => m.Value).Order();
}
