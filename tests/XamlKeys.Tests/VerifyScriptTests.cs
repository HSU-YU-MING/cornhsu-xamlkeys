using System.Text.RegularExpressions;

namespace XamlKeys.Tests;

/// <summary>
/// 本機驗證腳本自己的假綠燈（2026-12-24 稽核）。這些腳本守 README 的示範輸出與維護者專案的基準線，
/// 它們自己比錯了，守的東西就跟著失效。
/// </summary>
public class VerifyScriptTests
{
    private static string Script(string name) =>
        File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "scripts", name)).Replace("\r\n", "\n");

    // PowerShell 的 -eq 比字串不分大小寫：README 凍結的「!! FAIL dangling-static」被改成「!! fail」照樣過。
    // 拿 $expected／$actual 比的那一行一律要 -ceq。
    [Theory]
    [InlineData("verify-readme-sample.ps1")]
    [InlineData("verify-screen-sample.ps1")]
    [InlineData("verify-baselines.ps1")]
    public void The_output_comparison_is_case_sensitive(string script)
    {
        var lines = Script(script).Split('\n')
            .Where(l => l.Contains("$expected", StringComparison.Ordinal) && l.Contains("$actual", StringComparison.Ordinal)
                        && Regex.IsMatch(l, @"\s-[ci]?eq\s"))
            .ToList();
        Assert.NotEmpty(lines);
        Assert.All(lines, l => Assert.Contains(" -ceq ", l, StringComparison.Ordinal));
    }

    // corpus-run.sh 只跑點名的那幾個時，其他專案上一輪的報告要清掉：不然 corpus-compare 拿舊的來比，
    // 印「沒有差異」，而那些專案這一輪根本沒跑。這裡點一個不存在的名字（什麼都不會抓、不碰網路），
    // 確認語料表第一個專案留在輸出資料夾裡的舊報告被清掉了。
    [Fact]
    public void Corpus_run_with_names_clears_the_reports_of_the_projects_it_does_not_run()
    {
        var bash = BashPath() ?? throw new InvalidOperationException("Git Bash not found; this test needs it");

        var temp = Directory.CreateTempSubdirectory("xk-corpus").FullName;
        try
        {
            var first = File.ReadAllLines(Path.Combine(TestPaths.RepoRoot, "docs", "corpus.tsv"))[1].Split('\t')[0];
            var outDir = Directory.CreateDirectory(Path.Combine(temp, "out")).FullName;
            var stale = Path.Combine(outDir, first + ".json");
            File.WriteAllText(stale, """{"exitCode":0}""");

            var (exit, output) = RunProcess(bash, "--noprofile", "--norc", Unix(Path.Combine(TestPaths.RepoRoot, "scripts", "corpus-run.sh")),
                                            "false", Unix(Path.Combine(temp, "clones")), Unix(outDir), "no-such-project-in-the-corpus");
            Assert.True(exit == 0, output);

            Assert.False(File.Exists(stale), $"the stale report of '{first}' was left for corpus-compare to read");
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch (IOException) { }
        }

        static string Unix(string path) => path.Replace('\\', '/');
    }

    /// <summary>跑一個行程、等它結束（60 秒），回傳退出碼與 stdout＋stderr。</summary>
    private static (int Exit, string Output) RunProcess(string file, params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        Assert.True(p.WaitForExit(60_000), $"{Path.GetFileName(file)} did not finish within 60 seconds");
        return (p.ExitCode, output.Result + error.Result);
    }

    /// <summary>bash：Linux/macOS 用 PATH 上的；Windows 用 Git Bash（同 ActionPathTests，避開 System32 的 WSL 啟動器）。找不到回 null，呼叫端丟例外（不安靜地跳過）。</summary>
    private static string? BashPath()
    {
        if (!OperatingSystem.IsWindows()) return "bash";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            if (File.Exists(Path.Combine(dir, "git.exe")))
                foreach (var relative in new[] { @"..\bin", "", @"..\..\bin" })
                    if (Path.GetFullPath(Path.Combine(dir, relative, "bash.exe")) is var bash && File.Exists(bash)) return bash;
        var fallback = Path.Combine(Environment.GetEnvironmentVariable("ProgramW6432") ?? @"C:\Program Files", "Git", "bin", "bash.exe");
        return File.Exists(fallback) ? fallback : null;
    }

    // 本機驗證清單要跟 CI 對齊（2026-12-24 稽核：verify-screen-sample.ps1 在 CI 跑、三份文件都沒列）。
    // ci.yml 跑的每一支 scripts/verify-* 與 dotnet format，都要出現在三份文件的清單裡。
    [Theory]
    [InlineData("CONTRIBUTING.md")]
    [InlineData("CLAUDE.md")]
    [InlineData("AGENTS.md")]
    [InlineData("RELEASING.md")]
    public void The_local_verification_list_names_everything_ci_runs(string doc)
    {
        var ci = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, ".github", "workflows", "ci.yml"));
        var scripts = Regex.Matches(ci, @"scripts/(verify-[a-z-]+\.(?:ps1|sh))").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Contains("verify-screen-sample.ps1", scripts);   // 前提：這條守的就是它

        var text = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, doc));
        Assert.All(scripts, s => Assert.Contains(s, text, StringComparison.Ordinal));
        Assert.Contains("dotnet format XamlKeys.slnx --verify-no-changes", text, StringComparison.Ordinal);
    }

    // verify-baselines：工具跑掛（exit 2、沒寫 JSON）時不能去比 %TEMP% 裡上一輪的舊報告；三個專案都找不到時不能 exit 0。
    [Fact]
    public void Verify_baselines_does_not_compare_a_stale_report_or_pass_on_nothing()
    {
        var text = Script("verify-baselines.ps1");
        var run = text.IndexOf("& dotnet $dll.FullName", StringComparison.Ordinal);
        Assert.True(run > 0, "verify-baselines.ps1 no longer runs the tool this way -- update this test");

        var before = text[..run];
        var after = text[run..];
        Assert.Contains("Remove-Item -LiteralPath $out", before[before.LastIndexOf("foreach", StringComparison.Ordinal)..], StringComparison.Ordinal);
        Assert.Matches(@"\$code = \$LASTEXITCODE", after);
        Assert.Matches(@"if \(\$checked -eq 0\)[^\n]*\n[^\n]*\n\s*exit 1", text);
    }
}
