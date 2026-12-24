using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace XamlKeys.Tests;

/// <summary>
/// 靜態入口的退出路徑裡，2026-12-24 稽核時發現**沒有任何 CLI 測試走到**的那幾條：
/// exit 3 的前兩條理由（掃不到 XAML、掃不到鍵）、剖析成功率那道門的邊界、
/// 報告寫不出去的 exit 2、JSON 的 <c>exitCode</c> 跟行程退出碼是不是同一個數字、
/// 以及設定檔／baseline 的幾個真實會遇到的形狀（BOM、空檔、中文與 emoji 的鍵名）。
///
/// ⚠ 這幾條守的都是「假綠燈」那一側：exit 3 的理由要講得出來、寫不出去不能 exit 0、
///   baseline 讀不懂不能變成「什麼都壓掉」。
/// </summary>
public class CliExitPathTests : IDisposable
{
    private const string Ns =
        "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
        "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";

    private const string AppProj =
        "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType>" +
        "<UseWPF>true</UseWPF></PropertyGroup></Project>";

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

    /// <summary>一個空的暫存目錄（測試結束收掉）。</summary>
    private string Dir()
    {
        var dir = Directory.CreateTempSubdirectory("xamlkeys-exitpath");
        _dirs.Add(dir);
        return dir.FullName;
    }

    /// <summary>照相對路徑把檔案寫進一個新的暫存目錄。</summary>
    private string Tree(Dictionary<string, string> files)
    {
        var root = Dir();
        foreach (var (rel, content) in files)
        {
            var full = Path.Combine(root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }
        return root;
    }

    /// <summary>一個乾淨的小專案：一個鍵、一個引用，什麼都不該報。</summary>
    private string CleanProject() => Tree(new()
    {
        ["App.csproj"] = AppProj,
        ["App.xaml"] = $"<Application {Ns}><Application.Resources>" +
                       "<SolidColorBrush x:Key=\"AccentBrush\" Color=\"#0A7\" />" +
                       "</Application.Resources></Application>",
        ["Main.xaml"] = $"<Window {Ns}><Grid Background=\"{{StaticResource AccentBrush}}\" /></Window>",
    });

    private static int JsonExitCode(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.GetProperty("exitCode").GetInt32();
    }

    // ── exit 3 的理由：每一條都要講得出來 ──────────────────────────────────────

    [Fact] // 指錯路徑最常見的樣子：0 個檔、0 筆 finding。綠燈放行就是謊報健康
    public void A_root_with_no_xaml_is_untrustworthy_and_says_so()
    {
        var root = Dir();
        var json = Path.Combine(Dir(), "r.json");

        var (exit, stdout, err) = Run("--json", json, root);

        Assert.Equal(3, exit);
        Assert.Contains("no findings", stdout);
        Assert.Contains("result is not trustworthy: no XAML files were found under the scan root", err);
        Assert.Equal(3, JsonExitCode(json));
    }

    [Fact] // 只有測試路徑底下有 XAML：理由要指出被跳過了幾個、怎麼打開，不是叫人去改路徑
    public void A_root_whose_only_xaml_sits_under_test_paths_names_the_skipped_files()
    {
        var root = Tree(new()
        {
            ["Tests/Fixture.xaml"] = $"<ResourceDictionary {Ns}>" +
                                     "<SolidColorBrush x:Key=\"A\" Color=\"#000\" /></ResourceDictionary>",
        });

        var (exit, _, err) = Run(root);
        Assert.Equal(3, exit);
        Assert.Contains("1 file(s) were skipped because they sit under test paths", err);

        // 理由裡講的那個開關真的有用
        var (withTests, _, errWithTests) = Run("--include-tests", root);
        Assert.NotEqual(3, withTests);
        Assert.DoesNotContain("not trustworthy", errWithTests);
    }

    [Fact] // 讀到了檔、裡面沒有任何鍵：兩種下一步都要說，並報出掃了幾個檔
    public void Views_without_any_key_are_untrustworthy_and_the_reason_counts_the_files()
    {
        var root = Tree(new()
        {
            ["App.csproj"] = AppProj,
            ["Views/A.xaml"] = $"<Window {Ns}><Grid /></Window>",
            ["Views/B.xaml"] = $"<Window {Ns}><Grid /></Window>",
        });

        var (exit, _, err) = Run(root);

        Assert.Equal(3, exit);
        Assert.Contains("no resource keys were defined in the 2 XAML file(s) that were scanned", err);
        Assert.Contains("either this project defines none", err);
    }

    /// <summary>兩個檔裡一個讀不進來：剖析成功率 50%。</summary>
    private string HalfBroken() => Tree(new()
    {
        ["App.csproj"] = AppProj,
        ["App.xaml"] = $"<Application {Ns}><Application.Resources>" +
                       "<SolidColorBrush x:Key=\"AccentBrush\" Color=\"#0A7\" />" +
                       "</Application.Resources></Application>",
        ["Broken.xaml"] = "<Window",
    });

    [Fact] // 讀不進來的檔裡的引用沒看到 → 結論不可信。這一條以前只是結尾的一行 note、exit 0
    public void Too_many_unparsable_files_are_exit_three_with_the_parse_reason()
    {
        var (exit, _, err) = Run(HalfBroken());

        Assert.Equal(3, exit);
        Assert.Contains("1 of 2 XAML file(s) could not be parsed", err);
        Assert.Contains("references inside them were not seen", err);
    }

    [Fact] // --help 以前把 exit 3 講成「什麼都沒找到、或讀不到的字典太多」，漏了上面那一條（同一個 --min-coverage）
    public void The_help_names_every_way_to_exit_three_and_what_min_coverage_floors()
    {
        var (exit, help, _) = Run("--help");
        Assert.Equal(0, exit);

        var lines = help.Replace("\r\n", "\n").Split('\n');
        var three = string.Join(" ", lines.SkipWhile(l => !l.TrimStart().StartsWith("3  ", StringComparison.Ordinal))
                                          .Take(2).Select(l => l.Trim()));
        Assert.Contains("nothing found", three);
        Assert.Contains("dictionaries unreadable", three);
        Assert.Contains("fail to parse", three);

        var floor = string.Join(" ", lines.SkipWhile(l => !l.TrimStart().StartsWith("--min-coverage", StringComparison.Ordinal))
                                          .Take(2).Select(l => l.Trim()));
        Assert.Contains("XAML files that must parse", floor);
    }

    [Theory] // --min-coverage 也是剖析成功率的下限（docs/config-schema.md 寫的）；剛好等於下限算過
    [InlineData("50", 0)]
    [InlineData("50.1", 3)]
    [InlineData("0", 0)]
    public void The_coverage_floor_is_also_the_parse_floor_and_the_boundary_passes(string floor, int expected)
    {
        var (exit, _, err) = Run("--min-coverage", floor, HalfBroken());

        Assert.Equal(expected, exit);
        Assert.Equal(expected == 3, err.Contains("could not be parsed", StringComparison.Ordinal));
    }

    // ── JSON 的 exitCode 是「這一次執行的退出碼」 ─────────────────────────────

    [Theory] // 語料比對靠這個數字判斷「門動了沒」。它跟行程退出碼各說各話的話，比對就是假的
    [InlineData("demo", 3)]                              // 合併字典解析率低於下限
    [InlineData("demo --min-coverage 0", 1)]             // 有 fail 級的 finding
    [InlineData("demo --min-coverage 0 --write-baseline", 0)]   // 剛寫完 baseline 不擋
    [InlineData("clean", 0)]
    public void The_json_exit_code_is_the_exit_code_of_the_run(string scenario, int expected)
    {
        var parts = scenario.Split(' ');
        var root = parts[0] == "demo" ? TestPaths.Demo : CleanProject();
        var json = Path.Combine(Dir(), "r.json");

        var args = new List<string> { "--json", json };
        for (var i = 1; i < parts.Length; i++)
        {
            args.Add(parts[i]);
            if (parts[i] == "--min-coverage") args.Add(parts[++i]);
            else if (parts[i] == "--write-baseline") args.Add(Path.Combine(Dir(), "b.json"));
        }
        args.Add(root);

        var (exit, _, _) = Run([.. args]);

        Assert.Equal(expected, exit);
        Assert.Equal(exit, JsonExitCode(json));
    }

    // ── 寫不出去：exit 2，不是 exit 0 ─────────────────────────────────────────

    /// <summary>一個「父目錄其實是檔案」的路徑：哪個平台都寫不進去，也不用動權限。</summary>
    private string Unwritable(string name)
    {
        var blocker = Path.Combine(Dir(), "not-a-folder");
        File.WriteAllText(blocker, "");
        return Path.Combine(blocker, name);
    }

    [Theory] // 報告寫不出去卻 exit 0 的話，CI 會在一份不存在的報告上綠燈
    [InlineData("--json", "r.json")]
    [InlineData("--sarif", "r.sarif")]
    [InlineData("--html", "r.html")]
    [InlineData("--md", "r.md")]
    public void A_report_that_cannot_be_written_is_exit_two(string flag, string name)
    {
        var target = Unwritable(name);

        var (exit, _, err) = Run(flag, target, CleanProject());

        Assert.Equal(2, exit);
        Assert.Contains("cannot write '", err);
        Assert.False(File.Exists(target));
    }

    [Fact] // 寫 baseline 失敗也一樣：那一次本來是 exit 0（建立清單不擋），所以更不能悄悄過
    public void A_baseline_that_cannot_be_written_is_exit_two()
    {
        var target = Unwritable("b.json");

        var (exit, stdout, err) = Run("--min-coverage", "0", "--write-baseline", target, TestPaths.Demo);

        Assert.Equal(2, exit);
        Assert.Contains("cannot write baseline", err);
        Assert.DoesNotContain("wrote baseline", stdout);
    }

    // ── 2026-12-24 稽核：輸出路徑、--write-baseline、--msbuild、--exclude "" ──────────────

    [Theory] // 輸出路徑的資料夾不存在 → exit 2，不替人建（四件套一致）。路徑寫錯時安靜地生一個資料夾比報錯更難查
    [InlineData("--json")]
    [InlineData("--sarif")]
    [InlineData("--html")]
    [InlineData("--md")]
    [InlineData("--write-baseline")]
    public void An_output_folder_that_does_not_exist_is_exit_two_and_is_not_created(string flag)
    {
        var missing = Path.Combine(Dir(), "no-such-folder");
        var target = Path.Combine(missing, "out.file");

        var (exit, stdout, err) = Run("--min-coverage", "0", flag, target, TestPaths.Demo);

        Assert.Equal(2, exit);
        Assert.False(Directory.Exists(missing), $"{flag} created the folder it was asked to write into");
        Assert.Contains("does not exist", err);
        Assert.DoesNotContain("XAML file(s)", stdout);   // 檢查在分析之前：連報告都還沒印
    }

    [Fact] // 輸出路徑本身是資料夾
    public void An_output_path_that_is_a_folder_is_exit_two()
    {
        var (exit, _, err) = Run("--min-coverage", "0", "--json", Dir(), TestPaths.Demo);
        Assert.Equal(2, exit);
        Assert.Contains("is a folder", err);
    }

    [Fact] // 後面的報告寫不出去時，前面的 JSON 不能先落地：它會記著 exitCode 1，而行程是 exit 2
    public void No_report_is_written_when_a_later_one_cannot_be()
    {
        var json = Path.Combine(Dir(), "r.json");
        var md = Path.Combine(Dir(), "r.md");

        var (exit, _, _) = Run("--min-coverage", "0", "--json", json, "--md", md, "--sarif", Unwritable("r.sarif"),
                               TestPaths.Demo);

        Assert.Equal(2, exit);
        Assert.False(File.Exists(json), "the JSON report was written although the run ended with exit 2");
        Assert.False(File.Exists(md), "the Markdown report was written although the run ended with exit 2");
    }

    // 拿不到寫入權（另一個程式開著那個檔）的那一條：只在檢查之後、寫的時候才知道。
    // Windows 才擋得住（Linux 的 FileShare 只是建議）；CI 有 windows job
    [WindowsFact]
    public void A_report_that_is_locked_at_write_time_takes_the_others_with_it()
    {
        var json = Path.Combine(Dir(), "r.json");
        var md = Path.Combine(Dir(), "r.md");
        File.WriteAllText(md, "old");

        int exit;
        using (new FileStream(md, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            (exit, _, _) = Run("--min-coverage", "0", "--json", json, "--md", md, TestPaths.Demo);

        Assert.Equal(2, exit);
        Assert.False(File.Exists(json), "the JSON report was left behind with an exit code the run did not end with");
        Assert.Equal("old", File.ReadAllText(md));
    }

    /// <summary>只在 Windows 上跑（理由寫在用到它的測試上）。</summary>
    public sealed class WindowsFactAttribute : FactAttribute
    {
        public WindowsFactAttribute()
        {
            if (!OperatingSystem.IsWindows()) Skip = "only Windows enforces FileShare.None; CI's windows job runs this";
        }
    }

    [Fact] // 結果不可信時寫 baseline，等於把「工具沒看到」凍成「沒有債」—— 之後每一筆都會被當成新的
    public void An_untrustworthy_run_does_not_write_the_baseline()
    {
        var bl = Path.Combine(Dir(), "b.json");
        var json = Path.Combine(Dir(), "r.json");

        // 示範專案的合併字典解析率 66.7%，預設下限 80 → exit 3
        var (exit, stdout, err) = Run("--write-baseline", bl, "--json", json, TestPaths.Demo);

        Assert.Equal(3, exit);
        Assert.False(File.Exists(bl), "an untrustworthy result was frozen into the baseline");
        Assert.Contains("baseline not written", err);
        Assert.DoesNotContain("wrote baseline", stdout);
        Assert.Equal(3, JsonExitCode(json));   // 報告照寫，而且帶著真的退出碼
    }

    [Fact] // 可信的時候照舊寫（上面那條全紅也說明不了什麼的話，就是這條在顧）
    public void A_trustworthy_run_still_writes_the_baseline()
    {
        var bl = Path.Combine(Dir(), "b.json");
        var (exit, stdout, _) = Run("--min-coverage", "0", "--write-baseline", bl, TestPaths.Demo);
        Assert.Equal(0, exit);
        Assert.True(File.Exists(bl));
        Assert.Contains("wrote baseline", stdout);
    }

    [Fact] // --msbuild 在 exit 3 時要多一行 error：不然 VS 的錯誤清單是乾淨的，建置在「工具其實沒看到」時安靜地過
    public void MsBuild_says_the_result_is_not_trustworthy_on_exit_three()
    {
        var (exit, stdout, _) = Run("--msbuild", TestPaths.Demo);

        Assert.Equal(3, exit);
        var lines = stdout.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var last = lines.Last(l => l.Contains(" XK0", StringComparison.Ordinal));
        Assert.Contains("error XK0100:", last);              // 在每一筆診斷之後（判定之後才印）
        Assert.Contains("not trustworthy", last);
        Assert.StartsWith("XamlKeys : ", last);              // MSBuild 認得的「沒有檔案」寫法
        // 每一筆照 gate 分（同另外三支）：fail 級的照樣是 error，那一行是加在後面的
        Assert.Contains(lines, l => l.Contains("): error XK0001:", StringComparison.Ordinal));
    }

    [Fact] // 退出碼不是 3 的時候沒有那一行
    public void MsBuild_has_no_untrustworthy_line_when_the_result_can_be_trusted()
    {
        var (exit, stdout, _) = Run("--min-coverage", "0", "--msbuild", TestPaths.Demo);
        Assert.Equal(1, exit);
        Assert.DoesNotContain("XK0100", stdout);
    }

    [Fact] // error／warning 跟著 gate 走，不是跟著嚴重度：--fail-on warn 時 warn 級的也是 error
    public void MsBuild_errors_follow_the_gate()
    {
        var (_, byDefault, _) = Run("--min-coverage", "0", "--msbuild", TestPaths.Demo);
        Assert.Contains("): warning XK0003:", byDefault);    // dangling-dynamic 是 warn 級，預設 gate 不擋

        var (exit, warnGate, _) = Run("--min-coverage", "0", "--fail-on", "warn", "--msbuild", TestPaths.Demo);
        Assert.Equal(1, exit);
        Assert.Contains("): error XK0003:", warnGate);
        Assert.DoesNotContain("): warning XK0003:", warnGate);
    }

    [Fact] // 剛寫完 baseline 的那一次不擋（exit 0），所以沒有任何一筆是 error
    public void MsBuild_has_no_errors_on_the_run_that_writes_the_baseline()
    {
        var bl = Path.Combine(Dir(), "b.json");
        var (exit, stdout, _) = Run("--min-coverage", "0", "--write-baseline", bl, "--msbuild", TestPaths.Demo);
        Assert.Equal(0, exit);
        Assert.Contains("): warning XK0001:", stdout);
        Assert.DoesNotContain(": error XK", stdout);
    }

    [Theory] // 空的片段會比對到每一個路徑：整個專案被排除。空白也一樣危險（任何帶空格的路徑）。四件套一致：exit 2
    [InlineData("")]
    [InlineData("  ")]
    public void An_empty_exclude_fragment_is_exit_two(string fragment)
    {
        var (exit, _, err) = Run("--exclude", fragment, TestPaths.Demo);
        Assert.Equal(2, exit);
        Assert.Contains("--exclude", err);
    }

    // ── 設定檔與 baseline 的真實形狀 ─────────────────────────────────────────

    [Fact] // Windows 的記事本與 PowerShell 5.1 的 Out-File 會寫 BOM。拒收的話使用者會以為設定檔壞了
    public void A_config_with_a_utf8_bom_is_read()
    {
        var cfg = Path.Combine(Dir(), "c.json");
        File.WriteAllText(cfg, """{ "minCoverage": 0 }""", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        // 示範專案的解析率低於預設下限（exit 3）；設定檔真的被讀了才會掉到 findings 那一層
        var (exit, _, _) = Run("--config", cfg, TestPaths.Demo);
        Assert.Equal(1, exit);
    }

    [Fact] // 同一件事在 baseline：PowerShell 改過一次就帶 BOM，壓不掉會讓一個已收編的專案整片紅
    public void A_baseline_with_a_utf8_bom_still_suppresses()
    {
        var bl = Path.Combine(Dir(), "b.json");
        Run("--min-coverage", "0", "--write-baseline", bl, TestPaths.Demo);
        File.WriteAllText(bl, File.ReadAllText(bl), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var (exit, _, _) = Run("--min-coverage", "0", "--baseline", bl, TestPaths.Demo);
        Assert.Equal(0, exit);
    }

    [Fact] // 零位元組的設定檔是輸入錯誤，不是「沒設定」
    public void An_empty_config_file_is_an_input_error()
    {
        var cfg = Path.Combine(Dir(), "c.json");
        File.WriteAllText(cfg, "");

        var (exit, _, err) = Run("--config", cfg, TestPaths.Demo);
        Assert.Equal(2, exit);
        Assert.Contains("config is not valid JSON", err);
    }

    [Fact] // --config 指名的檔不存在：exit 2，訊息要帶著那個路徑
    public void A_config_flag_naming_a_missing_file_is_an_input_error()
    {
        var cfg = Path.Combine(Dir(), "nope.json");

        var (exit, _, err) = Run("--config", cfg, TestPaths.Demo);
        Assert.Equal(2, exit);
        Assert.Contains("nope.json", err);
    }

    [Fact] // 什麼都沒寫的設定檔被自動撿到：不是覆寫，所以不該出那句 note，結果也不能變
    public void An_empty_object_config_in_the_tree_changes_nothing_and_is_not_announced()
    {
        var plain = CleanProject();
        var withCfg = CleanProject();
        File.WriteAllText(Path.Combine(withCfg, "xamlkeys.config.json"), "{}");

        var (exitPlain, outPlain, _) = Run(plain);
        var (exitCfg, outCfg, errCfg) = Run(withCfg);

        Assert.Equal(exitPlain, exitCfg);
        Assert.Equal(outPlain, outCfg);
        Assert.DoesNotContain("found in the scanned tree", errCfg);
    }

    /// <summary>
    /// 一個 WPF 應用程式引用 WinUI 才有的框架鍵：在 WPF 方言下是 fail 級的 dangling-static。
    /// 設定檔寫 <c>dialect: winui</c> 就會把它變成「框架提供」—— 一行設定就能把 gate 關掉。
    /// </summary>
    private string WpfAppUsingAWinUiKey() => Tree(new()
    {
        ["App.csproj"] = AppProj,
        ["App.xaml"] = $"<Application {Ns}><Application.Resources>" +
                       "<SolidColorBrush x:Key=\"AccentBrush\" Color=\"#0A7\" />" +
                       "</Application.Resources></Application>",
        ["Main.xaml"] = $"<Window {Ns}><Grid Background=\"{{StaticResource AccentBrush}}\">" +
                        "<TextBlock Foreground=\"{StaticResource TextFillColorPrimaryBrush}\" /></Grid></Window>",
    });

    private static bool ConfigOverrides(string json)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(json));
        return doc.RootElement.GetProperty("summary").GetProperty("configOverrides").GetBoolean();
    }

    [Theory] // docs/config-schema.md：「任何非預設值 → configOverrides: true」。以前這三個看不到
    [InlineData("""{ "dialect": "winui" }""")]
    [InlineData("""{ "dialect": "wpf" }""")]   // 跟偵測結果一樣也算：它把偵測關掉了
    [InlineData("""{ "failOn": "warn" }""")]
    [InlineData("""{ "themeFiles": { "dark": ["Dark.xaml"] } }""")]
    [InlineData("""{ "themeFiles": { "light": ["Light.xaml"] } }""")]
    public void Every_non_default_config_value_shows_in_config_overrides(string config)
    {
        var cfg = Path.Combine(Dir(), "c.json");
        File.WriteAllText(cfg, config);
        var json = Path.Combine(Dir(), "r.json");

        Run("--config", cfg, "--json", json, CleanProject());

        Assert.True(ConfigOverrides(json), $"configOverrides stayed false for {config}");
    }

    [Fact] // 什麼都沒設：照舊是 false（不然上面那條全綠也說明不了什麼）
    public void A_run_with_no_settings_has_no_config_overrides()
    {
        var json = Path.Combine(Dir(), "r.json");
        Run("--json", json, CleanProject());
        Assert.False(ConfigOverrides(json));
    }

    [Fact] // 被掃的樹裡的設定檔寫 dialect，fail 級的 dangling-static 就不見了 —— 這件事一定要講出來
    public void A_dialect_in_the_scanned_trees_config_is_announced()
    {
        var plain = WpfAppUsingAWinUiKey();
        var (exitPlain, _, _) = Run(plain);
        Assert.Equal(1, exitPlain);   // 前提：沒有設定檔時它真的擋

        var withCfg = WpfAppUsingAWinUiKey();
        File.WriteAllText(Path.Combine(withCfg, "xamlkeys.config.json"), """{ "dialect": "winui" }""");
        var json = Path.Combine(Dir(), "r.json");
        var (exit, _, err) = Run("--json", json, withCfg);

        Assert.Equal(0, exit);   // 設定檔真的改了判定（這就是為什麼一定要講）
        Assert.Contains("found in the scanned tree", err);
        Assert.True(ConfigOverrides(json));
    }

    [Theory] // 那句 note 講的是**設定檔**。使用者自己下的旗標不是設定檔改的，不能算到它頭上
    [InlineData("--exclude", "zzz")]
    [InlineData("--min-coverage", "0")]
    [InlineData("--fail-on", "warn")]
    [InlineData("--dialect", "winui")]
    [InlineData("--include-tests", null)]
    public void A_flag_of_the_users_own_is_not_blamed_on_the_trees_config(string flag, string? value)
    {
        var root = CleanProject();
        File.WriteAllText(Path.Combine(root, "xamlkeys.config.json"), "{}");

        string[] args = value is null ? [flag, root] : [flag, value, root];
        var (_, _, err) = Run(args);

        Assert.DoesNotContain("found in the scanned tree", err);
    }

    [Fact] // 空的 entries 是合法的 baseline：一條都不壓
    public void An_empty_baseline_suppresses_nothing()
    {
        var bl = Path.Combine(Dir(), "b.json");
        File.WriteAllText(bl, """{ "keyVersion": 1, "entries": [] }""");

        var (exit, _, _) = Run("--min-coverage", "0", "--baseline", bl, TestPaths.Demo);
        Assert.Equal(1, exit);
    }

    // entries 缺了、不是陣列、或裡面有不是字串的東西：exit 2，跟設定檔的型別錯誤同一條規矩
    // （「打錯字的設定靜默失效」）。以前這裡默默當成空的 baseline —— 一條都不壓、exit 1，
    // 看起來像「已收編的債全部重新變紅」，使用者要猜是哪裡壞了。2026-12-24 稽核之後定成 exit 2。
    // ⚠ 這條也守「不能變成全部壓掉」：exit 2 本來就不是 0。
    [Theory]
    [InlineData("""{ "keyVersion": 1 }""")]
    [InlineData("""{ "keyVersion": 1, "entries": "everything" }""")]
    [InlineData("""{ "keyVersion": 1, "entries": [1] }""")]
    [InlineData("""{ "keyVersion": 1, "entries": [null] }""")]
    [InlineData("""[]""")]
    [InlineData("""1""")]
    public void A_malformed_baseline_is_an_input_error(string baseline)
    {
        var bl = Path.Combine(Dir(), "b.json");
        File.WriteAllText(bl, baseline);

        var (exit, _, err) = Run("--min-coverage", "0", "--baseline", bl, TestPaths.Demo);
        Assert.Equal(2, exit);
        Assert.Contains("baseline", err);
        Assert.DoesNotContain("Unhandled exception", err);
    }

    // externalDictionaries 的路徑是網路或裝置路徑 → exit 2（2026-12-24，四件套同一條規則）。設定檔可以是被掃的 PR 帶來的。
    // 開頭是分隔符、第二個字是分隔符或 ?：只看「開頭兩個分隔符」的話 \??\UNC\… 會漏掉。
    // 組合後的完整路徑另外由 SourceResolver 的掃描根白名單擋（HostileInputTests）。
    [Theory]
    [InlineData(@"\\evil-host\share")]
    [InlineData(@"//evil-host/share")]
    [InlineData(@"\\?\UNC\evil-host\share")]
    [InlineData(@"\??\UNC\evil-host\share")]
    [InlineData(@"\\.\UNC\evil-host\share")]
    [InlineData(@"\\.\pipe\x")]
    public void A_network_or_device_path_in_external_dictionaries_is_exit_two(string hostile)
    {
        var dir = Dir();
        File.WriteAllText(Path.Combine(dir, "App.xaml"), "<Application xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" />");
        File.WriteAllText(Path.Combine(dir, "xamlkeys.config.json"),
            System.Text.Json.JsonSerializer.Serialize(new { externalDictionaries = new[] { new { assembly = "Vendor", path = hostile } } }));

        var (exit, _, err) = Run("--min-coverage", "0", dir);

        Assert.Equal(2, exit);
        Assert.Contains("network or device path", err);
    }

    [Theory] // 合法的寫法照收：相對路徑（含 ./ 與 ../ 開頭）、磁碟代號開頭的絕對路徑（之後由掃描根白名單決定用不用）
    [InlineData("vendor/Themes", false)]
    [InlineData("./vendor", false)]
    [InlineData("../vendor", false)]
    [InlineData(@"C:\vendor", false)]
    [InlineData("/opt/vendor", false)]
    [InlineData(@"\vendor", false)]
    [InlineData(@"\\h\s", true)]
    [InlineData("//h/s", true)]
    [InlineData(@"\??\UNC\h\s", true)]
    [InlineData(@"/?/x", true)]
    public void Only_network_and_device_shapes_are_refused(string path, bool refused) =>
        Assert.Equal(refused, XamlKeys.Core.Config.LooksLikeNetworkOrDevicePath(path));

    // 設定檔的值型別錯：以前是未處理的 InvalidOperationException（Windows 上退出碼 -532462766），
    // 不在 0–3 之內。自動撿到的設定檔來自被掃的 PR，所以 PR 作者可以讓工具崩潰、不出任何報告。
    [Theory]
    [InlineData("""{ "severities": { "unused": 1 } }""")]
    [InlineData("""{ "severities": { "unused": null } }""")]
    [InlineData("""{ "externalDictionaries": [1] }""")]
    [InlineData("""{ "externalDictionaries": ["x"] }""")]
    [InlineData("""{ "externalDictionaries": [{ "assembly": 5, "path": "a" }] }""")]
    [InlineData("""{ "externalDictionaries": [{ "assembly": "A", "path": [] }] }""")]
    [InlineData("""{ "themeFiles": { "dark": 1 } }""")]
    [InlineData("""{ "themeFiles": { "dusk": ["x"] } }""")]
    public void A_wrongly_typed_config_is_exit_two_not_a_crash(string config)
    {
        var cfg = Path.Combine(Dir(), "c.json");
        File.WriteAllText(cfg, config);

        var (exit, _, err) = Run("--config", cfg, TestPaths.Demo);
        Assert.Equal(2, exit);
        Assert.DoesNotContain("Unhandled exception", err);

        // 同一份放進被掃的樹裡（自動撿到的那條路）
        var root = CleanProject();
        File.WriteAllText(Path.Combine(root, "xamlkeys.config.json"), config);
        var (exitAuto, _, errAuto) = Run(root);
        Assert.Equal(2, exitAuto);
        Assert.DoesNotContain("Unhandled exception", errAuto);
    }

    [Fact] // --config 指到資料夾：讀檔丟的是 UnauthorizedAccessException，以前沒人接
    public void A_config_path_that_is_a_folder_is_exit_two_not_a_crash()
    {
        var folder = Dir();

        var (exit, _, err) = Run("--config", folder, TestPaths.Demo);
        Assert.Equal(2, exit);
        Assert.Contains("cannot read config", err);
        Assert.DoesNotContain("Unhandled exception", err);

        // --rules 那條路也讀設定檔
        var (rulesExit, _, rulesErr) = Run("--rules", "--config", folder);
        Assert.Equal(2, rulesExit);
        Assert.Contains("cannot read config", rulesErr);
    }

    [Fact] // --baseline 指到資料夾
    public void A_baseline_path_that_is_a_folder_is_exit_two()
    {
        var (exit, _, err) = Run("--min-coverage", "0", "--baseline", Dir(), TestPaths.Demo);
        Assert.Equal(2, exit);
        Assert.DoesNotContain("Unhandled exception", err);
    }

    [Fact] // baseline 的 keyVersion 對不上（含整個缺）是 exit 2，並且叫人重產
    public void A_baseline_without_a_key_version_is_rejected()
    {
        var bl = Path.Combine(Dir(), "b.json");
        File.WriteAllText(bl, """{ "entries": [] }""");

        var (exit, _, err) = Run("--min-coverage", "0", "--baseline", bl, TestPaths.Demo);
        Assert.Equal(2, exit);
        Assert.Contains("keyVersion 0", err);
        Assert.Contains("--write-baseline", err);
    }

    // ── 中文與 emoji 的鍵名 ──────────────────────────────────────────────────

    /// <summary>同一本獨立字典裡重複定義一個中文＋emoji（含代理對）的鍵 —— fail 級的 duplicate-key。</summary>
    private string DuplicateNonAsciiKey() => Tree(new()
    {
        ["App.csproj"] = AppProj,
        ["App.xaml"] = $"<Application {Ns}><Application.Resources><ResourceDictionary>" +
                       "<ResourceDictionary.MergedDictionaries><ResourceDictionary Source=\"Theme.xaml\" />" +
                       "</ResourceDictionary.MergedDictionaries></ResourceDictionary>" +
                       "</Application.Resources></Application>",
        ["Theme.xaml"] = $"<ResourceDictionary {Ns}>" +
                         "<SolidColorBrush x:Key=\"標題🔑\" Color=\"#000\" />" +
                         "<SolidColorBrush x:Key=\"標題🔑\" Color=\"#111\" />" +
                         "</ResourceDictionary>",
        ["Main.xaml"] = $"<Window {Ns}><Grid Background=\"{{StaticResource 標題🔑}}\" /></Window>",
    });

    [Fact] // baseline 會把非 ASCII 跳脫成 \uXXXX（含代理對）。讀回來對不上的話，收編過的債每次都重新變紅
    public void A_non_ascii_key_survives_a_baseline_round_trip()
    {
        var root = DuplicateNonAsciiKey();
        var json = Path.Combine(Dir(), "r.json");
        var bl = Path.Combine(Dir(), "b.json");

        var (before, _, _) = Run("--json", json, root);
        Assert.Equal(1, before);
        Assert.Contains("\\uD83D\\uDD11", File.ReadAllText(json), StringComparison.OrdinalIgnoreCase); // JSON 照舊 ASCII

        Assert.Equal(0, Run("--write-baseline", bl, root).Exit);
        Assert.True(File.ReadAllBytes(bl).All(b => b < 0x80), "the baseline file should be ASCII");

        var (after, stdout, _) = Run("--baseline", bl, "--stale", root);
        Assert.Equal(0, after);
        Assert.Contains("every baseline entry still occurs", stdout);
    }
}
