using System.Text.RegularExpressions;
using XamlKeys.Core;

namespace XamlKeys.Tests;

/// <summary>
/// 文件與註解裡寫死的「內建清單有幾個鍵」要跟真的清單一樣。
///
/// 2026-12-24 稽核：FrameworkKeys.cs 的註解寫 3,573（舊清單的數字），清單重產之後是 3,586，
/// RELEASING.md 已經改了、註解沒改。數字寫在散文裡沒有人會去對，所以這裡對。
/// ⚠ CHANGELOG 的舊版段落不在這裡：那是當時的數字，是歷史，不改。
/// </summary>
public class DocumentedCountTests
{
    [Theory]
    [InlineData("src/XamlKeys.Core/FrameworkKeys.cs", @"WinUI 的 ([\d,]+) 個具名鍵")]
    [InlineData("RELEASING.md", @"WinUiFrameworkKeys\.json`（([\d,]+) 個鍵")]
    public void The_winui_key_count_written_in_prose_is_the_real_one(string file, string pattern)
    {
        var text = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, file));
        var m = Regex.Match(text, pattern);
        Assert.True(m.Success, $"{file} no longer states the count this way -- update the pattern");
        Assert.Equal(FrameworkKeys.Count, int.Parse(m.Groups[1].Value.Replace(",", ""), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void The_wpf_fluent_key_count_in_releasing_is_the_real_one()
    {
        var text = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "RELEASING.md"));
        var m = Regex.Match(text, @"WpfFluentKeys\.json`（([\d,]+) 個鍵");
        Assert.True(m.Success, "RELEASING.md no longer states the count this way -- update the pattern");
        Assert.Equal(FrameworkKeys.WpfFluentCount, int.Parse(m.Groups[1].Value.Replace(",", ""), System.Globalization.CultureInfo.InvariantCulture));
    }
}
