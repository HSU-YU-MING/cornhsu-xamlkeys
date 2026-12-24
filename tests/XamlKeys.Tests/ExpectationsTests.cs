using System.Text;
using System.Text.Json;
using XamlKeys.Core.Measured;

namespace XamlKeys.Tests;

/// <summary>
/// 情境清單（`--expectations`）。
///
/// **這裡真正要守的只有一條：匯出端少交一個必要控制項，不能是 exit 0。**
/// 在這個入口加進來之前，那正是它的答案 —— 畫面資料是匯出端交的，而匯出端自己說它交了幾個
/// 控制項。少交一個，這支只會看到「沒有那個控制項的查找紀錄」，也就是什麼都沒看到，
/// 然後 0 筆違規、綠燈。指紋擋不到它（指紋記的是 commit、匯出器與輸入檔的雜湊，
/// 跟交了幾個控制項無關），所以 2026-12-09 實跑時那份短紀錄的指紋是**對得上**的。
///
/// 其他案例是圍著那一條的保險：清單自己讀壞了、配錯了情境、點名了這個版本沒有的規則，
/// 都不能靜靜地變成「檢查過了」。
/// </summary>
public class ExpectationsTests
{
    private const string Full = """
        {"scenarioFormatVersion":1,"scenario":"preferences","requiredControls":["save","cancel"],
         "requiredRules":{"XamlKeys":["resource-key-resolves"],"XamlFit":["text-fits"]}}
        """;

    private static Expectations Read(string json) =>
        Expectations.Read(new MemoryStream(Encoding.UTF8.GetBytes(json)), "list.json");

    [Fact]
    public void A_short_recording_is_named_control_by_control()
    {
        // 這一條就是那個洞。少交的控制項要點名 —— 說「不完整」而不說少了哪一個，
        // 使用者沒辦法知道是匯出端漏了還是清單過期了。
        var missing = Read(Full).MissingFrom(["save"]);
        Assert.Equal(["cancel"], missing);
    }

    [Fact]
    public void A_complete_recording_has_nothing_missing()
    {
        Assert.Empty(Read(Full).MissingFrom(["cancel", "save", "extra"]));
    }

    [Fact]
    public void Control_ids_are_compared_exactly()
    {
        // 格式的 control.id 樣式只收字母數字與 . _ -，所以大小寫是有意義的區別。
        // 不分大小寫比對會把 Save 當成 save 交了 —— 那是放過一份短紀錄。
        Assert.Equal(["save"], Read(Full).MissingFrom(["Save", "cancel"]));
    }

    [Fact]
    public void An_empty_required_controls_array_counts_as_naming_none()
    {
        // ⚠ 2026-12-24 起整段不寫是 exit 2（上游綱要宣告它必填；四件套一致），明寫 [] 才收。
        //   收了也要說得出來：沒有東西在擋短紀錄。不要讓它看起來像「檢查過了，結果是 0 個」。
        var list = Read("""{"scenarioFormatVersion":1,"scenario":"x","requiredControls":[]}""");
        Assert.True(list.NamesNoRequiredControls);
        Assert.Empty(list.RequiredControls);
        Assert.Empty(list.MissingFrom([]));
    }

    [Fact]
    public void Another_tools_rules_do_not_make_this_tool_refuse_the_list()
    {
        // 一張表四支共用。別支加一條規則就讓這支整個不跑的話，共用就不可能。
        Assert.Empty(Read(Full).UnsupportedRules());
    }

    [Fact]
    public void A_rule_this_version_does_not_have_is_named()
    {
        var list = Read("""
            {"scenarioFormatVersion":1,"scenario":"x","requiredControls":[],"requiredRules":{"XamlKeys":["resource-key-resolves","colour-contrast"]}}
            """);
        Assert.Equal(["colour-contrast"], list.UnsupportedRules());
    }

    [Theory]
    [InlineData("[]", "must be a JSON object")]
    [InlineData("""{"scenarioFormatVersion":1,"requiredControls":["a"]}""", "needs a string")]
    [InlineData("""{"scenarioFormatVersion":1,"scenario":""}""", "is empty")]
    [InlineData("""{"scenarioFormatVersion":1,"scenario":42}""", "needs a string")]
    [InlineData("""{"scenarioFormatVersion":1,"scenario":"x","requiredControls":"save"}""", "array of strings")]
    [InlineData("""{"scenarioFormatVersion":1,"scenario":"x","requiredControls":[7]}""", "array of strings")]
    [InlineData("""{"scenarioFormatVersion":1,"scenario":"x","requiredControls":[""]}""", "empty entry")]
    [InlineData("""{"scenarioFormatVersion":1,"scenario":"x","requiredControls":[],"requiredRules":[]}""", "must be a JSON object")]
    [InlineData("""{"scenarioFormatVersion":1,"scenario":"x","requiredControls":[],"requiredRules":{"XamlKeys":"r"}}""", "array of strings")]
    // ⚠ 下面四行是 2026-12-24 起才拒收的（綱要的 required 三欄、版本 const 1；四件套一致）
    [InlineData("""{"scenario":"x","requiredControls":[]}""", "needs 'scenarioFormatVersion'")]
    [InlineData("""{"scenarioFormatVersion":2,"scenario":"x","requiredControls":[]}""", "scenarioFormatVersion 2 is not one this version reads")]
    [InlineData("""{"scenarioFormatVersion":"1","scenario":"x","requiredControls":[]}""", "is not one this version reads")]
    [InlineData("""{"scenarioFormatVersion":1,"scenario":"x"}""", "needs 'requiredControls'")]
    public void A_list_that_cannot_be_read_is_an_input_error(string json, string says)
    {
        // 讀不懂就丟 InvalidDataException，呼叫端轉成 exit 2（輸入檔錯誤，不是「有違規」）。
        // ⚠ 不要寬容：一份讀一半的清單會讓必要控制項那道門少守幾個 id，而且沒人會發現。
        var ex = Assert.Throws<InvalidDataException>(() => Read(json));
        Assert.Contains(says, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_shared_sample_list_is_readable_and_names_its_controls()
    {
        // 上游那份抄來的副本真的讀得起來 —— 這支工具是它的消費者，光比位元組不證明讀得懂。
        var path = Path.Combine(TestPaths.RepoRoot, "samples", "shared-screens", "expectations.json");
        using var input = File.OpenRead(path);
        var list = Expectations.Read(input, path);

        Assert.Equal("preferences", list.Scenario);
        Assert.False(list.NamesNoRequiredControls);
        Assert.Equal(["save"], list.RequiredControls);
        Assert.Empty(list.UnsupportedRules());
    }

    [Fact]
    public void The_shared_samples_all_carry_the_controls_their_list_requires()
    {
        // 上游的樣本與上游的清單本來就該對得上。對不上的時候要在這裡紅，
        // 而不是等到有人拿那些樣本跑 --screen 才發現 exit 3。
        var shared = Path.Combine(TestPaths.RepoRoot, "samples", "shared-screens");
        using var input = File.OpenRead(Path.Combine(shared, "expectations.json"));
        var list = Expectations.Read(input, "expectations.json");

        var samples = JsonDocument.Parse(File.ReadAllText(Path.Combine(shared, "expectations.json")))
            .RootElement.GetProperty("samples").EnumerateObject().Select(p => p.Name);

        foreach (var sample in samples)
        {
            using var file = File.OpenRead(Path.Combine(shared, sample));
            var screen = ScreenRecording.Read(file, sample);
            Assert.Equal(list.Scenario, screen.Combination.Scenario);
            Assert.Empty(list.MissingFrom(screen.Controls.Select(c => c.Id)));
        }
    }

    [Fact]
    public void The_demo_list_matches_the_demo_recordings()
    {
        // README 的示範就是這一組。示範自己 exit 3 的話，文件教的是一條走不通的路。
        var demo = Path.Combine(TestPaths.RepoRoot, "samples", "demo-screens");
        using var input = File.OpenRead(Path.Combine(demo, "expectations.json"));
        var list = Expectations.Read(input, "expectations.json");

        foreach (var sample in new[] { "main-window-light.json", "main-window-dark.json" })
        {
            using var file = File.OpenRead(Path.Combine(demo, sample));
            var screen = ScreenRecording.Read(file, sample);
            Assert.Equal(list.Scenario, screen.Combination.Scenario);
            Assert.Empty(list.MissingFrom(screen.Controls.Select(c => c.Id)));
        }
    }
}
