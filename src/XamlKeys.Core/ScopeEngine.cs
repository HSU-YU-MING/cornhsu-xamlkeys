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
        var scopes = EffectiveChain(chain, projectDir).ToList();
        var chainId = IdentityOf(scopes);
        if (_results.TryGetValue((chainId, key, side), out var memo)) return memo;
        return _results[(chainId, key, side)] = Resolve(key, scopes, chainId, side);
    }

    // ⚠ 2026-12-25 PR #44 的自動安全審查：拿掉攤平的快取之後（F34），每一次「查不到」都沿合併圖走完整張 ——
    //   一個合併了 D 本字典的 App，R 個找不到的引用就是 R × D。現在走圖只剩最後一種情形，其他都不走：
    //   1. 同一條（有效的）鏈、同一個鍵、同一側問過了 → 直接拿上次的答案（_results）。
    //   2. 整棵樹沒有任何一本字典有這個鍵（這一側看得到的）→ 一定找不到；答案只看鏈上第一個讀不到的合併，那一條鏈只算一次（_firstExternal）。
    //   3. 有，就從那幾本往**上**找「誰合併了它」（_parents），看鏈上第一個走得到它們的作用域是哪一個：
    //      - 一個都走不到 → 同 2（定義在別處、不在這個作用域 —— 也就是 out-of-scope）。
    //      - 第一個走得到的作用域只走得到其中**一本** → 就是那一本自己的第一個定義（只有一本，先後順序不影響答案）。
    //      - 走得到兩本以上 → 先後要看合併順序，照原本的方法走圖（WalkLookup）。
    //   為什麼跟走圖同一個答案：走圖時「已經走過」整次查找共用，而前面的作用域走過的那些（連同它們合併的）都沒有這個鍵，
    //   所以第一個走得到任何一本候選字典的作用域，就是走圖時命中的那一個作用域。
    //   記憶體：_results 一個引用最多一筆；鏈的身分用（上一段的身分, 字典）攤成一棵樹，共用尾巴，總數不超過字典數 × 方言那幾個 App。
    private readonly Dictionary<(int Chain, string Key, ThemeSide Side), LookupResult> _results = [];
    private readonly Dictionary<(int Prev, int Dict), int> _chainIds = [];
    private readonly Dictionary<int, string?> _firstExternal = [];
    private Dictionary<string, List<ResourceDictionaryNode>>? _definedIn;
    private Dictionary<int, List<int>>? _parents;

    /// <summary>有效鏈的身分：同一串字典 → 同一個整數。由尾巴往前疊，共用尾巴的鏈共用節點。</summary>
    private int IdentityOf(List<int> scopes)
    {
        var id = 0;
        for (var i = scopes.Count - 1; i >= 0; i--)
        {
            if (!_chainIds.TryGetValue((id, scopes[i]), out var next))
                _chainIds[(id, scopes[i])] = next = _chainIds.Count + 1;
            id = next;
        }
        return id;
    }

    private LookupResult Resolve(string key, List<int> scopes, int chainId, ThemeSide side)
    {
        _definedIn ??= BuildDefinedIn();
        if (!_definedIn.TryGetValue(key, out var holders)) return Missing(scopes, chainId);

        // ⚠ 第二輪的自動安全審查：第一版每次查找都把「有這個鍵的字典」逐本往上找一遍。同一個鍵常常定義在很多本
        //   （每個畫面自己的 <Window.Resources> 都有一個 Accent），n 個畫面各問一次就是 n²，而走圖第一步就命中了。
        //   所以先照鏈的順序看作用域**自己的**鍵，碰到第一個有合併別本字典的作用域就停 —— 走圖也是先看作用域自己的鍵、
        //   再進它合併的，所以停之前命中的就是走圖的答案。步數上限跟候選本數一樣多（往上找至少要碰每一本候選，這段不會比它貴）。
        //   ⚠ 第一版這裡是「沿合併圖走一小段」，答案一樣，但每次查找都要配置走訪用的物件；
        //   單獨量，F34_review_misses 的兩種情況成長從 1.06 升到 1.33，整套跑時紅（垃圾回收算在這條執行緒上）。這一段不配置任何東西。
        var budget = holders.Count + 8;
        for (var i = 0; i < scopes.Count && i < budget; i++)
        {
            if (!_byId.TryGetValue(scopes[i], out var scope)) continue;
            if (OwnKeysOf(scope).TryGetValue(key, out var own))
                foreach (var def in own)
                    if (SideMatches(def, side)) return new LookupResult(LookupStatus.Found, def);
            if (scope.Merged.Count > 0) break;
        }
        // 第三輪的審查：每個畫面合併**自己的**一本、那本定義 Accent 時，上面那段一碰到合併就停，又變成逐本往上找。
        // 所以再沿合併圖走一小段（步數上限同上）：走完了就是答案，走不完才往上找 —— 往上找的成本至少是候選本數，總成本最多兩倍。
        // ⚠ 還沒消掉的形狀（刻意，寫在這裡）：鍵定義在 n 本、從 n 條**不同的**鏈查、而那些鏈合併的字典又比 n 本多 ——
        //   走不完、往上找又要碰每一本候選，每次 O(n)。要消掉得跨查找記住「誰走得到哪一本候選」，
        //   那一份記憶跟著合併圖的深度長（F34 那條 L 層的鏈就是 L²/2），所以沒做。
        if (WalkLookup(key, scopes, side, budget) is { } near) return near;
        return Upward(key, holders, scopes, chainId, side);
    }

    private const int Several = int.MinValue;

    /// <summary>
    /// 從有這個鍵的字典往**上**沿「誰合併我」找，看鏈上第一個走得到它們的作用域是哪一個。
    /// 所有候選共用一次搜尋：每本字典記「走得到哪一本候選」，兩本以上記成 <see cref="Several"/>（每本最多進佇列兩次）。
    /// </summary>
    /// <remarks>
    /// 以前是每本候選各自往上找一遍，n 本候選共用同一串上層時，那串上層就被走 n 次。
    /// 刻意不跨查找記住：記的話一個鍵要留它整個上層的那麼多筆，F34 那條 L 層的鏈就又是 L²/2。
    /// </remarks>
    private LookupResult Upward(string key, List<ResourceDictionaryNode> holders, List<int> scopes, int chainId, ThemeSide side)
    {
        _parents ??= BuildParents();
        var reachedFrom = new Dictionary<int, int>();
        var queue = new Queue<int>();
        foreach (var node in holders)
            if (OwnKeysOf(node)[key].Any(def => SideMatches(def, side)) && reachedFrom.TryAdd(node.Id, node.Id))
                queue.Enqueue(node.Id);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!_parents.TryGetValue(id, out var ps)) continue;
            var from = reachedFrom[id];
            foreach (var p in ps)
            {
                if (!reachedFrom.TryGetValue(p, out var had)) { reachedFrom[p] = from; queue.Enqueue(p); }
                else if (had != Several && had != from) { reachedFrom[p] = Several; queue.Enqueue(p); }
            }
        }

        // 鏈上第一個走得到候選的作用域（同一本在鏈上出現兩次，只算前面那次）
        var best = int.MaxValue;
        var winner = 0;
        var seen = new HashSet<int>();
        for (var i = 0; i < scopes.Count && best == int.MaxValue; i++)
            if (seen.Add(scopes[i]) && reachedFrom.TryGetValue(scopes[i], out var from)) { best = i; winner = from; }

        if (best == int.MaxValue) return Missing(scopes, chainId);
        if (winner == Several) return WalkLookup(key, scopes, side, int.MaxValue)!;   // 先後要看合併順序
        return new LookupResult(LookupStatus.Found, OwnKeysOf(_byId[winner])[key].First(def => SideMatches(def, side)));
    }

    private LookupResult Missing(List<int> scopes, int chainId)
    {
        if (!_firstExternal.TryGetValue(chainId, out var external))
            _firstExternal[chainId] = external = ExternalsAlong(scopes).FirstOrDefault();
        return external is not null
            ? new LookupResult(LookupStatus.Unknown, ExternalSource: external)
            : new LookupResult(LookupStatus.NotFound);
    }

    private Dictionary<string, List<ResourceDictionaryNode>> BuildDefinedIn()
    {
        var byKey = new Dictionary<string, List<ResourceDictionaryNode>>(StringComparer.Ordinal);
        foreach (var d in _byId.Values)
            foreach (var key in OwnKeysOf(d).Keys)
            {
                if (!byKey.TryGetValue(key, out var list)) byKey[key] = list = [];
                list.Add(d);
            }
        return byKey;
    }

    /// <summary>子 → 合併它的那些。只收走圖時真的會走進去的邊（兩端都在這組字典裡）。</summary>
    private Dictionary<int, List<int>> BuildParents()
    {
        var parents = new Dictionary<int, List<int>>();
        foreach (var d in _byId.Values)
            foreach (var m in d.Merged)
                if (m.ResolvedDictionaryId is { } child && _byId.ContainsKey(child))
                {
                    if (!parents.TryGetValue(child, out var list)) parents[child] = list = [];
                    list.Add(d.Id);
                }
        return parents;
    }

    /// <summary>
    /// 沿合併圖走的查找。走超過 <paramref name="budget"/> 步就放棄、回 null（呼叫端改往上找）；
    /// 鏈上第一個走得到的作用域同時走得到兩本以上有這個鍵的字典時不設上限（先後要看合併順序）。
    /// </summary>
    private LookupResult? WalkLookup(string key, List<int> scopes, ThemeSide side, int budget)
    {
        string? firstExternal = null;
        var visited = new HashSet<int>();
        var steps = 0;

        foreach (var id in scopes)
        {
            string? scopeExternal = null;
            foreach (var d in Walk(id, visited))
            {
                if (++steps > budget) return null;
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
    public IEnumerable<string> ExternalsIn(IReadOnlyList<int> chain, string? projectDir = null) =>
        ExternalsAlong(EffectiveChain(chain, projectDir));

    /// <summary>
    /// 鏈上每一個讀不到的合併都在 <paramref name="allowed"/> 裡嗎（規則 108 問的就是這個）？同一條有效鏈只走一次。
    /// </summary>
    /// <remarks>
    /// 同一個理由（PR #44 的自動安全審查）：這一題是在「查不到」的那條路上問的，每個引用問一次就又是 R × D。
    /// 答案只跟鏈有關、跟鍵無關，所以照鏈的身分記住；<paramref name="allowed"/> 換了一份或長度變了就整批重算。
    /// </remarks>
    public bool AllExternalsIn(IReadOnlyList<int> chain, string? projectDir, IReadOnlySet<string> allowed)
    {
        if (!ReferenceEquals(allowed, _allowedFor) || allowed.Count != _allowedCount)
        {
            _allExternalsAllowed.Clear();
            _allowedFor = allowed;
            _allowedCount = allowed.Count;
        }
        var scopes = EffectiveChain(chain, projectDir).ToList();
        var chainId = IdentityOf(scopes);
        if (_allExternalsAllowed.TryGetValue(chainId, out var memo)) return memo;
        return _allExternalsAllowed[chainId] = ExternalsAlong(scopes).All(allowed.Contains);
    }

    private readonly Dictionary<int, bool> _allExternalsAllowed = [];
    private IReadOnlySet<string>? _allowedFor;
    private int _allowedCount = -1;

    private IEnumerable<string> ExternalsAlong(IEnumerable<int> scopes)
    {
        var visited = new HashSet<int>();
        foreach (var id in scopes)
            foreach (var d in Walk(id, visited))
                if (d.Node is null && d.External is { } external) yield return external;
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
            else if (d.External is { } external) externals.Add(external);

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
    /// 走過的（<paramref name="visited"/>）不再走，但那條邊照樣給一筆 (null, null)。
    /// </summary>
    /// <remarks>
    /// ⚠ 用自己的堆疊，不遞迴（2026-12-25 資安掃描 F29）：合併鏈的長度是被掃的 repo 決定的（每個檔最多 511 層行內字典，
    ///   檔與檔之間再用 Source= 接下去），一層一個 stack frame 的話，幾個小檔就讓行程 stack overflow —— 那個例外接不住，
    ///   行程直接死掉、退出碼不在 0–3。XamlScanner.MaxElementDepth 擋的是同一種死法，只是在元素樹上。
    ///   順序跟遞迴版完全一樣（先序：自己 → 第一個合併的整棵 → 第二個…）。
    /// ⚠ 走過的邊也要給一筆（2026-12-25 第四輪的自動安全審查）：WalkLookup 的步數上限是數這裡給出來的筆數，
    ///   以前只有走進新字典才給，同一本被合併 n 次時後面 n−1 條邊一步都不扣，上限擋不住，每次查找都看完 n 條邊。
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
                else yield return (null, null);   // 走過的：沒有新東西，但這條邊看過了 —— 讓呼叫端的步數上限扣得到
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
            ? Backwards(d.Merged)               // WPF：後宣告的贏 → 反向先查
            : d.Merged;                          // WinUI：宣告順序先查

    // ⚠ 不用 Enumerable.Reverse：它第一次 MoveNext 就把整串複製一份，走圖只走幾步也要付整串的錢（有步數上限的那段走圖靠這個）
    private static IEnumerable<MergedReference> Backwards(List<MergedReference> list)
    {
        for (var i = list.Count - 1; i >= 0; i--) yield return list[i];
    }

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
