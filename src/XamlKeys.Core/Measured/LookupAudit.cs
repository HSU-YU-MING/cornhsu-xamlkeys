namespace XamlKeys.Core.Measured;

/// <summary>
/// 一次查找為什麼評不了。每一個理由都是一條「結果會變寬鬆」的路，所以每一條都要計數（憲法第 2 條）。
/// ⚠ 這些**全部不能擋版**。能擋的只有 <see cref="RecordedViolation"/>。
/// </summary>
public enum LookupGap
{
    /// <summary>這個控制項整段 <c>resourceLookups</c> 都不在 —— 匯出端不記查找，不是查找失敗
    /// （格式第 1.9 條：整段不在 ≠ 採集失敗）。</summary>
    NoLookupSection,

    /// <summary>有那一段，但是空的 —— 這次執行這個控制項一次查找都沒走到。</summary>
    NoLookupReached,

    /// <summary>匯出端自己說不知道（<c>state: "Unknown"</c>）。路上有解析不到的外部字典，
    /// 不能斷言沒有 —— 跟靜態入口的 <see cref="LookupStatus.Unknown"/> 同一件事。</summary>
    ReportedUnknown,

    /// <summary>靜態掃到有人引用這個鍵，但這次執行的紀錄裡它一次都沒出現 ——
    /// 「只在還沒打開的對話框裡用到的鍵」就是這一類。<b>不是找不到</b>（第一不變量）。</summary>
    KeyNeverObserved,
}

/// <summary>靜態掃到的一個引用位置。同名鍵有多個位置時**全部列出來**，不挑一個（開工指令 2.2）。</summary>
public sealed record LookupCandidate(string File, int Line, RefKind Kind);

/// <summary>
/// 一次真的查找失敗。單位是「某一個畫面、某一個主題、某一個控制項的某一次查找」，
/// <b>不是那個鍵</b> —— 同一個鍵在淺色查到、深色查不到時，要指著深色那一次（開工指令 §8 第一案）。
///
/// ⚠ 刻意不跨主題合併。顏色那邊要合併才取得到「最糟的一側」（XamlContrast 的 MeasuredPair），
/// 查找這邊相反：每一次查找各自是一個可重現的事實，合併會把「哪一個主題壞了」這個答案弄掉。
/// </summary>
public sealed record RecordedViolation(
    string Screen, string Theme, string ControlId, string Key, IReadOnlyList<LookupCandidate> Candidates)
{
    /// <summary>靜態掃不到任何引用 —— 鍵名多半是執行期組出來的。查找失敗仍然是事實，
    /// 只是沒有一個原始碼位置可以指。</summary>
    public bool NoStaticReference => Candidates.Count == 0;

    /// <summary>同名鍵有多個引用位置：列候選，不挑一個。</summary>
    public bool Ambiguous => Candidates.Count > 1;
}

/// <summary>一個評不了的位置。</summary>
public sealed record LookupGapSite(LookupGap Reason, string Screen, string Theme, string Where);

/// <summary>讀畫面查找紀錄的判定結果。</summary>
public sealed class LookupResultSet
{
    public required IReadOnlyList<RecordedViolation> Violations { get; init; }
    public required IReadOnlyList<LookupGapSite> Gaps { get; init; }

    /// <summary>真的判定過的查找次數（Found 加 NotFound）。分母是它加上 <see cref="ReportedUnknown"/> ——
    /// 沒走到的查找不進分母，那不是「量不到」，是「這次沒用到」。</summary>
    public required int Decided { get; init; }

    /// <summary>匯出端說不知道的次數。</summary>
    public required int ReportedUnknown { get; init; }

    /// <summary>讀到的主題（去重後，有序）。</summary>
    public required IReadOnlyList<string> Themes { get; init; }

    public IEnumerable<LookupGapSite> GapsBy(LookupGap reason) => Gaps.Where(g => g.Reason == reason);
    public int CountOf(LookupGap reason) => Gaps.Count(g => g.Reason == reason);

    /// <summary>判定率：判定過的 ÷（判定過的 ＋ 說不知道的）。</summary>
    public double CoveragePercent =>
        Decided + ReportedUnknown == 0 ? 0 : 100.0 * Decided / (Decided + ReportedUnknown);
}

/// <summary>
/// 把畫面資料裡的查找紀錄，接上靜態掃到的引用。
///
/// 這支工具的第一不變量在這裡只有一種寫法：<b>「這次沒看到」永遠不會變成「找不到」。</b>
/// 只有匯出端明寫 <c>NotFound</c> 的那一次查找會進 <see cref="LookupResultSet.Violations"/>；
/// 其他全部進 <see cref="LookupResultSet.Gaps"/>，而 Gaps 一條都不擋版。
/// </summary>
public static class LookupAudit
{
    public static LookupResultSet Run(IReadOnlyList<ScreenRecording> screens, IReadOnlyList<KeyReference> statics)
    {
        var byKey = statics
            .GroupBy(r => r.Key, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<LookupCandidate>)g
                    .Select(r => new LookupCandidate(r.Location.File, r.Location.Line, r.Kind))
                    .Distinct()
                    .OrderBy(c => c.File, StringComparer.Ordinal).ThenBy(c => c.Line)
                    .ToList(),
                StringComparer.Ordinal);

        var violations = new List<RecordedViolation>();
        var gaps = new List<LookupGapSite>();
        var observed = new HashSet<string>(StringComparer.Ordinal);
        var decided = 0;
        var unknown = 0;

        foreach (var screen in screens)
        {
            var theme = screen.Combination.Theme;
            foreach (var control in screen.Controls)
            {
                if (control.Lookups is null)
                {
                    gaps.Add(new LookupGapSite(LookupGap.NoLookupSection, screen.Path, theme, control.Id));
                    continue;
                }

                if (control.Lookups.Count == 0)
                {
                    gaps.Add(new LookupGapSite(LookupGap.NoLookupReached, screen.Path, theme, control.Id));
                    continue;
                }

                foreach (var lookup in control.Lookups)
                {
                    observed.Add(lookup.Key);
                    switch (lookup.Status)
                    {
                        case LookupStatus.Found:
                            decided++;
                            break;

                        case LookupStatus.NotFound:
                            decided++;
                            violations.Add(new RecordedViolation(
                                screen.Path, theme, control.Id, lookup.Key,
                                byKey.TryGetValue(lookup.Key, out var found) ? found : []));
                            break;

                        default:
                            unknown++;
                            gaps.Add(new LookupGapSite(LookupGap.ReportedUnknown, screen.Path, theme,
                                                       $"{control.Id} / {lookup.Key}"));
                            break;
                    }
                }
            }
        }

        // 靜態有人引用、但這次執行一次都沒走到的鍵。⚠ 這一條是整支入口最容易被寫錯成「找不到」的地方：
        //   沒打開過的對話框裡的鍵，不是不存在的鍵。只計數，絕不擋版。
        foreach (var key in byKey.Keys.Where(k => !observed.Contains(k)).OrderBy(k => k, StringComparer.Ordinal))
            gaps.Add(new LookupGapSite(LookupGap.KeyNeverObserved, "-", "-", key));

        return new LookupResultSet
        {
            Violations = violations,
            Gaps = gaps,
            Decided = decided,
            ReportedUnknown = unknown,
            Themes = screens.Select(s => s.Combination.Theme).Distinct(StringComparer.Ordinal)
                            .OrderBy(t => t, StringComparer.Ordinal).ToList(),
        };
    }
}
