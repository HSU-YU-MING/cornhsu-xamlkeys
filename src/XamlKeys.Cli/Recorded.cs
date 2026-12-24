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
                            string expectationsPath, Config config, bool showInfo, Lang lang)
    {
        List<ScreenRecording> screens;
        ScreenFingerprint expected;
        Expectations list;
        try
        {
            using var fp = File.OpenRead(fingerprintPath);
            expected = ScreenRecording.ReadFingerprint(fp);

            using var ex = File.OpenRead(expectationsPath);
            list = Expectations.Read(ex, expectationsPath);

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

        // 清單點名的規則這個版本給不出來 —— 清單與工具版本對不上，是輸入錯誤（exit 2）。
        // ⚠ 不要降級成警告：清單要的那條規則沒跑，而這支照樣 exit 0 的話，
        //   四支合起來的那份報告就少一條判定，卻看不出少了哪一條。
        if (list.UnsupportedRules() is { Count: > 0 } unsupported)
        {
            Console.Error.WriteLine(
                $"the scenario list asks {Expectations.ToolName} for rule(s) this version does not have: " +
                string.Join(", ", unsupported.Select(Report.OneLine)) +
                $" (this version has {Expectations.RuleName})");
            return 2;
        }

        // 清單與畫面資料講的不是同一個情境 —— 檔案都讀得起來，但配錯了對。
        // ⚠ 這是 exit 2 不是 exit 3：不是「量到的不可信」，是「你給錯檔了」。
        foreach (var screen in screens)
        {
            if (string.Equals(screen.Combination.Scenario, list.Scenario, StringComparison.Ordinal)) continue;
            Console.Error.WriteLine(
                $"{Report.LineStart(screen.Path)} records scenario " +
                $"{Report.OneLine(screen.Combination.Scenario)}, but " +
                $"{Report.LineStart(expectationsPath)} is the list for " +
                $"{Report.OneLine(list.Scenario)}");
            return 2;
        }

        // ⚠ 指紋對不上 = exit 3，不是 exit 2。檔案讀得起來、格式也對，但這份資料不是這些工具、
        //   這個 commit 量出來的 —— 說不出「數字變了是因為工具改了還是 App 改了」。
        foreach (var screen in screens)
        {
            if (screen.Fingerprint.Matches(expected)) continue;
            Console.Error.WriteLine(lang.Note(
                $"result is not trustworthy: the fingerprint in {Report.LineStart(screen.Path)} " +
                $"does not match {Report.LineStart(fingerprintPath)}"));
            return 3;
        }

        // 必要控制項少交 = exit 3。**這是整個情境清單最重要的一格。**
        // 匯出端自己說它交了幾個控制項，少交一個，這支只會看到「沒有那個控制項的查找紀錄」，
        // 也就是什麼都沒看到 -- 然後 0 筆違規、exit 0。讓匯出端決定要稽核什麼，
        // 漏掉一個就能讓檢查通過（共用格式文件的關卡 5）。
        //
        // ⚠ 這跟四種 LookupGap 不是同一件事，所以不走「一條都不擋版」那條規矩：
        //   那四種是「這一次查找評不了」，而這一種是「版本控制裡指名要有的控制項根本沒出現」。
        //   單位是版本控制的那張清單（少一個就是真的沒收到），同 XamlA11y 的 recording 入口。
        foreach (var screen in screens)
        {
            var missing = list.MissingFrom(screen.Controls.Select(c => c.Id));
            if (missing.Count == 0) continue;
            Console.Error.WriteLine(lang.Note(
                $"result is not trustworthy: {Report.LineStart(screen.Path)} is missing " +
                $"{missing.Count} control(s) that {Report.LineStart(expectationsPath)} requires: " +
                string.Join(", ", missing.Select(Report.OneLine))));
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
            // 跟靜態入口最後那一行同一個寫法（Program.cs 的 untrustworthyReason）：
            // 前綴走 T、理由本身走訊息表 —— 那些理由兩個入口共用，不要在這裡再翻一次。
            Console.Error.WriteLine(lang.T("result is not trustworthy: ", "結果不能信：") +
                                    lang.Message(Report.OneLine(reason)));
            return 3;
        }

        // 對帳用的：靜態判定「整棵樹都沒有定義」的那些鍵。紀錄說查到了就是兩邊打架（exit 3）。
        // ⚠ 只收這兩種。out-of-scope 是「定義得到、但那個控制項看不見」—— 紀錄說 NotFound 跟它不衝突。
        var dangling = statics.Findings
            .Where(x => x.Kind is FindingKind.DanglingStatic or FindingKind.DanglingDynamic)
            .Select(x => x.Key)
            .ToHashSet(StringComparer.Ordinal);

        var result = LookupAudit.Run(screens, statics.CollectedReferences, dangling);
        Print(result, list, showInfo, lang);
        return Decide(result, lang);
    }

    private static void Print(LookupResultSet r, Expectations list, bool showInfo, Lang lang)
    {
        var o = Console.Out;
        // 跟 `Report.WriteConsole` 的 `Say` 同一個形狀：**整行**（含縮排、含插進去的值）交給 `Zh`
        // 的整行樣式比對。⚠ 縮排也算內容 —— 表裡那幾條的前導空白要跟這裡逐字一樣。
        void Say(string line) => o.WriteLine(lang.Note(line));

        // ⚠ 清單的 requiredControls 是空陣列的時候一定要說出來。缺那一段是 exit 2（Expectations.Read），
        //   但明寫 [] 是合法的（綱要的 minItems 是 0）—— 而那時沒有任何東西在擋「匯出端少交控制項」,
        //   那正是這個入口最容易被騙過去的地方。不說的話，使用者會以為上面那道門有在守。
        //   ⚠ 不要改成 exit 3：明寫「不要求」的清單會每天紅，然後把這個入口關掉（憲法第 4 條）。
        Say(list.NamesNoRequiredControls
            ? $"scenario: {Report.OneLine(list.Scenario)}  " +
              "(the list names no required controls, so nothing here checks for a short recording)"
            : $"scenario: {Report.OneLine(list.Scenario)}  " +
              $"({list.RequiredControls.Count} required control(s) present in every recording)");
        Say($"screens: {r.Themes.Count} theme(s) recorded " +
                    $"({string.Join(", ", r.Themes.Select(Report.OneLine))})");
        Say($"recorded lookups: {r.Decided} decided, {r.ReportedUnknown} reported unknown");

        foreach (var v in r.Violations)
        {
            // ⚠ 指的是「某一個主題的某一次查找」，不是那個鍵 —— 同一個鍵在淺色查到、深色查不到的時候，
            //   指著鍵名會讓人去改一個在淺色下完全正常的定義。
            Say($"  !! FAIL {Report.OneLine(v.Key)}  not found at runtime  " +
                        $"[{Report.OneLine(v.Theme)}]  {Report.OneLine(v.ControlId)}");
            if (v.NoStaticReference)
                Say("      no static reference to this key (the name is built at runtime)");
            else if (v.Ambiguous)
            {
                Say($"      {v.Candidates.Count} possible reference site(s), not narrowed down:");
                foreach (var c in v.Candidates)
                    o.WriteLine($"      - {Report.LineStart(c.File)}:{c.Line} ({c.Kind})");
            }
            else
                o.WriteLine($"      {Report.LineStart(v.Candidates[0].File)}:{v.Candidates[0].Line} " +
                            $"({v.Candidates[0].Kind})");
        }

        // ⚠ 跟上面的 FAIL 分開印，而且用 ?? 不是 !! —— 這不是「使用者寫錯了」，是「這份報告不能信」。
        foreach (var d in r.Disagreements)
        {
            o.WriteLine($"  ?? lookup-disagrees {Report.OneLine(d.Key)}  " +
                        $"[{Report.OneLine(d.Theme)}]  {Report.OneLine(d.ControlId)}");
            Say($"      the recording resolved it, but this tool says {Report.OneLine(d.StaticVerdict)}");
            foreach (var c in d.Candidates)
                o.WriteLine($"      - {Report.LineStart(c.File)}:{c.Line} ({c.Kind})");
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
            Say("  not decided:");
            foreach (var (gap, label) in present)
                o.WriteLine($"    {label,-24}  {r.CountOf(gap)}");
        }

        if (showInfo)
            foreach (var g in r.Gaps)
                o.WriteLine($"    info {Report.OneLine(g.Where)}  [{Report.OneLine(g.Theme)}]");

        Say($"decided: {r.CoveragePercent:F1}% of the recorded lookups " +
                    $"({r.Decided} of {r.Decided + r.ReportedUnknown})");

        // ⚠ 這個數字要一律印，連 0% 都印：低的時候代表這份報告大多靠匯出端自己說，
        //   而那正是使用者該知道的事（同 XamlFit 的 cross-checked）。
        Say($"cross-checked: {r.CrossCheckedPercent:F1}% of the decided lookups " +
                    $"({r.CrossChecked} of {r.Decided}) had a static reference to compare against");
    }

    private static int Decide(LookupResultSet r, Lang lang)
    {
        // ⚠ 順序跟靜態入口一樣：「不可信」排在「有違規」前面。
        //   一次都沒判定到的時候 violations 必然是空的 —— 綠燈放行就是謊報健康。
        // ⚠ 原因一定要印（2026-12-24 稽核）：以前這裡安靜地 exit 3，stderr 一個字都沒有，
        //   使用者只看得到上面「decided: 0.0%」那一行，猜不到那就是 exit 3 的理由。
        if (r.Decided == 0)
        {
            Console.Error.WriteLine(lang.Note(
                "result is not trustworthy: no recorded lookup could be decided " +
                "(every one was reported unknown or could not be evaluated)"));
            return 3;
        }

        // ⚠ 照 XamlFit 的形狀（measurement-disagrees）：兩邊打架是「結果不能信」，不是多一筆 fail。
        //   排在 violations 前面 —— 靜態有盲點的時候，那幾筆 FAIL 自己也可能是錯的。
        if (r.Disagreements.Count > 0)
        {
            Console.Error.WriteLine(lang.Note(
                $"result is not trustworthy: {r.Disagreements.Count} lookup(s) that the recording resolved " +
                "but this tool reports as dangling"));
            return 3;
        }

        // Gaps 一條都不擋版（第一不變量）。只有匯出端明寫 NotFound 的那幾次會擋。
        //
        // ⚠ --fail-on 在這個入口沒有作用，而且是刻意的：一次量到的查找失敗只有一個等級（fail）。
        //   「畫面用了備援值、看起來正常」不是減輕的理由 —— 原始的失敗要保留（開工指令 2.1）。
        //   這裡沒有 warn 級的結果可以讓 --fail-on warn 多抓到，也沒有理由讓 --fail-on fail 少抓。
        return r.Violations.Count > 0 ? 1 : 0;
    }
}
