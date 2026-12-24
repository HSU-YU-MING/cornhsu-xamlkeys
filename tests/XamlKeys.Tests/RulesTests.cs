using Core = XamlKeys.Core;

namespace XamlKeys.Tests;

/// <summary>
/// <c>--rules</c>（0.5）：規則目錄。四件套對齊那一項。
///
/// 守三件事：
///   1. 目錄不能跟報告漂開 —— 代號、slug 與預設判定都要是別處那一份真相源吐出來的。
///      新增一個 FindingKind 而忘了寫後果，這裡會紅。
///   2. 設定檔覆寫判定時要同時印生效值與預設值 —— 只印一個，目錄就跟這次的 gate 不一樣。
///   3. 它不分析，所以任何分析的輸入都是用法錯誤。
/// </summary>
public class RulesTests : IDisposable
{
    private readonly List<DirectoryInfo> _dirs = [];

    public void Dispose()
    {
        foreach (var d in _dirs)
            try { d.Delete(true); } catch (IOException) { /* 另一個行程還握著就算了 */ }
    }

    private DirectoryInfo Temp()
    {
        var d = Directory.CreateTempSubdirectory("xamlkeys-rules");
        _dirs.Add(d);
        return d;
    }

    // 以子行程跑真的 xamlkeys.dll：旗標解析與判定順序只存在於 Program.cs，Core 的單元測試碰不到
    private static (int Exit, string Out, string Err) Run(params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        psi.ArgumentList.Add(TestPaths.CliDll);
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = System.Diagnostics.Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, stdout, stderr);
    }

    [Fact]
    public void It_prints_and_exits_zero_without_a_path_to_scan()
    {
        var (exit, stdout, err) = Run("--rules");
        Assert.Equal(0, exit);
        Assert.Contains("x:Key", stdout, StringComparison.Ordinal);
        Assert.Equal("", err);
    }

    [Fact] // ⚠ 新增一種 finding 而忘了寫後果，這條會紅。那正是它存在的理由 ——
           // 而「忘了寫中文的後果」要分開擋：那一句會默默照英文印，只有讀中文的人看得到
    public void Every_finding_kind_is_in_the_catalogue_with_its_id_and_slug()
    {
        var text = Run("--rules").Out;
        foreach (Core.FindingKind k in Enum.GetValues<Core.FindingKind>())
        {
            Assert.Contains(Core.Report.RuleId(k), text, StringComparison.Ordinal);
            Assert.Contains(Core.Finding.KindSlug(k), text, StringComparison.Ordinal);

            var en = Core.Rules.Consequence(k, Core.Lang.En);
            var zh = Core.Rules.Consequence(k, Core.Lang.ZhHant);
            Assert.NotEqual("", en);
            Assert.NotEqual("", zh);
            Assert.NotEqual(en, zh);
        }
    }

    [Fact] // 預設判定是從 Config.DefaultSeverity 來的，不是這裡抄一份
    public void Each_kind_shows_its_default_severity()
    {
        var text = Run("--rules").Out;
        foreach (Core.FindingKind k in Enum.GetValues<Core.FindingKind>())
        {
            var line = text.Split('\n').FirstOrDefault(l => l.Contains(Core.Finding.KindSlug(k), StringComparison.Ordinal)
                                                            && l.Contains(Core.Report.RuleId(k), StringComparison.Ordinal));
            Assert.NotNull(line);
            Assert.Contains(Core.Finding.SeveritySlug(Core.Config.DefaultSeverity(k)), line, StringComparison.Ordinal);
        }
    }

    [Fact] // 憲法第 2 條：使用者要分得開「你寫錯了」與「我看不到」
    public void Kinds_that_may_be_the_tools_own_blind_spot_are_marked()
    {
        var text = Run("--rules").Out;
        Assert.Contains("(?)", text, StringComparison.Ordinal);
        Assert.Contains("may be the one not seeing enough", text, StringComparison.Ordinal);

        var all = Enum.GetValues<Core.FindingKind>();
        Assert.Contains(all, Core.Rules.MayBeOurBlindSpot);
        Assert.Contains(all, k => !Core.Rules.MayBeOurBlindSpot(k));

        // external 是最容易被讀成「過了」的那一種，所以它一定要標
        Assert.True(Core.Rules.MayBeOurBlindSpot(Core.FindingKind.External));
    }

    [Fact] // ⚠ 重點：只印生效值，使用者會以為 unused 本來就擋；只印預設值更糟 ——
           // 目錄會跟這次實際的 gate 不一樣
    public void An_overridden_severity_shows_both_the_effective_and_the_default_value()
    {
        var dir = Temp();
        var cfg = Path.Combine(dir.FullName, "c.json");
        File.WriteAllText(cfg, """{ "severities": { "unused": "fail" } }""");

        var text = Run("--rules", "--config", cfg).Out;
        var line = text.Split('\n').First(l => l.Contains("unused", StringComparison.Ordinal)
                                               && l.Contains("XK0006", StringComparison.Ordinal));
        Assert.Contains("fail", line, StringComparison.Ordinal);
        Assert.Contains("default warn", line, StringComparison.Ordinal);
    }

    [Fact] // 2026-12-15 拿真的編譯過的 WPF App 量出來的，兩句話都改過（四件套工作清單第 4 項）。
           // 這兩條是這支工具唯二會擋別人 PR 的判定，而它們憑什麼是 fail 全靠這兩句框架事實。
           // 在那之前：dangling-static 寫著 ResourceReferenceKeyNotFoundException（那其實是
           // FindResource 丟的，StaticResource 丟的是 XamlParseException）；duplicate-key 寫著
           // 「編譯器不擋」（獨立的字典檔確實不擋，但寫在同一個編譯的 XAML 檔裡擋得死死的：MC3020）。
    public void The_two_fail_level_rules_name_what_WPF_really_does()
    {
        var text = Run("--rules").Out;

        // StaticResource 找不到鍵：編譯 0 errors，載入時 XamlParseException（內層「找不到名為 'K' 的資源」）
        Assert.Contains("XamlParseException", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ResourceReferenceKeyNotFoundException", text, StringComparison.Ordinal);

        // 重複的鍵：兩種形狀的結果不一樣，所以不能只說一句「編譯器不擋」
        Assert.Contains("MC3020", text, StringComparison.Ordinal);
        Assert.Contains("in its own file", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_trust_gate_shows_the_configured_coverage_floor()
    {
        Assert.Contains("At least 80%", Run("--rules").Out, StringComparison.Ordinal);

        var dir = Temp();
        var cfg = Path.Combine(dir.FullName, "c.json");
        File.WriteAllText(cfg, """{ "minCoverage": 95 }""");
        Assert.Contains("At least 95%", Run("--rules", "--config", cfg).Out, StringComparison.Ordinal);
    }

    [Fact] // 三條放寬的路一定要在目錄裡：它們是「鍵算有人用，而工具沒看到真的查找」
    public void The_catalogue_names_the_loosening_paths_and_the_exit_3_gate()
    {
        var text = Run("--rules").Out;
        Assert.Contains("loosening paths", text, StringComparison.Ordinal);
        Assert.Contains("not trustworthy", text, StringComparison.Ordinal);
        Assert.Contains("is not a pass", text, StringComparison.Ordinal);
    }

    [Theory] // 默默忽略更糟：打 `. --rules --json r.json` 的人會以為報告寫出來了
    [InlineData("--json", "r.json")]
    [InlineData("--baseline", "b.json")]
    [InlineData("--only", "Views")]
    public void It_rejects_analysis_inputs(string flag, string value)
    {
        var (exit, _, err) = Run("--rules", flag, value);
        Assert.Equal(2, exit);
        Assert.Contains("analyses nothing", err, StringComparison.Ordinal);
        Assert.Contains(flag, err, StringComparison.Ordinal);
    }

    // 2026-12-24 稽核：這幾個以前被靜靜忽略（exit 0）。`--rules --min-coverage 50` 照印「At least 80%」，
    // 目錄就跟同一組旗標實際跑出來的 gate 不一樣。四件套定的是「--rules 只收 --config 與 --lang，
    // 其餘稽核輸入一律 exit 2」（README 寫的就是「拒收，不是忽略」）。
    [Theory]
    [InlineData("--min-coverage", "50")]
    [InlineData("--fail-on", "warn")]
    [InlineData("--dialect", "winui")]
    [InlineData("--include-tests", null)]
    [InlineData("--show-info", null)]
    [InlineData("--expect-fingerprint", "fp.json")]
    [InlineData("--expectations", "exp.json")]
    [InlineData("--msbuild", null)]
    [InlineData("--stale", null)]
    [InlineData("--sarif", "r.sarif")]
    [InlineData("--html", "r.html")]
    [InlineData("--md", "r.md")]
    [InlineData("--write-baseline", "b.json")]
    [InlineData("--exclude", "x")]
    [InlineData("--screen", "s.json")]
    public void It_rejects_every_analysis_flag_rather_than_ignoring_it(string flag, string? value)
    {
        string[] args = value is null ? ["--rules", flag] : ["--rules", flag, value];
        var (exit, stdout, err) = Run(args);
        Assert.Equal(2, exit);
        Assert.Contains("analyses nothing", err, StringComparison.Ordinal);
        Assert.Contains(flag, err, StringComparison.Ordinal);
        Assert.Equal("", stdout);   // 半份目錄也不印
    }

    [Theory] // 反方向：只收這兩個（加上說明類旗標）。這兩條變紅代表上面那張拒收表收太寬了
    [InlineData("--lang", "zh-Hant")]
    [InlineData("--lang", "en")]
    public void It_accepts_the_language(string flag, string value)
    {
        Assert.Equal(0, Run("--rules", flag, value).Exit);
    }

    [Fact] // 不可信的理由與目錄要印同一個門檻。以前理由寫 {:F0}（85.5 印成 86%）、目錄寫 {:0.#}（85.5%）
    public void The_untrustworthy_reason_prints_the_same_floor_as_the_catalogue()
    {
        var dir = Temp();
        var cfg = Path.Combine(dir.FullName, "c.json");
        File.WriteAllText(cfg, """{ "minCoverage": 85.5 }""");
        Assert.Contains("At least 85.5%", Run("--rules", "--config", cfg).Out, StringComparison.Ordinal);

        // 示範專案的合併字典解析率是 66.7%：低於 85.5 → exit 3，理由要寫 85.5%
        var (exit, _, err) = Run("--min-coverage", "85.5", TestPaths.Demo);
        Assert.Equal(3, exit);
        Assert.Contains("(minimum 85.5%)", err, StringComparison.Ordinal);
        Assert.DoesNotContain("86%", err, StringComparison.Ordinal);

        // 剖析成功率那一條（另一個理由、同一個門檻）
        var broken = Temp().FullName;
        File.WriteAllText(Path.Combine(broken, "App.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType><UseWPF>true</UseWPF></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(broken, "App.xaml"),
            "<Application xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
            "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"><Application.Resources>" +
            "<SolidColorBrush x:Key=\"A\" Color=\"#000\" /></Application.Resources></Application>");
        File.WriteAllText(Path.Combine(broken, "Broken.xaml"), "<Window");
        var (exitParse, _, errParse) = Run("--min-coverage", "50.5", broken);
        Assert.Equal(3, exitParse);
        Assert.Contains("(minimum 50.5% must parse)", errParse, StringComparison.Ordinal);

        // 中文的理由也要帶著同一個數字
        var (_, _, errZh) = Run("--lang", "zh-Hant", "--min-coverage", "85.5", TestPaths.Demo);
        Assert.Contains("85.5%", errZh, StringComparison.Ordinal);
    }

    [Theory] // 目錄是印到主控台的，不是 Markdown。英文用大寫強調，中文以前印出字面的 **
    [InlineData("en")]
    [InlineData("zh-Hant")]
    public void The_catalogue_prints_no_markdown(string lang)
    {
        var text = Run("--rules", "--lang", lang).Out;
        Assert.DoesNotContain("**", text, StringComparison.Ordinal);
    }

    [Fact] // #41 已經把兩份 README 的這句改掉：另外三支現在也讀 WinUI／Avalonia／MAUI。目錄沒跟著改
    public void The_catalogue_does_not_claim_to_be_the_only_tool_that_reads_more_than_wpf()
    {
        var en = Run("--rules").Out;
        Assert.DoesNotContain("one tool in the set that reads more than WPF", en, StringComparison.Ordinal);
        Assert.Contains("Xamarin.Forms", en, StringComparison.Ordinal);

        var zh = Run("--rules", "--lang", "zh-Hant").Out;
        Assert.DoesNotContain("只有這一支讀得比 WPF 多", zh, StringComparison.Ordinal);
    }

    [Fact] // exit 3 不只「解析率低於下限」：還有「什麼都沒找到」與「XAML 讀不進來的太多」（同一個 --min-coverage）
    public void The_catalogue_describes_every_way_to_exit_three()
    {
        var lines = Run("--rules").Out.Replace("\r\n", "\n").Split('\n');
        var line = string.Join(" ", lines.SkipWhile(l => !l.TrimStart().StartsWith("3 ", StringComparison.Ordinal))
                                         .Take(2).Select(l => l.Trim()));
        Assert.Contains("nothing found", line, StringComparison.Ordinal);
        Assert.Contains("dictionaries", line, StringComparison.Ordinal);
        Assert.Contains("parse", line, StringComparison.Ordinal);
    }

    [Fact]
    public void A_path_to_scan_with_rules_is_an_error_too()
    {
        var (exit, _, err) = Run("--rules", TestPaths.Demo);
        Assert.Equal(2, exit);
        Assert.Contains("a path to scan", err, StringComparison.Ordinal);
    }

    [Fact] // ⚠ 這一條走**真的 CLI**，而 ChineseTests 那一條是直接呼叫 Rules.Print ——
           // 少了這一條，CLI 忘了把語言傳下去的時候原始碼與單元測試都過，輸出卻一個字都不變
    public void The_catalogue_really_comes_out_in_chinese()
    {
        var (exit, stdout, err) = Run("--rules", "--lang", "zh-Hant");
        Assert.Equal(0, exit);
        Assert.Equal("", err);      // 0.5 那句「English only」的提醒已經沒有東西要提醒了

        Assert.Contains("它會報什麼", stdout, StringComparison.Ordinal);
        Assert.Contains("可信度那道門", stdout, StringComparison.Ordinal);
        Assert.Contains("退出碼", stdout, StringComparison.Ordinal);
        // 英文那一份的句子一句都不該剩
        Assert.DoesNotContain("what it reports", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("the trust gate", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Both .xaml and .axaml are scanned.", stdout, StringComparison.Ordinal);
        // 識別字照舊是英文
        Assert.Contains("x:Key", stdout, StringComparison.Ordinal);
        Assert.Contains("XK0001", stdout, StringComparison.Ordinal);
        Assert.Contains("dangling-static", stdout, StringComparison.Ordinal);
    }

    [Fact] // ⚠ 這一節講的是這支工具讀得最廣的地方（四件套裡唯一連 Xamarin.Forms 都讀的）。釘住每個
           // 框架的解析規則，因為那是**判定的一部分**（WinUI 是反序），不是介紹文字。
           // MAUI 那幾句也釘住 —— 它的順序 2026-12-15 查過了（跟 WPF 同一條），但「同一個字典既有
           // Source= 又有 MergedDictionaries」那一層兩邊不一樣、而且語料 0 筆所以沒做。查過的事實
           // 與沒做的那一層都要在目錄裡：只留前者就變成一張支援表上的勾
    public void The_catalogue_says_which_frameworks_it_reads_and_how_they_differ()
    {
        var text = Run("--rules").Out;

        Assert.Contains("WPF", text, StringComparison.Ordinal);
        Assert.Contains("WinUI/UWP", text, StringComparison.Ordinal);
        Assert.Contains("Avalonia", text, StringComparison.Ordinal);
        Assert.Contains("Xamarin.Forms", text, StringComparison.Ordinal);
        // 兩種副檔名都掃（.axaml 是 Avalonia 的慣用副檔名）
        Assert.Contains(".axaml", text, StringComparison.Ordinal);
        // 差在哪：這幾個字是判定本身，不是說明
        Assert.Contains("INVERSE", text, StringComparison.Ordinal);
        Assert.Contains("LAST dictionary merged", text, StringComparison.Ordinal);
        Assert.Contains("device styles", text, StringComparison.Ordinal);
        // MAUI：讀得到，而且 2026-12-15 對著框架原始碼查過了（MauiResolutionOrderTests 釘判定本身）
        Assert.Contains(".NET MAUI", text, StringComparison.Ordinal);
        Assert.Contains("checked against the framework's own source", text, StringComparison.Ordinal);
        // 查過了不代表每一層都模型化了：那一層要留在目錄裡，不能縮掉
        Assert.Contains("not MAUI-specific", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_config_that_cannot_be_read_is_still_an_error()
    {
        var (exit, _, err) = Run("--rules", "--config",
                                 Path.Combine(Path.GetTempPath(), "xk-no-such-config.json"));
        Assert.Equal(2, exit);
        Assert.Contains("config", err, StringComparison.OrdinalIgnoreCase);
    }
}
