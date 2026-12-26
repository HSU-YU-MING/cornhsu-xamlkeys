using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using XamlKeys.Core;

namespace XamlKeys.Tests;

/// <summary>
/// action.yml 把 finding 的 root 相對路徑補成 repo 路徑的那兩步（Annotate findings、Make SARIF paths repo-relative）。
/// 補錯了 GitHub 就對不上檔案：註記標不到 PR 的行上、code scanning 的位置是不存在的檔案 —— 而且兩者都不報錯。
/// 這裡用 runner 的方式（bash -eo pipefail）真的跑那兩步。形狀照 XamlContrast 的 ActionContractTests。
/// </summary>
public class ActionPathTests
{
    private static readonly string ActionYml = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "action.yml")).Replace("\r\n", "\n");

    private const string Annotate = "Annotate findings", Sarif = "Make SARIF paths repo-relative";

    /// <summary>（GITHUB_WORKSPACE、working-directory、root、註記該有的路徑、SARIF 該有的 uri）。finding 的檔案是 Views/Main.xaml。</summary>
    public static TheoryData<string, string, string, string, string> RootSpellings()
    {
        const string linux = "/home/runner/work/App/App", windows = @"D:\a\App\App";
        var data = new TheoryData<string, string, string, string, string>();
        void Add(string workspace, string workingDirectory, string root, string file, string? uri = null) =>
            data.Add(workspace, workingDirectory, root, file, uri ?? file);

        Add(linux, ".", ".", "Views/Main.xaml");                          // 前綴要是空的，不能接出 "./Views" 或 "/Views"
        Add(linux, ".", "src", "src/Views/Main.xaml");
        Add(linux, ".", "src/App/", "src/App/Views/Main.xaml");
        Add(linux, "./app/", "./src//x/.", "app/src/x/Views/Main.xaml");
        // 0.4.0 以前都對不上：..、反斜線、workspace 底下的絕對路徑（root 或 working-directory）
        Add(linux, "build", "../src", "src/Views/Main.xaml");
        Add(linux, "build/ci", "../../src/../app", "app/Views/Main.xaml");
        Add(linux, "app", "..", "Views/Main.xaml");
        Add(linux, ".", "src/..hidden/...", "src/..hidden/.../Views/Main.xaml"); // 以點開頭的資料夾名不是 ..
        Add(linux, ".", linux + "/src", "src/Views/Main.xaml");
        Add(linux, ".", linux, "Views/Main.xaml");
        Add(linux, ".", linux + "/", "Views/Main.xaml");
        Add(linux, "app", linux + "/src", "src/Views/Main.xaml");         // root 絕對時 working-directory 不算
        Add(linux, linux + "/build", "../src", "src/Views/Main.xaml");
        Add(linux, ".", linux + "-other/src", "home/runner/work/App/App-other/src/Views/Main.xaml"); // 只是字首相同，不在 workspace 裡
        Add(windows, ".", @"src\App", "src/App/Views/Main.xaml");
        Add(windows, @".\build", @"..\src\App\", "src/App/Views/Main.xaml");
        Add(windows, ".", windows + @"\src", "src/Views/Main.xaml");
        Add(windows, ".", windows + "/src", "src/Views/Main.xaml");       // ${{ github.workspace }}/src
        Add(windows, ".", "D:/a/App/App/src", "src/Views/Main.xaml");
        Add(windows, windows, "src", "src/Views/Main.xaml");
        // SARIF 的 uri 是 URI：空白、%、#、中文要編碼，斜線不編；註記的 file 不是 URI，跳脫照 workflow command 的規格
        Add(linux, ".", "My App", "My App/Views/Main.xaml", "My%20App/Views/Main.xaml");
        Add(linux, "src", "../My App", "My App/Views/Main.xaml", "My%20App/Views/Main.xaml");
        Add(linux, ".", linux + "/My App", "My App/Views/Main.xaml", "My%20App/Views/Main.xaml");
        Add(linux, ".", "50% #1/中文", "50%25 #1/中文/Views/Main.xaml", "50%25%20%231/%E4%B8%AD%E6%96%87/Views/Main.xaml");
        return data;
    }

    [Theory]   // jq 換成把 --arg 記下來的 stub：任何機器都跑得到
    [MemberData(nameof(RootSpellings))]
    public void Both_steps_compute_the_repository_prefix(string workspace, string workingDirectory, string root, string file, string uri)
    {
        _ = uri;   // 編碼在 jq 程式裡，由 The_steps_write_the_repository_path 看
        foreach (var (step, report) in new[] { (Annotate, "xamlkeys-report.json"), (Sarif, "xamlkeys.sarif") })
        {
            var r = Run(step, workspace, workingDirectory, root, report, "{}", stubJq: true);
            Assert.True(r.Exit == 0, r.Output);
            Assert.Equal($"root={file.Replace("%25", "%")[..^"Views/Main.xaml".Length]}\n", r.JqArgs);
        }
        Assert.Contains("""|= (($root + .) | split("/") | map(@uri) | join("/"))""", ActionYml);
    }

    [JqTheory]   // 同一件事用真的 jq 跑到底：印出來的註記與改寫後的 SARIF
    [MemberData(nameof(RootSpellings))]
    public void The_steps_write_the_repository_path(string workspace, string workingDirectory, string root, string file, string uri)
    {
        var a = Run(Annotate, workspace, workingDirectory, root, "xamlkeys-report.json", """
            { "findings": [ { "file": "Views/Main.xaml", "line": 42, "severity": "fail", "kind": "dangling-static", "message": "m" } ] }
            """);
        Assert.True(a.Exit == 0, a.Output);
        Assert.StartsWith($"::error file={file},line=42::", a.Output, StringComparison.Ordinal);

        var s = Run(Sarif, workspace, workingDirectory, root, "xamlkeys.sarif", CliSarif("Views/Main.xaml"));
        Assert.True(s.Exit == 0, s.Output);
        Assert.Equal([uri], UrisOf(s.Report));
    }

    [Fact]   // Action 把整條 uri 一起編碼，前提是 CLI 輸出的是原樣的路徑。CLI 哪天自己編碼，Action 就要改成只編前綴
             // （不然 %20 會變成 %2520）—— 這條紅了就是在提醒你
    public void The_cli_writes_sarif_paths_unencoded() => Assert.Equal(["My Views/50% #1.xaml"], UrisOf(CliSarif("My Views/50% #1.xaml")));

    private static string CliSarif(string file)
    {
        var dir = Directory.CreateTempSubdirectory("xk-action-sarif");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "App.csproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType><UseWPF>true</UseWPF></PropertyGroup></Project>");
            var xaml = Path.Combine(dir.FullName, file);
            Directory.CreateDirectory(Path.GetDirectoryName(xaml)!);
            File.WriteAllText(xaml, """
                <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Background="{StaticResource Missing}" />
                """);
            return ReportSarif.ToSarif(Analyzer.Run(dir.FullName, new Config()), "0.0.0-test");
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    private static List<string?> UrisOf(string sarif) =>
        [.. JsonDocument.Parse(sarif).RootElement.GetProperty("runs")[0].GetProperty("results").EnumerateArray()
            .Select(x => x.GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString())];

    /// <summary>bash 跑得到 jq 才跑。GitHub 的 runner 都有，所以在那裡不略過：沒有就該紅，不能看起來像跑過。</summary>
    public sealed class JqTheoryAttribute : TheoryAttribute
    {
        public JqTheoryAttribute()
        {
            var exe = OperatingSystem.IsWindows() ? "jq.exe" : "jq";
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" &&
                !(Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Any(d => File.Exists(Path.Combine(d, exe))))
                Skip = "jq is not installed here; GitHub's runners have it, so CI runs this";
        }
    }

    // ⚠ 2026-12-24 稽核（安全）：安裝那一步以前在 workspace 裡跑 `dotnet tool install`，而 NuGet 從目前的資料夾
    //   往上找 nuget.config —— workspace 是 PR 的內容，PR 放一份 nuget.config 就能換掉 Cornhsu.XamlKeys
    //   （釘了版本也一樣），一支 exit 0 的假工具。這裡真的跑那一步的腳本，把 dotnet 換成記下「在哪裡被呼叫」的 stub。
    [Fact]
    public void The_install_step_runs_dotnet_in_an_empty_folder_outside_the_workspace()
    {
        var temp = Directory.CreateTempSubdirectory("xk-install").FullName;
        try
        {
            string Unix(string p) => p.Replace('\\', '/');
            var runnerTemp = Directory.CreateDirectory(Path.Combine(temp, "runner-temp")).FullName;
            var workspace = Directory.CreateDirectory(Path.Combine(temp, "workspace")).FullName;
            File.WriteAllText(Path.Combine(workspace, "nuget.config"), "<configuration />");
            var script = Path.Combine(temp, "step.sh");
            File.WriteAllText(script, """
                dotnet() {
                  pwd > "$RUNNER_TEMP/dotnet-cwd"
                  ls -A > "$RUNNER_TEMP/dotnet-cwd-listing"
                }

                """.Replace("\r\n", "\n") + Script("Install XamlKeys"));

            var (exit, output) = RunInstallStep(Unix(script), workspace, new()
            {
                ["RUNNER_TEMP"] = Unix(runnerTemp),
                ["GITHUB_PATH"] = Unix(Path.Combine(temp, "github-path")),
                ["XK_VERSION"] = "1.2.3",
            });
            Assert.True(exit == 0, output);

            var cwd = File.ReadAllText(Path.Combine(runnerTemp, "dotnet-cwd")).Trim();
            var listing = File.ReadAllText(Path.Combine(runnerTemp, "dotnet-cwd-listing")).Trim();
            Assert.DoesNotContain("/workspace", cwd, StringComparison.Ordinal);
            Assert.Contains("/runner-temp/", cwd, StringComparison.Ordinal);
            Assert.Equal("", listing);   // 空的：裡面沒有任何 nuget.config
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch (IOException) { }
        }
    }

    // ⚠ 2026-12-26 攻擊面分析 F304：PR 把 working-directory 那個資料夾換成連結，整次掃描就從連結指到的地方開始 ——
    //   行程的目前目錄是實體路徑，CLI 認不出它是從 checkout 連出去的。Run audit 從 workspace 開始、逐段問 -L、查完才 cd。
    //   0.8.0 是在 Validate inputs 查（只認相對路徑與照字面落在 workspace 底下的絕對路徑），這裡改成 Run audit 那一道。
    //   拒絕時 step 自己不失敗：exit=2 寫進 output，交給最後的 Enforce gate（中間幾步走「CLI exit 2、沒有報告」那條路）。
    //   目錄接合點在 Windows 上不需要權限，Git Bash 的 -L 認得它，所以本機也真的跑得到。
    [Theory]
    [InlineData("app", true)]
    [InlineData("app/sub", true)]
    [InlineData("./plain/../app/", true)]
    [InlineData("plain//..//app//sub", true)]       // 照字面寫得不一樣、走到的是同一個連結
    [InlineData("{workspace}/app", true)]           // workspace 底下的絕對路徑
    [InlineData("plain", false)]
    [InlineData("plain/sub", false)]
    [InlineData(".", false)]
    [InlineData("", false)]
    [InlineData("../outside-link", false)]          // checkout 外面的連結：照舊
    public void The_audit_step_refuses_a_working_directory_through_a_link_in_the_checkout(string workingDirectory, bool refused)
    {
        var temp = Directory.CreateTempSubdirectory("xk-workdir").FullName;
        var links = new List<string>();
        try
        {
            var workspace = Directory.CreateDirectory(Path.Combine(temp, "workspace")).FullName;
            var target = Directory.CreateDirectory(Path.Combine(temp, "elsewhere", "sub")).Parent!.FullName;
            Directory.CreateDirectory(Path.Combine(workspace, "plain", "sub"));
            foreach (var link in new[] { Path.Combine(workspace, "app"), Path.Combine(temp, "outside-link") })
            {
                if (!TryDirLink(link, target)) return;   // 這台機器建不了連結
                links.Add(link);
            }

            var run = RunAudit(workspace, workingDirectory.Replace("{workspace}", workspace.Replace('\\', '/')));
            Assert.True(run.Exit == 0, run.ToString());   // 兩種情況 step 都不失敗
            if (refused)
            {
                Assert.Contains("::error title=XamlKeys::working-directory goes through a symbolic link or junction (app)", run.Stdout, StringComparison.Ordinal);
                Assert.DoesNotContain("::stop-commands::", run.Stdout, StringComparison.Ordinal);   // 稽核根本沒跑
                Assert.Null(run.Pwd);
                Assert.Equal("exit=2\n", run.Output);
            }
            else
            {
                Assert.DoesNotContain("::error", run.Stdout, StringComparison.Ordinal);
                Assert.NotNull(run.Pwd);
                Assert.Equal("exit=0\n", run.Output);
            }
        }
        finally
        {
            foreach (var link in links) Directory.Delete(link);   // 拿掉連結本身，不碰它指到的地方
            try { Directory.Delete(temp, recursive: true); } catch (IOException) { }
        }
    }

    // 絕對路徑也要查（XamlContrast 提交後的兩輪安全審查）：workflow 寫 github.workspace 加 /app 是常見寫法。
    // 0.8.0 那一道照字面比前綴：Windows 上大小寫不同、或寫成 Git Bash 的 /d/… 就整段跳過。
    // Windows、macOS 不分大小寫（runner 給的 RUNNER_OS），.. 繞回來、重複斜線、反斜線都要走到同一個連結
    [Fact]
    public void An_absolute_working_directory_inside_the_workspace_is_checked_too()
    {
        var temp = Directory.CreateTempSubdirectory("xk-workdir-abs").FullName;
        var app = "";
        try
        {
            var workspace = Directory.CreateDirectory(Path.Combine(temp, "workspace")).FullName;
            Directory.CreateDirectory(Path.Combine(workspace, "real", "sub"));
            app = Path.Combine(workspace, "app");
            if (!TryDirLink(app, Path.Combine(workspace, "real"))) { app = ""; return; }
            var os = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux";

            var shapes = new List<string>
            {
                Path.Combine(workspace, "app", "sub"),
                Path.Combine(workspace, "real", "..", "app", "sub"),
                workspace.Replace('\\', '/') + "//app//sub",
                workspace.Replace('\\', '/') + "/./app/./sub/",
            };
            if (OperatingSystem.IsWindows())
            {
                shapes.Add(Path.Combine(workspace, "app", "sub").ToUpperInvariant());   // 前綴不分大小寫
                var unix = workspace.Replace('\\', '/');
                shapes.Add("/" + char.ToLowerInvariant(unix[0]) + unix[2..] + "/app/sub");   // Git Bash 的 /c/…
            }
            foreach (var shape in shapes)
            {
                var r = RunAudit(workspace, shape, os);
                Assert.True(r.Output == "exit=2\n", $"{shape}:\n{r}");
                Assert.Contains("::error title=XamlKeys::working-directory goes through a symbolic link or junction (app)", r.Stdout,
                    StringComparison.OrdinalIgnoreCase);   // 路徑照輸入的寫法印（Windows 上大寫的那一格是大寫）
            }

            var real = RunAudit(workspace, Path.Combine(workspace, "real", "sub"), os);
            Assert.DoesNotContain("::error", real.Stdout, StringComparison.Ordinal);
            Assert.Equal("exit=0\n", real.Output);

            var elsewhere = Directory.CreateDirectory(Path.Combine(temp, "elsewhere")).FullName;   // 真的在 workspace 外面：不歸這一格管
            Assert.Equal("exit=0\n", RunAudit(workspace, elsewhere, os).Output);
        }
        finally
        {
            if (app != "") Directory.Delete(app);
            try { Directory.Delete(temp, recursive: true); } catch (IOException) { }
        }
    }

    // XamlContrast 2.6.0 發版後的自動安全審查（四件套同一個洞）：step 寫了 working-directory: 的話，runner 在腳本開始之前
    // 就切進那個資料夾，連結檢查變成「先用、後查」（連結指到網路分享時，Windows runner 在檢查之前就連出去了）。
    // 這裡的 harness 不照 working-directory: 切資料夾，所以先用、後查跑不出差別 —— 只能釘住寫法：
    // Run audit 不准有那一行，資料夾由腳本在檢查之後自己 cd 進去
    [Fact]
    public void The_audit_step_enters_the_working_directory_only_after_the_link_check()
    {
        Assert.DoesNotMatch(new Regex(@"^      working-directory:", RegexOptions.Multiline), StepBlock("Run audit"));
        var script = Script("Run audit");
        var check = script.IndexOf("if [ -L \"$p\" ]", StringComparison.Ordinal);
        var enter = script.IndexOf("cd -- \"$XK_WORKDIR\"", StringComparison.Ordinal);
        var stop = script.IndexOf("echo \"::stop-commands::", StringComparison.Ordinal);
        Assert.True(check > 0 && enter > check, "the cd into working-directory must come after the link walk");
        Assert.True(stop > enter, "the link walk must come before ::stop-commands:: (its annotation would be ignored otherwise)");

        var temp = Directory.CreateTempSubdirectory("xk-workdir-cd").FullName;
        try
        {
            var workspace = Directory.CreateDirectory(Path.Combine(temp, "workspace")).FullName;
            Directory.CreateDirectory(Path.Combine(workspace, "app", "sub"));
            var real = RunAudit(workspace, "app/sub");
            Assert.Equal("exit=0\n", real.Output);
            Assert.EndsWith("/app/sub", real.Pwd, StringComparison.Ordinal);   // 稽核照舊在 working-directory 裡跑

            var missing = RunAudit(workspace, "no/such/folder");
            Assert.True(missing.Exit == 0, missing.ToString());   // 同連結那一格：step 不失敗，exit=2 交給 Enforce gate
            Assert.Contains("::error title=XamlKeys::working-directory does not exist or cannot be entered", missing.Stdout, StringComparison.Ordinal);
            Assert.DoesNotContain("::stop-commands::", missing.Stdout, StringComparison.Ordinal);
            Assert.Null(missing.Pwd);
            Assert.Equal("exit=2\n", missing.Output);
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>Pwd：stub 的 xamlkeys 被呼叫時的目前目錄（沒被呼叫是 null）；Output：GITHUB_OUTPUT 的內容。</summary>
    private sealed record AuditRun(int Exit, string Stdout, string Stderr, string Output, string? Pwd)
    {
        public override string ToString() => $"exit {Exit}\n--- stdout\n{Stdout}\n--- stderr\n{Stderr}\n--- GITHUB_OUTPUT\n{Output}";
    }

    /// <summary>
    /// 用 bash 跑 Run audit 那一步（xamlkeys 換成記下目前目錄、exit 0 的 stub）。工作目錄 = workspace：
    /// 那一步沒寫 working-directory:，composite step 就是從 workspace 開始。RUNNER_OS 只在給了的時候設（CI 上繼承來的拿掉）。
    /// </summary>
    private static AuditRun RunAudit(string workspace, string workingDirectory, string? runnerOs = null)
    {
        var temp = Directory.CreateTempSubdirectory("xk-audit").FullName;
        try
        {
            string Unix(string p) => p.Replace('\\', '/');
            string? Text(string name) => Path.Combine(temp, name) is var f && File.Exists(f) ? File.ReadAllText(f).Replace("\r\n", "\n") : null;
            var script = Path.Combine(temp, "step.sh");
            File.WriteAllText(script, """
                xamlkeys() {
                  pwd > "$RUNNER_TEMP/xk-pwd"
                  return 0
                }

                """.Replace("\r\n", "\n") + Script("Run audit"));

            var psi = new ProcessStartInfo(BashPath())
            {
                WorkingDirectory = workspace,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
            };
            foreach (var a in new[] { "--noprofile", "--norc", "-eo", "pipefail", Unix(script) }) psi.ArgumentList.Add(a);
            psi.Environment["RUNNER_TEMP"] = Unix(temp);
            psi.Environment["GITHUB_WORKSPACE"] = Unix(workspace);
            psi.Environment["GITHUB_OUTPUT"] = Unix(Path.Combine(temp, "github-output"));
            psi.Environment.Remove("RUNNER_OS");
            if (runnerOs is not null) psi.Environment["RUNNER_OS"] = runnerOs;
            psi.Environment["XK_ROOT"] = ".";
            psi.Environment["XK_CONFIG"] = "";
            psi.Environment["XK_BASELINE"] = "";
            psi.Environment["XK_FAIL_ON"] = "";
            psi.Environment["XK_MIN_COVERAGE"] = "";
            psi.Environment["XK_SARIF"] = "false";
            psi.Environment["XK_WORKDIR"] = workingDirectory;
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            Assert.True(p.WaitForExit(30_000), "bash did not finish within 30 seconds");
            return new AuditRun(p.ExitCode, stdout.Result.Replace("\r\n", "\n"), stderr.Result, Text("github-output") ?? "", Text("xk-pwd")?.Trim());
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>step 從 `- name:` 到下一個 `- name:` 的整段 YAML（含 shell:、env: 那些 runner 讀的欄位）。</summary>
    private static string StepBlock(string step)
    {
        var m = Regex.Match(ActionYml, $@"^    - name: {Regex.Escape(step)}\n(?<body>(?:(?!    - name: ).*\n)*)", RegexOptions.Multiline);
        Assert.True(m.Success, $"action.yml: step `{step}` not found");
        return m.Groups["body"].Value;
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

    /// <summary>用 bash 跑一份腳本（工作目錄 = <paramref name="workingDirectory"/>，即 composite step 的預設 workspace）。</summary>
    private static (int Exit, string Output) RunInstallStep(string script, string workingDirectory, Dictionary<string, string> env)
    {
        var psi = new ProcessStartInfo(BashPath())
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in new[] { "--noprofile", "--norc", "-eo", "pipefail", script }) psi.ArgumentList.Add(a);
        foreach (var (k, v) in env) psi.Environment[k] = v;
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        Assert.True(p.WaitForExit(30_000), "bash did not finish within 30 seconds");
        return (p.ExitCode, output.Result + error.Result);
    }

    /// <summary>step 的 `run: |` 內容（去掉 8 格縮排）。</summary>
    private static string Script(string step)
    {
        var m = Regex.Match(ActionYml, $@"^    - name: {Regex.Escape(step)}\n(?:(?!    - name: ).*\n)*?      run: \|\n(?<body>(?:(?:        .*)?\n)*)", RegexOptions.Multiline);
        Assert.True(m.Success, $"action.yml: step `{step}` not found");
        return string.Join("\n", m.Groups["body"].Value.Split('\n').Select(l => l.Length >= 8 ? l[8..] : l.TrimStart()));
    }

    /// <summary>bash：Linux/macOS 用 PATH 上的；Windows 用 Git Bash（從 PATH 上的 git.exe 反推，避開 System32 的 WSL 啟動器）。</summary>
    private static string BashPath()
    {
        if (!OperatingSystem.IsWindows()) return "bash";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            if (File.Exists(Path.Combine(dir, "git.exe")))
                foreach (var relative in new[] { @"..\bin", "", @"..\..\bin" })   // Git\cmd、Git\bin、Git\mingw64\bin
                    if (Path.GetFullPath(Path.Combine(dir, relative, "bash.exe")) is var bash && File.Exists(bash)) return bash;
        var fallback = Path.Combine(Environment.GetEnvironmentVariable("ProgramW6432") ?? @"C:\Program Files", "Git", "bin", "bash.exe");
        return File.Exists(fallback) ? fallback : throw new InvalidOperationException("Git Bash not found; this test needs it");
    }

    /// <summary>Output：stdout 接 stderr；JqArgs：stub 記到的 --arg；Report：跑完之後那個報告檔的內容。</summary>
    private sealed record StepRun(int Exit, string Output, string JqArgs, string Report);

    private static StepRun Run(string step, string workspace, string workingDirectory, string root, string reportName, string report, bool stubJq = false)
    {
        var temp = Directory.CreateTempSubdirectory("xk-action").FullName;
        try
        {
            string Unix(string p) => p.Replace('\\', '/');
            string Text(string name) => Path.Combine(temp, name) is var f && File.Exists(f) ? File.ReadAllText(f).Replace("\r\n", "\n") : "";
            var stub = stubJq
                ? """
                  jq() {
                    while [ "$#" -gt 0 ]; do
                      if [ "$1" = --arg ]; then printf '%s=%s\n' "$2" "$3" >> "$RUNNER_TEMP/jq-args"; fi
                      shift
                    done
                  }

                  """.Replace("\r\n", "\n")
                : "";
            var script = Path.Combine(temp, "step.sh");
            File.WriteAllText(script, stub + Script(step));
            File.WriteAllText(Path.Combine(temp, reportName), report);

            var psi = new ProcessStartInfo(BashPath())
            {
                WorkingDirectory = temp,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,   // 中文 Windows 的預設是 Big5
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
            };
            foreach (var a in new[] { "--noprofile", "--norc", "-eo", "pipefail", Unix(script) }) psi.ArgumentList.Add(a);
            psi.Environment["RUNNER_TEMP"] = Unix(temp);
            psi.Environment["GITHUB_WORKSPACE"] = workspace;
            psi.Environment["XK_ROOT"] = root;
            psi.Environment["XK_WORKDIR"] = workingDirectory;
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            Assert.True(p.WaitForExit(30_000), "bash did not finish within 30 seconds");
            return new StepRun(p.ExitCode, stdout.Result.Replace("\r\n", "\n") + stderr.Result, Text("jq-args"), Text(reportName));
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch (IOException) { }
        }
    }
}
