namespace XamlKeys.Core;

/// <summary>
/// 「哪些開頭（或結尾）是這個鍵的開頭（或結尾）」的索引：一棵壓縮過的字元樹（radix tree），查一個鍵只沿著它走一趟。
/// </summary>
/// <remarks>
/// 2026-12-25 資安掃描 F27／F28：C# 組字的樣式（<c>$"Icon{n}"</c>、<c>$"{x}Brush"</c>、<c>"Pre" + x + "Suf"</c>）
/// 以前放在清單裡，每一個鍵都把整份清單掃一遍 —— 鍵的數量與樣式的數量都是被掃的 repo 決定的，相乘就是平方。
/// 換成這棵樹之後，一個鍵只會碰到真的是它開頭（結尾）的那幾個樣式。
/// ⚠ PR #44 的自動安全審查：第一版一個字一個節點（每個節點還帶一份 Dictionary），開頭／結尾是被掃的 repo 寫的、長度沒有上限
///   （組字的樣式有好幾條是 <c>[…]*</c>），幾 MB 的長字串就是幾百倍的記憶體。現在只在**分岔處**有節點，
///   一條邊記的是「哪一個字串的第幾個字到第幾個字」（指回原本就留著的那個字串，不複製），所以節點數不超過開頭（結尾）的個數 × 2，
///   跟它們多長無關。查找照樣是沿著鍵走一趟、每個字最多比一次。
///   **沒有截長度**：截了就得證明被截掉的永遠對不上，而這裡用不著 —— 答案跟逐字的那一版一模一樣（隨機比對的測試釘著）。
/// </remarks>
internal sealed class AffixTrie<T> where T : class
{
    private sealed class Node
    {
        /// <summary>這條進來的邊：<see cref="Source"/> 依走的方向數的第 <see cref="Start"/> 個字起、共 <see cref="Length"/> 個字。</summary>
        public string Source = "";
        public int Start;
        public int Length;
        public Dictionary<char, Node>? Next;
        public T? Value;
    }

    private readonly Node _root = new();
    private readonly bool _fromEnd;

    /// <param name="fromEnd">true：索引結尾（從鍵的最後一個字往前走）。</param>
    public AffixTrie(bool fromEnd = false) => _fromEnd = fromEnd;

    public bool IsEmpty { get; private set; } = true;

    /// <summary>依走的方向數的第 <paramref name="i"/> 個字。</summary>
    private char At(string s, int i) => _fromEnd ? s[s.Length - 1 - i] : s[i];

    /// <summary>取得這個開頭（結尾）的值，沒有就用 <paramref name="create"/> 建一個。</summary>
    public T GetOrAdd(string affix, Func<T> create)
    {
        IsEmpty = false;
        var node = _root;
        var i = 0;
        while (i < affix.Length)
        {
            var c = At(affix, i);
            node.Next ??= [];
            if (!node.Next.TryGetValue(c, out var child))
            {
                // 沒有這個方向的邊：剩下的整段變成一條新邊
                var leaf = new Node { Source = affix, Start = i, Length = affix.Length - i };
                node.Next[c] = leaf;
                return leaf.Value = create();
            }

            var j = 0;
            while (j < child.Length && i + j < affix.Length && At(child.Source, child.Start + j) == At(affix, i + j)) j++;
            if (j < child.Length)
            {
                // 在邊的中間分岔（或到底）：從第 j 個字切開，上半段變成新的中間節點
                var mid = new Node { Source = child.Source, Start = child.Start, Length = j, Next = [] };
                child.Start += j;
                child.Length -= j;
                mid.Next[At(child.Source, child.Start)] = child;
                node.Next[c] = mid;
                child = mid;
            }
            node = child;
            i += j;
        }
        return node.Value ??= create();
    }

    /// <summary>
    /// 每一個是 <paramref name="key"/> 的開頭（結尾）、而且長度不超過 <paramref name="maxLength"/> 的索引項，
    /// 由短到長。空字串的那一項（如果有）也算。
    /// </summary>
    public IEnumerable<(int Length, T Value)> Matches(string key, int maxLength = int.MaxValue)
    {
        var node = _root;
        if (node.Value is { } v0) yield return (0, v0);
        var limit = Math.Min(key.Length, maxLength);
        var depth = 0;
        while (depth < limit)
        {
            if (node.Next is null || !node.Next.TryGetValue(At(key, depth), out var child)) yield break;
            // 值只掛在節點上（邊的尾端），邊走不完就不會再有更長的了
            if (depth + child.Length > limit) yield break;
            for (var j = 1; j < child.Length; j++)      // 第 0 個字就是剛剛查表用的那個
                if (At(child.Source, child.Start + j) != At(key, depth + j)) yield break;
            depth += child.Length;
            node = child;
            if (node.Value is { } v) yield return (depth, v);
        }
    }
}

/// <summary>
/// 「固定開頭＋固定結尾」的組字樣式，各自記著它在哪些專案裡（<c>null</c> 專案代表不限）。
/// 查的時候先走開頭的樹，再在每一個命中的開頭底下走結尾的樹。
/// </summary>
/// <remarks>
/// ⚠ 答案跟逐條比對完全一樣：一個樣式 (P, S) 符合鍵 K 的條件是 K 以 P 開頭、以 S 結尾、而且長度夠
///   （<paramref name="strict"/> 時 K 要比 P＋S 長，不然至少一樣長），再加上呼叫端給的專案條件。
///   同一個 (P, S, 專案) 出現幾次都只記一次 —— 以前每一份複製的查找都多掃一次。
/// </remarks>
internal sealed class ComposedPatternIndex
{
    private sealed class Projects
    {
        public bool AnyProjectStrict;
        public bool AnyProjectLoose;
        public readonly HashSet<string> Strict = new(StringComparer.Ordinal);
        public readonly HashSet<string> Loose = new(StringComparer.Ordinal);
    }

    private readonly AffixTrie<AffixTrie<Projects>> _byPrefix = new();

    public bool IsEmpty => _byPrefix.IsEmpty;

    /// <param name="strict">true：鍵要比開頭＋結尾長（中間至少一個字）。false：一樣長也算。</param>
    public void Add(string prefix, string suffix, string? project, bool strict)
    {
        var p = _byPrefix.GetOrAdd(prefix, () => new AffixTrie<Projects>(fromEnd: true))
                         .GetOrAdd(suffix, () => new Projects());
        if (project is null)
        {
            if (strict) p.AnyProjectStrict = true;
            else p.AnyProjectLoose = true;
        }
        else if (strict) p.Strict.Add(project);
        else p.Loose.Add(project);
    }

    /// <summary>有沒有一個樣式符合 <paramref name="key"/>，而且 <paramref name="projectOk"/> 對它的專案說好（null 專案不問）。</summary>
    public bool Any(string key, Func<string, bool>? projectOk = null)
    {
        foreach (var (pLen, suffixes) in _byPrefix.Matches(key))
            foreach (var (sLen, projects) in suffixes.Matches(key, key.Length - pLen))
            {
                var loose = key.Length >= pLen + sLen;
                var strict = key.Length > pLen + sLen;
                if (strict && (projects.AnyProjectStrict || Ok(projects.Strict))) return true;
                if (loose && (projects.AnyProjectLoose || Ok(projects.Loose))) return true;
            }
        return false;

        bool Ok(HashSet<string> projects)
        {
            if (projects.Count == 0) return false;
            if (projectOk is null) return true;
            foreach (var p in projects)
                if (projectOk(p)) return true;
            return false;
        }
    }
}
