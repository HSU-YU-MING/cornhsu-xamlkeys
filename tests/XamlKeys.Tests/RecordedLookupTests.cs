using System.Text.Json;
using XamlKeys.Core;
using XamlKeys.Core.Measured;

namespace XamlKeys.Tests;

/// <summary>
/// 讀畫面查找紀錄的入口（<c>--screen</c>）。
///
/// 這裡的重點全部是第一不變量的一個面：<b>「這次沒看到」永遠不能變成「找不到」。</b>
/// 這支工具最嚴重的失敗模式不是漏報，是叫人刪掉其實有用的東西 —— 而「沒打開過的對話框裡的鍵」
/// 跟「真的不存在的鍵」在靜態分析眼裡長得一模一樣。
///
/// 共用樣本那幾個案例刻意拿 <c>expectations.json</c> 的 XamlKeys 那一欄當答案，而不是自己寫一份：
/// 上游改了那張表、副本沒跟著換，這裡就會紅在「我的答案跟格式說的不一樣」。
/// 2026-12-09 那次漂移（五格 text-contrast 一直要求消費端拿不該評分的欄位評分）就是這樣對出來的。
/// </summary>
public class RecordedLookupTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("xamlkeys-recorded");
    public void Dispose() => _dir.Delete(true);

    private static string Shared => Path.Combine(TestPaths.RepoRoot, "samples", "shared-screens");

    private const string Ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                              "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";

    private void Put(string rel, string content)
    {
        var path = Path.Combine(_dir.FullName, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    /// <summary>一個最小但合法的專案：定義 AccentBrush，兩個視窗各引用它一次。</summary>
    private AnalysisResult Project(string extraWindow = "<Grid />")
    {
        Put("App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>" +
                          "<OutputType>WinExe</OutputType></PropertyGroup></Project>");
        Put("App.xaml", $"<Application {Ns}><Application.Resources>" +
                        "<SolidColorBrush x:Key=\"AccentBrush\" Color=\"#0A7\" />" +
                        "<SolidColorBrush x:Key=\"DialogOnlyBrush\" Color=\"#F0F\" />" +
                        "</Application.Resources></Application>");
        Put("Main.xaml", $"<Window {Ns}><Grid Background=\"{{DynamicResource AccentBrush}}\" /></Window>");
        Put("Dialog.xaml", $"<Window {Ns}><Grid Background=\"{{DynamicResource DialogOnlyBrush}}\" />" +
                           $"{extraWindow}</Window>");
        return Analyzer.Run(_dir.FullName, new Config(), collectReferences: true);
    }

    /// <summary>靜態那邊一個懸空判定都沒有 —— 絕大多數案例的前提，所以給個名字。
    /// ⚠ 刻意是個具名常數而不是在每個呼叫點寫 <c>[]</c>：那樣會讓「這個案例沒有要對帳」
    /// 看起來像「忘了傳」。</summary>
    internal static readonly IReadOnlySet<string> NoDangling = new HashSet<string>(StringComparer.Ordinal);

    [Fact] // 2026-12-15 補的對帳（四件套工作清單第 4 項）。在這之前這個入口收了靜態引用，
           // 卻只拿來當「鍵 → 原始碼位置」的索引 —— 靜態的判定跟紀錄的狀態從來沒有被比過，
           // 所以這個入口整個是匯出端的一面之詞。照 XamlFit 的形狀：對不上是不可信，不是 fail。
    public void A_key_the_recording_resolved_but_this_tool_calls_dangling_is_a_disagreement()
    {
        var statics = Project();
        var result = LookupAudit.Run(
            [Screen("light", ("grid", "AccentBrush", "Found"))],
            statics.CollectedReferences,
            new HashSet<string>(StringComparer.Ordinal) { "AccentBrush" });

        // 判定還是算一次（App 真的查到了），而且不是違規 —— 錯的是這支工具，不是使用者。
        Assert.Equal(1, result.Decided);
        Assert.Empty(result.Violations);

        var d = Assert.Single(result.Disagreements);
        Assert.Equal("AccentBrush", d.Key);
        Assert.Equal("light", d.Theme);
        Assert.Equal("grid", d.ControlId);
        Assert.NotEmpty(d.Candidates); // 指得出是哪一行說它懸空的，不然使用者無從查起
    }

    [Fact] // ⚠ 反方向刻意**不是**打架，而這一條就是釘住那個「刻意」：紀錄說找不到、靜態說定義得到，
           // 正是 out-of-scope 在講的事（鍵存在，但那個控制項的作用域看不見它）—— 兩邊都對。
           // 做成打架的話，每一個真的 out-of-scope 都會變成 exit 3，而那條路一天到晚亮紅燈就會被關掉。
    public void A_key_the_recording_missed_but_this_tool_can_define_is_not_a_disagreement()
    {
        var statics = Project();

        // ⚠ 兩邊**一致**的案例：靜態說懸空、紀錄也說找不到。這一條刻意把鍵放進懸空集合 ——
        //   傳空集合的話，不管條件寫成什麼樣子都不會有 disagreement，這個測試就釘不住任何東西。
        var result = LookupAudit.Run(
            [Screen("dark", ("grid", "AccentBrush", "NotFound"))],
            statics.CollectedReferences,
            new HashSet<string>(StringComparer.Ordinal) { "AccentBrush" });

        Assert.Empty(result.Disagreements); // 兩邊同意，沒有東西打架
        Assert.Single(result.Violations);   // 查找失敗照樣擋版

        // 而且它算對過帳了 —— 靜態有這個鍵的引用，兩邊的答案真的被比過。
        Assert.Equal(1, result.CrossChecked);
    }

    [Fact] // 對帳率：鍵名是執行期組出來的時候靜態一筆引用都沒有，那一次查找只有匯出端的一面之詞。
           // ⚠ 它照樣算判定（Decided），所以光看判定率看不出這件事 —— 這就是要有第二個數字的理由。
    public void A_lookup_with_no_static_reference_counts_as_decided_but_not_as_cross_checked()
    {
        var statics = Project();
        var result = LookupAudit.Run(
            [Screen("light", ("grid", "AccentBrush", "Found"), ("grid", "BuiltAtRuntime42", "Found"))],
            statics.CollectedReferences,
            NoDangling);

        Assert.Equal(2, result.Decided);
        Assert.Equal(1, result.CrossChecked);
        Assert.Equal(50.0, result.CrossCheckedPercent);
    }

    private static ScreenRecording Screen(string theme, params (string Control, string Key, string State)[] lookups)
    {
        var controls = lookups
            .GroupBy(l => l.Control, StringComparer.Ordinal)
            .Select(g => new
            {
                id = g.Key,
                resourceLookups = g.Select(l => new { key = l.Key, result = new { state = l.State } }).ToArray(),
            })
            .ToArray();

        var screen = new
        {
            screenFormatVersion = 1,
            runId = "11111111-1111-4111-8111-111111111111",
            fingerprint = Fingerprint,
            combination = new
            {
                platform = "windows",
                language = "en",
                theme,
                scenario = "preferences",
                controlState = "default",
                translationMode = "real",
                size = new { width = 800.0, height = 600.0 },
                scale = 1.0,
            },
            controls,
        };
        var json = JsonSerializer.Serialize(screen);
        using var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        return ScreenRecording.Read(input, $"{theme}.json");
    }

    /// <summary>指紋直接拿共用樣本裡那一份真的 —— 自己捏一個就會跟格式漂開（第一版捏的那個連綱要都
    /// 過不了：欄位其實叫 appCommit／exporterVersion，tools 的值是物件不是字串）。</summary>
    private static readonly JsonElement Fingerprint =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(Shared, "pass.json")))
            .RootElement.GetProperty("fingerprint").Clone();

    // ── 開工指令 §8 的三個驗收案例 ──────────────────────────────────────────

    [Fact]
    public void A_key_found_in_light_and_missing_in_dark_points_at_the_dark_lookup()
    {
        var statics = Project();
        var result = LookupAudit.Run(
            [Screen("light", ("grid", "AccentBrush", "Found")),
             Screen("dark", ("grid", "AccentBrush", "NotFound"))],
            statics.CollectedReferences, NoDangling);

        var v = Assert.Single(result.Violations);
        // 指著那一次查找，不是指著那個鍵 —— 淺色下它完全正常。
        Assert.Equal("dark", v.Theme);
        Assert.Equal("AccentBrush", v.Key);
        Assert.Equal("grid", v.ControlId);
        Assert.Equal(2, result.Decided);
    }

    [Fact]
    public void A_key_used_only_in_a_dialog_that_never_opened_is_counted_and_never_gates()
    {
        var statics = Project();
        // 這次執行只走到 Main 的那個查找；Dialog 根本沒打開。
        var result = LookupAudit.Run([Screen("light", ("grid", "AccentBrush", "Found"))],
                                     statics.CollectedReferences, NoDangling);

        Assert.Empty(result.Violations);
        var gap = Assert.Single(result.GapsBy(LookupGap.KeyNeverObserved));
        Assert.Equal("DialogOnlyBrush", gap.Where);
    }

    [Fact]
    public void The_same_key_referenced_from_two_places_lists_both_candidates()
    {
        // Dialog 也引用 AccentBrush：同名鍵有兩個引用位置。
        var statics = Project("<Border Background=\"{DynamicResource AccentBrush}\" />");
        var result = LookupAudit.Run([Screen("dark", ("grid", "AccentBrush", "NotFound"))],
                                     statics.CollectedReferences, NoDangling);

        var v = Assert.Single(result.Violations);
        Assert.True(v.Ambiguous, "同名鍵有多個位置時要列候選，不要挑一個");
        Assert.Equal(2, v.Candidates.Count);
        Assert.Equal(["Dialog.xaml", "Main.xaml"], v.Candidates.Select(c => Path.GetFileName(c.File)).ToArray());
    }

    // ── 第一不變量 ───────────────────────────────────────────────────────────

    [Fact]
    public void A_lookup_the_exporter_could_not_decide_is_never_a_violation()
    {
        var statics = Project();
        var result = LookupAudit.Run([Screen("light", ("grid", "AccentBrush", "Unknown"))],
                                     statics.CollectedReferences, NoDangling);

        Assert.Empty(result.Violations);
        Assert.Equal(1, result.CountOf(LookupGap.ReportedUnknown));
        // 說不知道的那一次不算判定過 —— 判定率要看得出來。
        Assert.Equal(0, result.Decided);
        Assert.Equal(0, result.CoveragePercent);
    }

    [Fact]
    public void A_control_with_no_lookup_section_is_told_apart_from_one_that_reached_none()
    {
        var statics = Project();
        var noSection = """
            {"screenFormatVersion":1,"runId":"11111111-1111-4111-8111-111111111111",
             "fingerprint":FP,
             "combination":{"platform":"windows","language":"en","theme":"light","scenario":"preferences",
                            "controlState":"default","translationMode":"real",
                            "size":{"width":800.0,"height":600.0},"scale":1.0},
             "controls":[{"id":"a","accessibility":{"state":"observed","name":"Save","role":"button"}},
                         {"id":"b","accessibility":{"state":"observed","name":"Cancel","role":"button"},"resourceLookups":[]}]}
            """.Replace("FP", JsonSerializer.Serialize(Fingerprint));

        using var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(noSection));
        var screen = ScreenRecording.Read(input, "both.json");
        var result = LookupAudit.Run([screen], statics.CollectedReferences, NoDangling);

        // 「這個匯出端不記查找」與「這次一次都沒走到」是兩件事，收斂成一樣就看不出該修哪一邊。
        // ⚠ 控制項 a 必須帶另一段（這裡放 accessibility）—— 格式第 1.9 條要求每個控制項至少有一段量測，
        //   所以「完全沒有任何一段」的控制項根本不合法，不是這支工具要處理的狀態。
        //   控制項 b 也一樣：只有一個空的 resourceLookups 不算量測（綱要 2026-12-24 起），所以也帶 accessibility。
        Assert.Equal(1, result.CountOf(LookupGap.NoLookupSection));
        Assert.Equal(1, result.CountOf(LookupGap.NoLookupReached));
        Assert.Empty(result.Violations);
    }

    [Fact]
    public void A_runtime_built_key_name_still_reports_the_failure_without_a_location()
    {
        var statics = Project();
        var result = LookupAudit.Run([Screen("light", ("grid", "Icon_Save", "NotFound"))],
                                     statics.CollectedReferences, NoDangling);

        var v = Assert.Single(result.Violations);
        Assert.True(v.NoStaticReference);
        Assert.Empty(v.Candidates);
    }

    // ── 共用樣本：答案來自 expectations.json ─────────────────────────────────

    [Theory]
    [InlineData("pass.json")]
    [InlineData("violation.json")]
    [InlineData("missing.json")]
    [InlineData("colours-only.json")]
    [InlineData("colours-measured.json")]
    [InlineData("operation-complete.json")]
    [InlineData("operation-interrupted.json")]
    public void The_shared_samples_get_the_verdict_the_format_says_they_should(string sample)
    {
        var expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(Shared, "expectations.json")))
            .RootElement.GetProperty("samples").GetProperty(sample)
            .GetProperty("resource-key-resolves").GetString();

        using var input = File.OpenRead(Path.Combine(Shared, sample));
        var screen = ScreenRecording.Read(input, sample);
        var result = LookupAudit.Run([screen], [], NoDangling);

        var actual = result.Violations.Count > 0 ? "rule-violation"
                   : result.Decided > 0 ? "pass"
                   : "missing-measurement";
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Every_shared_sample_is_covered_by_a_case_here()
    {
        // 上游加了新樣本、這裡沒跟上的話，上面那個 Theory 會靜靜地少跑一個案例。
        var samples = JsonDocument.Parse(File.ReadAllText(Path.Combine(Shared, "expectations.json")))
            .RootElement.GetProperty("samples").EnumerateObject().Select(p => p.Name)
            .OrderBy(s => s, StringComparer.Ordinal).ToArray();
        var covered = typeof(RecordedLookupTests)
            .GetMethod(nameof(The_shared_samples_get_the_verdict_the_format_says_they_should))!
            .GetCustomAttributes(typeof(InlineDataAttribute), false)
            .Cast<InlineDataAttribute>()
            .Select(a => (string)a.GetData(null!).Single().Single()!)
            .OrderBy(s => s, StringComparer.Ordinal).ToArray();

        Assert.Equal(samples, covered);
    }

    // ── 輸入檔錯誤與指紋 ─────────────────────────────────────────────────────

    [Fact]
    public void An_unknown_lookup_state_is_an_input_error()
    {
        var json = """
            {"screenFormatVersion":1,"runId":"11111111-1111-4111-8111-111111111111",
             "fingerprint":FP,
             "combination":{"platform":"windows","language":"en","theme":"light","scenario":"preferences",
                            "controlState":"default","translationMode":"real",
                            "size":{"width":800.0,"height":600.0},"scale":1.0},
             "controls":[{"id":"a","resourceLookups":[{"key":"K","result":{"state":"Maybe"}}]}]}
            """.Replace("FP", JsonSerializer.Serialize(Fingerprint));

        using var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        Assert.Throws<InvalidDataException>(() => ScreenRecording.Read(input, "bad.json"));
    }

    [Fact]
    public void The_fingerprint_ignores_formatting_but_not_values()
    {
        var a = Screen("light", ("grid", "AccentBrush", "Found")).Fingerprint;
        var b = Screen("dark", ("grid", "AccentBrush", "Found")).Fingerprint;
        Assert.True(a.Matches(b), "同一份指紋在兩個主題的檔案裡要算對得上");

        var changed = Fingerprint.GetRawText()
            .Replace("1111111111111111111111111111111111111111", new string('b', 40));
        using var other = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(changed));
        Assert.False(a.Matches(ScreenRecording.ReadFingerprint(other)), "appCommit 不一樣就不能算對得上");
    }
}

/// <summary>
/// 惡意輸入的實證（開工指令 §8 最後一項）。那份 JSON 是另一台電腦上的 App 跑出來的，
/// 鍵名、控制項 ID、主題名稱都不能信。
///
/// 實查格式之後發現可攻擊面比想像的小，而且**是格式自己擋掉的**：
/// <c>control.id</c> 與 <c>combination.theme</c> 的樣式是 <c>^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$</c>，
/// 連空白、冒號、方括號、<c>@</c> 都進不來；<c>resourceLookup.key</c> 的樣式只擋換行。
/// 所以真正要靠程式守的只有鍵名這一個欄位 —— 下面每一條都指明是誰擋的。
/// </summary>
public class RecordedLookupHostileInputTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("xamlkeys-recorded-hostile");
    public void Dispose() => _dir.Delete(true);

    private static string Shared => Path.Combine(TestPaths.RepoRoot, "samples", "shared-screens");

    private static string Screen(string key, string controlId = "grid", string theme = "light")
    {
        var fingerprint = JsonDocument.Parse(File.ReadAllText(Path.Combine(Shared, "pass.json")))
            .RootElement.GetProperty("fingerprint").GetRawText();
        return $@"{{""screenFormatVersion"":1,""runId"":""11111111-1111-4111-8111-111111111111"",
          ""fingerprint"":{fingerprint},
          ""combination"":{{""platform"":""windows"",""language"":""en"",""theme"":{JsonSerializer.Serialize(theme)},
                          ""scenario"":""preferences"",""controlState"":""default"",""translationMode"":""real"",
                          ""size"":{{""width"":800.0,""height"":600.0}},""scale"":1.0}},
          ""controls"":[{{""id"":{JsonSerializer.Serialize(controlId)},
                        ""resourceLookups"":[{{""key"":{JsonSerializer.Serialize(key)},
                                             ""result"":{{""state"":""NotFound""}}}}]}}]}}";
    }

    private static ScreenRecording Read(string json)
    {
        using var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        return ScreenRecording.Read(input, "hostile.json");
    }

    [Fact]
    public void A_key_name_with_a_newline_is_rejected_by_the_format_itself()
    {
        // `x:Key="A&#10;::error::..."` 是合法的 XAML，但在共用格式裡不是合法的鍵名
        // （resourceLookup.key 的樣式是 ^[^\r\n]+$）。擋在這裡最好：根本進不到任何輸出。
        Assert.Throws<InvalidDataException>(() => Read(Screen("A\n::error::set-output name=x")));
    }

    [Theory]
    [InlineData("gr id")]
    [InlineData("[x](http://example.com)")]
    [InlineData("@someone")]
    [InlineData("a\n::error::x")]
    public void A_hostile_control_id_is_rejected_by_the_format_itself(string id)
    {
        // nodeId 的樣式只收字母數字與 . _ - —— Markdown 的連結語法與 @ 提及都構不出來。
        Assert.Throws<InvalidDataException>(() => Read(Screen("K", controlId: id)));
    }

    [Fact]
    public void A_hostile_theme_name_is_rejected_by_the_format_itself()
    {
        Assert.Throws<InvalidDataException>(() => Read(Screen("K", theme: "da rk")));
    }

    [Fact]
    public void A_key_name_that_looks_like_a_ci_command_never_reaches_the_start_of_a_line()
    {
        // 格式允許這個鍵名（沒有換行），所以這一條要靠輸出守：GitHub Actions 會先去掉行首空白
        // 再判斷 `::` 指令，所以只縮排不夠 —— 前面要有固定的非空白字元。
        var screen = Read(Screen("::error::set-output name=x"));
        var lookup = Assert.Single(Assert.Single(screen.Controls).Lookups!);
        Assert.Equal("::error::set-output name=x", lookup.Key);

        var result = LookupAudit.Run([screen], [], RecordedLookupTests.NoDangling);
        var line = $"  !! FAIL {Report.OneLine(Assert.Single(result.Violations).Key)}  not found at runtime";
        Assert.StartsWith("  !! FAIL ", line);
        Assert.DoesNotContain("\n::", line);
        // 去掉行首空白之後第一個字元仍然不是冒號 —— 這才是 Actions 真正看的東西。
        Assert.StartsWith("!!", line.TrimStart());
    }

    [Theory]
    [InlineData("--md")]
    [InlineData("--msbuild")]
    [InlineData("--json")]
    [InlineData("--sarif")]
    [InlineData("--html")]
    [InlineData("--baseline")]
    [InlineData("--write-baseline")]
    public void The_report_outputs_cannot_be_reached_from_the_screen_entry_at_all(string flag)
    {
        // §8 要求證明主控台、--msbuild、--md 三種輸出都沒被操弄。後兩種的答案比「有消毒」更強：
        // 它們配 --screen 是用法錯誤（exit 2），所以惡意字串連產生 Markdown 或 MSBuild 診斷的機會都沒有。
        // 這裡真的跑 CLI —— 讀 Program.cs 的字串只證明程式碼長什麼樣，不證明它會那樣跑。
        var screen = Path.Combine(_dir.FullName, "screen.json");
        File.WriteAllText(screen, Screen("::error::set-output name=x"));
        var fingerprint = Path.Combine(_dir.FullName, "fingerprint.json");
        File.WriteAllText(fingerprint, JsonDocument.Parse(File.ReadAllText(Path.Combine(Shared, "pass.json")))
            .RootElement.GetProperty("fingerprint").GetRawText());

        var list = Path.Combine(_dir.FullName, "expectations.json");
        File.WriteAllText(list, """{"scenarioFormatVersion":1,"scenario":"preferences","requiredControls":["grid"],"requiredRules":{"XamlKeys":["resource-key-resolves"]}}""");

        string[] tail = ["--expect-fingerprint", fingerprint, "--expectations", list];
        string[] args = flag is "--msbuild"
            ? [_dir.FullName, "--screen", screen, .. tail, flag]
            : [_dir.FullName, "--screen", screen, ..tail, flag,
               Path.Combine(_dir.FullName, "out.txt")];

        var (exit, stdout, stderr) = RunCli(args);
        Assert.Equal(2, exit);
        // 要的是「這個旗標配不上這個入口」那句，不是隨便一個 exit 2 ——
        // --stale 沒給 --baseline 也會 exit 2，但那是另一件事。
        Assert.Contains($"{flag} is not supported with --screen", stderr, StringComparison.Ordinal);
        // 悄悄忽略才是真正危險的：使用者以為自己拿到了報告。
        Assert.DoesNotContain("::error::", stdout, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_dir.FullName, "out.txt")), "不該寫出任何報告");
    }

    private static (int Exit, string Out, string Err) RunCli(params string[] args)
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
        var o = p.StandardOutput.ReadToEnd();
        var e = p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, o, e);
    }
}
