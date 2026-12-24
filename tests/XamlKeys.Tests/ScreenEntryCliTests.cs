using System.Diagnostics;
using System.Text;

namespace XamlKeys.Tests;

/// <summary>
/// <c>--screen</c> 入口在 CLI 層級的判定順序（<c>Recorded.Run</c>／<c>Decide</c>）。
///
/// 2026-12-24 稽核時這幾條**沒有任何 CLI 測試**：情境配錯對、清單點名不支援的規則、
/// 少交必要控制項、靜態掃描本身不可信、兩邊打架。單元測試有 <c>Expectations</c> 與
/// <c>LookupAudit</c>，但 <c>RecordedLookupTests</c> 那條「共用樣本該得到什麼判定」是在測試裡
/// 自己重寫一份判定 —— <c>Recorded.Decide</c> 改了它不會紅。這裡真的跑 CLI。
///
/// ⚠ 順序本身就是契約：輸入錯誤（2）排在不可信（3）前面，不可信排在違規（1）前面。
///   每一條都刻意讓「下一級」也成立，才看得出是誰贏。
/// </summary>
public class ScreenEntryCliTests : IDisposable
{
    private const string Ns =
        "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
        "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";

    private const string DefaultExpectations =
        """{"scenario":"preferences","requiredControls":["grid"],"requiredRules":{"XamlKeys":["resource-key-resolves"]}}""";

    private readonly List<DirectoryInfo> _dirs = [];

    public void Dispose()
    {
        foreach (var d in _dirs)
            try { d.Delete(true); } catch (IOException) { /* 另一個行程還握著就算了 */ }
    }

    private static (int Exit, string Out, string Err) Run(params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        psi.ArgumentList.Add(TestPaths.CliDll);
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();

        return (p.ExitCode, stdout, stderr);
    }

    private static readonly string Fingerprint =
        System.Text.Json.JsonDocument
            .Parse(File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "samples", "shared-screens", "pass.json")))
            .RootElement.GetProperty("fingerprint").GetRawText();

    /// <summary>
    /// 一個能跑的組合。<paramref name="mainXaml"/> 是 Window 裡面的內容；
    /// <paramref name="lookups"/> 是 grid 這個控制項的 <c>resourceLookups</c> 陣列內容。
    /// </summary>
    private sealed record Case(string Root, string Screen, string Fingerprint, string Expectations)
    {
        public string[] Args(params string[] extra) =>
            [Root, "--screen", Screen, "--expect-fingerprint", Fingerprint, "--expectations", Expectations, .. extra];
    }

    private Case Make(string lookups,
                      string mainXaml = "<Grid Background=\"{DynamicResource AccentBrush}\" />",
                      string expectations = DefaultExpectations,
                      string screenScenario = "preferences",
                      bool withProject = true)
    {
        var dir = Directory.CreateTempSubdirectory("xamlkeys-screen-order");
        _dirs.Add(dir);
        var root = Path.Combine(dir.FullName, "src");
        Directory.CreateDirectory(root);

        if (withProject)
        {
            File.WriteAllText(Path.Combine(root, "App.csproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType>" +
                "</PropertyGroup></Project>");
            File.WriteAllText(Path.Combine(root, "App.xaml"),
                $"<Application {Ns}><Application.Resources>" +
                "<SolidColorBrush x:Key=\"AccentBrush\" Color=\"#0A7\" />" +
                "</Application.Resources></Application>");
            File.WriteAllText(Path.Combine(root, "Main.xaml"), $"<Window {Ns}>{mainXaml}</Window>");
        }

        // 輸入檔放在掃描根外面：它們不是被稽核的 XAML
        var fp = Path.Combine(dir.FullName, "fingerprint.json");
        File.WriteAllText(fp, Fingerprint);
        var exp = Path.Combine(dir.FullName, "expectations.json");
        File.WriteAllText(exp, expectations);

        var screen = Path.Combine(dir.FullName, "screen.json");
        File.WriteAllText(screen, $@"{{""screenFormatVersion"":1,""runId"":""11111111-1111-4111-8111-111111111111"",
          ""fingerprint"":{Fingerprint},
          ""combination"":{{""platform"":""windows"",""language"":""en"",""theme"":""light"",
                          ""scenario"":""{screenScenario}"",""controlState"":""default"",""translationMode"":""real"",
                          ""size"":{{""width"":800.0,""height"":600.0}},""scale"":1.0}},
          ""controls"":[{{""id"":""grid"",""resourceLookups"":[{lookups}]}}]}}");

        return new Case(root, screen, fp, exp);
    }

    private static string Lookup(string key, string state) =>
        $@"{{""key"":""{key}"",""result"":{{""state"":""{state}""}}}}";

    // ── exit 2：輸入錯誤排在最前面 ──────────────────────────────────────────

    // 清單要的規則這個版本沒有：exit 2。而且排在「指紋對不上」（exit 3）前面 ——
    // 清單與工具版本配錯是「你給錯檔了」，不是「量到的不可信」
    [Fact]
    public void A_list_asking_for_an_unknown_rule_is_exit_two_even_when_the_fingerprint_is_wrong()
    {
        var c = Make(Lookup("AccentBrush", "Found"),
            expectations: """{"scenario":"preferences","requiredControls":["grid"],"requiredRules":{"XamlKeys":["resource-key-resolves","no-such-rule"]}}""");
        File.WriteAllText(c.Fingerprint, Fingerprint.Replace("1111111111111111111111111111111111111111", new string('b', 40)));

        var (exit, _, err) = Run(c.Args());

        Assert.Equal(2, exit);
        Assert.Contains("no-such-rule", err);
        Assert.Contains("this version has resource-key-resolves", err);
        Assert.DoesNotContain("fingerprint", err);
    }

    [Fact] // 別支工具那幾欄刻意不碰：一張表四支共用，加一條別支的規則這支不能就不跑了
    public void Rules_listed_for_the_other_tools_are_not_this_tools_business()
    {
        var c = Make(Lookup("AccentBrush", "Found"),
            expectations: """{"scenario":"preferences","requiredControls":["grid"],"requiredRules":{"XamlKeys":["resource-key-resolves"],"XamlFit":["something-only-xamlfit-has"]}}""");

        var (exit, _, _) = Run(c.Args());
        Assert.Equal(0, exit);
    }

    [Fact] // 情境配錯對：檔案都讀得起來，只是給錯了清單 → exit 2，兩個情境都要點名
    public void A_recording_of_another_scenario_is_exit_two_and_names_both()
    {
        var c = Make(Lookup("AccentBrush", "NotFound"), screenScenario: "about-dialog");

        var (exit, stdout, err) = Run(c.Args());

        Assert.Equal(2, exit);                       // 不是 1：那筆 NotFound 不該被拿來判
        Assert.Contains("records scenario about-dialog", err);
        Assert.Contains("is the list for preferences", err);
        Assert.Equal("", stdout);
    }

    [Theory] // 輸入檔讀不了（不存在、是個資料夾）：exit 2，不是崩潰
    [InlineData("screen-missing")]
    [InlineData("screen-is-a-folder")]
    [InlineData("expectations-missing")]
    public void An_unreadable_input_file_is_exit_two(string what)
    {
        var c = Make(Lookup("AccentBrush", "Found"));
        string[] args = what switch
        {
            "screen-missing" => [c.Root, "--screen", c.Screen + ".nope", "--expect-fingerprint", c.Fingerprint,
                                 "--expectations", c.Expectations],
            "screen-is-a-folder" => [c.Root, "--screen", c.Root, "--expect-fingerprint", c.Fingerprint,
                                     "--expectations", c.Expectations],
            _ => [c.Root, "--screen", c.Screen, "--expect-fingerprint", c.Fingerprint,
                  "--expectations", c.Expectations + ".nope"],
        };

        var (exit, _, err) = Run(args);

        Assert.Equal(2, exit);
        Assert.Contains("cannot read screen data", err);
    }

    // ── exit 3：不可信排在違規前面 ──────────────────────────────────────────

    // 必要控制項少交：exit 3 並逐一點名。這一條排在 NotFound（exit 1）前面 ——
    // 少交的那個控制項可能正好是查找成功的那些，剩下的報告是挑過的
    [Fact]
    public void A_missing_required_control_is_exit_three_and_beats_a_violation()
    {
        var c = Make(Lookup("AccentBrush", "NotFound"),
            expectations: """{"scenario":"preferences","requiredControls":["grid","save-button","grid"]}""");

        var (exit, _, err) = Run(c.Args());

        Assert.Equal(3, exit);
        Assert.Contains("result is not trustworthy", err);
        Assert.Contains("missing 1 control(s)", err);   // 清單裡重複的 grid 不算兩次
        Assert.Contains("save-button", err);
    }

    // 掃描根底下沒有 XAML：紀錄說 Found 也不能 exit 0。靜態引用接不回原始碼位置，
    // 每一筆都會看起來像執行期組出來的鍵名
    [Fact]
    public void A_scan_root_with_no_xaml_is_exit_three_even_when_every_lookup_was_found()
    {
        var c = Make(Lookup("AccentBrush", "Found"), withProject: false);

        var (exit, _, err) = Run(c.Args());

        Assert.Equal(3, exit);
        Assert.Contains("result is not trustworthy: no XAML files were found under the scan root", err);
    }

    // ⚠ 這個入口看的是 ReferencesIncomplete，不是 Untrustworthy：合併字典解析率低只關於 unused，
    // 而這裡沒有計算 unused。拿它擋，一個跟查找紀錄無關的數字就會讓這裡 exit 3
    [Fact]
    public void Unresolved_merges_do_not_make_the_screen_entry_untrustworthy()
    {
        var c = Make(Lookup("AccentBrush", "Found"),
            mainXaml: "<Window.Resources><ResourceDictionary><ResourceDictionary.MergedDictionaries>" +
                      "<ResourceDictionary Source=\"pack://application:,,,/Elsewhere;component/Nope.xaml\" />" +
                      "</ResourceDictionary.MergedDictionaries></ResourceDictionary></Window.Resources>" +
                      "<Grid Background=\"{DynamicResource AccentBrush}\" />");

        // 同一棵樹走靜態入口是 exit 3（解析率 0%）
        Assert.Equal(3, Run(c.Root).Exit);

        var (exit, _, err) = Run(c.Args());
        Assert.Equal(0, exit);
        Assert.DoesNotContain("not trustworthy", err);
    }

    // 靜態說整棵樹都沒有定義、紀錄卻查到了 = 靜態有盲點 → exit 3。
    // 排在 violations 前面：那時候同一份報告裡的 FAIL 自己也可能是錯的
    [Fact]
    public void A_lookup_the_recording_resolved_but_this_tool_calls_dangling_is_exit_three()
    {
        var c = Make(Lookup("Ghost", "Found") + "," + Lookup("AccentBrush", "NotFound"),
            mainXaml: "<Grid Background=\"{DynamicResource AccentBrush}\" Tag=\"{StaticResource Ghost}\" />");

        var (exit, stdout, err) = Run(c.Args());

        Assert.Equal(3, exit);
        Assert.Contains("?? lookup-disagrees Ghost", stdout);
        Assert.Contains("the recording resolved it, but this tool says", stdout);
        Assert.Contains("1 lookup(s) that the recording resolved but this tool reports as dangling", err);
    }

    [Fact] // 反方向（靜態說懸空、紀錄也說找不到）是一致：照樣是違規（exit 1），而且算「對過帳」
    public void A_lookup_both_sides_call_missing_is_a_violation_and_counts_as_cross_checked()
    {
        var c = Make(Lookup("Ghost", "NotFound"),
            mainXaml: "<Grid Tag=\"{StaticResource Ghost}\" />");

        var (exit, stdout, err) = Run(c.Args());

        Assert.Equal(1, exit);
        Assert.Contains("!! FAIL Ghost  not found at runtime  [light]  grid", stdout);
        Assert.Contains("Main.xaml:1 (Static)", stdout);
        Assert.Contains("cross-checked: 100.0% of the decided lookups (1 of 1)", stdout);
        Assert.DoesNotContain("lookup-disagrees", stdout);
        Assert.DoesNotContain("not trustworthy", err);
    }

    [Fact] // 鍵定義得到、紀錄說找不到 = out-of-scope 在講的事，兩邊都對 → 違規，不是打架
    public void A_definable_key_the_recording_missed_is_a_violation_not_a_disagreement()
    {
        var c = Make(Lookup("AccentBrush", "NotFound"));

        var (exit, stdout, _) = Run(c.Args());

        Assert.Equal(1, exit);
        Assert.DoesNotContain("lookup-disagrees", stdout);
    }

    // ── exit 0 的那幾條要講出它沒守什麼 ──────────────────────────────────────

    // 清單沒寫 requiredControls 不是輸入錯誤（上游沒宣告它必填），但第一行一定要講出來：
    // 沒有東西在擋短紀錄。不說，使用者會以為那道門有在守
    [Fact]
    public void A_list_without_required_controls_passes_but_says_nothing_checks_for_a_short_recording()
    {
        var c = Make(Lookup("AccentBrush", "Found"), expectations: """{"scenario":"preferences"}""");

        var (exit, stdout, _) = Run(c.Args());

        Assert.Equal(0, exit);
        var first = stdout.Split('\n')[0].TrimEnd('\r');
        Assert.Equal("scenario: preferences  (the list names no required controls, " +
                     "so nothing here checks for a short recording)", first);
    }

    [Fact] // 一筆 Found、一筆 Unknown：通過，但說不知道的那一筆要有計數，--show-info 時逐筆列出
    public void Undecided_lookups_are_counted_and_listed_with_show_info()
    {
        var c = Make(Lookup("AccentBrush", "Found") + "," + Lookup("Mystery", "Unknown"));

        var (exit, stdout, _) = Run(c.Args());
        Assert.Equal(0, exit);
        Assert.Contains("recorded lookups: 1 decided, 1 reported unknown", stdout);
        Assert.Contains("decided: 50.0% of the recorded lookups (1 of 2)", stdout);
        Assert.DoesNotContain("    info ", stdout);

        var (exitInfo, withInfo, _) = Run(c.Args("--show-info"));
        Assert.Equal(0, exitInfo);
        Assert.Contains("    info grid / Mystery  [light]", withInfo);
    }

    [Fact] // --fail-on 在這個入口刻意沒有作用：量到的查找失敗只有 fail 一級，warn 不會多抓、fail 不會少抓
    public void Fail_on_does_not_change_the_screen_verdict()
    {
        var found = Make(Lookup("AccentBrush", "Found"));
        var missed = Make(Lookup("AccentBrush", "NotFound"));

        Assert.Equal(0, Run(found.Args("--fail-on", "warn")).Exit);
        Assert.Equal(1, Run(missed.Args("--fail-on", "fail")).Exit);
    }

    [Fact] // 中文＋emoji（代理對）的鍵名：查找失敗照樣擋，而且照樣接得回靜態引用的位置
    public void A_non_ascii_key_still_finds_its_static_reference()
    {
        var c = Make(Lookup("標題🔑", "NotFound"),
            mainXaml: "<Grid Background=\"{DynamicResource 標題🔑}\" />");

        var (exit, stdout, _) = Run(c.Args());

        Assert.Equal(1, exit);
        Assert.Contains("Main.xaml:1 (Dynamic)", stdout);
        Assert.DoesNotContain("no static reference to this key", stdout);
    }
}
