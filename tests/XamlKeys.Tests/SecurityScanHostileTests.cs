using System.Diagnostics;
using System.Text;
using XamlKeys.Core;

namespace XamlKeys.Tests;

/// <summary>
/// 2026-12-25 資安掃描（CLAUDE-SECURITY-20261224-075550）抓到的連結、當掉、編碼那幾條。成長的那幾條在 <see cref="SecurityScanGrowthTests"/>。
/// </summary>
/// <remarks>
/// 連結的測試照 <see cref="HostileInputTests"/> 的做法：建不了連結的機器（Windows 沒開開發人員模式時建不了**檔案**符號連結）
/// 就直接結束，不假裝驗過 —— 那幾條在 CI 的 Linux job 上才真的跑得到。
/// </remarks>
public class SecurityScanHostileTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("xamlkeys-scan");
    private readonly DirectoryInfo _outside = Directory.CreateTempSubdirectory("xamlkeys-outside");

    public void Dispose()
    {
        // 先拿掉連結本身（不碰它指到的地方），再刪資料夾
        foreach (var e in _dir.EnumerateFileSystemInfos("*", SearchOption.AllDirectories).ToList())
            if (e.LinkTarget is not null || (e.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                if (e is DirectoryInfo di) di.Delete(); else e.Delete();
            }
        _dir.Delete(true);
        _outside.Delete(true);
    }

    private const string Ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                              "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";

    /// <summary>一本定義了鍵、也用到它的畫面：結果可信（不是 exit 3），報告照寫。</summary>
    private const string Healthy = "<Window " + Ns + "><Window.Resources><SolidColorBrush x:Key=\"Accent\" Color=\"Red\" /></Window.Resources>" +
                                   "<Border Background=\"{StaticResource Accent}\" /></Window>";

    private const string WinExe = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup></Project>";

    private string Put(string rel, string content)
    {
        var path = Path.Combine(_dir.FullName, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private AnalysisResult Analyze(string csproj = WinExe)
    {
        Put("App.csproj", csproj);
        return Analyzer.Run(_dir.FullName, new Config());
    }

    private static bool TryFileLink(string link, string target)
    {
        try { File.CreateSymbolicLink(link, target); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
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

    // ── 共用的那道檢查 ──────────────────────────────────────────────────────

    [Fact]
    public void The_shared_link_gate_refuses_a_link_anywhere_below_the_root()
    {
        var root = Path.Combine(_dir.FullName, "r");
        var sep = Path.DirectorySeparatorChar;
        var asked = new List<string>();
        bool LinkAt(string p) { asked.Add(p); return p.EndsWith($"{sep}Views", StringComparison.Ordinal); }

        Assert.True(SourceResolver.IsPlainPathUnder(root, $"{root}{sep}A{sep}B.xaml.cs", LinkAt));
        Assert.False(SourceResolver.IsPlainPathUnder(root, $"{root}{sep}Views{sep}B.xaml.cs", LinkAt));
        // 根外面、根之後有冒號（替代資料流）：連屬性都不讀
        asked.Clear();
        Assert.False(SourceResolver.IsPlainPathUnder(root, $"{_outside.FullName}{sep}x.cs", LinkAt));
        Assert.False(SourceResolver.IsPlainPathUnder(root, $"{root}{sep}x.cs:stream", LinkAt));
        Assert.Empty(asked);
    }

    // ── F2：code-behind 的候選 ──────────────────────────────────────────────

    [Fact]
    public void F2_a_code_behind_that_is_a_link_out_of_the_root_is_never_read()
    {
        // x:Name 給的鍵只有在 code-behind 提到那個名字時才不算沒人用。code-behind 是連到根外面的檔時，
        // 那個檔裡寫了什麼都不能算數 —— 修正前會讀進來，鍵就被它救回去。
        var target = Path.Combine(_outside.FullName, "Secret.cs");
        File.WriteAllText(target, "class Main { void M() { var t = OrphanTip; } }");
        Put("Main.xaml", $"<Window {Ns} x:Class=\"App.Main\"><Window.Resources><ToolTip x:Key=\"OrphanTip\" x:Name=\"OrphanTip\" /></Window.Resources></Window>");
        if (!TryFileLink(Path.Combine(_dir.FullName, "Main.xaml.cs"), target)) return;   // 這台機器建不了檔案連結

        var r = Analyze();

        Assert.Contains(r.Findings, f => f.Kind == FindingKind.Unused && f.Key == "OrphanTip");
    }

    // ── F13：Directory.Build.props ──────────────────────────────────────────

    [Fact]
    public void F13_a_Directory_Build_props_that_is_a_link_is_skipped()
    {
        // 連結指到的檔說「這是 WinUI」；跟著連結走的話專案會被當成 WinUI（合併優先序整個反過來）。
        var target = Path.Combine(_outside.FullName, "Directory.Build.props");
        File.WriteAllText(target, "<Project><PropertyGroup><UseWinUI>true</UseWinUI></PropertyGroup></Project>");
        Put("Main.xaml", $"<Window {Ns} />");
        if (!TryFileLink(Path.Combine(_dir.FullName, "Directory.Build.props"), target)) return;

        Put("App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup></Project>");
        var projects = new ProjectIndex(_dir.FullName, [Path.Combine(_dir.FullName, "App.csproj")], [Path.Combine(_dir.FullName, "Main.xaml")]);

        Assert.False(projects.IsInWinUi(Path.Combine(_dir.FullName, "Main.xaml")));
    }

    [Fact]
    public void F13_a_plain_Directory_Build_props_still_counts()
    {
        Put("Directory.Build.props", "<Project><PropertyGroup><UseWinUI>true</UseWinUI></PropertyGroup></Project>");
        Put("Main.xaml", $"<Window {Ns} />");
        Put("App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup></Project>");
        var projects = new ProjectIndex(_dir.FullName, [Path.Combine(_dir.FullName, "App.csproj")], [Path.Combine(_dir.FullName, "Main.xaml")]);

        Assert.True(projects.IsInWinUi(Path.Combine(_dir.FullName, "Main.xaml")));
    }

    // ── F31：自動撿到的設定檔 ───────────────────────────────────────────────

    [Fact]
    public void F31_an_auto_discovered_config_that_is_a_link_is_refused_with_exit_2()
    {
        // 目錄接合點在 Windows 上不需要權限，所以這條在本機也跑得到：名字叫 xamlkeys.config.json 的連結
        Put("Main.xaml", $"<Window {Ns} />");
        Put("App.csproj", WinExe);
        if (!TryDirLink(Path.Combine(_dir.FullName, Config.DefaultFileName), _outside.FullName)) return;

        var (exit, _, err) = Cli(_dir.FullName);

        Assert.Equal(2, exit);
        Assert.Contains("symbolic link or junction", err);
        Assert.Contains("--config", err);
    }

    [Fact]
    public void F31_an_auto_discovered_config_file_link_is_refused_with_exit_2()
    {
        var target = Path.Combine(_outside.FullName, "real.json");
        File.WriteAllText(target, "{ \"failOn\": \"warn\" }");
        Put("Main.xaml", $"<Window {Ns} />");
        Put("App.csproj", WinExe);
        if (!TryFileLink(Path.Combine(_dir.FullName, Config.DefaultFileName), target)) return;

        var (exit, _, err) = Cli(_dir.FullName);

        Assert.Equal(2, exit);
        Assert.Contains("symbolic link or junction", err);
    }

    [Fact]
    public void F31_a_plain_auto_discovered_config_is_still_read()
    {
        Put("Main.xaml", $"<Window {Ns} />");
        Put("App.csproj", WinExe);
        Put(Config.DefaultFileName, "{ \"failOn\": \"nope\" }");   // 讀得到才會因為值不對而 exit 2

        var (exit, _, err) = Cli(_dir.FullName);

        Assert.Equal(2, exit);
        Assert.DoesNotContain("symbolic link", err);
    }

    // ── F4：報告寫到連結上 ──────────────────────────────────────────────────

    [Fact]
    public void F4_a_report_path_that_is_a_link_is_refused_and_its_target_is_untouched()
    {
        var target = Path.Combine(_outside.FullName, "victim.txt");
        File.WriteAllText(target, "keep me");
        Put("Main.xaml", $"<Window {Ns} />");
        Put("App.csproj", WinExe);
        var link = Path.Combine(_dir.FullName, "xamlkeys.sarif");
        if (!TryFileLink(link, target)) return;

        var (exit, _, err) = Cli(_dir.FullName, "--sarif", link);

        Assert.Equal(2, exit);
        Assert.Contains("symbolic link or junction", err);
        Assert.Equal("keep me", File.ReadAllText(target));
    }

    [Fact]
    public void F4_a_dangling_link_does_not_create_a_file_elsewhere()
    {
        var target = Path.Combine(_outside.FullName, "created-by-the-tool.json");
        Put("Main.xaml", $"<Window {Ns} />");
        Put("App.csproj", WinExe);
        var link = Path.Combine(_dir.FullName, "out.json");
        if (!TryFileLink(link, target)) return;

        var (exit, _, _) = Cli(_dir.FullName, "--json", link);

        Assert.Equal(2, exit);
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void F4_a_folder_under_the_scan_root_that_is_a_link_is_refused_and_nothing_lands_behind_it()
    {
        // 自動安全審查（PR #44）：只查最後一段的話，PR 把 checkout 裡的 reports/ 換成接合點，
        // `--sarif reports/x.sarif` 就寫到接合點指的地方。目錄接合點在 Windows 上不需要權限，所以本機也跑得到。
        Put("Main.xaml", $"<Window {Ns} />");
        Put("App.csproj", WinExe);
        if (!TryDirLink(Path.Combine(_dir.FullName, "reports"), _outside.FullName)) return;
        var output = Path.Combine(_dir.FullName, "reports", "xamlkeys.sarif");

        var (exit, _, err) = Cli(_dir.FullName, "--sarif", output);

        Assert.Equal(2, exit);
        Assert.Contains("symbolic link or junction", err);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_outside.FullName));
    }

    [Fact]
    public void F4_a_linked_folder_outside_the_scan_root_is_still_written_through()
    {
        // 根外面的資料夾是使用者自己指定的（macOS 的 /tmp 本身就是連結）：只查最後一段，照寫。
        Put("Main.xaml", Healthy);
        Put("App.csproj", WinExe);
        var linkedFolder = Path.Combine(_outside.FullName, "via-link");
        var real = Directory.CreateDirectory(Path.Combine(_outside.FullName, "real"));
        if (!TryDirLink(linkedFolder, real.FullName)) return;
        try
        {
            var (exit, _, err) = Cli(_dir.FullName, "--json", Path.Combine(linkedFolder, "r.json"));

            Assert.Equal(0, exit);
            Assert.True(File.Exists(Path.Combine(real.FullName, "r.json")), err);
        }
        finally { Directory.Delete(linkedFolder); }   // 拿掉連結本身，不碰它指到的地方
    }

    [Fact]
    public void F4_a_linked_folder_under_the_working_directory_is_refused_even_outside_the_scan_root()
    {
        // 提交後的審查（第二輪）：CI 的 checkout 是目前目錄，掃的是 src/、報告寫在 checkout 根的 reports/ ——
        // 那個資料夾一樣是被掃的分支放的。第一版只把掃描根當成不可信，這裡只查最後一段，接合點就穿過去了。
        Put(Path.Combine("src", "Main.xaml"), Healthy);
        Put(Path.Combine("src", "App.csproj"), WinExe);
        if (!TryDirLink(Path.Combine(_dir.FullName, "reports"), _outside.FullName)) return;

        var (exit, _, err) = CliIn(_dir.FullName, Path.Combine(_dir.FullName, "src"), "--json", Path.Combine("reports", "r.json"));

        Assert.Equal(2, exit);
        Assert.Contains("symbolic link or junction", err);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_outside.FullName));
    }

    [Fact]
    public void F4_a_scan_root_that_is_a_link_under_the_working_directory_does_not_let_the_report_through()
    {
        // 提交後的審查（第三輪）：報告在掃描根底下時第二版只從根開始查，而根本身（checkout 裡的 src/）是接合點 ——
        // 報告就寫到接合點指的地方。要從目前目錄與掃描根裡比較外層的那個開始查。
        var real = Directory.CreateDirectory(Path.Combine(_outside.FullName, "real-src"));
        File.WriteAllText(Path.Combine(real.FullName, "Main.xaml"), Healthy);
        File.WriteAllText(Path.Combine(real.FullName, "App.csproj"), WinExe);
        if (!TryDirLink(Path.Combine(_dir.FullName, "src"), real.FullName)) return;

        var (exit, _, err) = CliIn(_dir.FullName, "src", "--json", Path.Combine("src", "r.json"));

        Assert.Equal(2, exit);
        Assert.Contains("symbolic link or junction", err);
        Assert.False(File.Exists(Path.Combine(real.FullName, "r.json")));
    }

    [Fact]
    public void F4_a_scan_root_that_is_a_link_is_refused_even_when_the_working_directory_is_elsewhere()
    {
        // 提交後的審查（第四輪）：目前目錄不在 checkout 裡時（`cd /; xamlkeys /checkout/src --json /checkout/src/r.json`），
        // 外層就是掃描根，而逐段查是從根「之後」開始的 —— 根自己（PR 放的 src/）是接合點也照樣寫穿過去。
        var real = Directory.CreateDirectory(Path.Combine(_outside.FullName, "real-src"));
        File.WriteAllText(Path.Combine(real.FullName, "Main.xaml"), Healthy);
        File.WriteAllText(Path.Combine(real.FullName, "App.csproj"), WinExe);
        var root = Path.Combine(_dir.FullName, "src");
        if (!TryDirLink(root, real.FullName)) return;
        var elsewhere = Directory.CreateDirectory(Path.Combine(_outside.FullName, "cwd"));

        var (exit, _, err) = CliIn(elsewhere.FullName, root, "--json", Path.Combine(root, "r.json"));

        Assert.Equal(2, exit);
        Assert.Contains("scanned folder is itself a symbolic link or junction", err);
        Assert.False(File.Exists(Path.Combine(real.FullName, "r.json")));
    }

    [Fact]
    public void F4_a_link_above_the_scan_root_inside_the_checkout_is_refused_too()
    {
        // 提交後的審查（第五輪）：目前目錄在 checkout 外面、掃的是 checkout 深處，根自己不是連結、根的上層（PR 放的 mid/）是 ——
        // 報告就從 mid/ 寫出去。checkout 的根由 `.git` 認出來，從那裡往下每一段都查。
        Directory.CreateDirectory(Path.Combine(_dir.FullName, ".git"));
        var real = Directory.CreateDirectory(Path.Combine(_outside.FullName, "real-mid"));
        var src = Directory.CreateDirectory(Path.Combine(real.FullName, "src"));
        File.WriteAllText(Path.Combine(src.FullName, "Main.xaml"), Healthy);
        File.WriteAllText(Path.Combine(src.FullName, "App.csproj"), WinExe);
        if (!TryDirLink(Path.Combine(_dir.FullName, "mid"), real.FullName)) return;
        var root = Path.Combine(_dir.FullName, "mid", "src");
        var elsewhere = Directory.CreateDirectory(Path.Combine(_outside.FullName, "cwd"));

        var (exit, _, err) = CliIn(elsewhere.FullName, root, "--json", Path.Combine(root, "r.json"));

        Assert.Equal(2, exit);
        Assert.Contains("inside the checkout", err);
        Assert.False(File.Exists(Path.Combine(src.FullName, "r.json")));
    }

    [Fact]
    public void F4_a_report_beside_the_scan_root_in_the_checkout_does_not_go_through_a_link()
    {
        // 提交後的審查（第六輪）：報告在 checkout 底下、卻不在掃描根也不在目前目錄底下（`cd /; xamlkeys /co/src --json /co/reports/r.json`），
        // 以前只查最後一段，PR 把 reports/ 換成接合點就寫穿過去。
        Directory.CreateDirectory(Path.Combine(_dir.FullName, ".git"));
        Put(Path.Combine("src", "Main.xaml"), Healthy);
        Put(Path.Combine("src", "App.csproj"), WinExe);
        var target = Directory.CreateDirectory(Path.Combine(_outside.FullName, "reports-target"));
        if (!TryDirLink(Path.Combine(_dir.FullName, "reports"), target.FullName)) return;
        var elsewhere = Directory.CreateDirectory(Path.Combine(_outside.FullName, "cwd"));

        var (exit, _, err) = CliIn(elsewhere.FullName, Path.Combine(_dir.FullName, "src"), "--json", Path.Combine(_dir.FullName, "reports", "r.json"));

        Assert.Equal(2, exit);
        Assert.Contains("inside the checkout", err);
        Assert.False(File.Exists(Path.Combine(target.FullName, "r.json")));
    }

    [Fact]
    public void F4_a_trailing_separator_on_a_linked_scan_root_does_not_skip_the_check()
    {
        // 提交後的審查（第六輪）：`xamlkeys src/` 留著結尾的分隔符號、而 src 是接合點、指到一個有 .git 的資料夾 ——
        // 「外層是不是掃描根」的比較對不上，根自己是連結那一道就被跳過了。
        var real = Directory.CreateDirectory(Path.Combine(_outside.FullName, "real-src"));
        Directory.CreateDirectory(Path.Combine(real.FullName, ".git"));
        File.WriteAllText(Path.Combine(real.FullName, "Main.xaml"), Healthy);
        File.WriteAllText(Path.Combine(real.FullName, "App.csproj"), WinExe);
        var root = Path.Combine(_dir.FullName, "src");
        if (!TryDirLink(root, real.FullName)) return;
        var elsewhere = Directory.CreateDirectory(Path.Combine(_outside.FullName, "cwd"));

        var (exit, _, err) = CliIn(elsewhere.FullName, root + Path.DirectorySeparatorChar, "--json", Path.Combine(root, "r.json"));

        Assert.Equal(2, exit);
        Assert.Contains("scanned folder is itself a symbolic link or junction", err);
        Assert.False(File.Exists(Path.Combine(real.FullName, "r.json")));
    }

    [Fact]
    public void F4_a_plain_checkout_scanned_from_elsewhere_is_still_written()
    {
        Directory.CreateDirectory(Path.Combine(_dir.FullName, ".git"));
        Put(Path.Combine("a", "src", "Main.xaml"), Healthy);
        Put(Path.Combine("a", "src", "App.csproj"), WinExe);
        var root = Path.Combine(_dir.FullName, "a", "src");
        var elsewhere = Directory.CreateDirectory(Path.Combine(_outside.FullName, "cwd"));

        var (exit, _, err) = CliIn(elsewhere.FullName, root, "--json", Path.Combine(root, "r.json"));

        Assert.Equal(0, exit);
        Assert.True(File.Exists(Path.Combine(root, "r.json")), err);
    }

    [Fact]
    public void F4_a_plain_folder_under_the_working_directory_is_still_written()
    {
        Put(Path.Combine("src", "Main.xaml"), Healthy);
        Put(Path.Combine("src", "App.csproj"), WinExe);
        Directory.CreateDirectory(Path.Combine(_dir.FullName, "reports"));

        var (exit, _, err) = CliIn(_dir.FullName, Path.Combine(_dir.FullName, "src"), "--json", Path.Combine("reports", "r.json"));

        Assert.Equal(0, exit);
        Assert.True(File.Exists(Path.Combine(_dir.FullName, "reports", "r.json")), err);
    }

    [Fact]
    public void F4_a_plain_folder_under_the_scan_root_is_still_written()
    {
        Put("Main.xaml", Healthy);
        Put("App.csproj", WinExe);
        Directory.CreateDirectory(Path.Combine(_dir.FullName, "reports"));
        var output = Path.Combine(_dir.FullName, "reports", "r.json");

        var (exit, _, err) = Cli(_dir.FullName, "--json", output);

        Assert.Equal(0, exit);
        Assert.True(File.Exists(output), err);
    }

    [Fact]
    public void The_link_gate_asks_from_the_outside_in()
    {
        // 自動安全審查（XamlContrast 那一輪）：先問最深那一段的話，作業系統解析那條路徑時已經穿過上面那個連結了
        //（指到 \\主機\分享 就是一次 SMB 連線）。所以要先問上層，上層是連結就不再往下問。
        var root = Path.Combine(_dir.FullName, "r");
        var asked = new List<string>();
        var link = Path.Combine(root, "a", "b");
        var ok = SourceResolver.IsPlainPathUnder(root, Path.Combine(root, "a", "b", "c", "x.sarif"),
            p => { asked.Add(p); return string.Equals(p, link, StringComparison.OrdinalIgnoreCase); });

        Assert.False(ok);
        Assert.Equal([Path.Combine(root, "a"), link], asked);
    }

    [Fact]
    public void The_link_gate_refuses_a_segment_whose_attributes_cannot_be_read()
    {
        // 讀不出屬性（這裡用 NUL 讓它丟例外）要當成「是連結」—— 拒絕，不是放行
        Assert.True(SourceResolver.DefaultIsLink(Path.Combine(_dir.FullName, "a\0b")));
        // 不存在不是讀不到：後面每一段也都不存在，作業系統不會穿過任何東西
        Assert.False(SourceResolver.DefaultIsLink(Path.Combine(_dir.FullName, "no-such-folder", "x.json")));
        Assert.False(SourceResolver.DefaultIsLink(_dir.FullName));
    }

    // ── F8：專案檔裡的 NUL ──────────────────────────────────────────────────

    [Fact]
    public void F8_a_NUL_in_a_ProjectReference_does_not_crash_the_audit()
    {
        Put("Lib/Lib.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Put("Main.xaml", $"<Window {Ns}><Border Background=\"{{StaticResource Missing}}\" /></Window>");

        var r = Analyze("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup>" +
                        "<ItemGroup><ProjectReference Include=\"Lib\0\\Lib.csproj\" /><ProjectReference Include=\"Lib\\Lib.csproj\" /></ItemGroup></Project>");

        Assert.Contains(r.Findings, f => f.Key == "Missing");
    }

    // ── F9：巢狀的標記延伸 ──────────────────────────────────────────────────

    [Fact]
    public void F9_deeply_nested_markup_extensions_do_not_overflow_the_stack()
    {
        // 屬性值裡 20 萬層 {StaticResource {StaticResource …}}。修正前一層一個 stack frame —— 那個例外接不住，行程直接死掉。
        const int depth = 50_000;
        var v = new StringBuilder();
        for (var i = 0; i < depth; i++) v.Append("{StaticResource ");
        v.Append('K');
        v.Append('}', depth);
        Put("Main.xaml", $"<Window {Ns}><Border Tag=\"{v}\" /></Window>");

        var r = Analyze();

        // 太深的那一段算成「看不懂的引用」（有計數），不是默默丟掉
        Assert.NotEmpty(r.UnresolvedSites);
    }

    [Fact]
    public void F9_nesting_within_the_limit_still_reads_every_level()
    {
        var found = MarkupExtensions.Scan("{Binding X, Converter={StaticResource A}, FallbackValue={DynamicResource B}}").ToList();
        Assert.Contains(found, r => r.Key == "A" && r.Kind == RefKind.Static);
        Assert.Contains(found, r => r.Key == "B" && r.Kind == RefKind.Dynamic);
    }

    [Fact]
    public void F9_many_arguments_in_one_extension_are_not_quadratic()
    {
        var g = Growth.Of(n =>
        {
            var s = "{Binding X, " + string.Join(", ", Enumerable.Range(0, n).Select(i => $"P{i}={{StaticResource K{i}}}")) + "}";
            return () => MarkupExtensions.Scan(s).ToList();
        }, small: 2_000);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    // ── F29：很長的合併鏈 ───────────────────────────────────────────────────

    [Fact]
    public void F29_a_very_long_merge_chain_does_not_overflow_the_stack()
    {
        // 200 個檔、每個檔 200 層行內字典（各自在 MaxElementDepth 之內），檔與檔用 Source= 接起來：四萬本字典的一條鏈。
        // 修正前查找沿這條鏈一層一個 stack frame 遞迴 —— 行程直接死掉，整個測試回合跟著沒了。
        const int files = 200, perFile = 200;
        for (var f = 0; f < files; f++)
        {
            var sb = new StringBuilder($"<ResourceDictionary {Ns}>");
            for (var i = 0; i < perFile; i++) sb.Append("<ResourceDictionary.MergedDictionaries><ResourceDictionary>");
            if (f + 1 < files) sb.Append($"<ResourceDictionary.MergedDictionaries><ResourceDictionary Source=\"D{f + 1}.xaml\" /></ResourceDictionary.MergedDictionaries>");
            for (var i = 0; i < perFile; i++) sb.Append("</ResourceDictionary></ResourceDictionary.MergedDictionaries>");
            if (f + 1 == files) sb.Append("<SolidColorBrush x:Key=\"Deepest\" Color=\"Red\" />");
            sb.Append("</ResourceDictionary>");
            Put($"D{f}.xaml", sb.ToString());
        }
        Put("App.xaml", $"<Application {Ns}><Application.Resources><ResourceDictionary Source=\"D0.xaml\" /></Application.Resources></Application>");
        Put("Main.xaml", $"<Window {Ns}><Border Background=\"{{StaticResource Deepest}}\" Tag=\"{{StaticResource Missing}}\" /></Window>");

        var r = Analyze();

        Assert.DoesNotContain(r.Findings, f => f.Key == "Deepest");                 // 走得到鏈的最底
        Assert.Contains(r.Findings, f => f.Key == "Missing");
    }

    // ── F15：中文訊息的樣式逾時 ─────────────────────────────────────────────

    [Fact]
    public void F15_a_translation_that_times_out_falls_back_to_english_instead_of_crashing()
    {
        // 照掃描報告的形狀湊一個會大量回溯的字串：幾百個 '、十幾段分隔句、幾百個 " ("，而且**沒有**結尾的 ");" ——
        // 樣式 '(.+?)' is shadowed by a different definition at (.+?) \((.+?)\); 對不上，每一種切法都要試過才放棄。
        var key = new StringBuilder(new string('\'', 400));
        for (var i = 0; i < 12; i++) key.Append("' is shadowed by a different definition at ");
        for (var i = 0; i < 250; i++) key.Append(" (x");
        var message = key.ToString();
        Assert.True(message.Length < 2_000, "must stay under Zh.Longest or the regexes never run");

        try
        {
            var ok = Zh.TryMessage(message, out var zh);   // 修正前：RegexMatchTimeoutException 直接丟出去
            Assert.True(Zh.TimeoutsSoFar > 0, "the crafted message no longer times out -- the test is not exercising the fallback");
            Assert.False(ok);
            Assert.Equal(message, zh);   // 整句照英文，不是換到一半的句子
        }
        finally { Zh.ForgetTimeouts(); }
    }

    // ── F17：屬性展開 ───────────────────────────────────────────────────────

    [Fact]
    public void F17_property_expansion_cannot_blow_up_exponentially()
    {
        // 十層、每層把上一層重複十次：展開就是 10^10 個字（沒有 DTD 的 billion laughs）。修正前記憶體不足，行程死掉。
        var props = new StringBuilder("<P0>abcdefghij</P0>");
        for (var i = 1; i <= 10; i++)
            props.Append($"<P{i}>{string.Concat(Enumerable.Repeat($"$(P{i - 1})", 10))}</P{i}>");
        Put("Themes/Real.xaml", $"<ResourceDictionary {Ns}><SolidColorBrush x:Key=\"Real\" Color=\"Red\" /></ResourceDictionary>");
        Put("App.xaml", $"<Application {Ns}><Application.Resources><ResourceDictionary Source=\"Linked/Real.xaml\" /></Application.Resources></Application>");
        Put("Main.xaml", $"<Window {Ns}><Border Background=\"{{StaticResource Real}}\" /></Window>");

        var r = Analyze("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType>" + props +
                        "<ThemeDir>$(MSBuildThisFileDirectory)Themes</ThemeDir></PropertyGroup>" +
                        "<ItemGroup><Page Include=\"$(P10)\\X.xaml\" /><Page Include=\"$(ThemeDir)\\Real.xaml\" Link=\"Linked\\Real.xaml\" /></ItemGroup></Project>");

        // 正常大小的屬性照樣展開（連結照樣解析得到）
        Assert.DoesNotContain(r.Findings, f => f.Key == "Real");
    }

    // ── F32：檔名裡的百分比編碼 ─────────────────────────────────────────────

    [Fact]
    public void F32_a_percent_encoded_xaml_file_name_is_read_as_written()
    {
        // 檔名就叫 Th%41.xaml。XmlReader.Create(路徑字串) 會把它當 URI 解碼成 ThA.xaml —— 讀的就不是列舉到的那個檔。
        Put("Th%41.xaml", $"<ResourceDictionary {Ns}><SolidColorBrush x:Key=\"FromTheRealFile\" Color=\"Red\" /></ResourceDictionary>");
        Put("ThA.xaml", $"<ResourceDictionary {Ns}><SolidColorBrush x:Key=\"FromTheDecodedName\" Color=\"Red\" /></ResourceDictionary>");

        var r = Analyze();

        Assert.Contains(r.Findings, f => f.Key == "FromTheRealFile");
        Assert.Equal(2, r.KeysDefined);
    }

    [Fact]
    public void F32_a_percent_encoded_projitems_name_is_read_as_written()
    {
        Put("Shared/Sh%41.projitems", "<Project><ItemGroup><Page Include=\"$(MSBuildThisFileDirectory)Colors.xaml\" /></ItemGroup></Project>");
        Put("Shared/Colors.xaml", $"<ResourceDictionary {Ns}><SolidColorBrush x:Key=\"Surface\" Color=\"White\" /></ResourceDictionary>");
        Put("App/App.xaml", $"<Application {Ns}><Application.Resources><ResourceDictionary Source=\"Colors.xaml\" /></Application.Resources></Application>");
        Put("App/Main.xaml", $"<Window {Ns}><Border Background=\"{{StaticResource Surface}}\" /></Window>");
        Put("App/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup>" +
                              "<Import Project=\"..\\Shared\\Sh%41.projitems\" /></Project>");

        var r = Analyzer.Run(_dir.FullName, new Config());

        Assert.DoesNotContain(r.Findings, f => f.Key == "Surface");
        Assert.Empty(r.ExternalSources);
    }

    // ── F7：內容的指紋 ──────────────────────────────────────────────────────

    [Theory]
    [InlineData("<SolidColorBrush x:Key=\"A\" Color=\"Red\" Opacity=\"0.5\" />",
                "<SolidColorBrush Opacity=\"0.5\"   Color=\"Red\" x:Key=\"A\" />", true)]        // 屬性順序、空白、鍵
    [InlineData("<SolidColorBrush x:Key=\"A\" Color=\"Red\" />",
                "<SolidColorBrush x:Key=\"A\" Color=\"Blue\" />", false)]
    [InlineData("<Style x:Key=\"A\" TargetType=\"Button\"><Setter Property=\"Tag\" Value=\"1\" /></Style>",
                "<Style x:Key=\"A\" TargetType=\"Button\">\n   <Setter Property=\"Tag\" Value=\"1\" />\n</Style>", true)]
    [InlineData("<Style x:Key=\"A\" TargetType=\"Button\"><Setter Property=\"Tag\" Value=\"1\" /></Style>",
                "<Style x:Key=\"A\" TargetType=\"Button\"><Setter Property=\"Tag\" Value=\"2\" /></Style>", false)]
    [InlineData("<Style x:Key=\"A\" TargetType=\"Button\"><Setter Property=\"Tag\" Value=\"1\" /></Style>",
                "<Style x:Key=\"A\" TargetType=\"Button\"><Setter Value=\"1\" Property=\"Tag\" /></Style>", false)]   // 裡層的屬性順序照舊算
    [InlineData("<Style x:Key=\"A\" TargetType=\"Button\"><Style.Resources><SolidColorBrush x:Key=\"In1\" /></Style.Resources></Style>",
                "<Style x:Key=\"A\" TargetType=\"Button\"><Style.Resources><SolidColorBrush x:Key=\"In2\" /></Style.Resources></Style>", false)]   // 裡層的鍵照舊算
    [InlineData("<TextBlock x:Key=\"A\">  hello   world </TextBlock>",
                "<TextBlock x:Key=\"A\">hello world</TextBlock>", true)]
    public void F7_the_content_digest_keeps_the_old_identical_rules(string first, string second, bool same)
    {
        Put("One.xaml", $"<ResourceDictionary {Ns}>{first}</ResourceDictionary>");
        Put("Two.xaml", $"<ResourceDictionary {Ns}>{second}</ResourceDictionary>");
        var scanner = new XamlScanner(_dir.FullName, new SourceResolver(_dir.FullName, []));
        scanner.ScanFile(Path.Combine(_dir.FullName, "One.xaml"));
        scanner.ScanFile(Path.Combine(_dir.FullName, "Two.xaml"));

        var hashes = scanner.Definitions.Where(d => d.Key == "A").Select(d => d.ContentHash).ToList();
        Assert.Equal(2, hashes.Count);
        Assert.Equal(same, hashes[0] == hashes[1]);
    }
}
