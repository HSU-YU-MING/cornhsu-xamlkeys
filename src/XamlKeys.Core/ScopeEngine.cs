namespace XamlKeys.Core;

/// <summary>
/// 作用域查找。
///
/// WPF 的規則（微軟文件，2026-11-14 查證）：
///   - 字典**自己的**項目優先於合併進來的。
///   - 合併進來的字典之間，**最後宣告的贏**（the last dictionary found sequentially
///     in the MergedDictionaries collection）。實作上等於「反向搜尋，第一個命中的就是答案」。
///   - 跨合併字典的重複鍵是合法的，不會丟錯 —— 只有單一字典內部要求唯一。
///
/// ⚠ WinUI／UWP 是**相反**的（依宣告順序的反向檢查，等於先宣告的贏）。
///   同一份 XAML 搬到 Uno/WinUI 會換答案，所以 dialect 是查找的參數，不是細節。
/// </summary>
public sealed class ScopeEngine
{
    private readonly Dictionary<int, ResourceDictionaryNode> _byId;
    private readonly IReadOnlyList<ThemeSide> _sides;
    private readonly int[] _appScope;

    // ⚠ 查找不線性掃過鍵：ScreenToGif 有 45,054 個鍵、5,509 個引用，每次查找都線性掃過是 2.5 億次比對（實測 8.5 秒）。
    //   以前的做法是替每本字典快取一份攤平的順序＋依鍵名分組的索引；2026-12-25 起改成每本字典只索引**自己的**鍵
    //   （OwnKeysOf），查找時沿合併圖走（見 Lookup 的說明）。

    private sealed record Scope(
        List<KeyDefinition> Order,
        Dictionary<string, List<KeyDefinition>> ByKey,
        List<string> Externals);

    /// <param name="dialect">非 null 時，整組字典一律用這個方言（明寫 --dialect、或測試）。
    /// null 時用**每本字典自己的** <see cref="ResourceDictionaryNode.Dialect"/> ——
    /// 一棵樹裡可以同時有 WPF 與 WinUI 專案。</param>
    public ScopeEngine(IReadOnlyList<ResourceDictionaryNode> dictionaries, XamlDialect? dialect = null,
                       IReadOnlyList<ThemeSide>? sides = null)
    {
        _byId = dictionaries.ToDictionary(d => d.Id);

        if (dialect is { } forced)
            foreach (var d in dictionaries) d.Dialect = forced;
        _sides = sides ?? [ThemeSide.Neutral];
        // Application.Resources，加上「程式在執行期合併進來的」字典 ——
        // 後者是主題切換的標準寫法，靜態看不到合併邊，但執行期確實在作用域裡。
        _appScope = dictionaries
            .Where(d => d.IsApplicationScope || d.IsRuntimeLoaded)
            .Select(d => d.Id)
            .ToArray();

        var mergeTargets = new HashSet<int>();
        foreach (var d in dictionaries)
            foreach (var m in d.Merged)
                if (m.ResolvedDictionaryId is { } id) mergeTargets.Add(id);

        RootDictionaries = dictionaries.Where(d => !mergeTargets.Contains(d.Id)).ToList();
    }

    /// <summary>沒有被任何人合併的字典 —— 重複鍵的偵測從這些點出發，避免同一組重複報很多次。</summary>
    public IReadOnlyList<ResourceDictionaryNode> RootDictionaries { get; }

    /// <param name="projectDir">引用所在檔案的專案目錄。
    /// ⚠ 不能從 chain[0] 推：畫面檔常常沒有自己的 &lt;X.Resources&gt;，鏈是空的 ——
    /// 而那正是最常見的情形。推不出來就只好接全樹的 Application 作用域，
    /// 於是別的專案合併的一本看不到的字典會污染這裡（實測 wpfui）。</param>
    /// <remarks>
    /// ⚠ 2026-12-25 資安掃描 F34：以前替每一本被問到的字典把它合併進來的**全部**鍵攤平成一份清單＋索引、一直留著。
    ///   一條 L 層的合併鏈上每一層都有引用時，那是 L²/2 份 —— 幾百 KB 的巢狀 XAML 就要好幾 GB。
    ///   現在沿著合併圖走（跟攤平時同一個順序：自己的鍵 → 合併進來的，依方言的順序），第一個命中就停；
    ///   每本字典只留**自己的**鍵的索引（總量就是鍵的總數）。
    ///   「已經走過」整次查找共用一份：鏈上後面的作用域再碰到同一本字典時，它（連同它合併的）剛剛已經找過、沒找到，
    ///   而它的第一個讀不到的合併如果有，那時就已經記下來了 —— 所以答案跟以前逐一攤平完全一樣，只是不重走。
    /// </remarks>
    public LookupResult Lookup(string key, IReadOnlyList<int> chain, ThemeSide side, string? projectDir = null)
    {
        string? firstExternal = null;
        var visited = new HashSet<int>();

        foreach (var id in EffectiveChain(chain, projectDir))
        {
            string? scopeExternal = null;
            foreach (var d in Walk(id, visited))
            {
                if (d.Node is null)
                {
                    scopeExternal ??= d.External;
                    continue;
                }
                if (OwnKeysOf(d.Node).TryGetValue(key, out var candidates))
                    foreach (var def in candidates)          // 自己的鍵照宣告順序
                        if (SideMatches(def, side))
                            return new LookupResult(LookupStatus.Found, def);
            }

            if (firstExternal is null && scopeExternal is not null) firstExternal = scopeExternal;
        }

        return firstExternal is not null
            ? new LookupResult(LookupStatus.Unknown, ExternalSource: firstExternal)
            : new LookupResult(LookupStatus.NotFound);
    }

    /// <summary>規則 108：整條查找鏈上所有讀不到的合併（Lookup 只回報第一個）。同一本字典只走一次（呼叫端只拿它當集合用）。</summary>
    public IEnumerable<string> ExternalsIn(IReadOnlyList<int> chain, string? projectDir = null)
    {
        var visited = new HashSet<int>();
        foreach (var id in EffectiveChain(chain, projectDir))
            foreach (var d in Walk(id, visited))
                if (d.Node is null) yield return d.External!;
    }

    private readonly Dictionary<int, Dictionary<string, List<KeyDefinition>>> _ownKeys = [];

    private Dictionary<string, List<KeyDefinition>> OwnKeysOf(ResourceDictionaryNode d)
    {
        if (_ownKeys.TryGetValue(d.Id, out var byKey)) return byKey;
        byKey = new Dictionary<string, List<KeyDefinition>>(StringComparer.Ordinal);
        foreach (var k in d.OwnKeys)
        {
            if (!byKey.TryGetValue(k.Key, out var list)) byKey[k.Key] = list = [];
            list.Add(k);
        }
        return _ownKeys[d.Id] = byKey;
    }

    /// <summary>真正的查找鏈：元素自己的作用域 → …→ 檔案根 → **同一個專案的** Application.Resources。
    ///
    /// ⚠ Application 那一層不在掃描器建的鏈裡（它在別的檔案），一定要補上，
    ///   否則全域色票會被整批報成懸空。
    /// ⚠ 但只能補**同一個專案的**。實測（wpfui）：補全樹的話，
    ///   `samples/Wpf.Ui.Demo.Mvvm/App.xaml` 合併的一本看不到的字典，
    ///   會讓函式庫 `src/Wpf.Ui/` 底下每一個檔案的查找都變成「不可知」，
    ///   一筆真的懸空引用因此被降級成 external。</summary>
    private IEnumerable<int> EffectiveChain(IReadOnlyList<int> chain, string? projectDir)
    {
        foreach (var id in chain) yield return id;

        var project = projectDir
                   ?? (chain.Count > 0 && _byId.TryGetValue(chain[0], out var first) ? first.ProjectDir : null);

        foreach (var id in _appScope)
        {
            if (chain.Contains(id)) continue;

            // 專案推不出來時（檔案不在任何 csproj 底下）保守一點：全部都接
            // ⚠ 反過來不行：引用在某個專案裡時，**不屬於任何專案**的 App.xaml 不接。
            //   2026-11-15 第九輪 dotnet/maui：src/ProfiledAot/src/maui/App.xaml 沒有 csproj，它合併一本不存在的 Styles.xaml
            //   —— 舊版把它接進整個 repo 每一個專案的作用域，真的懸空全部被降級成「也許在那本看不到的裡面」。
            if (project is not null && _byId.TryGetValue(id, out var app)
                && !string.Equals(app.ProjectDir, project, StringComparison.OrdinalIgnoreCase)
                && !app.LinkedProjects.Contains(project, StringComparer.OrdinalIgnoreCase))   // 規則 77：連結進這個專案的 App.xaml 也是它的
                continue;

            yield return id;
        }
    }

    private bool SideMatches(KeyDefinition def, ThemeSide side)
    {
        if (side == ThemeSide.Neutral) return true;
        var defSide = _byId.TryGetValue(def.DictionaryId, out var d) ? d.Side : ThemeSide.Neutral;
        return defSide == ThemeSide.Neutral || defSide == side;
    }

    /// <summary>一本字典攤平的查找順序。**不快取**：只有 <see cref="DuplicatesIn"/> 用，而它對每本根字典只問一次。</summary>
    private Scope OrderFor(int dictId)
    {
        var order = new List<KeyDefinition>();
        var externals = new List<string>();
        foreach (var d in Walk(dictId, []))
            if (d.Node is { } node) order.AddRange(node.OwnKeys);
            else externals.Add(d.External!);

        var byKey = new Dictionary<string, List<KeyDefinition>>(StringComparer.Ordinal);
        foreach (var d in order)
        {
            if (!byKey.TryGetValue(d.Key, out var list)) byKey[d.Key] = list = [];
            list.Add(d);
        }

        return new Scope(order, byKey, externals);
    }

    /// <summary>
    /// 從一本字典沿合併邊走：先給字典自己（Node），再依方言的順序給它合併進來的 —— 讀不到的那一條給 External。
    /// 走過的（<paramref name="visited"/>）不再走。
    /// </summary>
    /// <remarks>
    /// ⚠ 用自己的堆疊，不遞迴（2026-12-25 資安掃描 F29）：合併鏈的長度是被掃的 repo 決定的（每個檔最多 511 層行內字典，
    ///   檔與檔之間再用 Source= 接下去），一層一個 stack frame 的話，幾個小檔就讓行程 stack overflow —— 那個例外接不住，
    ///   行程直接死掉、退出碼不在 0–3。XamlScanner.MaxElementDepth 擋的是同一種死法，只是在元素樹上。
    ///   順序跟遞迴版完全一樣（先序：自己 → 第一個合併的整棵 → 第二個…）。
    /// </remarks>
    private IEnumerable<(ResourceDictionaryNode? Node, string? External)> Walk(int dictId, HashSet<int> visited)
    {
        var stack = new Stack<IEnumerator<MergedReference>>();
        try
        {
            if (Enter(dictId) is { } first)
            {
                yield return (first, null);
                stack.Push(MergedInOrder(first).GetEnumerator());
            }

            while (stack.Count > 0)
            {
                var top = stack.Peek();
                if (!top.MoveNext())
                {
                    top.Dispose();
                    stack.Pop();
                    continue;
                }

                var m = top.Current;
                if (m.ResolvedDictionaryId is not { } id)
                {
                    yield return (null, m.RawSource);
                    continue;
                }
                if (Enter(id) is { } child)
                {
                    yield return (child, null);
                    stack.Push(MergedInOrder(child).GetEnumerator());
                }
            }
        }
        finally
        {
            while (stack.Count > 0) stack.Pop().Dispose();
        }

        // ⚠ 字典互相合併會成環（A 合併 B、B 合併 A）。visited 同時也避免同一本被合併兩次時
        //    它的鍵出現兩份，被誤判成自己蓋自己。
        ResourceDictionaryNode? Enter(int id) =>
            visited.Add(id) && _byId.TryGetValue(id, out var d) ? d : null;
    }

    /// <summary>
    /// ⚠ 方言是**每本字典自己的**（跟著它所屬的專案），不是整次掃描一個值。
    ///    一棵樹裡可以同時有 WPF 與 WinUI 專案，而兩者的合併優先序相反。
    /// </summary>
    private static IEnumerable<MergedReference> MergedInOrder(ResourceDictionaryNode d) =>
        d.Dialect == XamlDialect.Wpf
            ? Enumerable.Reverse(d.Merged)      // WPF：後宣告的贏 → 反向先查
            : d.Merged;                          // WinUI：宣告順序先查

    /// <summary>某個作用域裡被重複定義、而且「後面那個永遠贏不了」的鍵。依側分開算 ——
    /// Dark 與 Light 各定義一次不是覆蓋，那是正常的雙主題寫法。</summary>
    public IEnumerable<(string Key, KeyDefinition Winner, List<KeyDefinition> Losers)> DuplicatesIn(int dictId)
    {
        var scope = OrderFor(dictId);
        if (scope.Order.Count < 2) yield break;

        foreach (var side in _sides)
        {
            // 只有「同一個鍵名出現過兩次以上」的才需要看 —— 其餘直接跳過
            foreach (var (key, defs) in scope.ByKey)
            {
                if (defs.Count < 2) continue;

                var visible = defs.Where(d => SideMatches(d, side)).ToList();
                if (visible.Count < 2) continue;

                // ByKey 的每個 list 維持 order 的先後：第一個就是贏家
                yield return (key, visible[0], visible.Skip(1).ToList());
            }
        }
    }
}
