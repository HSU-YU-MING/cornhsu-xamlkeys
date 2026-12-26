namespace XamlKeys.Core;

/// <summary>
/// 找出「看起來是同一個鍵、只是名字不一樣」的候選。
///
/// 為什麼值得做：懸空與沒人用的鍵，絕大多數是**打錯字或改名留下的**。
/// 實測（QuillNest）：`InverseBoolToVis` 被定義了卻沒人用，而 `InverseBoolToVisibilityConverter`
/// 被引用 12 次 —— 兩者是同一次重新命名的兩半。工具報出「沒人用」是對的，
/// 但直接講出另一半，使用者才看得懂發生了什麼事。
///
/// 刻意保守：寧可不給建議，也不要給錯的建議。門檻見 <see cref="Suggest"/>。
/// </summary>
public static class NearMiss
{
    /// <summary>
    /// 從 <paramref name="candidates"/> 裡找一個跟 <paramref name="key"/> 夠像的。
    /// 找不到就回 null。
    ///
    /// 兩種「夠像」：
    ///   - 其中一個是另一個的**前綴**，而且短的那個至少 6 個字（改名加後綴最常見的形狀）
    ///   - 扣掉共同前後綴之後，剩下的「相異部分」編輯距離夠小
    ///
    /// ⚠ 第二條一定要先扣掉共同前後綴。實測（ScreenToGif）：鍵名都在同一個命名空間底下
    /// （`Vector.*`、`Style.Button.*`），直接比整串的話每個鍵都跟每個鍵很像 ——
    /// `Vector.Back` 會建議 `Vector.Clock`、`TextPrimaryColor` 會建議 `LightPrimaryColor`。
    /// 那種建議比沒有建議更糟，因為它看起來像答案。
    /// </summary>
    public static string? Suggest(string key, IEnumerable<string> candidates)
    {
        if (key.Length < 4) return null;

        string? best = null;
        var bestScore = int.MaxValue;

        foreach (var c in candidates)
        {
            if (c.Length < 4) continue;
            if (c.StartsWith('{')) continue;   // markup 鍵的身分（{x:Static …}）不是打錯字的另一半
            if (string.Equals(c, key, StringComparison.Ordinal)) continue;

            // 前綴：InverseBoolToVis -> InverseBoolToVisibilityConverter
            var (shortName, longName) = key.Length <= c.Length ? (key, c) : (c, key);
            if (shortName.Length >= 6 && longName.StartsWith(shortName, StringComparison.Ordinal))
            {
                var score = longName.Length - shortName.Length;
                if (score < bestScore) { bestScore = score; best = c; }
                continue;
            }

            // 相異部分：扣掉共同前綴與共同後綴
            var p = CommonPrefix(key, c);
            var sfx = CommonSuffix(key, c, p);

            var coreA = key.Length - p - sfx;
            var coreB = c.Length - p - sfx;
            if (coreA <= 0 || coreB <= 0) continue;           // 其實是前綴／後綴關係，上面已處理

            // 相異的部分本身要夠像：距離不超過較短那一側的一半，且最多 2
            var budget = Math.Min(2, Math.Max(1, Math.Min(coreA, coreB) / 2));
            // ⚠ 長度差超過 budget 就不可能配上（Distance 第一行也是這樣判）—— 要在 Substring 之前判：
            //   不然一個短鍵對一個幾十萬字的候選，先複製那一大段才被拒絕，每一對的工作量跟著候選的長度走，
            //   SuggestAll 的預算（每對算「1 + 鍵長」）就估不住（提交後的安全審查）。判過之後 coreB ≤ coreA + 2。
            if (Math.Abs(coreA - coreB) > budget) continue;

            var d = Distance(key.Substring(p, coreA), c.Substring(p, coreB), budget);
            if (d >= 0 && d < bestScore) { bestScore = d; best = c; }
        }

        return best;
    }

    /// <summary>一次分析的預算（工作單位，見 <see cref="SuggestAll"/>）。二十億：真實專案用得到的是它的零頭
    /// （語料裡 finding 最多的專案約兩千筆；兩千個鍵 × 一萬個名字 × 二十幾個字約五億，還有四倍的餘裕）。
    /// 刻意做大的檔最多讓這一步花掉這麼多 —— 2026-12-26 本機 Debug 量到最壞的形狀（等長、逼出編輯距離）每單位約 9 ns，
    /// 也就是十幾秒，而且不再隨檔案變大（修正前同一個 N = 7,000 的檔兩處各算一次，36 秒，N 再大就是平方地長）。</summary>
    internal const long DefaultBudget = 2_000_000_000;

    /// <summary>
    /// 一批鍵各自最像的候選（<see cref="Suggest"/> 的結果，含「沒有」）—— 或者，整批的工作量超過預算時，一個都不算。
    /// </summary>
    /// <remarks>
    /// ⚠ 2026-12-26 攻擊面分析 F101：鍵數 × 候選數是平方，而兩個數字都是被掃的 XAML 決定的 ——
    ///   一個檔定義 N 個沒人用的鍵、引用 N 個不存在的鍵，就是 2 × N² 次比對，CI 跑到逾時為止。
    ///   比對前先估：每一個鍵對每一個候選算「1 + 鍵長」個單位（前後綴、前綴與帶狀編輯距離每一對都不超過較短那一側的常數倍），
    ///   不到 4 個字的鍵不算（<see cref="Suggest"/> 直接回 null）。
    ///   - 估出來在剩下的預算內：照算，結果跟一個一個呼叫 <see cref="Suggest"/> 一模一樣；
    ///   - 超過：**這一批全部不算**，回空的字典、在 <see cref="NearMissBudget.Skipped"/> 記下幾個鍵沒有建議。
    ///   全有或全無是刻意的：算到預算用完為止的話，哪幾個鍵拿得到建議會跟著檔案列舉的順序變。
    ///   這裡只決定那半句「Did you mean」，不影響任何 finding、等級或退出碼。
    ///   ⚠ 沒做「依長度與開頭字元建索引、照算」：前綴那條規則讓任意長的候選都可能配上（InverseBoolToVis → …Converter），
    ///   開頭字元也可能就是打錯的那一個字（`Xrimary` 對 `Primary`）—— 一個能保證跟現在結果完全相同的索引，
    ///   在刻意做成同長度、同開頭的輸入上照樣退化成平方，最後還是要靠預算。
    /// </remarks>
    internal static Dictionary<string, string?> SuggestAll(IReadOnlyCollection<string> keys, IReadOnlyCollection<string> candidates,
                                                           NearMissBudget budget)
    {
        var found = new Dictionary<string, string?>(StringComparer.Ordinal);
        long cost = 0;
        foreach (var k in keys)
        {
            if (k.Length < 4) continue;
            cost += (long)candidates.Count * (1 + k.Length);
            if (cost > budget.Remaining) break;   // 已經超過了，不必再加（也不會溢位）
        }

        if (cost > budget.Remaining)
        {
            budget.Skip(keys.Count(k => k.Length >= 4));
            return found;
        }

        budget.Spend(cost);
        foreach (var k in keys) found[k] = Suggest(k, candidates);
        return found;
    }

    private static int CommonPrefix(string a, string b)
    {
        var n = Math.Min(a.Length, b.Length);
        var i = 0;
        while (i < n && a[i] == b[i]) i++;
        return i;
    }

    private static int CommonSuffix(string a, string b, int prefix)
    {
        var n = Math.Min(a.Length, b.Length) - prefix;
        var i = 0;
        while (i < n && a[a.Length - 1 - i] == b[b.Length - 1 - i]) i++;
        return i;
    }

    /// <summary>
    /// 編輯距離，超過 budget 就提早放棄（回 -1）。
    ///
    /// ⚠ 用 Damerau（相鄰兩字互換算 **1** 次編輯），不是純 Levenshtein。
    /// 轉置是最典型的打字錯誤（`PrimaryBrsuh` ↔ `PrimaryBrush`），
    /// 純 Levenshtein 算它 2 次，在相異部分只有兩三個字時一定超標。
    /// </summary>
    /// <remarks>
    /// ⚠ 只算對角線兩側 <paramref name="budget"/> 格以內（2026-12-25 資安掃描 F22）。離對角線更遠的格子，
    ///   值一定大於 budget（光是長度差就要那麼多次插入／刪除），算了也只會被丟掉 —— 那一帶一律當成「超標」。
    ///   結果跟整張表算完一樣（距離不超過 budget 時一模一樣，超過時一樣回 -1），工作量從 長×長 變成 長×budget。
    ///   以前整張表都算：兩個三萬字的鍵一對就是九億格，而鍵名與配對數都是被掃的 XAML 決定的。
    /// </remarks>
    internal static int Distance(string a, string b, int budget)
    {
        if (Math.Abs(a.Length - b.Length) > budget) return -1;

        var over = budget + 1;                   // 帶外的格子：一定超標
        // 三列：prev2 給轉置用
        var prev2 = new int[b.Length + 1];
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        Array.Fill(prev2, over);
        Array.Fill(cur, over);
        for (var j = 0; j <= b.Length; j++) prev[j] = j <= budget ? j : over;

        for (var i = 1; i <= a.Length; i++)
        {
            var lo = Math.Max(1, i - budget);
            var hi = Math.Min(b.Length, i + budget);
            cur[lo - 1] = lo - 1 == 0 ? i : over;   // 帶的左邊一格（第 0 欄是真的值 i）
            if (hi + 1 <= b.Length) cur[hi + 1] = over;
            var rowMin = lo - 1 == 0 ? i : over;

            for (var j = lo; j <= hi; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                var v = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);

                // 轉置：a[i-2]a[i-1] 與 b[j-2]b[j-1] 剛好互換
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    v = Math.Min(v, prev2[j - 2] + 1);

                if (v > over) v = over;
                cur[j] = v;
                if (v < rowMin) rowMin = v;
            }

            if (rowMin > budget) return -1;      // 這一列已經全部超標，不可能再變好

            var spare = prev2;
            prev2 = prev;
            prev = cur;
            cur = spare;
        }

        return prev[b.Length] <= budget ? prev[b.Length] : -1;
    }
}

/// <summary>「Did you mean」建議的工作量預算：一次分析一份，懸空與沒人用兩處共用（<see cref="NearMiss.SuggestAll"/>）。</summary>
internal sealed class NearMissBudget(long units)
{
    /// <summary>還剩多少單位。</summary>
    public long Remaining { get; private set; } = units;

    /// <summary>已經花掉（估出來、照算了）的單位。測試拿它確認工作量有上限，不靠計時。</summary>
    public long Spent { get; private set; }

    /// <summary>因為超過預算而沒有算建議的鍵名數。</summary>
    public int Skipped { get; private set; }

    public void Spend(long cost)
    {
        Remaining -= cost;
        Spent += cost;
    }

    public void Skip(int keys) => Skipped += keys;
}
