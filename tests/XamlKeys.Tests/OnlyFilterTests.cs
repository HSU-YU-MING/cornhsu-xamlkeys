using Core = XamlKeys.Core;

namespace XamlKeys.Tests;

/// <summary>
/// --only 的縮小語意（<see cref="Core.AnalysisResult.KeepOnly"/>）。四件套對齊那一項。
///
/// 守的是「篩掉之後不會變成假通過，也不會把真實的債刪掉」：
///   1. 有檔案歸屬的東西跟著縮（finding、解析失敗、無法解析的位置、無效的 ignore、動態鍵位置）。
///   2. 計數器**不縮**：解析率是 exit 3 那道門，分母縮到一個資料夾那道門就沒意義了。
///      unusedDefinitions 不算計數器：它是「留下來的 unused finding 涵蓋幾個定義」，跟著縮。
///   3. 對不到任何檔要回報 —— 路徑打錯會得到 0 條 finding、exit 0，一個綠燈的假通過。
///
/// --only 搭 --write-baseline 的拒收與「不算 stale」在 <see cref="CliContractTests"/>：
/// 那兩條是 Program.cs 的判定順序，Core 碰不到。
/// </summary>
public class OnlyFilterTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "xamlkeys-only-root");

    private static Core.Finding Find(string file) => new()
    {
        Kind = Core.FindingKind.DanglingStatic,
        Severity = Core.Severity.Fail,
        Key = "K",
        Location = new Core.SourceLocation(file, 1),
        Message = "x",
    };

    private static Core.AnalysisResult Result()
    {
        var r = new Core.AnalysisResult { Root = Root, Config = new Core.Config() };
        r.Findings.AddRange([Find("Views/Main.xaml"), Find("Views/Dialogs/Save.xaml"), Find("Legacy/Old.xaml")]);
        r.ParseErrors.AddRange([new Core.ParseError("Views/Broken.xaml", "bad"), new Core.ParseError("Legacy/Broken.xaml", "bad")]);
        r.UnresolvedSites.AddRange([new Core.SourceLocation("Views/App.xaml", 3), new Core.SourceLocation("Legacy/App.xaml", 4)]);
        r.InvalidIgnores.Add(new Core.SourceLocation("Legacy/Old.xaml", 9));
        r.KeysDefined = 40;
        r.References = 90;
        r.MergeEdges = 6;
        r.MergeEdgesResolved = 4;
        r.XamlFiles = 7;
        return r;
    }

    [Fact]
    public void Only_a_file_keeps_just_that_files_findings()
    {
        var r = Result();
        r.KeepOnly(["Views/Main.xaml"], out var unmatched);
        Assert.Empty(unmatched);
        Assert.Equal(["Views/Main.xaml"], r.Findings.Select(f => f.Location.File));
    }

    [Fact] // 資料夾：底下全部，含更深的層
    public void Only_a_folder_keeps_everything_under_it()
    {
        var r = Result();
        r.KeepOnly(["Views"], out _);
        Assert.Equal(["Views/Main.xaml", "Views/Dialogs/Save.xaml"], r.Findings.Select(f => f.Location.File));
    }

    [Fact] // 整段比對：Views 不會配到 ViewsOld
    public void A_folder_name_matches_whole_segments_only()
    {
        var r = new Core.AnalysisResult { Root = Root, Config = new Core.Config() };
        r.Findings.AddRange([Find("Views/Main.xaml"), Find("ViewsOld/Main.xaml")]);
        r.KeepOnly(["Views"], out var unmatched);
        Assert.Empty(unmatched);
        Assert.Equal(["Views/Main.xaml"], r.Findings.Select(f => f.Location.File));
    }

    [Fact]
    public void Several_onlys_are_unioned()
    {
        var r = Result();
        r.KeepOnly(["Views/Main.xaml", "Legacy"], out var unmatched);
        Assert.Empty(unmatched);
        Assert.Equal(["Views/Main.xaml", "Legacy/Old.xaml"], r.Findings.Select(f => f.Location.File));
    }

    [Fact] // Windows 上 views\ 與 Views\ 是同一個目錄
    public void Matching_ignores_case()
    {
        var r = Result();
        r.KeepOnly(["VIEWS/main.XAML"], out var unmatched);
        Assert.Empty(unmatched);
        Assert.Single(r.Findings);
    }

    [Fact] // shell 展開出來的完整路徑也要收
    public void An_absolute_path_under_the_root_is_accepted()
    {
        var r = Result();
        r.KeepOnly([Path.Combine(Root, "Views", "Main.xaml")], out var unmatched);
        Assert.Empty(unmatched);
        Assert.Single(r.Findings);
    }

    [Fact] // 有檔案歸屬的其他清單也跟著縮 —— 不然報告會指到沒在看的檔案
    public void The_other_file_attributed_lists_narrow_too()
    {
        var r = Result();
        r.KeepOnly(["Views"], out _);
        Assert.Equal(["Views/Broken.xaml"], r.ParseErrors.Select(e => e.File));
        Assert.Equal(["Views/App.xaml"], r.UnresolvedSites.Select(l => l.File));
        Assert.Empty(r.InvalidIgnores);     // 那一條在 Legacy
    }

    [Fact] // ⚠ 重點：計數器不縮。解析率是 exit 3 那道門,把分母縮到一個資料夾
           // 那道門就失去意義 —— 而它守的正是「工具其實沒看懂這個專案」
    public void The_project_wide_counters_are_not_narrowed()
    {
        var r = Result();
        r.KeepOnly(["Views/Main.xaml"], out _);
        Assert.Equal(40, r.KeysDefined);
        Assert.Equal(90, r.References);
        Assert.Equal(6, r.MergeEdges);
        Assert.Equal(4, r.MergeEdgesResolved);
        Assert.Equal(7, r.XamlFiles);
    }

    [Fact] // ⚠ unusedDefinitions 不是計數器，是「這些 unused finding 涵蓋幾個定義」—— 跟著 finding 縮。
           //   2026-12-24 稽核：以前不縮，於是 --only 一個沒有 unused 的資料夾也會印
           //   「the 0 unused finding(s) cover 22 definition(s)」，summary.unusedDefinitions 也是全專案的
    public void Unused_definitions_follow_the_unused_findings_that_were_kept()
    {
        var r = Core.Analyzer.Run(TestPaths.Demo, new Core.Config());
        var unused = r.Findings.Where(f => f.Kind == Core.FindingKind.Unused).ToList();
        Assert.True(r.UnusedDefinitions > unused.Count, "the demo needs a key defined in more than one dictionary");
        var keptFile = unused.First(f => f.Definitions > 1).Location.File;

        r.KeepOnly([keptFile], out _);

        var kept = r.Findings.Where(f => f.Kind == Core.FindingKind.Unused).ToList();
        Assert.Equal(kept.Sum(f => f.Definitions), r.UnusedDefinitions);

        // 而一個沒有 unused 的範圍是 0，結尾那句 note 也不出現
        var other = Core.Analyzer.Run(TestPaths.Demo, new Core.Config());
        var noUnused = other.Findings.First(f => other.Findings.All(g => g.Kind != Core.FindingKind.Unused
                                                                        || g.Location.File != f.Location.File)).Location.File;
        other.KeepOnly([noUnused], out _);
        Assert.Equal(0, other.UnusedDefinitions);
        var console = new StringWriter();
        Core.Report.WriteConsole(console, other, showInfo: false);
        Assert.DoesNotContain("definition(s) -- a key name defined in several dictionaries", console.ToString());
    }

    [Fact] // 對不到就要回報：呼叫端靠這個把它變成 exit 2,而不是 0 條 finding 的 exit 0
    public void A_value_that_matches_nothing_is_reported()
    {
        var r = Result();
        r.KeepOnly(["Views/Nope.xaml"], out var unmatched);
        Assert.Equal(["Views/Nope.xaml"], unmatched);
        Assert.Empty(r.Findings);
    }

    [Fact]
    public void One_bad_value_among_good_ones_is_still_reported()
    {
        Result().KeepOnly(["Views", "Nope"], out var unmatched);
        Assert.Equal(["Nope"], unmatched);
    }
}
