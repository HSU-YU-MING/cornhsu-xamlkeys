using System.Diagnostics;
using System.Text;
using XamlKeys.Core;

namespace XamlKeys.Tests;

/// <summary>
/// 2026-12-26 攻擊面分析（CLAUDE-SECURITY-20261226-075047）的七條：F101（「Did you mean」的平方）、
/// F201／F202／F304（操作者指名的輸入檔與掃描根經過連結）、F301（externalDictionaries 指到不會被掃的資料夾）、
/// F302（設定檔的空白 exclude）、F303（--only 指著一個乾淨的檔）。
/// </summary>
/// <remarks>
/// 連結的測試照 <see cref="SecurityScanHostileTests"/> 的做法：目錄接合點在 Windows 上不需要權限，所以本機也跑得到；
/// 建不了連結的機器就直接結束，不假裝驗過。
/// </remarks>
public class AttackSurfaceTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("xamlkeys-surface");
    private readonly DirectoryInfo _outside = Directory.CreateTempSubdirectory("xamlkeys-surface-outside");

    public void Dispose()
    {
        // 先拿掉連結本身（不碰它指到的地方），再刪資料夾
        foreach (var root in new[] { _dir, _outside })
            foreach (var e in root.EnumerateFileSystemInfos("*", SearchOption.AllDirectories).ToList())
                if (e.LinkTarget is not null || (e.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    if (e is DirectoryInfo di) di.Delete(); else e.Delete();
                }
        _dir.Delete(true);
        _outside.Delete(true);
    }

    private const string Ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                              "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";

    /// <summary>一本定義了鍵、也用到它的畫面：結果可信，exit 0。</summary>
    private const string Healthy = "<Window " + Ns + "><Window.Resources><SolidColorBrush x:Key=\"Accent\" Color=\"Red\" /></Window.Resources>" +
                                   "<Border Background=\"{StaticResource Accent}\" /></Window>";

    /// <summary>同上，再多一筆 fail 級的懸空引用：沒有 baseline 是 exit 1，baseline 收了它就是 exit 0。</summary>
    private const string OneDangling = "<Window " + Ns + "><Window.Resources><SolidColorBrush x:Key=\"Accent\" Color=\"Red\" /></Window.Resources>" +
                                       "<StackPanel><Border Background=\"{StaticResource Accent}\" /><Border Background=\"{StaticResource Nowhere}\" /></StackPanel></Window>";

    private const string WinExe = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup></Project>";

    private static void Put(string dir, string rel, string content)
    {
        var path = Path.Combine(dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string Project(string dir, string xaml = Healthy)
    {
        Put(dir, "Main.xaml", xaml);
        Put(dir, "App.csproj", WinExe);
        return dir;
    }

    private static bool TryDirLink(string link, string target)
    {
        try { Directory.CreateSymbolicLink(link, target); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (!OperatingSystem.IsWindows()) return false;
        var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
        p!.WaitForExit();
        return p.ExitCode == 0 && Directory.Exists(link);
    }

    private static (int Exit, string Out, string Err) Cli(params string[] args) => CliIn(null, args);

    private static (int Exit, string Out, string Err) CliIn(string? workingDirectory, params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory ?? "",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["DO_NOT_TRACK"] = "1";
        psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        psi.ArgumentList.Add(TestPaths.CliDll);
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, stdout.Result, stderr);
    }

    private string Elsewhere() => Directory.CreateDirectory(Path.Combine(_outside.FullName, "cwd")).FullName;

    // ── F201：--baseline ────────────────────────────────────────────────────

    [Fact]
    public void F201_a_baseline_behind_a_link_inside_the_scan_root_is_refused()
    {
        // PR 把進版控的 baseline（或它所在的資料夾）換成連結：修正前照樣跟過去讀（exit 0 或印出目標檔的 JSON 錯誤）。
        Project(_dir.FullName);
        var real = Directory.CreateDirectory(Path.Combine(_outside.FullName, "real"));
        File.WriteAllText(Path.Combine(real.FullName, "b.json"), "not json at all");
        if (!TryDirLink(Path.Combine(_dir.FullName, "ci"), real.FullName)) return;

        var (exit, _, err) = CliIn(Elsewhere(), _dir.FullName, "--baseline", Path.Combine(_dir.FullName, "ci", "b.json"));

        Assert.Equal(2, exit);
        Assert.Contains("(--baseline)", err);
        Assert.Contains("inside the scanned folder and goes through a symbolic link or junction", err);
        Assert.DoesNotContain("not valid JSON", err);   // 連過去的檔一個字都沒讀
    }

    [Fact]
    public void F201_a_baseline_behind_a_link_inside_the_working_directory_is_refused()
    {
        // CI 的形狀：目前目錄是 checkout，掃的是 src/，baseline 在 checkout 根的 ci/ —— 不在掃描根底下也要查。
        Project(Path.Combine(_dir.FullName, "src"));
        var real = Directory.CreateDirectory(Path.Combine(_outside.FullName, "real"));
        File.WriteAllText(Path.Combine(real.FullName, "b.json"), "not json at all");
        if (!TryDirLink(Path.Combine(_dir.FullName, "ci"), real.FullName)) return;

        var (exit, _, err) = CliIn(_dir.FullName, "src", "--baseline", Path.Combine("ci", "b.json"));

        Assert.Equal(2, exit);
        Assert.Contains("inside the working directory and goes through a symbolic link or junction", err);
    }

    [Fact]
    public void F201_a_baseline_reached_through_a_link_outside_is_read_as_before()
    {
        // 放在機器別處、經過連結的 baseline 是使用者自己的安排：照舊讀（維護者的決定）。
        // baseline 收了那一筆 fail 級的懸空 → exit 0，證明它真的被讀了。
        Project(_dir.FullName, OneDangling);
        var real = Directory.CreateDirectory(Path.Combine(_outside.FullName, "real"));
        var cwd = Elsewhere();
        Assert.Equal(0, CliIn(cwd, _dir.FullName, "--write-baseline", Path.Combine(real.FullName, "b.json")).Exit);
        var via = Path.Combine(_outside.FullName, "via");
        if (!TryDirLink(via, real.FullName)) return;

        var (exit, _, err) = CliIn(cwd, _dir.FullName, "--baseline", Path.Combine(via, "b.json"));

        Assert.True(exit == 0, err);
        Assert.Equal(1, CliIn(cwd, _dir.FullName).Exit);   // 對照：沒有 baseline 是 exit 1
    }

    [Fact]
    public void F201_a_plain_baseline_inside_the_scan_root_is_read_as_before()
    {
        Project(_dir.FullName, OneDangling);
        var b = Path.Combine(_dir.FullName, "ci", "b.json");
        Directory.CreateDirectory(Path.GetDirectoryName(b)!);
        Assert.Equal(0, Cli(_dir.FullName, "--write-baseline", b).Exit);

        var (exit, _, err) = Cli(_dir.FullName, "--baseline", b);

        Assert.True(exit == 0, err);
    }

    // ── F202：--screen、--expect-fingerprint、--expectations ────────────────

    private static readonly string DemoScreens = Path.Combine(TestPaths.RepoRoot, "samples", "demo-screens");

    /// <summary>示範紀錄的四個檔複製到 <paramref name="dir"/>。</summary>
    private static void CopyScreens(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (var f in Directory.EnumerateFiles(DemoScreens, "*.json"))
            File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
    }

    [Theory]
    [InlineData("--screen")]
    [InlineData("--expect-fingerprint")]
    [InlineData("--expectations")]
    public void F202_a_screen_input_behind_a_link_inside_the_scan_root_is_refused(string flag)
    {
        // 情境清單本來就該進版控；被稽核的分支把它（或紀錄、指紋）換成連結，修正前 File.OpenRead 照樣跟過去。
        Project(_dir.FullName);
        CopyScreens(Path.Combine(_dir.FullName, "rec"));
        var real = Path.Combine(_outside.FullName, "real");
        CopyScreens(real);
        if (!TryDirLink(Path.Combine(_dir.FullName, "linked"), real)) return;
        string P(string f, string name) => Path.Combine(_dir.FullName, f == flag ? "linked" : "rec", name);

        var (exit, _, err) = CliIn(Elsewhere(), _dir.FullName,
            "--screen", P("--screen", "main-window-light.json"),
            "--expect-fingerprint", P("--expect-fingerprint", "expected-fingerprint.json"),
            "--expectations", P("--expectations", "expectations.json"));

        Assert.Equal(2, exit);
        Assert.Contains($"({flag})", err);
        Assert.Contains("goes through a symbolic link or junction", err);
        Assert.DoesNotContain("cannot read screen data", err);   // 一個檔都沒打開
    }

    [Fact]
    public void F202_screen_inputs_reached_through_a_link_outside_are_read_as_before()
    {
        // 紀錄放在別處（另一個有權限的 job 產的），經過連結 —— 照舊讀，結果跟示範一樣（exit 1：示範刻意含一筆真的查找失敗）。
        var real = Path.Combine(_outside.FullName, "real");
        CopyScreens(real);
        var via = Path.Combine(_outside.FullName, "via");
        if (!TryDirLink(via, real)) return;

        var (exit, _, err) = CliIn(Elsewhere(), TestPaths.Demo,
            "--screen", Path.Combine(via, "main-window-light.json"),
            "--screen", Path.Combine(via, "main-window-dark.json"),
            "--expect-fingerprint", Path.Combine(via, "expected-fingerprint.json"),
            "--expectations", Path.Combine(via, "expectations.json"));

        Assert.True(exit == 1, err);
        Assert.DoesNotContain("symbolic link", err);
    }

    // ── F304：掃描根 ────────────────────────────────────────────────────────

    [Fact]
    public void F304_a_scan_root_that_is_a_link_inside_the_working_directory_is_refused_even_with_no_report()
    {
        // Action 的 `root: src/MyApp`：PR 把 src/MyApp 換成指到 runner 別處的連結。修正前照樣列舉進去（exit 0），
        // 那裡的鍵名與路徑就進了註記與報告 —— 只有在報告要寫進根底下時才查根，而 Action 從不那樣寫。
        var real = Project(Path.Combine(_outside.FullName, "real-src"));
        if (!TryDirLink(Path.Combine(_dir.FullName, "src"), real)) return;

        var (exit, _, err) = CliIn(_dir.FullName, "src");

        Assert.Equal(2, exit);
        Assert.Contains("cannot scan 'src'", err);
        Assert.Contains("inside the working directory and is, or sits under, a symbolic link or junction", err);
    }

    [Fact]
    public void F304_a_link_above_the_scan_root_inside_the_checkout_is_refused()
    {
        // 目前目錄在 checkout 外面，掃的是 checkout 深處，根的上層（PR 放的 mid/）是連結。checkout 的根由 .git 認出來。
        Directory.CreateDirectory(Path.Combine(_dir.FullName, ".git"));
        var real = Directory.CreateDirectory(Path.Combine(_outside.FullName, "real-mid"));
        Project(Path.Combine(real.FullName, "src"));
        if (!TryDirLink(Path.Combine(_dir.FullName, "mid"), real.FullName)) return;

        var (exit, _, err) = CliIn(Elsewhere(), Path.Combine(_dir.FullName, "mid", "src"));

        Assert.Equal(2, exit);
        Assert.Contains("inside the checkout and is, or sits under, a symbolic link or junction", err);
    }

    [Fact]
    public void F304_a_scan_root_reached_through_a_link_outside_the_working_directory_and_checkout_is_scanned_as_before()
    {
        // 本機掃一個連結過去的資料夾是正常用法：連結不在目前目錄、也不在任何 checkout 裡，照舊。
        var real = Project(Path.Combine(_outside.FullName, "real-src"), OneDangling);
        var via = Path.Combine(_outside.FullName, "via");
        if (!TryDirLink(via, real)) return;

        var (exit, stdout, err) = CliIn(_dir.FullName, via);

        Assert.True(exit == 1, err);
        Assert.Contains("Nowhere", stdout);
    }

    [Fact]
    public void F304_a_plain_scan_root_under_the_working_directory_is_scanned_as_before()
    {
        Project(Path.Combine(_dir.FullName, "src", "App"));

        var (exit, _, err) = CliIn(_dir.FullName, Path.Combine("src", "App"));

        Assert.True(exit == 0, err);
    }

    // ── F301：externalDictionaries 指到不會被掃的資料夾 ─────────────────────

    [Theory]
    [InlineData("ThirdParty/HC/Themes", "ThirdParty", null, false, "matches the exclude fragment 'ThirdParty'")]
    [InlineData("vendor/HC/Themes", null, null, false, null)]
    [InlineData("bin/HC", null, null, false, "'bin' is a folder the scan always skips")]
    [InlineData(".vendor/HC", null, null, false, "starts with a dot")]
    [InlineData("Tests/HC", null, null, false, "'Tests' is a test folder")]
    [InlineData("Tests/HC", null, null, true, null)]
    [InlineData("vendor/HC", null, "dor/H", false, "matches the exclude fragment 'dor/H'")]
    [InlineData("vendor/HC", null, "HC/Gen", false, null)]   // 只排掉那裡的一部分檔：不是整批略過，不擋
    public void F301_the_folder_check_follows_the_enumeration_rules(string folder, string? configExclude, string? flagExclude,
                                                                    bool includeTests, string? reason)
    {
        var cfg = new Config { IncludeTests = includeTests };
        if (configExclude is not null) cfg.Exclude.Add(configExclude);
        if (flagExclude is not null) cfg.Exclude.Add(flagExclude);

        var why = Analyzer.SkippedDirectoryReason(_dir.FullName, Path.Combine(_dir.FullName, folder), cfg);

        if (reason is null) Assert.Null(why);
        else Assert.Contains(reason, why);
    }

    [Fact]
    public void F301_a_folder_outside_the_root_is_not_judged_here()
    {
        // 根外面的目錄由 SourceResolver 那道「只收根底下」擋（照舊不生效），這裡不判，也不碰檔案系統
        Assert.Null(Analyzer.SkippedDirectoryReason(_dir.FullName, _outside.FullName, new Config { Exclude = { "x" } }));
    }

    [Fact]
    public void F301_externalDictionaries_in_an_excluded_folder_is_exit_2()
    {
        // 修正前：設定照收、那裡的字典一本都沒掃到、合併照舊是 external，而原因哪裡都不印。
        Project(_dir.FullName);
        Put(_dir.FullName, "ThirdParty/HandyControl/Themes/Theme.xaml", "<ResourceDictionary " + Ns + " />");
        Put(_dir.FullName, "xamlkeys.config.json",
            """{ "exclude": ["ThirdParty"], "externalDictionaries": [{ "assembly": "HandyControl", "path": "ThirdParty/HandyControl/Themes" }] }""");

        var (exit, _, err) = Cli(_dir.FullName);

        Assert.Equal(2, exit);
        Assert.Contains("externalDictionaries path for 'HandyControl' is never scanned", err);
        Assert.Contains("exclude fragment 'ThirdParty'", err);
    }

    [Fact]
    public void F301_the_command_line_exclude_counts_too()
    {
        Project(_dir.FullName);
        Put(_dir.FullName, "vendor/HC/Theme.xaml", "<ResourceDictionary " + Ns + " />");
        var cfg = Path.Combine(_outside.FullName, "c.json");
        File.WriteAllText(cfg, """{ "externalDictionaries": [{ "assembly": "HC", "path": "vendor/HC" }] }""");

        Assert.Equal(0, Cli(_dir.FullName, "--config", cfg).Exit);   // 對照：沒排除就照常跑

        var (exit, _, err) = Cli(_dir.FullName, "--config", cfg, "--exclude", "vendor");
        Assert.Equal(2, exit);
        Assert.Contains("is never scanned", err);
    }

    // ── F302：設定檔的空白 exclude ──────────────────────────────────────────

    [Theory]
    [InlineData(" ")]
    [InlineData("")]
    [InlineData("\t")]
    public void F302_a_blank_exclude_in_the_config_file_is_refused(string blank)
    {
        var path = Path.Combine(_outside.FullName, "c.json");
        File.WriteAllText(path, $$"""{ "exclude": ["Generated", {{System.Text.Json.JsonSerializer.Serialize(blank)}}] }""");

        var ex = Assert.Throws<ConfigException>(() => Config.Load(path));
        Assert.Contains("exclude entries must be non-empty", ex.Message);
    }

    [Fact]
    public void F302_an_auto_discovered_config_with_a_space_exclude_is_exit_2_not_a_narrower_audit()
    {
        // 修正前："exclude": [" "] 照收，"Views/Main Window.xaml" 整個離開稽核，只印那句籠統的 note。
        Project(_dir.FullName);
        Put(_dir.FullName, "Views/Main Window.xaml",
            "<Window " + Ns + "><Border Background=\"{StaticResource Nowhere}\" /></Window>");
        Put(_dir.FullName, "xamlkeys.config.json", """{ "exclude": [" "] }""");

        var (exit, _, err) = Cli(_dir.FullName);

        Assert.Equal(2, exit);
        Assert.Contains("exclude entries must be non-empty", err);
    }

    // ── F303：--only 指著一個乾淨的檔 ───────────────────────────────────────

    [Fact]
    public void F303_only_naming_a_clean_scanned_file_reports_nothing_and_exits_0()
    {
        // 修正前："--only matched no file"、exit 2 —— 只看有沒有東西報出來，不看有沒有掃到。
        Project(_dir.FullName);
        Put(_dir.FullName, "Views/Clean.xaml", "<UserControl " + Ns + " />");

        var (exit, stdout, err) = Cli(_dir.FullName, "--only", "Views/Clean.xaml");

        Assert.True(exit == 0, err);
        Assert.DoesNotContain("matched no file", err);
        Assert.Contains("only: Views/Clean.xaml", err);
        Assert.DoesNotContain("Clean.xaml:", stdout);
    }

    [Fact]
    public void F303_only_naming_a_folder_that_holds_only_clean_files_exits_0()
    {
        Project(_dir.FullName, OneDangling);   // 懸空的那一筆在 Main.xaml，不在 Views/
        Put(_dir.FullName, "Views/Clean.xaml", "<UserControl " + Ns + " />");

        var (exit, _, err) = Cli(_dir.FullName, "--only", "Views");

        Assert.True(exit == 0, err);
    }

    [Fact]
    public void F303_a_scanned_file_matches_in_KeepOnly_even_with_nothing_reported_in_it()
    {
        Project(_dir.FullName, OneDangling);
        Put(_dir.FullName, "Views/Clean.xaml", "<UserControl " + Ns + " />");
        var r = Analyzer.Run(_dir.FullName, new Config());

        r.KeepOnly(["Views/Clean.xaml", "Views", "Views/Nope.xaml", "Main.xaml"], out var unmatched);

        Assert.Equal(["Views/Nope.xaml"], unmatched);
        Assert.All(r.Findings, f => Assert.Equal("Main.xaml", f.Location.File));
        Assert.NotEmpty(r.Findings);
    }

    [Fact]
    public void F303_a_typo_is_still_exit_2()
    {
        Project(_dir.FullName);

        var (exit, _, err) = Cli(_dir.FullName, "--only", "Views/Nope.xaml");

        Assert.Equal(2, exit);
        Assert.Contains("--only matched no file", err);
    }

    [Fact]
    public void F303_an_excluded_file_is_not_a_match()
    {
        // 「有掃到」才算：排除掉的檔存在於磁碟上，但工具沒看它 —— 報 0 筆會是假通過
        Project(_dir.FullName);
        Put(_dir.FullName, "Generated/G.xaml", "<UserControl " + Ns + " />");

        var (exit, _, err) = Cli(_dir.FullName, "--exclude", "Generated", "--only", "Generated/G.xaml");

        Assert.Equal(2, exit);
        Assert.Contains("--only matched no file", err);
    }

    // ── F101：「Did you mean」的工作量有上限 ───────────────────────────────

    [Fact]
    public void F101_within_the_budget_the_suggestions_are_exactly_what_Suggest_gives()
    {
        string[] candidates = ["PrimaryBrush", "SecondaryBrush", "InverseBoolToVisibilityConverter", "Abc", "{x:Static A.B}"];
        string[] keys = ["PrimaryBrsuh", "InverseBoolToVis", "Unrelated", "Ab"];
        var budget = new NearMissBudget(long.MaxValue);

        var all = NearMiss.SuggestAll(keys, candidates, budget);

        foreach (var k in keys) Assert.Equal(NearMiss.Suggest(k, candidates), all[k]);
        Assert.Equal("PrimaryBrush", all["PrimaryBrsuh"]);
        Assert.Equal(0, budget.Skipped);
        // 估的是「每個候選 1 + 鍵長」，不到 4 個字的鍵不算
        Assert.Equal(candidates.Length * (13L + 17 + 10), budget.Spent);
    }

    [Fact]
    public void F101_over_the_budget_the_whole_batch_goes_without_and_is_counted()
    {
        string[] candidates = ["PrimaryBrush", "SecondaryBrush"];
        string[] keys = ["PrimaryBrsuh", "SecondaryBrsuh", "Ab"];
        var budget = new NearMissBudget(2 * (13 + 15) - 1);   // 差一個單位

        var all = NearMiss.SuggestAll(keys, candidates, budget);

        Assert.Empty(all);
        Assert.Equal(2, budget.Skipped);   // "Ab" 本來就不會有建議，不算
        Assert.Equal(0, budget.Spent);
    }

    [Fact]
    public void F101_the_analysis_shares_one_budget_and_only_the_hint_changes()
    {
        // 懸空的 PrimaryBrsuh 平常會得到「Did you mean 'PrimaryBrush'?」，沒人用的 PrimaryBrush 會得到「renamed?」。
        Project(_dir.FullName, "<Window " + Ns + "><Window.Resources><SolidColorBrush x:Key=\"PrimaryBrush\" Color=\"Red\" />" +
                               "<SolidColorBrush x:Key=\"Accent\" Color=\"Red\" /></Window.Resources>" +
                               "<StackPanel><Border Background=\"{StaticResource Accent}\" />" +
                               "<Border Background=\"{StaticResource PrimaryBrsuh}\" /></StackPanel></Window>");

        var normal = Analyzer.Run(_dir.FullName, new Config());
        var starved = Analyzer.Run(_dir.FullName, new Config(), collectReferences: false, nearMissBudget: 0);

        Assert.Contains(normal.Findings, f => f.Message.Contains("Did you mean 'PrimaryBrush'?"));
        Assert.Contains(normal.Findings, f => f.Message.Contains("A similarly named key 'PrimaryBrsuh' is referenced"));
        Assert.Equal(0, normal.NearMissHintsSkipped);

        Assert.DoesNotContain(starved.Findings, f => f.Message.Contains("Did you mean") || f.Message.Contains("similarly named"));
        Assert.Equal(2, starved.NearMissHintsSkipped);
        // 只少了那半句：同樣的 finding、同樣的等級
        Assert.Equal(normal.Findings.Select(f => (f.Kind, f.Severity, f.Key, f.Location.ToString())),
                     starved.Findings.Select(f => (f.Kind, f.Severity, f.Key, f.Location.ToString())));

        var console = new StringWriter();
        Report.WriteConsole(console, starved, showInfo: true, Lang.En);
        Assert.Contains("note: 2 dangling or unused key(s) got no 'did you mean' suggestion", console.ToString());
    }

    [Fact]
    public void F101_one_crafted_file_does_not_make_the_default_run_quadratic()
    {
        // 攻擊的形狀：一個檔定義 N 個沒人用的鍵、引用 N 個不存在的鍵 —— 修正前是 2 × N² 次比對（N = 7,000 時約一億對）。
        // 不計時：用預設預算跑，斷言兩處都整批跳過（工作量是 0，不是 N²）。修正前沒有預算，這兩處照算 —— 拿掉預算那一行
        // （SuggestAll 的 `if (cost > budget.Remaining)`）這條就紅（NearMissHintsSkipped 是 0），而且要跑上好一陣子。
        const int n = 7_000;   // 鍵長 40：N × N × 41 ≈ 2.01e9，剛好超過 DefaultBudget（2e9）
        var sb = new StringBuilder("<Window " + Ns + "><Window.Resources>");
        for (var i = 0; i < n; i++) sb.Append($"<SolidColorBrush x:Key=\"Defined{new string('d', 27)}{i:D6}\" Color=\"Red\" />");
        sb.Append("</Window.Resources><StackPanel>");
        for (var i = 0; i < n; i++) sb.Append($"<Border Background=\"{{StaticResource Missing{new string('m', 27)}{i:D6}}}\" />");
        sb.Append("</StackPanel></Window>");
        Project(_dir.FullName, sb.ToString());

        var r = Analyzer.Run(_dir.FullName, new Config());

        Assert.Equal(n, r.Count(FindingKind.DanglingStatic));
        Assert.Equal(n, r.Count(FindingKind.Unused));
        Assert.Equal(2 * n, r.NearMissHintsSkipped);
    }

    [Fact] // 提交後的安全審查：短鍵對很長的候選，每一對的工作量要跟著鍵走，不是跟著候選走（SuggestAll 的預算是這樣估的）。
           // 不計時：數這一步配置了多少記憶體。修正前 Substring 先把候選的相異部分整段複製（一百萬字 = 2 MB）才被拒絕
    public void A_short_key_against_a_huge_candidate_does_not_copy_the_candidate()
    {
        // 共同前綴 "Pr" 讓相異部分從第 2 個字開始：從 0 開始取整串的話 Substring 回原字串、不複製，這條就測不到東西
        var huge = "Pr" + new string('x', 1_000_000);
        Assert.Null(NearMiss.Suggest("Primary1", [huge]));   // 先跑一次，JIT 的配置不算進去
        var before = GC.GetAllocatedBytesForCurrentThread();
        var hint = NearMiss.Suggest("Primary1", [huge, huge, huge]);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Null(hint);
        Assert.True(allocated < 64 * 1024, $"allocated {allocated} bytes for three candidates");
    }

}
