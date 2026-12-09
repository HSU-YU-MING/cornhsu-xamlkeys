using XamlKeys.Core;
using XamlKeys.Core.Measured;

namespace XamlKeys.Cli;

/// <summary>
/// 讀畫面查找紀錄的入口（<c>--screen</c>）。輸出面刻意只有兩樣：主控台與退出碼。
///
/// ⚠ 沒有 JSON／SARIF／HTML／Markdown／baseline。理由跟 XamlContrast 的量測入口一樣：
/// 那些是凍結面，而它們的每一筆都要一個原始碼位置（<c>File</c>／<c>Line</c>）。一次真的查找失敗
/// 在「同名鍵有多個引用位置」與「鍵名是執行期組出來的」兩種情況下**沒有**唯一位置，
/// 硬塞一個就是編造。所以那些旗標配 <c>--screen</c> 一律是用法錯誤（exit 2），不是悄悄忽略。
/// </summary>
internal static class Recorded
{
    internal static int Run(string root, IReadOnlyList<string> screenPaths, string fingerprintPath,
                            Config config, bool showInfo)
    {
        List<ScreenRecording> screens;
        ScreenFingerprint expected;
        try
        {
            using var fp = File.OpenRead(fingerprintPath);
            expected = ScreenRecording.ReadFingerprint(fp);

            screens = [];
            foreach (var path in screenPaths)
            {
                using var input = File.OpenRead(path);
                screens.Add(ScreenRecording.Read(input, path));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                      or System.Text.Json.JsonException or InvalidDataException)
        {
            // 輸入檔壞掉是 exit 2（用法／輸入錯誤），不是 exit 1（有違規）——
            // CI 上這兩件事要修的東西完全不同。
            Console.Error.WriteLine($"cannot read screen data: {Report.OneLine(ex.Message)}");
            return 2;
        }

        // ⚠ 指紋對不上 = exit 3，不是 exit 2。檔案讀得起來、格式也對，但這份資料不是這些工具、
        //   這個 commit 量出來的 —— 說不出「數字變了是因為工具改了還是 App 改了」。
        foreach (var screen in screens)
        {
            if (screen.Fingerprint.Matches(expected)) continue;
            Console.Error.WriteLine(
                $"result is not trustworthy: the fingerprint in {Report.LineStart(screen.Path)} " +
                $"does not match {Report.LineStart(fingerprintPath)}");
            return 3;
        }

        // 靜態引用是為了把紀錄接回原始碼位置（開工指令 2.2）。零 XAML 保護照用靜態入口那一套 ——
        // 掃不到鍵的時候這個接合沒有意義，而「接不上」會讓每一筆都看起來像執行期組出來的鍵名。
        //
        // ⚠ 看的是 ReferencesIncomplete，不是 Untrustworthy：後者還包含合併鏈的解析率，而那一條
        //   **只**關於 unused —— 這個入口完全沒有計算 unused。拿它擋，示範專案（合併解析率 66.7%）
        //   就會在一個跟查找紀錄無關的數字上 exit 3。
        var statics = Analyzer.Run(root, config, collectReferences: true);
        if (statics.ReferencesIncomplete(out var reason))
        {
            Console.Error.WriteLine($"result is not trustworthy: {Report.OneLine(reason)}");
            return 3;
        }

        var result = LookupAudit.Run(screens, statics.CollectedReferences);
        Print(result, showInfo);
        return Decide(result);
    }

    private static void Print(LookupResultSet r, bool showInfo)
    {
        var o = Console.Out;
        o.WriteLine($"screens: {r.Themes.Count} theme(s) recorded " +
                    $"({string.Join(", ", r.Themes.Select(Report.OneLine))})");
        o.WriteLine($"recorded lookups: {r.Decided} decided, {r.ReportedUnknown} reported unknown");

        foreach (var v in r.Violations)
        {
            // ⚠ 指的是「某一個主題的某一次查找」，不是那個鍵 —— 同一個鍵在淺色查到、深色查不到的時候，
            //   指著鍵名會讓人去改一個在淺色下完全正常的定義。
            o.WriteLine($"  !! FAIL {Report.OneLine(v.Key)}  not found at runtime  " +
                        $"[{Report.OneLine(v.Theme)}]  {Report.OneLine(v.ControlId)}");
            if (v.NoStaticReference)
                o.WriteLine("      no static reference to this key (the name is built at runtime)");
            else if (v.Ambiguous)
            {
                o.WriteLine($"      {v.Candidates.Count} possible reference site(s), not narrowed down:");
                foreach (var c in v.Candidates)
                    o.WriteLine($"      - {Report.LineStart(c.File)}:{c.Line} ({c.Kind})");
            }
            else
                o.WriteLine($"      {Report.LineStart(v.Candidates[0].File)}:{v.Candidates[0].Line} " +
                            $"({v.Candidates[0].Kind})");
        }

        // 每一條寬鬆的路都要有計數（憲法第 2 條）。預設只印有發生的那幾條。
        var reasons = new (LookupGap Gap, string Label)[]
        {
            (LookupGap.ReportedUnknown, "reported-unknown"),
            (LookupGap.KeyNeverObserved, "key-never-observed"),
            (LookupGap.NoLookupSection, "no-lookup-section"),
            (LookupGap.NoLookupReached, "no-lookup-reached"),
        };
        var present = reasons.Where(x => r.CountOf(x.Gap) > 0).ToList();
        if (present.Count > 0)
        {
            o.WriteLine("  not decided:");
            foreach (var (gap, label) in present)
                o.WriteLine($"    {label,-24}  {r.CountOf(gap)}");
        }

        if (showInfo)
            foreach (var g in r.Gaps)
                o.WriteLine($"    info {Report.OneLine(g.Where)}  [{Report.OneLine(g.Theme)}]");

        o.WriteLine($"decided: {r.CoveragePercent:F1}% of the recorded lookups " +
                    $"({r.Decided} of {r.Decided + r.ReportedUnknown})");
    }

    private static int Decide(LookupResultSet r)
    {
        // ⚠ 順序跟靜態入口一樣：「不可信」排在「有違規」前面。
        //   一次都沒判定到的時候 violations 必然是空的 —— 綠燈放行就是謊報健康。
        if (r.Decided == 0) return 3;

        // Gaps 一條都不擋版（第一不變量）。只有匯出端明寫 NotFound 的那幾次會擋。
        //
        // ⚠ --fail-on 在這個入口沒有作用，而且是刻意的：一次量到的查找失敗只有一個等級（fail）。
        //   「畫面用了備援值、看起來正常」不是減輕的理由 —— 原始的失敗要保留（開工指令 2.1）。
        //   這裡沒有 warn 級的結果可以讓 --fail-on warn 多抓到，也沒有理由讓 --fail-on fail 少抓。
        return r.Violations.Count > 0 ? 1 : 0;
    }
}
