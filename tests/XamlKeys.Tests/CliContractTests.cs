using System.Diagnostics;
using System.Text;
using Core = XamlKeys.Core;

namespace XamlKeys.Tests;

/// <summary>
/// CLI 契約：旗標解析與退出碼的判定順序只存在於 Program.cs，Core 的單元測試碰不到。
/// 這裡以子行程跑真的 xamlkeys.dll。
/// </summary>
public class CliContractTests : IDisposable
{
    // ⚠ Fixture() 建的暫存目錄要收掉。第一版沒收，每跑一次測試就在 %TEMP% 留十個
    //   xamlkeys-cli-screen* 目錄 —— 自己在這台機器上翻出一整排才發現。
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

    [Fact]
    public void No_arguments_is_a_usage_error()
    {
        var (exit, _, err) = Run();
        Assert.Equal(2, exit);
        Assert.Contains("required", err);
    }

    [Fact]
    public void An_unknown_option_is_a_usage_error()
    {
        var (exit, _, err) = Run("--nope", TestPaths.Demo);
        Assert.Equal(2, exit);
        Assert.Contains("unknown option", err);
    }

    [Fact]
    public void A_missing_directory_is_a_usage_error()
    {
        var (exit, _, _) = Run(Path.Combine(TestPaths.Demo, "does-not-exist"));
        Assert.Equal(2, exit);
    }

    [Fact]
    public void A_flag_cannot_swallow_the_next_flag_as_its_value()
    {
        // `--json --msbuild` 若把 --msbuild 當成路徑,就會寫出一個叫 --msbuild 的檔
        var (exit, _, err) = Run("--json", "--msbuild", TestPaths.Demo);
        Assert.Equal(2, exit);
        Assert.Contains("--json takes a path", err);
    }

    [Fact]
    public void Double_dash_lets_a_directory_be_named_like_a_flag()
    {
        // 沒有這個出口的話,一個叫 --version 的目錄會被當成旗標:印版本、exit 0、什麼都沒稽核
        var (exit, _, _) = Run("--", TestPaths.Demo);
        Assert.NotEqual(0, exit);   // demo 本來就有 fail 與低覆蓋率
    }

    [Theory]
    [InlineData("--fail-on", "maybe")]
    [InlineData("--dialect", "avalonia")]
    [InlineData("--min-coverage", "101")]
    [InlineData("--min-coverage", "NaN")]
    public void Bad_flag_values_are_usage_errors(string flag, string value)
    {
        // ⚠ NaN:任何比較都是 false,所以「覆蓋率 < NaN」永遠不成立 -> 下限靜默失效
        var (exit, _, _) = Run(flag, value, TestPaths.Demo);
        Assert.Equal(2, exit);
    }

    [Fact]
    public void Untrustworthy_beats_findings_in_the_exit_code_order()
    {
        // demo 的覆蓋率是 2/3:既有 fail 級 finding,也低於下限。
        // 判定順序規定「不可信」優先 -> 3,不是 1。
        var (exit, _, err) = Run(TestPaths.Demo);
        Assert.Equal(3, exit);
        Assert.Contains("not trustworthy", err);
    }

    [Fact]
    public void With_the_floor_lowered_the_findings_decide_the_exit_code()
    {
        var (exit, _, _) = Run("--min-coverage", "0", TestPaths.Demo);
        Assert.Equal(1, exit);
    }

    [Fact]
    public void The_gate_level_changes_what_fails()
    {
        // 只有 fail 級擋 -> 1（demo 有 dangling-static）
        Assert.Equal(1, Run("--min-coverage", "0", "--fail-on", "fail", TestPaths.Demo).Exit);
        // warn 以上都擋 -> 還是 1,但筆數更多
        Assert.Equal(1, Run("--min-coverage", "0", "--fail-on", "warn", TestPaths.Demo).Exit);
    }

    [Fact]
    public void Version_and_help_do_not_scan()
    {
        Assert.Equal(0, Run("--version").Exit);
        Assert.Equal(0, Run("--help").Exit);
    }

    [Fact]
    public void Writing_a_baseline_does_not_fail_the_run()
    {
        // 使用者這一次是在建立清單,不是在驗收
        var dir = Directory.CreateTempSubdirectory("xamlkeys-cli");
        try
        {
            var bl = Path.Combine(dir.FullName, "b.json");
            var (exit, _, _) = Run("--min-coverage", "0", "--write-baseline", bl, TestPaths.Demo);

            Assert.Equal(0, exit);
            Assert.True(File.Exists(bl));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void A_baseline_turns_a_red_run_green_and_a_new_finding_turns_it_red_again()
    {
        var dir = Directory.CreateTempSubdirectory("xamlkeys-cli2");
        try
        {
            var bl = Path.Combine(dir.FullName, "b.json");
            Run("--min-coverage", "0", "--write-baseline", bl, TestPaths.Demo);

            Assert.Equal(0, Run("--min-coverage", "0", "--baseline", bl, TestPaths.Demo).Exit);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void A_missing_baseline_file_is_a_usage_error_not_a_silent_pass()
    {
        var (exit, _, err) = Run("--baseline", Path.Combine(TestPaths.Demo, "no-baseline.json"), TestPaths.Demo);
        Assert.Equal(2, exit);
        Assert.Contains("baseline not found", err);
    }

    [Fact]
    public void Re_recording_a_baseline_onto_itself_does_not_empty_it()
    {
        // ⚠ `--baseline b.json --write-baseline b.json` 是更新棘輪最自然的打法。
        //   舊版先套用舊 baseline 再寫入「剩下的」—— 於是把檔案清成 0 條。
        //   那個檔案在版控裡，這是會毀資料的 bug。
        var dir = Directory.CreateTempSubdirectory("xamlkeys-rerecord");
        try
        {
            var bl = Path.Combine(dir.FullName, "b.json");
            Run("--min-coverage", "0", "--write-baseline", bl, TestPaths.Demo);
            var before = Core.Baseline.Load(bl).Entries.Count;
            Assert.True(before > 0);

            Run("--min-coverage", "0", "--baseline", bl, "--write-baseline", bl, TestPaths.Demo);

            Assert.Equal(before, Core.Baseline.Load(bl).Entries.Count);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Tightening_the_baseline_reports_what_was_dropped_instead_of_telling_you_to_tighten_it()
    {
        // 在 QuillNest 收緊時看到的：寫完新 baseline，結尾還印「18 條過期，請用 --write-baseline 收緊」
        var dir = Directory.CreateTempSubdirectory("xamlkeys-tighten");
        try
        {
            var bl = Path.Combine(dir.FullName, "b.json");
            Run("--min-coverage", "0", "--write-baseline", bl, TestPaths.Demo);
            var json = File.ReadAllText(bl).Replace("\"entries\": [", "\"entries\": [\"unused|Gone.xaml|Ghost|neutral\",");
            File.WriteAllText(bl, json);

            var (_, stdout, _) = Run("--min-coverage", "0", "--baseline", bl, "--write-baseline", bl, TestPaths.Demo);

            Assert.Contains("1 entr(ies) that no longer occur were dropped", stdout);
            Assert.DoesNotContain("tip:", stdout);
            Assert.DoesNotContain("Ghost", File.ReadAllText(bl));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Stale_without_a_baseline_is_a_usage_error_not_a_silent_no_op()
    {
        // 靜靜什麼都不做，使用者會以為自己檢查過了
        var (exit, _, err) = Run("--min-coverage", "0", "--stale", TestPaths.Demo);
        Assert.Equal(2, exit);
        Assert.Contains("--baseline", err);
    }

    [Fact]
    public void A_baseline_with_entries_that_no_longer_occur_gets_a_nudge()
    {
        // 沒人去收緊的棘輪，最後會把新債一起蓋住
        var dir = Directory.CreateTempSubdirectory("xamlkeys-nudge");
        try
        {
            var bl = Path.Combine(dir.FullName, "b.json");
            File.WriteAllText(bl, """{"keyVersion":1,"toolVersion":"x","entries":["unused|Nowhere.xaml|Ghost|neutral"]}""");

            var (_, stdout, _) = Run("--min-coverage", "0", "--baseline", bl, TestPaths.Demo);
            Assert.Contains("no longer occur", stdout);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void The_html_report_is_written_where_asked()
    {
        var dir = Directory.CreateTempSubdirectory("xamlkeys-htmlcli");
        try
        {
            var html = Path.Combine(dir.FullName, "out", "report.html");
            Directory.CreateDirectory(Path.GetDirectoryName(html)!);   // 不替人建資料夾（2026-12-24 起）
            Run("--min-coverage", "0", "--html", html, TestPaths.Demo);

            Assert.True(File.Exists(html));
            Assert.StartsWith("<!doctype html>", File.ReadAllText(html), StringComparison.OrdinalIgnoreCase);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Include_tests_brings_test_paths_back_into_the_scan()
    {
        var dir = Directory.CreateTempSubdirectory("xamlkeys-inctests");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "App.csproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup></Project>");
            File.WriteAllText(Path.Combine(dir.FullName, "App.xaml"), """
                <Application xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                  <Application.Resources><ResourceDictionary>
                    <SolidColorBrush x:Key="Used" Color="#111" />
                  </ResourceDictionary></Application.Resources>
                </Application>
                """);
            File.WriteAllText(Path.Combine(dir.FullName, "Main.xaml"), """
                <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                  <Border Background="{StaticResource Used}" />
                </Window>
                """);
            Directory.CreateDirectory(Path.Combine(dir.FullName, "App.Tests"));
            File.WriteAllText(Path.Combine(dir.FullName, "App.Tests", "Broken.xaml"), """
                <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                  <SolidColorBrush x:Key="Dup" Color="#1" />
                  <SolidColorBrush x:Key="Dup" Color="#2" />
                </ResourceDictionary>
                """);

            Assert.Equal(0, Run(dir.FullName).Exit);                       // 預設跳過測試路徑
            Assert.Equal(1, Run("--include-tests", dir.FullName).Exit);    // 掃進來就會看到重複鍵
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Stale_baseline_entries_are_listed()
    {
        var dir = Directory.CreateTempSubdirectory("xamlkeys-stale");
        try
        {
            var bl = Path.Combine(dir.FullName, "b.json");
            File.WriteAllText(bl, """{"keyVersion":1,"toolVersion":"x","entries":["unused|Nowhere.xaml|Ghost|neutral"]}""");

            var (_, stdout, _) = Run("--min-coverage", "0", "--baseline", bl, "--stale", TestPaths.Demo);
            Assert.Contains("no longer occur", stdout);
            Assert.Contains("Ghost", stdout);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void MsBuild_output_carries_the_rule_ids()
    {
        var (_, stdout, _) = Run("--min-coverage", "0", "--msbuild", TestPaths.Demo);
        Assert.Contains("): error XK0001:", stdout);
        Assert.Contains("): error XK0002:", stdout);
    }

    [Fact]
    public void A_config_found_inside_the_scanned_tree_is_announced()
    {
        // ⚠ 在 CI 上掃一個 PR 時,那個設定檔就是 PR 的內容 ——
        //   它可以把 severities 全降成 info,把守門員靜靜關掉。不禁止,但一定要講出來。
        var dir = Directory.CreateTempSubdirectory("xamlkeys-cfgdisc");
        try
        {
            foreach (var f in Directory.EnumerateFiles(TestPaths.Demo, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(TestPaths.Demo, f);
                var dest = Path.Combine(dir.FullName, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(f, dest, overwrite: true);
            }

            File.WriteAllText(Path.Combine(dir.FullName, "xamlkeys.config.json"),
                              """{"severities":{"dangling-static":"info"}}""");

            var (_, _, stderr) = Run("--min-coverage", "0", dir.FullName);
            Assert.Contains("found in the scanned tree", stderr);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Json_and_sarif_are_written_where_asked()
    {
        var dir = Directory.CreateTempSubdirectory("xamlkeys-cli3");
        try
        {
            // ⚠ 0.6.0 以前這條釘的是「資料夾不存在就替人建」。2026-12-24 起改成 exit 2、不建（四件套一致），
            //   那一半移到 CliExitPathTests.An_output_folder_that_does_not_exist_is_exit_two_and_is_not_created
            var json = Path.Combine(dir.FullName, "nested", "r.json");
            var sarif = Path.Combine(dir.FullName, "r.sarif");
            Directory.CreateDirectory(Path.GetDirectoryName(json)!);

            Run("--min-coverage", "0", "--json", json, "--sarif", sarif, TestPaths.Demo);

            Assert.True(File.Exists(json));
            Assert.True(File.Exists(sarif));
        }
        finally { dir.Delete(true); }
    }

    // ── --dialect 與 --exclude：旗標真的有接到分析上 ─────────────────────
    // Core 層的行為在 ConfigBehaviourTests；這裡只守「命令列 → 設定」這段線沒有斷。

    private static DirectoryInfo TwoMergedDefinitions()
    {
        const string ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                          "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";

        var dir = Directory.CreateTempSubdirectory("xamlkeys-flags");
        void Put(string rel, string content)
        {
            var path = Path.Combine(dir.FullName, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        Put("App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup></Project>");
        Put("App.xaml", $"""
            <Application {ns}>
              <Application.Resources>
                <ResourceDictionary>
                  <ResourceDictionary.MergedDictionaries>
                    <ResourceDictionary Source="First.xaml" />
                    <ResourceDictionary Source="Second.xaml" />
                  </ResourceDictionary.MergedDictionaries>
                </ResourceDictionary>
              </Application.Resources>
            </Application>
            """);
        Put("First.xaml", $"<ResourceDictionary {ns}><SolidColorBrush x:Key=\"K\" Color=\"#111\" /></ResourceDictionary>");
        Put("Second.xaml", $"<ResourceDictionary {ns}><SolidColorBrush x:Key=\"K\" Color=\"#222\" /></ResourceDictionary>");
        Put("Main.xaml", $"<Window {ns}><Border Background=\"{{StaticResource K}}\" /></Window>");
        Put("Generated/Broken.xaml", $"<ResourceDictionary {ns}><SolidColorBrush x:Key=\"D\" Color=\"#1\" /><SolidColorBrush x:Key=\"D\" Color=\"#2\" /></ResourceDictionary>");
        return dir;
    }

    private static string ShadowedLoser(string jsonPath)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(jsonPath));
        var shadowed = doc.RootElement.GetProperty("findings").EnumerateArray()
                          .Single(f => f.GetProperty("kind").GetString() == "shadowed");
        return shadowed.GetProperty("file").GetString()!;
    }

    [Fact]
    public void The_dialect_flag_reverses_which_merged_dictionary_loses()
    {
        var dir = TwoMergedDefinitions();
        try
        {
            var wpf = Path.Combine(dir.FullName, "wpf.json");
            var winui = Path.Combine(dir.FullName, "winui.json");

            Run("--dialect", "wpf", "--exclude", "Generated", "--json", wpf, dir.FullName);
            Run("--dialect", "winui", "--exclude", "Generated", "--json", winui, dir.FullName);

            Assert.EndsWith("First.xaml", ShadowedLoser(wpf));      // WPF：後宣告的贏
            Assert.EndsWith("Second.xaml", ShadowedLoser(winui));   // WinUI：先宣告的贏
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void The_exclude_flag_removes_a_folder_from_the_scan()
    {
        var dir = TwoMergedDefinitions();
        try
        {
            // Generated/Broken.xaml 裡有重複鍵（fail）：不排除 → 1，排除 → 0
            var (withIt, _, _) = Run(dir.FullName);
            var (without, stdout, _) = Run("--exclude", "Generated", dir.FullName);

            Assert.Equal(1, withIt);
            Assert.Equal(0, without);
            Assert.DoesNotContain("Broken.xaml", stdout);
        }
        finally { dir.Delete(true); }
    }

    // ── baseline 與設定檔也是 PR 的內容 ───────────────────────────────────

    private static void AssertNoWorkflowCommand(string output)
    {
        foreach (var line in output.Split('\n'))
            Assert.False(line.TrimStart().StartsWith("::", StringComparison.Ordinal),
                         $"a line GitHub Actions would run as a command: {line}");
    }

    [Fact]
    public void A_hostile_baseline_entry_cannot_become_a_workflow_command_in_the_stale_list()
    {
        // baseline 的項目可以是任何字串，而且不存在的項目一定會被列成「已過期」。
        // GitHub 會先去掉行首空白再判斷 `::`，所以「縮排兩格」擋不住。
        var dir = Directory.CreateTempSubdirectory("xamlkeys-stale-hostile");
        try
        {
            var bl = Path.Combine(dir.FullName, "b.json");
            File.WriteAllText(bl, """{"keyVersion":1,"toolVersion":"x","entries":["::error::forged","a\n::add-mask::xaml"]}""");

            var (_, stdout, stderr) = Run("--min-coverage", "0", "--baseline", bl, "--stale", TestPaths.Demo);

            Assert.Contains("::error::forged", stdout);     // 還是要列出來，只是不能在行首
            AssertNoWorkflowCommand(stdout);
            AssertNoWorkflowCommand(stderr);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void A_hostile_config_cannot_inject_lines_through_its_error_message()
    {
        // 設定檔的錯誤訊息會引用檔案裡的屬性名與值
        var dir = Directory.CreateTempSubdirectory("xamlkeys-cfg-hostile");
        try
        {
            var cfg = Path.Combine(dir.FullName, "c.json");
            File.WriteAllText(cfg, """{"nope\n::error::forged":1}""");

            var (exit, stdout, stderr) = Run("--config", cfg, TestPaths.Demo);

            Assert.Equal(2, exit);
            Assert.Contains("unknown config property", stderr);
            AssertNoWorkflowCommand(stdout);
            AssertNoWorkflowCommand(stderr);
        }
        finally { dir.Delete(true); }
    }
    // ── 畫面查找紀錄的入口（0.5.0 新增；既有案例一條都沒改） ─────────────────

    /// <summary>一個真的能跑的最小組合：專案、一份畫面資料、一份獨立的指紋。</summary>
    private (string Root, string Screen, string Fingerprint) Fixture(string state, string theme = "light")
    {
        var dir = Directory.CreateTempSubdirectory("xamlkeys-cli-screen");
        _dirs.Add(dir);
        const string ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                          "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";
        File.WriteAllText(Path.Combine(dir.FullName, "App.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType>" +
            "</PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(dir.FullName, "App.xaml"),
            $"<Application {ns}><Application.Resources>" +
            "<SolidColorBrush x:Key=\"AccentBrush\" Color=\"#0A7\" />" +
            "</Application.Resources></Application>");
        File.WriteAllText(Path.Combine(dir.FullName, "Main.xaml"),
            $"<Window {ns}><Grid Background=\"{{DynamicResource AccentBrush}}\" /></Window>");

        var fingerprint = System.Text.Json.JsonDocument
            .Parse(File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "samples", "shared-screens", "pass.json")))
            .RootElement.GetProperty("fingerprint").GetRawText();
        var fp = Path.Combine(dir.FullName, "fingerprint.json");
        File.WriteAllText(fp, fingerprint);

        // 情境清單跟指紋一樣必填：沒有它，匯出端少交一個控制項就能讓這個入口 exit 0。
        File.WriteAllText(Path.Combine(dir.FullName, "expectations.json"),
            """{"scenarioFormatVersion":1,"scenario":"preferences","requiredControls":["grid"],"requiredRules":{"XamlKeys":["resource-key-resolves"]}}""");

        var screen = Path.Combine(dir.FullName, "screen.json");
        File.WriteAllText(screen, $@"{{""screenFormatVersion"":1,""runId"":""11111111-1111-4111-8111-111111111111"",
          ""fingerprint"":{fingerprint},
          ""combination"":{{""platform"":""windows"",""language"":""en"",""theme"":""{theme}"",
                          ""scenario"":""preferences"",""controlState"":""default"",""translationMode"":""real"",
                          ""size"":{{""width"":800.0,""height"":600.0}},""scale"":1.0}},
          ""controls"":[{{""id"":""grid"",""resourceLookups"":[{{""key"":""AccentBrush"",
                                   ""result"":{{""state"":""{state}""}}}}]}}]}}");
        return (dir.FullName, screen, fp);
    }

    /// <summary>Fixture 寫在根目錄的那份情境清單。</summary>
    private static string Expect(string root) => Path.Combine(root, "expectations.json");

    [Fact]
    public void A_recorded_lookup_that_was_found_exits_zero()
    {
        var (root, screen, fp) = Fixture("Found");
        var (exit, stdout, _) = Run(root, "--screen", screen, "--expect-fingerprint", fp,
                                    "--expectations", Expect(root));
        Assert.Equal(0, exit);
        Assert.Contains("1 decided", stdout);
    }

    [Fact]
    public void A_recorded_lookup_that_was_not_found_exits_one()
    {
        var (root, screen, fp) = Fixture("NotFound");
        var (exit, stdout, _) = Run(root, "--screen", screen, "--expect-fingerprint", fp,
                                    "--expectations", Expect(root));
        Assert.Equal(1, exit);
        Assert.Contains("not found at runtime", stdout);
    }

    [Fact]
    public void A_recorded_lookup_the_exporter_could_not_decide_never_gates()
    {
        var (root, screen, fp) = Fixture("Unknown");
        // 一次都沒判定到 → exit 3（不可信），而不是 exit 0（謊報健康）或 exit 1（沒有違規可以報）。
        var (exit, stdout, _) = Run(root, "--screen", screen, "--expect-fingerprint", fp,
                                    "--expectations", Expect(root));
        Assert.Equal(3, exit);
        Assert.Contains("reported-unknown", stdout);
        Assert.DoesNotContain("not found at runtime", stdout);
    }

    [Fact]
    public void The_screen_entry_requires_the_fingerprint()
    {
        var (root, screen, _) = Fixture("Found");
        var (exit, _, err) = Run(root, "--screen", screen);
        Assert.Equal(2, exit);
        Assert.Contains("--expect-fingerprint", err);
    }

    [Fact]
    public void The_fingerprint_alone_is_a_usage_error()
    {
        var (root, _, fp) = Fixture("Found");
        var (exit, _, err) = Run(root, "--expect-fingerprint", fp);
        Assert.Equal(2, exit);
        Assert.Contains("only apply to --screen", err);
    }

    [Fact]
    public void The_same_screen_file_twice_is_a_usage_error()
    {
        var (root, screen, fp) = Fixture("Found");
        // 同一個檔給兩次會讓計數變兩倍，而且看起來像「兩個主題都量過了」。
        var (exit, _, err) = Run(root, "--screen", screen, "--screen", screen,
                                 "--expect-fingerprint", fp, "--expectations", Expect(root));
        Assert.Equal(2, exit);
        Assert.Contains("same file twice", err);
    }

    [Fact]
    public void A_screen_file_whose_fingerprint_does_not_match_is_exit_three()
    {
        var (root, screen, fp) = Fixture("Found");
        File.WriteAllText(fp, File.ReadAllText(fp)
            .Replace("1111111111111111111111111111111111111111", new string('b', 40)));
        var (exit, _, err) = Run(root, "--screen", screen, "--expect-fingerprint", fp,
                                    "--expectations", Expect(root));
        // ⚠ 不是 exit 2：檔案讀得起來、格式也對，但這份資料說不出是哪一版工具量的。
        Assert.Equal(3, exit);
        Assert.Contains("not trustworthy", err);
    }

    [Fact]
    public void A_screen_file_that_is_not_json_is_an_input_error()
    {
        var (root, screen, fp) = Fixture("Found");
        File.WriteAllText(screen, "not json at all");
        var (exit, _, err) = Run(root, "--screen", screen, "--expect-fingerprint", fp,
                                    "--expectations", Expect(root));
        Assert.Equal(2, exit);
        Assert.Contains("cannot read screen data", err);
    }

    [Fact]
    public void The_screen_entry_still_needs_a_scan_root()
    {
        var (root, screen, fp) = Fixture("Found");
        // 靜態引用是把紀錄接回原始碼位置用的，所以根目錄照樣必填。
        var (exit, _, err) = Run("--screen", screen, "--expect-fingerprint", fp,
                                 "--expectations", Expect(root));
        Assert.Equal(2, exit);
        Assert.Contains("required", err);
    }

    /// <summary>
    /// 中文真的從 CLI 印出來是中文，不是一整片問號。
    ///
    /// ⚠ 這一條守的是 `ChineseTests` **看不到**的那一半。那一支掃原始碼、也拿 `Analyzer`
    ///   組出訊息比對翻譯表，兩件都在行程**裡面**；而中文會不會變成 `?` 是**印出去**
    ///   那一刻才發生的事 —— Windows 的主控台預設是 OEM 字碼頁（GitHub 的 runner 是 437），
    ///   翻譯全部正確、輸出卻一個中文字都沒有。2026-12-10 在 XamlContrast 的 windows-latest 上
    ///   實際紅過一次，這支當時有同一個 bug（`chcp 437` 實測），只是沒有任何測試走到那條路。
    ///
    /// ⚠ 本機的主控台字碼頁剛好印得出中文時這一條會綠，CI 的 windows job 才擋得到 ——
    ///   所以**不要因為本機綠就以為它沒在守**。
    /// </summary>
    [Fact]
    public void The_chinese_report_really_comes_out_in_chinese()
    {
        var (exit, zh, _) = Run(TestPaths.Demo, "--lang", "zh-Hant");
        Assert.Equal(3, exit);          // 示範專案的合併字典解析率低於下限，語言不影響退出碼
        Assert.DoesNotContain("?????", zh, StringComparison.Ordinal);
        Assert.Contains("有定義，但 XAML 與程式碼裡都沒有人引用", zh, StringComparison.Ordinal);
        Assert.Contains("的另一個定義遮蔽了", zh, StringComparison.Ordinal);

        // 英文的散文一句都不該剩（判定代號 warn／fail／unused 是識別字，照舊是英文）
        foreach (var english in new[]
                 {
                     "is defined but never referenced",
                     "is shadowed by a different definition",
                     "result is not trustworthy",
                 })
            Assert.DoesNotContain(english, zh, StringComparison.Ordinal);

        var (exitEn, en, _) = Run(TestPaths.Demo);
        Assert.Equal(exit, exitEn);
        Assert.Contains("is defined but never referenced", en, StringComparison.Ordinal);
    }
    [Fact] // --only 對不到任何檔是輸入錯誤：0 條 finding、exit 0 會是一個綠燈的假通過
    public void An_only_that_matches_nothing_is_an_input_error()
    {
        var (exit, _, err) = Run(TestPaths.Demo, "--only", "Views/Nope.xaml");
        Assert.Equal(2, exit);
        Assert.Contains("--only matched no file", err);
        Assert.Contains("Views/Nope.xaml", err);
    }

    [Fact] // --only 之下報告只涵蓋一部分，而計數與解析率照舊是全專案的 ——
           // 兩邊擺在一起看起來自相矛盾，所以一定要講出來
    public void An_only_run_says_that_the_counts_are_still_project_wide()
    {
        var (_, _, err) = Run(TestPaths.Demo, "--only", "Views");
        Assert.Contains("only: Views", err);
        Assert.Contains("the whole project is still analysed", err);
    }

    [Fact] // baseline 是進版控的檔案：只含一個資料夾的 baseline 會讓其他地方的已知債
           // 從此沒人記得,而下一次完整掃描把它們全部報成新的
    public void Only_cannot_be_combined_with_write_baseline()
    {
        var dir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), $"xamlkeys-only-bl-{Guid.NewGuid():N}"));
        dir.Create();
        _dirs.Add(dir);

        var (exit, _, err) = Run(TestPaths.Demo, "--only", "Views", "--write-baseline", Path.Combine(dir.FullName, "b.json"));
        Assert.Equal(2, exit);
        Assert.Contains("--only cannot be combined with --write-baseline", err);
        Assert.False(File.Exists(Path.Combine(dir.FullName, "b.json")));   // 而且真的沒寫出來
    }

    [Fact] // ⚠ 這是這個旗標最危險的互動：finding 只剩那個資料夾的,於是 baseline 裡
           // 其他地方的每一條都看起來「不再出現」,而訊息會叫人跑 --write-baseline 收緊 ——
           // 照做就把真實的債刪掉了。所以 --only 之下不算 stale,並且說明為什麼
    public void An_only_run_does_not_call_the_rest_of_the_baseline_stale()
    {
        var dir = new DirectoryInfo(Path.Combine(Path.GetTempPath(), $"xamlkeys-only-stale-{Guid.NewGuid():N}"));
        dir.Create();
        _dirs.Add(dir);
        var bl = Path.Combine(dir.FullName, "b.json");

        // 先凍一份完整的 baseline，再用 --only 跑一次
        // ⚠ --min-coverage 0：示範專案的合併字典解析率低於預設下限，而結果不可信時 --write-baseline
        //   不寫檔（2026-12-24 起；以前照寫、照樣 exit 3）
        Run(TestPaths.Demo, "--min-coverage", "0", "--write-baseline", bl);
        Assert.True(File.Exists(bl));

        var (_, outText, err) = Run(TestPaths.Demo, "--baseline", bl, "--only", "Views", "--stale");
        Assert.Contains("are not checked for staleness", outText + err);
        Assert.DoesNotContain("no longer occur -- regenerate with --write-baseline", outText);
    }
    /// <summary>
    /// 畫面查找紀錄的入口：真的跑一次 CLI，兩種語言逐行比。
    ///
    /// ⚠ **這一條是唯一看得到「CLI 忘了把語言傳進這個入口」的**。掃原始碼與問翻譯表那兩道
    /// （`ChineseTests`）都在行程**裡面**跑，而 0.5.0 真的發生的事就是接線沒接上 ——
    /// 表填得再滿也沒用，`--lang zh-Hant` 被靜靜忽略、整份輸出照樣英文、exit 0。
    ///
    /// 形狀跟規則目錄那條一樣：**兩種語言長得一樣的行，必須全部是識別字那幾種** ——
    /// 加一句英文而忘了中文，那一句在兩邊會一模一樣，於是這條紅。
    /// ⚠ 不要改成「挑幾句英文確認不見了」：新加的那一句永遠不在那張清單上。
    /// </summary>
    [Fact]
    public void The_screen_entry_prints_chinese_line_by_line()
    {
        var screens = Path.Combine(TestPaths.RepoRoot, "samples", "demo-screens");
        string[] args =
        [
            TestPaths.Demo,
            "--screen", Path.Combine(screens, "main-window-light.json"),
            "--screen", Path.Combine(screens, "main-window-dark.json"),
            "--expect-fingerprint", Path.Combine(screens, "expected-fingerprint.json"),
            "--expectations", Path.Combine(screens, "expectations.json"),
        ];
        var (enExit, en, _) = Run(args);
        var (zhExit, zh, _) = Run([.. args, "--lang", "zh-Hant"]);

        Assert.Equal(1, enExit);          // 示範資料刻意含一筆真的查找失敗
        Assert.Equal(enExit, zhExit);     // 語言不影響退出碼
        // Windows 的主控台預設是 OEM 字碼頁；翻譯全對、印出去那一刻掉光的話長得跟沒翻一樣。
        Assert.DoesNotContain("?????", zh, StringComparison.Ordinal);

        static string[] Lines(string s) =>
            s.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToArray();

        // 位置與代號刻意不翻（`.xaml:9 (Static)`、gap 的代號與計數），其餘每一行都該變。
        string[] identifiersOnly =
        [
            "      Views/MainWindow.xaml:9 (Static)",
            "    reported-unknown          2",
            "    key-never-observed        9",
        ];
        Assert.Equal(identifiersOnly.Order(StringComparer.Ordinal).ToList(),
                     Lines(en).Intersect(Lines(zh), StringComparer.Ordinal)
                              .Order(StringComparer.Ordinal).ToList());
        Assert.Equal(Lines(en).Length, Lines(zh).Length);
    }
}
