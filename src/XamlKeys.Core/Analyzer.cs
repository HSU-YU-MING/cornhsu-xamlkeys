namespace XamlKeys.Core;

public sealed class AnalysisResult
{
    public required string Root { get; init; }
    public required Config Config { get; init; }
    public List<Finding> Findings { get; } = [];

    /// <summary>
    /// 把報告縮到 --only 指名的那些檔案或資料夾（專案內相對正斜線路徑；root 底下的絕對路徑也收）。
    /// 分析本身**不能**只掃那幾個檔 —— 字典的合併邊、鍵的定義處與引用處散在整個專案，
    /// 只掃一個檔會把所有鍵都判成 dangling。所以是「全部分析完、只報一部分」。
    ///
    /// ⚠ 只縮「有檔案歸屬」的那幾項（finding、解析失敗、無法解析的位置、無效的 ignore、動態鍵位置）。
    ///   計數器（KeysDefined、References、MergeEdges／MergeEdgesResolved、放寬那三條的計數）**不縮**：
    ///   它們是整個專案的事實，而解析率是 exit 3 那道門 —— 把分母縮到一個資料夾會讓那道門失去意義。
    ///   ⚠ 所以摘要的檔數與鍵數會大於報告涵蓋的範圍，CLI 必須把 --only 印出來說明。
    /// </summary>
    /// <param name="unmatched">對不到任何檔案的那幾個值（原樣）。非空時呼叫端要當成輸入錯誤 ——
    /// 路徑打錯會得到 0 條 finding、exit 0，一個綠燈的假通過。</param>
    public void KeepOnly(IReadOnlyList<string> only, out List<string> unmatched)
    {
        var wanted = only
            .Select(o => (Given: o, Rel: Rel(Path.IsPathRooted(o) ? Path.GetRelativePath(Root, Path.GetFullPath(o)) : o)))
            .ToList();
        var hit = new bool[wanted.Count];

        bool Here(string file)
        {
            var rel = Rel(file);
            var any = false;
            for (var k = 0; k < wanted.Count; k++)
                // 檔案本身，或那個資料夾底下。整段比對（Dialogs 不吃 DialogsOld），不分大小寫（Windows）
                if (string.Equals(rel, wanted[k].Rel, StringComparison.OrdinalIgnoreCase) ||
                    rel.StartsWith(wanted[k].Rel + "/", StringComparison.OrdinalIgnoreCase)) { hit[k] = true; any = true; }
            return any;
        }

        // ⚠ 2026-12-26 攻擊面分析 F303：「對得到」是**有掃到的檔**，不是「有東西報出來的檔」。只看報出來的那幾項的話，
        //   `--only` 指著一個乾淨的檔（剛修好的那一個）會被說成「matched no file」、exit 2 —— 綠燈變成用法錯誤。
        //   先拿掃到的檔對一次（只標記，不刪任何東西）；剩下對不到的才是打錯字。
        foreach (var f in ScannedFiles) Here(f);

        Findings.RemoveAll(f => !Here(f.Location.File));
        ParseErrors.RemoveAll(e => !Here(e.File));
        UnresolvedSites.RemoveAll(l => !Here(l.File));
        InvalidIgnores.RemoveAll(l => !Here(l.File));
        DynamicKeySites.RemoveAll(d => !Here(d.Location.File));
        // ⚠ UnusedDefinitions 不是全專案的計數器，是「這些 unused finding 涵蓋幾個定義」——
        //   不跟著縮的話，--only 一個沒有 unused 的資料夾也會印「the 0 unused finding(s) cover 22 definition(s)」
        //   （2026-12-24 稽核；Baseline.Apply 早就這樣扣）
        UnusedDefinitions = Findings.Where(f => f.Kind == FindingKind.Unused).Sum(f => f.Definitions);

        unmatched = [.. wanted.Where((_, k) => !hit[k]).Select(w => w.Given)];

        // SourceLocation.File 本來就是正斜線相對路徑；使用者在 Windows 上給的 --only 可能用反斜線
        static string Rel(string path) => path.Replace(Path.DirectorySeparatorChar, '/').TrimEnd('/');
    }

    /// <summary>這一次列舉到、交給掃描器的每一個檔（根相對、正斜線）：XAML、C#／C++、專案檔。
    /// 只給 <see cref="KeepOnly"/> 判斷 <c>--only</c> 的值有沒有對到檔用。</summary>
    internal List<string> ScannedFiles { get; } = [];

    public int XamlFiles { get; set; }
    public int CSharpFiles { get; set; }
    public int Dictionaries { get; set; }
    public int MergeEdges { get; set; }
    public int MergeEdgesResolved { get; set; }
    public int KeysDefined { get; set; }
    public int References { get; set; }
    public int Suppressed { get; set; }

    /// <summary>Suppressed 裡被 baseline 濾掉的那部分。分開記，主控台才講得出「是 baseline 濾掉的」——
    /// 否則使用者會去找根本不存在的 ignore 註解。</summary>
    public int BaselineSuppressed { get; set; }
    public List<ParseError> ParseErrors { get; } = [];
    public List<SourceLocation> UnresolvedSites { get; } = [];

    /// <summary>全部的引用（鍵名、位置、種類）。<b>只在 Analyzer.Run 的 collectReferences 打開時才填</b> ——
    /// 大專案上這是幾萬筆，每次掃描都留著等於白佔記憶體。畫面查找紀錄的入口要靠它把紀錄接回原始碼位置。</summary>
    public List<KeyReference> CollectedReferences { get; } = [];

    /// <summary>沒寫理由、因此無效的 ignore 註解。⚠ 一定要講出來 ——
    /// 使用者以為自己壓掉了,實際上沒有。</summary>
    public List<SourceLocation> InvalidIgnores { get; } = [];
    public List<DynamicKeySite> DynamicKeySites { get; } = [];

    /// <summary>因為在「用變數查找」的 C# 檔裡以字串出現、而被算成有人用的鍵名數。
    /// ⚠ 這是一條放寬的路（見 CSharpScanner.LiteralsNearDynamicLookups），一定要計數。</summary>
    public int KeysNamedNearDynamicLookups { get; set; }

    /// <summary>因為符合 C# 裡組出來的鍵名樣式（<c>$"Icon{name}"</c> 的 <c>Icon…</c>）而被算成可能有人用的鍵名數。
    /// ⚠ 放寬的路，一定要計數。</summary>
    public int KeysMatchingComposedLookups { get; set; }

    /// <summary>名字以一般字串出現在同一個專案的 C# 裡（不是查找參數）而被算成有人用的鍵名數。
    /// 鍵名交給自己寫的輔助方法時（<c>BindBrush(p, this, "FnBlade")</c>）就是這樣。⚠ 放寬的路，一定要計數。</summary>
    public int KeysNamedInCode { get; set; }

    /// <summary>XAML 沒有定義、但名字出現在 C# 字串裡的 DynamicResource 引用數 —— 程式在執行期把鍵寫進資源。
    /// 不報懸空。⚠ 放寬的路，一定要計數。</summary>
    public int DynamicKeysNamedInCode { get; set; }

    /// <summary>XAML 沒有定義、但 C# 用 Resources.Add／Resources[…] = 加進資源的鍵的引用數。不報懸空。</summary>
    public int KeysAddedInCode { get; set; }
    /// <summary>引用的鍵以「C# 組鍵名寫進資源」的固定開頭起頭（規則 90）—— 不報懸空。</summary>
    public int KeysMatchingComposedWrites { get; set; }

    /// <summary>UserControl 裡的 DynamicResource：自己的作用域沒有，但它在 XAML 裡**每一個**被放置的地方都有。
    /// 不報 out-of-scope。⚠ 放寬的路，一定要計數。</summary>
    public int KeysResolvedThroughHosts { get; set; }

    /// <summary>寫在自訂控制項元素上（或裡面）的引用，由那個控制項類別自己的 &lt;X.Resources&gt; 提供。不報 out-of-scope。</summary>
    public int KeysFromControlResources { get; set; }

    /// <summary>為了在啟動時被建立而放在 App.xaml 資源裡的物件（Caliburn.Micro 的 &lt;local:Bootstrapper x:Key="…"/&gt;）。不報 unused。</summary>
    public int StartupResources { get; set; }

    /// <summary>字典裡有 x:Key 的子字典（執行期由程式挑一本合併）的個數。裡面的鍵當成可見、彼此互斥。</summary>
    public int KeyedDictionaries { get; set; }

    /// <summary>別的專案（使用函式庫的 App）蓋掉函式庫定義的鍵名數 —— 刻意的覆寫，不報 shadowed。</summary>
    public int LibraryKeyOverrides { get; set; }

    /// <summary>以元素寫法載入（<c>&lt;suki:SukiTheme/&gt;</c>）、而類別就在這棵樹裡的字典數 —— 原本會算成 external。</summary>
    public int ClassBackedDictionaries { get; set; }

    /// <summary>重新定義了框架內建鍵（WinUI 的輕量樣式覆寫、System* 前綴）而沒有判「沒人用」的鍵名數。
    /// 框架自己的樣板在執行期會讀它們 —— 原始碼樹裡看不到這個引用。</summary>
    public int FrameworkKeyOverrides { get; set; }

    /// <summary>因為「只被沒人用的資源引用」而連帶判成沒人用的鍵名數（含在 unused 計數裡）。</summary>
    public int UnusedOnlyViaUnused { get; set; }

    /// <summary>懸空或沒人用、卻因為這棵樹太大而沒有算「Did you mean」建議的鍵名數（<see cref="NearMiss.SuggestAll"/> 的預算）。
    /// 只少了訊息結尾那半句建議，finding 本身照報。主控台的摘要會講出來。</summary>
    public int NearMissHintsSkipped { get; set; }
    public List<string> ExternalSources { get; } = [];

    /// <summary>內容已知的主題合併來源（鍵名有清單）：算進覆蓋率的「解析得到」，見 FrameworkKeys.IsKnownThemeSource。</summary>
    public List<string> KnownThemeSources { get; } = [];

    /// <summary>這棵樹合併了的選用主題套件（avalonia-fluent、community-toolkit…）。</summary>
    public IReadOnlySet<string> ThemePacksInUse { get; set; } = new HashSet<string>();
    public bool HasApplication { get; set; }
    public List<ThemeSide> Sides { get; } = [];

    public int Projects { get; set; }
    public int ApplicationProjects { get; set; }

    /// <summary>因為定義在函式庫專案而沒有判斷「沒人用」的鍵數。
    /// ⚠ 一定要出現在 summary —— 否則使用者會以為工具看過那些鍵了。</summary>
    public int LibraryKeysNotChecked { get; set; }

    /// <summary>被認成「同一組的替代字典」（語系／主題變體）而沒有報覆蓋的組數。</summary>
    public int VariantDictionaryGroups { get; set; }

    /// <summary>解析不到、但確認是框架提供的引用數。</summary>
    public int FrameworkProvided { get; set; }

    /// <summary>這棵樹引用了 .NET 內建的 Fluent 主題（PresentationFramework.Fluent）。</summary>
    public bool WpfFluentThemeInUse { get; set; }

    /// <summary>程式在執行期合併進來的字典數（主題切換）。</summary>
    public int RuntimeLoadedDictionaries { get; set; }

    /// <summary>分層主題裡被覆寫、但在另一個主題裡是贏家的定義數（Windows11 主題蓋掉一部分 Windows10 的色票）。不報 shadowed。</summary>
    public int LayeredOverrides { get; set; }

    /// <summary>規則 108：擋在前面的看不到的來源全是這棵樹裡程式寫內容的字典、而鍵名在樹裡哪裡都沒出現 —— 照常報懸空的引用數。</summary>
    public int KeysNoCodeBuiltDictionaryNames { get; set; }
    /// <summary>被合併順序蓋掉、但有 {StaticResource} 在載入時解析到它的定義（規則 88）—— 不報 shadowed。</summary>
    public int ShadowedButResolvedByStatic { get; set; }

    /// <summary>以 x:Name 命名、code-behind 當欄位（或 C++/WinRT 存取函式）使用的資源數。不報 unused。</summary>
    public int KeysUsedAsFields { get; set; }

    /// <summary>x:Class 字典在 C# 裡被 new 出來的個數。不報孤兒，但也不加進任何作用域。</summary>
    public int DictionariesCreatedInCode { get; set; }

    /// <summary>放在 Resources 裡的 TeachingTip（WinUI 的掛法，用自己的 IsOpen 打開）。不報 unused。</summary>
    public int PlacedTeachingTips { get; set; }

    /// <summary>不在 Resources 裡的 &lt;ResourceDictionary&gt; 元素（圖表 Palette）裡的鍵。由那個控制項讀，不報 unused。</summary>
    public int InlineDictionaryKeys { get; set; }

    /// <summary>同一本字典裡、條件互補（條件式 XAML 的 Present／NotPresent）的同名定義數。執行期只有一個存在，不報重複鍵與覆蓋。</summary>
    public int ConditionalAlternatives { get; set; }

    /// <summary>框架隱含載入的主題字典數（Themes/Generic.xaml 之類）。</summary>
    public int ImplicitThemeDictionaries { get; set; }

    /// <summary>被認成「執行期才挑一本」的家族（語系檔、主題檔）而沒有報孤兒的檔案數。</summary>
    public int RuntimeSelectedFamilyFiles { get; set; }

    /// <summary>函式庫專案裡解析不到、因此沒有納入 gate 的引用數。</summary>
    public int LibraryUnresolvedReferences { get; set; }

    /// <summary>unused 的 finding 涵蓋的定義總數（同名鍵在多本變體字典裡只報一筆）。</summary>
    public int UnusedDefinitions { get; set; }

    /// <summary>鍵定義在別的專案裡而沒有判斷作用域的引用數。</summary>
    public int CrossProjectReferences { get; set; }

    /// <summary>被當成測試素材而跳過的檔案數。</summary>
    public int TestFilesExcluded { get; set; }

    public double Coverage => MergeEdges == 0 ? 100.0 : 100.0 * MergeEdgesResolved / MergeEdges;

    /// <summary>
    /// 整份結果不可信。⚠ 判定順序與訊息都是凍結面的一部分（<c>FrozenContractTests</c> 守著）。
    /// </summary>
    public bool Untrustworthy(out string reason)
    {
        // ⚠ 順序照原樣：掃不到東西 → 合併解析率 → 剖析失敗。兩個條件同時成立時印哪一句是看得見的
        //   行為，重排等於無聲地換掉使用者讀到的原因。
        if (NothingScanned(out reason)) return true;
        if (MergesUnresolved(out reason)) return true;
        if (ReferencesUnparsed(out reason)) return true;

        reason = "";
        return false;
    }

    /// <summary>
    /// 「掃到的引用清單湊不齊」。這是 <see cref="Untrustworthy"/> 的子集：掃不到 XAML、掃不到鍵、
    /// 或太多檔剖析失敗（它們裡面的引用我們沒看到）。
    ///
    /// 把引用接回原始碼位置的消費端看這一條，不看合併鏈的解析率 —— 解析率低只代表 unused 不可信，
    /// 而那是這個入口完全沒有計算的東西。⚠ 反過來不行：剖析失敗會讓「靜態掃不到這個鍵的引用」
    /// 這句話變成謊話（引用其實在那個讀不進來的檔裡），所以那一條**要**看。
    /// </summary>
    public bool ReferencesIncomplete(out string reason)
    {
        if (NothingScanned(out reason)) return true;
        if (ReferencesUnparsed(out reason)) return true;

        reason = "";
        return false;
    }

    private bool NothingScanned(out string reason)
    {
        if (XamlFiles == 0)
        {
            reason = TestFilesExcluded > 0
                ? $"no XAML files were found under the scan root -- {TestFilesExcluded} file(s) were skipped " +
                  $"because they sit under test paths (set includeTests in the config to scan them)"
                : "no XAML files were found under the scan root";
            return true;
        }
        // ⚠ 這一條以前只說「the scan root may be wrong」—— 而這裡 XamlFiles > 0，它明明找到了檔案
        //   也讀完了。真的指錯路徑的情況上面那一條（XamlFiles == 0）就接住了，走到這裡的專案是
        //   「讀到了，裡面沒有資源鍵」。把兩種可能都說出來，使用者才知道下一步要往哪走：
        //   這個專案本來就沒有字典，還是根目錄指到了只有畫面、沒有定義鍵的那一層。
        if (KeysDefined == 0)
        {
            reason = $"no resource keys were defined in the {XamlFiles} XAML file(s) that were scanned -- " +
                     "either this project defines none, or the scan root points at a folder that has views " +
                     "but not the dictionaries that define their keys";
            return true;
        }

        reason = "";
        return false;
    }

    /// <summary>⚠ 這一條是**只**關於 unused 的：合併鏈有讀不到的字典，就說不出「沒有人用這個鍵」。
    /// 引用清單本身不會因此變錯，所以只接引用的消費端（畫面查找紀錄的入口）不看這一條。</summary>
    private bool MergesUnresolved(out string reason)
    {
        if (Coverage < Config.MinCoverage)
        {
            reason = $"only {Coverage:F1}% of merged dictionaries could be resolved " +
                     $"(minimum {Config.MinCoverage:0.#}%) -- 'unused' cannot be trusted";
            return true;
        }

        reason = "";
        return false;
    }

    /// <summary>⚠ 讀不進來的檔跟讀不到的字典一樣危險：它裡面的引用我們沒看到，
    /// 於是它用到的鍵會被報成「沒人用」。之前這只是結尾的一行 note，退出碼照樣 0 ——
    /// 那就是另一條「謊報健康」的通道。接引用的消費端也要看這一條：引用其實在那個讀不進來的檔裡時，
    /// 「靜態掃不到這個鍵的引用」就是一句謊話。</summary>
    private bool ReferencesUnparsed(out string reason)
    {
        var parsed = XamlFiles - ParseErrors.Count;
        if (XamlFiles > 0 && 100.0 * parsed / XamlFiles < Config.MinCoverage)
        {
            reason = $"{ParseErrors.Count} of {XamlFiles} XAML file(s) could not be parsed " +
                     $"(minimum {Config.MinCoverage:0.#}% must parse) -- references inside them were not seen";
            return true;
        }

        reason = "";
        return false;
    }

    public int Count(FindingKind k) => Findings.Count(f => f.Kind == k);
    public int CountSeverity(Severity s) => Findings.Count(f => f.Severity == s);
}

/// <summary>
/// 作用域查找與 finding 判定。
///
/// 核心不變量（違反任何一條就會害使用者刪掉有用的東西）：
///   1. 路上遇到解析不到的外部字典 -> Unknown，**絕不是** NotFound。
///   2. 「沒人用」只看鍵名有沒有被任何地方引用過，不看作用域 —— 刻意少報。
///   3. 鍵在專案裡找得到、只是不在這條鏈上 -> OutOfScope（warn），不是懸空（fail）。
///   4. 函式庫專案不報 unused／orphan，作用域放寬到整個專案 —— 它的字典是給別人合併的。
///   5. 框架自己提供的鍵不是懸空。
/// </summary>
public sealed partial class Analyzer
{
    private static readonly string[] DefaultExcludes =
        ["bin", "obj", "node_modules", "packages", "artifacts", "TestResults"];

    /// <summary>兩本字典的鍵有這個比例以上重疊、而且都夠大時，當成「同一組的替代字典」
    /// （語系檔、深淺主題檔），不報覆蓋。</summary>
    private const double VariantOverlap = 0.6;
    private const int VariantMinKeys = 5;

    /// <param name="collectReferences">把全部的引用留在 <see cref="AnalysisResult.CollectedReferences"/>。
    /// 預設關 —— 只有讀畫面查找紀錄的入口需要（它要把紀錄接回原始碼位置）。</param>
    public static AnalysisResult Run(string root, Config config, bool collectReferences = false) =>
        Run(root, config, collectReferences, NearMiss.DefaultBudget);

    /// <param name="nearMissBudget">「Did you mean」建議的工作量預算（<see cref="NearMiss.SuggestAll"/>）。只有測試會改它。</param>
    internal static AnalysisResult Run(string root, Config config, bool collectReferences, long nearMissBudget)
    {
        root = Path.GetFullPath(root);
        var result = new AnalysisResult { Root = root, Config = config };

        var testSkipped = 0;
        var xamlFiles = EnumerateFiles(root, "*.xaml", config, () => testSkipped++)
                        .Concat(EnumerateFiles(root, "*.axaml", config, () => testSkipped++)).ToList();
        var csFiles = EnumerateFiles(root, "*.cs", config).ToList();
        // ⚠ C++/WinRT 的 XAML 專案是 .vcxproj（2026-11-15 第八輪：Windows Terminal、Windows App SDK 範例）
        var projFiles = EnumerateFiles(root, "*.csproj", config)
                        .Concat(EnumerateFiles(root, "*.vcxproj", config))
                        .Concat(EnumerateFiles(root, "*.vbproj", config)).ToList();   // VB.NET 的 WPF／UWP 專案（Windows-universal-samples 的 vb/）
        result.TestFilesExcluded = testSkipped;

        result.XamlFiles = xamlFiles.Count;
        result.CSharpFiles = csFiles.Count;

        var projects = new ProjectIndex(root, projFiles, xamlFiles);

        // 規則 72：C++/WinRT 專案的程式碼也要讀 —— Resources().Lookup(box_value(L"Key"))、
        // 以及 x:Name 資源的存取函式。只讀有 XAML 的 .vcxproj 專案底下的 .cpp／.h（Windows Terminal 有上千個 C++ 檔）。
        if (projects.CppProjectDirs.Count > 0)
        {
            var xamlProjects = xamlFiles.Select(f => projects.ProjectDirOf(f)).OfType<string>()
                                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var cppDirs = projects.CppProjectDirs.Where(xamlProjects.Contains).ToList();
            if (cppDirs.Count > 0)
                csFiles.AddRange(EnumerateFiles(root, "*.cpp", config).Concat(EnumerateFiles(root, "*.h", config))
                    .Where(f => projects.ProjectDirOf(f) is { } p && cppDirs.Contains(p, StringComparer.OrdinalIgnoreCase)));
        }
        result.Projects = projects.ProjectCount;
        result.ApplicationProjects = projects.ApplicationCount;
        foreach (var f in xamlFiles.Concat(csFiles).Concat(projFiles))
            result.ScannedFiles.Add(Path.GetRelativePath(root, f).Replace('\\', '/'));

        var resolver = new SourceResolver(root, projFiles, config.ExternalDictionaries);
        var scanner = new XamlScanner(root, resolver);
        foreach (var f in xamlFiles) scanner.ScanFile(f);
        // ⚠ 去重用集合，不要用 List.Contains（2026-12-25 資安掃描 F26）：同一個網址對到幾十萬個命名空間時，
        //   每加一個都把整條清單掃一遍就是平方。清單本身的順序照舊（第一次出現的順序）。
        var xmlnsSeen = new HashSet<(string, string)>();
        foreach (var (url, clr) in CSharpScanner.ReadXmlnsDefinitions(csFiles))
        {
            if (!xmlnsSeen.Add((url, clr))) continue;
            if (!scanner.XmlnsMap.TryGetValue(url, out var list)) scanner.XmlnsMap[url] = list = [];
            list.Add(clr);
        }
        scanner.LinkMergedDictionaries();
        scanner.ResolveElementTypes();
        result.KeyedDictionaries = scanner.KeyedDictionaries;
        result.ClassBackedDictionaries = scanner.ClassBackedDictionariesLinked;

        var cs = new CSharpScanner(root) { ProjectOf = projects.ProjectDirOf };
        foreach (var d in scanner.Definitions)
            if (d.IsMarkupKey && !d.IsFrameworkKey && d.MemberName is { } member)
            {
                cs.WordsToFind.Add(member);
                if (d.MarkupType is { } type) cs.TypesToFind.Add(type);
            }
        foreach (var cls in scanner.UsesOfClass.Keys.Concat(scanner.DictionaryByClass.Keys))
            cs.ClassesToFind.Add(cls[(cls.LastIndexOf('.') + 1)..]);
        foreach (var f in csFiles) cs.ScanFile(f);

        result.ParseErrors.AddRange(scanner.Errors);
        result.UnresolvedSites.AddRange(scanner.UnresolvedSites);
        result.InvalidIgnores.AddRange(scanner.InvalidIgnores);
        result.DynamicKeySites.AddRange(cs.DynamicSites);

        var dicts = scanner.Dictionaries;
        result.Dictionaries = dicts.Count;
        result.KeysDefined = scanner.Definitions.Count;

        // 讀不到的合併先記下來，等方言定了再分「內容已知的主題」與「真的看不到」（見下面 AssignDialects 之後）
        var externalMerges = new List<(string Source, ResourceDictionaryNode Dict)>();
        foreach (var d in dicts)
            foreach (var m in d.Merged)
            {
                result.MergeEdges++;
                if (m.IsExternal) externalMerges.Add((m.RawSource, d));
                else result.MergeEdgesResolved++;
            }

        // 每本字典記住自己屬於哪個專案 —— Application.Resources 的作用域是該專案的,
        // 不是整棵樹的（見 ScopeEngine.EffectiveChain）。
        foreach (var d in dicts)
        {
            d.ProjectDir = projects.ProjectDirOf(d.File);
            if (d.ProjectDir is null) d.LinkedProjects = resolver.LinkedInto(d.File);
        }

        ApplyThemeSides(dicts, config);
        var themeEntries = PropagateThemeSides(dicts);
        // 規則 66：mergedDictionaries.Add(new DarkTheme()) —— x:Class 字典在 C# 裡被建立（限相關專案）
        // ⚠ 2026-11-15 第八輪 Xamarin.Forms 的 ThemingDemo：舊版只認字面路徑，DarkTheme.xaml 被報成孤兒。
        var createdDicts = new HashSet<int>();
        foreach (var (cls, id) in scanner.DictionaryByClass)
        {
            var shortName = cls[(cls.LastIndexOf('.') + 1)..];
            var dictProject = projects.ProjectDirOf(dicts[id].File);
            if (cs.ClassesCreatedInCodeByProject.Any(c => c.Class == shortName
                    && (c.Project is null || dictProject is null || projects.Related(c.Project).Contains(dictProject))))
                createdDicts.Add(id);
        }
        foreach (var id in createdDicts) dicts[id].IsCreatedInCode = true;
        // 規則 87：Application 類別把它加進 Application.Resources —— 這種知道放在哪裡，算那個專案的 Application 作用域
        foreach (var (cls, id) in scanner.DictionaryByClass)
        {
            var shortName = cls[(cls.LastIndexOf('.') + 1)..];
            var dictProject = projects.ProjectDirOf(dicts[id].File);
            if (!cs.DictionariesAddedToApplication.Any(c => c.Class == shortName
                    && string.Equals(c.Project, dictProject, StringComparison.OrdinalIgnoreCase)))
                continue;
            dicts[id].IsRuntimeLoaded = true;
            result.RuntimeLoadedDictionaries++;
        }
        result.DictionariesCreatedInCode = createdDicts.Count;
        // 規則 98：執行期主題樣板（ControlzEx／MahApps 的 Theme.Template.xaml）—— 值是 {{ThemeName}} 這種佔位字，
        // ThemeManager 執行期填好、XamlReader.Load、加進 Application.Resources。沒人合併它是正常的。
        // ⚠ 2026-11-16 第十六輪 ControlzEx：Showcase 的 Theme.Template.xaml 被報孤兒，引用它的 53 筆報 out-of-scope。
        var mergedTargets = dicts.SelectMany(x => x.Merged).Select(m => m.ResolvedDictionaryId).OfType<int>().ToHashSet();
        foreach (var d in dicts.Where(d => d.IsStandaloneFile && !mergedTargets.Contains(d.Id)))
        {
            string text;
            try { text = File.ReadAllText(d.File); }
            catch (IOException) { continue; }
            if (!ThemeTemplatePlaceholder().IsMatch(text)) continue;
            d.IsRuntimeLoaded = true;
            result.RuntimeLoadedDictionaries++;
        }
        // 規則 92：App 繼承的是樹外的類別（AppSuiteApplication 之類）—— 那個基底可能在程式裡加資源，Application 作用域裡有看不到的東西
        // ⚠ 2026-11-15 第十五輪 ULogViewer：App : AppSuiteApplication（CarinaStudio.AppSuite，NuGet），Fluent 主題、圖示都由它載入 —— 720 筆假懸空、232 筆假 gate。
        foreach (var d in dicts.Where(d => d.IsApplicationScope))
        {
            if (!scanner.ClassOfFile.TryGetValue(Path.GetFullPath(d.File), out var appClass)) continue;
            var shortName = appClass[(appClass.LastIndexOf('.') + 1)..];
            if (!cs.ClassBases.TryGetValue(shortName, out var baseClass)) continue;
            if (cs.TypeAliases.TryGetValue(baseClass, out var aliased)) baseClass = aliased;   // Avalonia 的範例：using AvApplication = Avalonia.Application
            // WPF 的 code-behind 常常只寫介面（partial class App : IDisposable, ISingleInstanceApp）—— 基底在 XAML 的根元素
            // ⚠ 2026-11-15 第十五輪 Flow Launcher、ScreenToGif：第一版把 IDisposable 當成樹外的基底，程式查找的真懸空跟著被遮掉
            if (baseClass.Length > 1 && baseClass[0] == 'I' && char.IsUpper(baseClass[1])) continue;
            if (ResourceFreeApplicationBases.Contains(baseClass) || cs.ClassesDeclared.Contains(baseClass)) continue;
            d.Merged.Add(new MergedReference
            {
                RawSource = $"<{baseClass}/> (base class of {shortName})",
                Location = new SourceLocation(Path.GetRelativePath(root, d.File).Replace(Path.DirectorySeparatorChar, '/'), 1),
                ResolvedDictionaryId = null,
                ExternalReason = $"the application class derives from '{baseClass}', which is not in this tree; a library base class can add resources in code",
            });
            externalMerges.Add((d.Merged[^1].RawSource, d));   // 算進看不到的來源（覆蓋率、程式查找的「樹裡有沒有看不到的東西」）
            result.MergeEdges++;
        }
        MarkRuntimeLoaded(dicts,
                          [.. cs.LoadedDictionaryPaths, .. scanner.MentionedPaths.Select(m => (m.Path, projects.ProjectDirOf(m.File)))],
                          result, resolver.ProjectDirsOfAssembly);
        result.HasApplication = projects.HasAnyApplication;

        var sides = DetermineSides(dicts);
        result.Sides.AddRange(sides);

        var allRefs = scanner.References.Concat(cs.References).ToList();
        result.References = allRefs.Count;

        // 方言。
        // ⚠ 這會把合併字典的優先序整個倒過來（WPF 後宣告的贏、WinUI 相反），
        //   判錯的話 shadowed 的贏家與輸家會對調，使用者會改錯那一個。
        //
        //   兩條教訓：
        //   (a) **依據是 csproj，不是 XAML 寫法** —— wpfui 是 WPF 函式庫但刻意沿用
        //       WinUI 的 {ThemeResource} 與鍵名，只看 XAML 會判錯。
        //   (b) **逐專案判，不是整棵樹判一次** —— ModernWpf 是 WPF 函式庫，
        //       但 repo 裡一個 tools/ 底下的輔助工具寫了 <UseWinUI>true</UseWinUI>，
        //       整次掃描的優先序因此被翻過來。
        //   明寫 --dialect／config 時一律照使用者說的，整棵樹同一個值。
        AssignDialects(dicts, projects, config, allRefs);

        // 內容已知的主題（WinUI 的 XamlControlsResources、Avalonia 的 FluentTheme、CommunityToolkit、Uno…）：
        // 鍵名都在清單裡，不算「讀不到」。查找時仍是看不到的合併（不在清單的鍵照舊是 external）。
        // ⚠ 要在方言定了之後才分：Uno 的清單只對 WinUI 字典算（跟 Avalonia 同名的主題元素撞名）。
        foreach (var (source, d) in externalMerges)
        {
            if (FrameworkKeys.IsKnownThemeSource(source, d.Dialect))
            {
                result.MergeEdgesResolved++;
                if (!result.KnownThemeSources.Contains(source)) result.KnownThemeSources.Add(source);
            }
            else if (!result.ExternalSources.Contains(source)) result.ExternalSources.Add(source);
        }

        // 選用的主題清單只在真的合併了那個主題時才算（.NET 的 WPF Fluent、Avalonia、Uno…）。
        // 沒用它的專案不該被這份清單遮掉真懸空。
        result.ThemePacksInUse = FrameworkKeys.PacksUsedBy(externalMerges.Select(e => (e.Source, e.Dict.Dialect)));
        result.WpfFluentThemeInUse = result.ThemePacksInUse.Contains("wpf-fluent");

        // dialect 傳 null：每本字典用自己專案的方言（AssignDialects 已經設好）
        var engine = new ScopeEngine(dicts, dialect: null, SidesPresent(dicts));
        var ctx = new Context(root, dicts, projects, scanner.Definitions, allRefs, engine, config, themeEntries)
        { HintBudget = new NearMissBudget(nearMissBudget) };
        if (collectReferences) result.CollectedReferences.AddRange(allRefs);
        ctx.ClassOfFile = scanner.ClassOfFile;
        ctx.XamarinFormsFiles = scanner.XamarinFormsFiles;
        ctx.AvaloniaFiles = scanner.AvaloniaFiles;
        ctx.LinkedInto = resolver.LinkedInto;
        ctx.UsesOfClass = scanner.UsesOfClass;
        ctx.ClassesCreatedInCode.UnionWith(cs.ClassesCreatedInCode);
        foreach (var site in cs.DynamicSites) ctx.DynamicSiteFiles.Add(site.Location.File);
        ctx.MarkupMembersInCode.UnionWith(cs.WordsFound);
        ctx.MarkupTypesInTree.UnionWith(cs.TypesDeclared);
        ctx.QualifiedMarkupTypesInTree.UnionWith(cs.QualifiedTypesDeclared);

        // ⚠ 下面三條「C# 讓它算有人用」都只標**相關專案裡的那幾份定義**（同一個專案、或以 ProjectReference 連在一起的，
        //   見 ProjectIndex.Related），不是把鍵名加進全樹的 ReferencedNames。
        //   unused 以名字算（為了在地化），加名字等於全樹同名的定義一起赦免 —— 實測 maui-samples：
        //   某個範例的 C# 有 "Success"，另一個範例 Colors.xaml 裡真的沒人用的 Success 就跟著消失了。
        // 只計「真的會被判 unused 的鍵」：函式庫的鍵本來就不判，算進來只會灌水。
        var appKeys = ctx.Definitions.Where(d => !ctx.InLibrary(ctx.ById[d.DictionaryId].File))
                                     .Select(d => d.Key).ToHashSet(StringComparer.Ordinal);
        var defsByProjectAndName = ctx.Definitions
            .GroupBy(d => (ctx.ById[d.DictionaryId].ProjectDir ?? "", d.Key))
            .ToDictionary(g => g.Key, g => g.ToList());

        // 回傳這次新救回的鍵名（之前沒有任何引用、也還沒被別的規則救過、而且會被判 unused 的）
        bool Rescue(KeyDefinition d)
        {
            ctx.CSharpNames.Add(d.Key);
            var fresh = !ctx.ReferencedNames.Contains(d.Key) && !ctx.UsedByCodeNames.Contains(d.Key) && appKeys.Contains(d.Key);
            ctx.UsedByCode.Add(d);
            return fresh;
        }

        // 規則 31：用變數查找的檔裡，跟某個鍵同名的字串（理由見 CSharpScanner.LiteralsNearDynamicLookups）
        var near = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (text, loc) in cs.LiteralsNearDynamicLookups)
            foreach (var proj in ctx.Projects.Related(ctx.Projects.ProjectDirOf(ctx.Abs(loc.File))))
            {
                if (!defsByProjectAndName.TryGetValue((proj, text), out var defs)) continue;
                foreach (var d in defs) if (Rescue(d)) near.Add(d.Key);
                ctx.UsedByCodeNames.UnionWith(defs.Select(d => d.Key));
            }
        result.KeysNamedNearDynamicLookups = near.Count;

        // 規則 35：組出來但有固定開頭／結尾的鍵名（$"Icon{name}"、"Icon" + name）→ 同一個專案裡符合樣式的鍵。
        // ⚠ 這是一條放寬的路，所以：樣式要夠長（DynamicKeySite.MinPatternLength）、只比同一個專案、一定計數。
        var patterns = cs.DynamicSites.Where(s => s.HasPattern).ToList();
        // 規則 64：組出來、前後都有固定部分的字串字面，即使沒有直接傳給查找（先存進變數）也算。
        // ⚠ 2026-11-15 第八輪 dnGrep：bgColor = $"Match.Group.{groupIdx}.Highlight.Background"; …SetResourceReference(…, bgColor)
        //   —— 6 套主題各 9 個鍵被報成沒人用。只收前後各至少 3 個字的（只有一頭的太寬，見 CSharpScanner）。
        var literalPatterns = cs.ComposedLiteralsInCode.ToList();
        if (patterns.Count > 0 || literalPatterns.Count > 0)
        {
            // ⚠ 建索引，不要每個定義都把全部樣式掃一遍（2026-12-25 資安掃描 F27）：定義與樣式的數量都是被掃的 repo 決定的，
            //   同一個 FindResource("zzz" + a) 複製到一萬個檔就是一萬條樣式。索引裡同一個 (開頭, 結尾, 專案) 只記一次，
            //   查一個鍵只碰真的是它開頭、結尾的那幾條。符合的條件跟以前逐條比完全一樣（ComposedPatternIndex 的說明）。
            var index = new ComposedPatternIndex();
            foreach (var p in patterns) index.Add(p.Prefix!, p.Suffix, p.Project, strict: false);
            foreach (var l in literalPatterns) index.Add(l.Prefix, l.Suffix, l.Project, strict: true);

            var rescued = new HashSet<string>(StringComparer.Ordinal);
            foreach (var d in ctx.Definitions)
            {
                var proj = ctx.ById[d.DictionaryId].ProjectDir;
                if (!index.Any(d.Key, proj is null ? null : p => ctx.Projects.Related(p).Contains(proj)))
                    continue;
                if (Rescue(d)) rescued.Add(d.Key);
            }
            ctx.UsedByCodeNames.UnionWith(rescued);
            result.KeysMatchingComposedLookups = rescued.Count;
        }

        // 規則 43：名字以一般字串出現在同一個專案的 C# 裡（不是查找參數）。規則 31 的放寬版，理由見 CSharpScanner.NamesInCode。
        var namedInCode = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (text, proj, inWriter) in cs.NamesInCode.Distinct())
        {
            if (inWriter) continue;   // 寫進資源的檔是在定義，不是在使用（見 CSharpScanner.NamesInCode）
            foreach (var q in ctx.Projects.Related(proj))
            {
                if (!defsByProjectAndName.TryGetValue((q, text), out var defs)) continue;
                foreach (var d in defs) if (Rescue(d)) namedInCode.Add(d.Key);
            }
        }
        ctx.UsedByCodeNames.UnionWith(namedInCode);
        result.KeysNamedInCode = namedInCode.Count;

        // 懸空的 DynamicResource 判定用：整棵樹的字串（執行期寫進資源的鍵跨專案 —— dnSpy 的主程式寫、外掛的 XAML 讀）
        ctx.NamesInCode.UnionWith(cs.NamesInCode.Select(n => n.Text));

        // 規則 108：用元素合併、類別就在這棵樹的 C# 裡、直接繼承 ResourceDictionary 的字典（Unigram 的 <common:Theme/>）。
        // 它的內容是程式寫的 —— 我們讀得到那些程式：它寫得出來的鍵名，一定在 C# 裡以字串（或組字的固定片段）出現過。
        // ⚠ 那個檔從樹外的組件載入 XAML 時不算（ModernWpf 的 FluentControlsResources 載入
        //   /PresentationFramework.Fluent;component/Themes/Fluent.xaml —— KeyboardFocusBorderColorBrush 就在那裡）。
        foreach (var (source, _) in externalMerges)
            if (source.Length > 3 && source[0] == '<' && source.EndsWith("/>", StringComparison.Ordinal)
                && cs.XamlAssembliesNamedByClass.TryGetValue(source[1..^2], out var asms)
                && asms.All(a => resolver.ProjectDirsOfAssembly(a).Count > 0))
                ctx.CodeBuiltSources.Add(source);
        ctx.ComposedSuffixesInCode.AddRange(cs.ComposedSuffixesInCode);
        ctx.ComposedNamesInCode.AddRange(cs.ComposedNamesInCode);
        foreach (var (prefix, proj) in cs.KeyPrefixesAddedInCode)
            ctx.KeyPrefixesAddedInCode.Add((prefix, proj ?? ""));
        foreach (var (k, proj) in cs.KeysAddedInCode)
        {
            if (!ctx.KeysAddedInCode.TryGetValue(proj ?? "", out var set))
                ctx.KeysAddedInCode[proj ?? ""] = set = new HashSet<string>(StringComparer.Ordinal);
            set.Add(k);
        }

        EmitDuplicateKeys(dicts, result, config);
        EmitReferenceFindings(ctx, sides, result);
        EmitShadowed(ctx, result);
        EmitUnused(ctx, result);
        EmitDeadLocalCopies(ctx, result);   // ⚠ 要在 EmitReferenceFindings 之後：靠它收集 Reached／OpenNames
        EmitUnusedOnlyViaUnused(ctx, result);   // ⚠ 要在上面兩個之後：從它們報出來的定義往下推
        EmitOrphanDictionaries(ctx, result);

        result.Findings.Sort(CompareFindings);
        return result;
    }

    /// <summary>判定期間用得到的所有索引。</summary>
    private sealed class Context
    {
        private readonly string _root;

        public Context(string root, IReadOnlyList<ResourceDictionaryNode> dicts, ProjectIndex projects,
                       IReadOnlyList<KeyDefinition> defs, List<KeyReference> refs,
                       ScopeEngine engine, Config config,
                       Dictionary<int, HashSet<int>> themeEntries)
        {
            _root = root;
            ThemeEntriesOf = themeEntries;
            Dicts = dicts;
            Projects = projects;
            Definitions = defs;
            References = refs;
            Engine = engine;
            Config = config;

            ById = dicts.ToDictionary(d => d.Id);
            DefinedNames = new HashSet<string>(defs.Select(d => d.Key), StringComparer.Ordinal);
            ReferencedNames = new HashSet<string>(refs.Select(r => r.Key), StringComparer.Ordinal);

            // 函式庫專案的作用域：整個專案的鍵（使用者會合併哪幾本，我們不可能知道）
            DefinedByProject = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in defs)
            {
                var dict = ById[d.DictionaryId];
                var proj = projects.ProjectDirOf(dict.File) ?? "";
                if (!DefinedByProject.TryGetValue(proj, out var set))
                    DefinedByProject[proj] = set = new HashSet<string>(StringComparer.Ordinal);
                set.Add(d.Key);
            }
        }

        public IReadOnlyList<ResourceDictionaryNode> Dicts { get; }
        public ProjectIndex Projects { get; }
        public IReadOnlyList<KeyDefinition> Definitions { get; }
        public List<KeyReference> References { get; }
        public ScopeEngine Engine { get; }
        public Config Config { get; }
        public Dictionary<int, ResourceDictionaryNode> ById { get; }
        public HashSet<string> DefinedNames { get; }
        public HashSet<string> ReferencedNames { get; }
        public Dictionary<string, HashSet<string>> DefinedByProject { get; }

        /// <summary>至少被一個 XAML 引用靜態解析到的定義（以參考比較）。</summary>
        public HashSet<KeyDefinition> Reached { get; } = [];
        /// <summary>有 {StaticResource} 解析到的定義。StaticResource 在載入那一刻解析，字典檔裡的引用拿到的是同檔（前面）的那份，
        /// 不管之後合併順序誰蓋掉誰 —— 這種定義不是「永遠贏不了」（規則 88）。</summary>
        public HashSet<KeyDefinition> ReachedByStatic { get; } = [];

        /// <summary>有引用在靜態上**沒有**解析成功的鍵名（解析不到、被 ignore 掉而沒查）。
        /// 執行期沿著視覺樹往上找時，這種引用可能落到任何一份同名的定義上 —— 見 EmitDeadLocalCopies。</summary>
        public HashSet<string> OpenNames { get; } = new(StringComparer.Ordinal);

        /// <summary>C# 用過的鍵名：字面查找，加上「變數查找旁邊的同名字串」。
        /// C# 可以對任何一個元素呼叫 FindResource，所以這些名字的每一份定義都可能被用到。</summary>
        public HashSet<string> CSharpNames { get; } = new(StringComparer.Ordinal);

        /// <summary>markup 鍵的成員名裡，在 C# 出現過的（見 EmitUnused）。</summary>
        public HashSet<string> MarkupMembersInCode { get; } = new(StringComparer.Ordinal);
        public HashSet<string> ExternalLibraryKeyNames { get; } = new(StringComparer.Ordinal);
        public HashSet<string> MarkupTypesInTree { get; } = new(StringComparer.Ordinal);
        public HashSet<string> QualifiedMarkupTypesInTree { get; } = new(StringComparer.Ordinal);

        /// <summary>Xamarin.Forms 內建的裝置樣式（Device.Styles.*Key 的值），執行期由框架放進資源。</summary>
        private static readonly HashSet<string> XamarinFormsDeviceStyles = new(StringComparer.Ordinal)
            { "TitleStyle", "SubtitleStyle", "BodyStyle", "CaptionStyle", "ListItemTextStyle", "ListItemDetailTextStyle" };

        public IReadOnlySet<string> XamarinFormsFiles { get; set; } = new HashSet<string>();
        public IReadOnlySet<string> AvaloniaFiles { get; set; } = new HashSet<string>();

        public Func<string, IReadOnlyList<string>> LinkedInto { get; set; } = _ => [];

        /// <summary>檔案所屬的專案：專案目錄底下的就是那個；不在任何專案底下、但被 Link 連進專案的，算第一個連它的專案（規則 77）。</summary>
        /// <remarks>⚠ 2026-11-15 第十輪 Windows-universal-samples：每個範例的頁面放在 shared/，連進 cs／cpp／vb 三個專案。
        ///   當成「不屬於任何專案」的話它會接進整個 repo 每一本 App.xaml，任何一本讀不到就全部變成 external。</remarks>
        public string? ProjectOfFile(string file)
        {
            var abs = Abs(file);
            return Projects.ProjectDirOf(abs) ?? LinkedInto(abs).FirstOrDefault();
        }

        private readonly Dictionary<string, string> _codeBehindText = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>XAML 檔的 code-behind 候選：X.xaml.cs、X.cs（WPF-Samples 的 HexSphereDemo），
        /// 以及 C++/WinRT 的 X.xaml.cpp、X.xaml.h、X.cpp、X.h。</summary>
        public static string[] CodeBehindCandidates(string xamlFile)
        {
            var stem = xamlFile[..^Path.GetExtension(xamlFile).Length];
            return [xamlFile + ".cs", stem + ".cs", xamlFile + ".cpp", xamlFile + ".h", stem + ".cpp", stem + ".h", xamlFile + ".vb", stem + ".vb"];
        }

        /// <remarks>
        /// ⚠ 候選路徑是字串接出來的，不在列舉過的檔案集合裡（列舉會跳過連結）—— 2026-12-25 資安掃描 F2：
        ///   PR 把 <c>Views/Probe.xaml.cs</c> 做成連結，這裡就讀到根外面的檔（讀不了的檔還會丟沒接住的例外、
        ///   指到 /dev/zero 會讀到記憶體不足）。現在跟合併路徑走同一道檢查（<see cref="SourceResolver.IsPlainPathUnder"/>）：
        ///   根底下、沒有任何一段是連結，才去碰它。是連結就當成沒有 code-behind。
        /// </remarks>
        public string CodeBehindText(string file)
        {
            if (_codeBehindText.TryGetValue(file, out var text)) return text;
            var abs = Abs(file);
            try
            {
                text = SourceResolver.IsPlainPathUnder(_root, abs, notALinkCache: _notALink) && File.Exists(abs)
                    ? File.ReadAllText(abs) : "";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { text = ""; }
            return _codeBehindText[file] = text;
        }

        private readonly Dictionary<string, bool> _notALink = SourceResolver.NewLinkCache();

        /// <summary>這一次分析裡「Did you mean」建議的工作量預算（懸空與沒人用兩處共用，見 <see cref="NearMiss.SuggestAll"/>）。</summary>
        public NearMissBudget HintBudget { get; init; } = new(NearMiss.DefaultBudget);

        /// <summary>這個 XAML 檔的 code-behind（任一候選）以完整的字提到 word。</summary>
        public bool CodeBehindMentions(string xamlFile, string word) =>
            CodeBehindCandidates(xamlFile)
                // 連結進專案的 XAML（Windows-universal-samples 的 shared/）：code-behind 在連它的專案資料夾裡（cs/Scenario1.xaml.cs）
                .Concat(LinkedInto(Abs(xamlFile)).SelectMany(p => CodeBehindCandidates(Path.Combine(p, Path.GetFileName(xamlFile)))))
                .Any(cb => MentionsWord(CodeBehindText(cb), word));
        private HashSet<string>? _xfProjects;

        /// <summary>Xamarin.Forms 的裝置樣式，而且引用在 Xamarin.Forms 的檔或專案裡。
        /// ⚠ 2026-11-15 第八輪 xamarin-forms-samples：{DynamicResource TitleStyle} 被報成懸空 44 次。
        ///   .NET MAUI 沒有在語料裡看到同樣的用法，不算（沒證據不放寬）。</summary>
        public bool IsXamarinFormsDeviceStyle(KeyReference r)
        {
            if (!XamarinFormsDeviceStyles.Contains(r.Key)) return false;
            var abs = Abs(r.Location.File);
            if (XamarinFormsFiles.Contains(abs)) return true;
            _xfProjects ??= XamarinFormsFiles.Select(f => Projects.ProjectDirOf(f)).OfType<string>()
                                             .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return Projects.ProjectDirOf(abs) is { } p && _xfProjects.Contains(p);
        }

        /// <summary>有 Application.Resources 的檔（App.xaml）。</summary>
        public HashSet<string> AppScopeFiles => _appScopeFiles ??= Dicts.Where(d => d.IsApplicationScope)
            .Select(d => d.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
        private HashSet<string>? _appScopeFiles;

        /// <summary>markup 鍵的型別宣告在這棵樹的 C# 裡嗎？XAML 寫明了命名空間就連命名空間一起比。</summary>
        public bool MarkupTypeInTree(KeyDefinition d) =>
            d.MarkupType is not { } type
            || (d.MarkupTypeNamespace is { } ns ? QualifiedMarkupTypesInTree.Contains($"{ns}.{type}")
                                                  || QualifiedMarkupTypesInTree.Contains(type)
                                                : MarkupTypesInTree.Contains(type));

        /// <summary>因為 C# 而算成有人用的**定義**（規則 31／35／43）。以定義為單位、限同一個專案 ——
        /// 見 Analyzer.Run 裡那三條規則上面的說明。</summary>
        public HashSet<KeyDefinition> UsedByCode { get; } = [];
        /// <summary>UsedByCode 涵蓋的鍵名（判 shadowed 時「這個名字有人用」）。</summary>
        public HashSet<string> UsedByCodeNames { get; } = new(StringComparer.Ordinal);

        /// <summary>已經被報成「沒人用」的定義（以參考比較）。連帶判定從這裡往下推。</summary>
        public HashSet<KeyDefinition> UnusedDefs { get; } = [];

        /// <summary>重新定義框架內建鍵的鍵名（見 EmitUnused）。</summary>
        public HashSet<string> FrameworkOverrideNames { get; } = new(StringComparer.Ordinal);

        /// <summary>有「用變數查找」的 C# 檔（相對路徑）。</summary>
        public HashSet<string> DynamicSiteFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>字典 Id -> 把它合併進來的那些「主題入口」（見 MutuallyExclusive）。</summary>
        public Dictionary<int, HashSet<int>> ThemeEntriesOf { get; }

        /// <summary>整棵樹 C# 裡不是查找參數的字串（見 CSharpScanner.NamesInCode）。</summary>
        public HashSet<string> NamesInCode { get; } = new(StringComparer.Ordinal);

        /// <summary>規則 108：類別在這棵樹裡、程式寫內容的字典（"&lt;Theme/&gt;"）。</summary>
        public HashSet<string> CodeBuiltSources { get; } = new(StringComparer.Ordinal);

        /// <summary>規則 108：擋住這個引用的看不到的來源全是樹裡的程式字典，而鍵名在整棵樹（XAML 定義、C# 字串、組字）都沒出現 ——
        /// 那些程式寫不出這個名字，不能拿它們當「也許在那裡」。</summary>
        public bool NoCodeBuiltSourceCanSupply(IEnumerable<string> sources, string key) =>
            !DefinedNames.Contains(key) && !IsNamedInCode(key) && sources.All(CodeBuiltSources.Contains);
        public List<string> ComposedSuffixesInCode { get; } = [];
        public List<(string Prefix, string Suffix)> ComposedNamesInCode { get; } = [];

        /// <summary>專案 → C# 加進資源的鍵（見 CSharpScanner.KeysAddedInCode）。</summary>
        public Dictionary<string, HashSet<string>> KeysAddedInCode { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>專案 → C# 用固定開頭組出來寫進資源的鍵（規則 90）。</summary>
        public List<(string Prefix, string Project)> KeyPrefixesAddedInCode { get; } = [];

        /// <summary>這個鍵的開頭，是不是引用所在專案（或相關專案）的 C# 用來組鍵名寫進資源的那個（規則 90）。</summary>
        /// <remarks>
        /// ⚠ 2026-12-25 資安掃描 F28：以前每一個引用都把整份開頭清單掃一遍（引用數 × 開頭數，兩個都是被掃的 repo 決定的）。
        ///   現在開頭放在 <see cref="AffixTrie{T}"/> 裡，同一個 (鍵, 專案) 只算一次。
        ///   清單是在分析中途才填好的，所以索引與快取跟著清單的長度走 —— 長度變了就重建。
        /// </remarks>
        public bool IsAddedInCodeByPrefix(string key, string? project)
        {
            if (_prefixIndexBuiltAt != KeyPrefixesAddedInCode.Count)
            {
                _prefixIndex = new AffixTrie<HashSet<string>>();
                foreach (var (prefix, proj) in KeyPrefixesAddedInCode)
                    _prefixIndex.GetOrAdd(prefix, () => new HashSet<string>(StringComparer.Ordinal)).Add(proj);
                _prefixIndexBuiltAt = KeyPrefixesAddedInCode.Count;
                _addedByPrefix.Clear();
            }
            if (_prefixIndex.IsEmpty) return false;
            if (_addedByPrefix.TryGetValue((key, project), out var known)) return known;

            var related = Projects.Related(project);
            var found = false;
            foreach (var (_, projects) in _prefixIndex.Matches(key))
            {
                foreach (var p in projects)
                    if (related.Contains(p)) { found = true; break; }
                if (found) break;
            }
            return _addedByPrefix[(key, project)] = found;
        }

        private AffixTrie<HashSet<string>> _prefixIndex = new();
        private int _prefixIndexBuiltAt = -1;
        private readonly Dictionary<(string, string?), bool> _addedByPrefix = [];

        /// <summary>引用所在的檔屬於 UWP 專案嗎（連結進 UWP 專案的檔也算）。</summary>
        public bool InUwp(string file)
        {
            var abs = Abs(file);
            if (Projects.ProjectDirOf(abs) is { } dir) return Projects.UwpProjectDirs.Contains(dir);
            return LinkedInto(abs).Any(Projects.UwpProjectDirs.Contains);
        }

        /// <summary>這個鍵是不是由引用所在專案（或相關專案）的 C# 加進資源的。</summary>
        public bool IsAddedInCode(string key, string? project)
        {
            foreach (var p in Projects.Related(project))
                if (KeysAddedInCode.TryGetValue(p, out var set) && set.Contains(key)) return true;
            return false;
        }

        /// <summary>鍵名本身、或「字串＋組出來的固定結尾」（"SukiAccentColor" ＋ $"{x}75"）出現在 C# 裡。</summary>
        /// <remarks>
        /// ⚠ 2026-12-25 資安掃描 F28：以前每一個引用都把兩份樣式清單整份掃一遍，而且不記答案。
        ///   現在結尾與「開頭＋結尾」各放進索引（只碰真的是這個鍵結尾、開頭的那幾條），同一個鍵只算一次。
        ///   三份輸入是分析途中才填好的，所以快取跟著它們的長度走，長度一變就重建（答案跟逐條比完全一樣）。
        /// </remarks>
        public bool IsNamedInCode(string key)
        {
            var stamp = (NamesInCode.Count, ComposedSuffixesInCode.Count, ComposedNamesInCode.Count);
            if (_namedIndexStamp != stamp)
            {
                _suffixIndex = new AffixTrie<string>(fromEnd: true);
                foreach (var s in ComposedSuffixesInCode) _suffixIndex.GetOrAdd(s, () => s);
                _composedNameIndex = new ComposedPatternIndex();
                foreach (var (p, s) in ComposedNamesInCode) _composedNameIndex.Add(p, s, project: null, strict: true);
                _namedInCode.Clear();
                _namedIndexStamp = stamp;
            }
            if (_namedInCode.TryGetValue(key, out var known)) return known;
            return _namedInCode[key] = Compute();

            bool Compute()
            {
                if (NamesInCode.Contains(key)) return true;
                foreach (var (sLen, _) in _suffixIndex.Matches(key, key.Length - 3))
                    if (NamesInCode.Contains(key[..^sLen])) return true;
                return _composedNameIndex.Any(key);
            }
        }

        private (int, int, int) _namedIndexStamp = (-1, -1, -1);
        private AffixTrie<string> _suffixIndex = new(fromEnd: true);
        private ComposedPatternIndex _composedNameIndex = new();
        private readonly Dictionary<string, bool> _namedInCode = new(StringComparer.Ordinal);

        /// <summary>兩兩的變體判定快取（見 AreVariants 的檔頭）。</summary>
        public Dictionary<(int, int), bool> VariantVerdict { get; } = [];

        private readonly Dictionary<int, HashSet<string>> _keySets = [];

        /// <summary>一本字典自己的鍵名集合，建一次就好。</summary>
        public HashSet<string> KeySetOf(int dictId)
        {
            if (_keySets.TryGetValue(dictId, out var set)) return set;

            set = ById.TryGetValue(dictId, out var d)
                ? d.OwnKeys.Select(k => k.Key).ToHashSet(StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);

            _keySets[dictId] = set;
            return set;
        }

        /// <summary>這個鍵名在樹裡的第一個定義（給 out-of-scope 指路用）。</summary>
        public KeyDefinition? FirstDefinitionOf(string key) =>
            Definitions.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.Ordinal));

        /// <summary>這個鍵名在「引用所在的專案」裡的第一個定義。
        /// ⚠ 2026-11-15 第七輪：maui-samples 的 TabbedPageSVGIcons 引用自己 Colors.xaml 的 Primary，
        ///   訊息卻指向另一個範例（BeginnersTask）的 Colors.xaml —— 跟著指路會改錯專案。</summary>
        public KeyDefinition? FirstDefinitionInProjectOf(string file, string key)
        {
            var proj = Projects.ProjectDirOf(Abs(file));
            return Definitions.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.Ordinal)
                && string.Equals(Projects.ProjectDirOf(Abs(ById[d.DictionaryId].File)), proj, StringComparison.OrdinalIgnoreCase));
        }

        public IReadOnlyDictionary<string, string> ClassOfFile { get; set; } = new Dictionary<string, string>();
        public IReadOnlyDictionary<string, List<ElementUse>> UsesOfClass { get; set; } = new Dictionary<string, List<ElementUse>>();
        public HashSet<string> ClassesCreatedInCode { get; } = new(StringComparer.Ordinal);

        /// <summary>引用寫在自訂控制項元素上或裡面，而那個控制項類別自己的資源有這個鍵（每一個失敗的側都要有）。</summary>
        public bool ControlResourcesProvide(KeyReference r, IReadOnlyList<ThemeSide> sides, string? refProject)
        {
            if (r.EnclosingClassScopes is not { Count: > 0 } scopes) return false;
            var related = Projects.Related(refProject);
            var chain = scopes.Where(id => ById.TryGetValue(id, out var d) && related.Contains(d.ProjectDir ?? "")).ToList();
            if (chain.Count == 0) return false;
            var found = new List<KeyDefinition>();
            foreach (var side in sides)
            {
                var res = Engine.Lookup(r.Key, chain, side, refProject);
                if (res.Status != LookupStatus.Found || res.Definition is null) return false;
                found.Add(res.Definition);
            }
            Reached.UnionWith(found);
            return true;
        }

        /// <summary>
        /// UserControl（有 x:Class 的畫面檔）裡的引用：它在 XAML 裡被放置的每一處，作用域都找得到這個鍵嗎？
        /// </summary>
        /// <returns>null：不知道（不是 x:Class 檔、沒有在 XAML 裡被放置、或 C# 也會建立它）。
        /// 否則 All 表示每一處都有；不是的話 Missing 是第一個沒有的地方。</returns>
        /// <remarks>
        /// ⚠ 2026-11-15 第七輪實測 AvalonDock 的 AvalonDockCodeApp：Views/SearchView.xaml 等五個 UserControl 用
        ///   DynamicResource 取 MainWindow.xaml 的 AppPanelBg…，MainWindow 在自己的資源裡用 DataTemplate 放
        ///   &lt;views:SearchView/&gt;。執行期往上找得到；舊版報 57 筆 out-of-scope。
        /// ⚠ 只給 DynamicResource 用（呼叫端判斷）：StaticResource 在控制項自己 InitializeComponent() 時就解析，
        ///   那時它還沒被放進宿主，宿主的資源看不到。
        /// ⚠ C# 也會 new 它（或 typeof、DI 註冊）的話，宿主不只這些 —— 不放寬。
        /// </remarks>
        public (bool All, ElementUse? Missing)? HostsProvide(KeyReference r, IReadOnlyList<ThemeSide> sides)
        {
            var file = Abs(r.Location.File);
            return ClassOfFile.TryGetValue(file, out var cls)
                ? HostsProvide(cls, r.Key, sides, Projects.ProjectDirOf(file), 0, [])
                : null;
        }

        /// <remarks>
        /// ⚠ 記答案（2026-12-25 資安掃描 F30）：一串五層的 UserControl、每一層在下一層被放 n 次，以前每一處都把上一層
        ///   整個重走一遍 —— n + n² + … + n⁵ 次查找，而且每一個 DynamicResource 引用都重來一次。
        ///   答案只看 (類別, 鍵, 側, 專案, 深度, 走過的類別)，所以照這些記；深度與路徑都在鍵裡，
        ///   遇到環、超過四層時的「不知道」跟以前完全一樣。
        ///   命中時不再把找到的定義併進 <see cref="Reached"/>：第一次算的時候已經併過，而 Reached 只增不減。
        /// </remarks>
        private (bool All, ElementUse? Missing)? HostsProvide(string cls, string key, IReadOnlyList<ThemeSide> sides,
                                                              string? project, int depth, HashSet<string> path)
        {
            if (depth > 4 || path.Contains(cls)) return null;
            var memoKey = (cls, key, string.Join(",", sides), project, depth,
                           string.Join("\n", path.Order(StringComparer.Ordinal)));
            if (_hostsMemo.TryGetValue(memoKey, out var known)) return known;
            return _hostsMemo[memoKey] = HostsProvideUncached(cls, key, sides, project, depth, path);
        }

        private readonly Dictionary<(string, string, string, string?, int, string), (bool All, ElementUse? Missing)?> _hostsMemo = [];

        private (bool All, ElementUse? Missing)? HostsProvideUncached(string cls, string key, IReadOnlyList<ThemeSide> sides,
                                                                      string? project, int depth, HashSet<string> path)
        {
            if (ClassesCreatedInCode.Contains(cls[(cls.LastIndexOf('.') + 1)..])) return null;
            if (!UsesOfClass.TryGetValue(cls, out var uses)) return null;

            // 同名類別可能在不相干的專案裡各有一個（MAUI 與 Xamarin.Forms 版的同一個範例）：只認相關專案的放置處
            var related = Projects.Related(project);
            var mine = uses.Where(u => related.Contains(Projects.ProjectDirOf(Abs(u.Location.File)) ?? "")).ToList();
            if (mine.Count == 0) return null;

            var deeper = new HashSet<string>(path) { cls };
            var found = new List<KeyDefinition>();
            foreach (var u in mine)
            {
                var hostFile = Abs(u.Location.File);
                var hostProject = Projects.ProjectDirOf(hostFile);
                var here = true;
                foreach (var side in sides)
                {
                    var res = Engine.Lookup(key, u.Chain, side, hostProject);
                    if (res.Status == LookupStatus.Found && res.Definition is { } def) found.Add(def);
                    else { here = false; break; }
                }
                if (here) continue;

                // 宿主自己也是被放進別處的控制項：再往上一層
                if (ClassOfFile.TryGetValue(hostFile, out var hostCls)
                    && HostsProvide(hostCls, key, sides, hostProject, depth + 1, deeper) is { All: true })
                    continue;

                return (false, u);
            }

            Reached.UnionWith(found);
            return (true, null);
        }

        public ResourceDictionaryNode? DictOfRef(KeyReference r) =>
            r.ScopeChain.Count > 0 && ById.TryGetValue(r.ScopeChain[0], out var d) ? d : null;

        /// <summary>這個引用該用哪個方言判「框架提供」：所在字典的方言；畫面檔沒有字典時看檔案本身。
        /// ⚠ 不能用整棵樹的多數決 —— MAUI 專案裡的 WinUI 字典、混了 WPF 與 WinUI 的樹（PowerToys）都會判錯。</summary>
        public XamlDialect DialectOfRef(KeyReference r)
        {
            if (!Config.DialectAutoDetected || Projects.ProjectCount == 0) return Config.Dialect;
            if (DictOfRef(r) is { } d) return d.Dialect;
            var abs = Abs(r.Location.File);
            if (Projects.IsInWinUi(abs) || LooksWinUi(abs)) return XamlDialect.WinUi;
            if (Projects.ProjectDirOf(abs) is not null) return XamlDialect.Wpf;
            var linkers = LinkedInto(abs).ToList();
            if (linkers.Count > 0) return Projects.IsWinUiDir(linkers[0]) ? XamlDialect.WinUi : XamlDialect.Wpf;
            return Projects.NearestProjectsAreWinUi(abs) ? XamlDialect.WinUi : XamlDialect.Wpf;   // 規則 91
        }

        /// <summary>
        /// 合併了這條鏈上某本字典的「上層」（誰合併我、誰又合併它…）裡，第一個看不到的合併來源。
        /// </summary>
        /// <remarks>
        /// ⚠ 2026-11-15 實測 SukiUI：DatePicker.axaml 引用 <c>SimpleDateTimePickerUpButton</c>，那是 Avalonia
        ///   Simple 主題的鍵；SukiTheme.axaml 合併了 DatePicker 所在的字典，同一層也放了 <c>&lt;SimpleTheme/&gt;</c>。
        ///   執行期的查找會往上走到那裡，但靜態作用域只有 DatePicker.axaml 自己 —— 36 筆報成懸空。
        ///   上層合併了看不到的東西時，這個鍵可能就在那裡：是「沒看到」，不是「看到了、沒有」。
        /// </remarks>
        public string? ExternalAbove(IReadOnlyList<int> chain, string? project) =>
            ExternalsAbove(chain, project).FirstOrDefault();

        /// <summary>合併我的上層（同一個專案）合併的所有讀不到的字典。</summary>
        public IEnumerable<string> ExternalsAbove(IReadOnlyList<int> chain, string? project)
        {
            if (_parents is null)
            {
                _parents = new Dictionary<int, List<int>>();
                foreach (var d in Dicts)
                    foreach (var m in d.Merged)
                        if (m.ResolvedDictionaryId is { } child)
                        {
                            if (!_parents.TryGetValue(child, out var list)) _parents[child] = list = [];
                            list.Add(d.Id);
                        }
            }

            var seen = new HashSet<int>(chain);
            var queue = new Queue<int>();
            foreach (var id in chain)
                if (_parents.TryGetValue(id, out var ps))
                    foreach (var p in ps) if (seen.Add(p)) queue.Enqueue(p);

            while (queue.Count > 0)
            {
                var id = queue.Dequeue();
                if (!ById.TryGetValue(id, out var node)) continue;
                // ⚠ 只看**同一個專案**的上層。別的專案（使用這個函式庫的 App）合併了什麼，
                //   不代表函式庫自己找得到 —— 實測 MaterialDesign：MahApps 整合專案同時合併了核心庫的
                //   DataGrid.ComboBox.xaml 與 <MahAppsBundledTheme/>，不限專案的話，核心庫裡
                //   一筆真的懸空（MaterialDesign.Brush.TextBox.ComboBoxHover）被降級成 external。
                if (!string.Equals(node.ProjectDir, project, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var m in node.Merged)
                    if (m.IsExternal) yield return m.RawSource;
                if (_parents.TryGetValue(id, out var ps))
                    foreach (var p in ps) if (seen.Add(p)) queue.Enqueue(p);
            }
        }

        private Dictionary<int, List<int>>? _parents;

        /// <summary>⚠ finding 與引用帶的是**相對於掃描根**的路徑（baseline 要跨 OS 可攜），
        /// 但 ProjectIndex 收的是絕對路徑。直接把相對路徑丟給 Path.GetFullPath 會對著
        /// 行程的工作目錄解析 —— 結果是每一個引用都比對不到專案，整批被當成「函式庫、跨專案」
        /// 而靜默跳過。這個 bug 曾經讓 wpfui 的 289 筆 out-of-scope 看起來像被修好了。</summary>
        public string Abs(string file) =>
            Path.IsPathRooted(file) ? file : Path.GetFullPath(Path.Combine(_root, file));

        /// <summary>這個引用所在的檔，是在函式庫專案裡嗎？</summary>
        public bool InLibrary(string file)
        {
            var abs = Abs(file);
            // 連結進專案的檔（規則 77）：照連它的那個專案判
            if (Projects.ProjectDirOf(abs) is null && LinkedInto(abs).FirstOrDefault() is { } linker)
                return !Projects.IsApplicationDir(linker);
            return !Projects.IsInApplication(abs);
        }

        public bool DefinedSomewhereInProjectOf(string file, string key)
        {
            var proj = Projects.ProjectDirOf(Abs(file)) ?? "";
            return DefinedByProject.TryGetValue(proj, out var set) && set.Contains(key);
        }
    }

    // ── 各類 finding ───────────────────────────────────────────────────────

    /// <summary>同一本字典裡同一個鍵兩次 —— 非法 XAML，載入時 parser 會丟錯。</summary>
    private static void EmitDuplicateKeys(IReadOnlyList<ResourceDictionaryNode> dicts, AnalysisResult result, Config cfg)
    {
        foreach (var d in dicts)
        {
            foreach (var group in d.OwnKeys.GroupBy(k => k.Key, StringComparer.Ordinal))
            {
                if (group.Count() < 2) continue;

                var ordered = group.OrderBy(k => k.Location.Line).ToList();
                for (var i = 1; i < ordered.Count; i++)
                {
                    var dup = ordered[i];
                    if (dup.SuppressedReason is not null) { result.Suppressed++; continue; }

                    // 規則 82：條件式 XAML —— <contract7Present:Style x:Key="K"/> 與 <contract7NotPresent:Style x:Key="K"/>
                    // 互補，執行期只會載入其中一個。⚠ 2026-11-15 第十一輪 Microsoft Calculator：10 筆 gate 擋的假重複鍵。
                    if (ordered.Take(i).All(o => KeyDefinition.Complementary(o, dup)))
                    {
                        result.ConditionalAlternatives++;
                        continue;
                    }

                    result.Findings.Add(new Finding
                    {
                        Kind = FindingKind.DuplicateKey,
                        Severity = cfg.SeverityFor(FindingKind.DuplicateKey),
                        Key = dup.Key,
                        Location = dup.Location,
                        Related = ordered[0].Location,
                        Message = $"key '{dup.Key}' is defined more than once in the same dictionary; " +
                                  $"XAML requires keys to be unique within one dictionary and the parser throws at load time " +
                                  $"(first defined at {ordered[0].Location})",
                    });
                }
            }
        }
    }

    private static void EmitReferenceFindings(Context ctx, List<ThemeSide> sides, AnalysisResult result)
    {
        var cfg = ctx.Config;
        // 懸空的 finding：在 result.Findings 裡的位置、鍵、帶建議重建它的方法（建議在迴圈之後一次算，見最後）
        var needHint = new List<(int Index, string Key, Func<string, Finding> Build)>();

        foreach (var r in ctx.References)
        {
            if (r.SuppressedReason is not null) { result.Suppressed++; ctx.OpenNames.Add(r.Key); continue; }

            // C# 的查找沒有靜態作用域（執行期沿真實樹走）：只能確認鍵名存不存在。
            if (r.Kind == RefKind.CSharp)
            {
                ctx.CSharpNames.Add(r.Key);
                if (r.IsWrite) continue;   // 寫入是定義，不是查找
                if (!ctx.DefinedNames.Contains(r.Key)
                    && ctx.IsAddedInCode(r.Key, ctx.Projects.ProjectDirOf(ctx.Abs(r.Location.File))))
                { result.KeysAddedInCode++; continue; }
                if (!ctx.DefinedNames.Contains(r.Key)
                    && ctx.IsAddedInCodeByPrefix(r.Key, ctx.Projects.ProjectDirOf(ctx.Abs(r.Location.File))))
                { result.KeysMatchingComposedWrites++; continue; }
                if (!ctx.DefinedNames.Contains(r.Key)
                    && (FrameworkKeys.IsProvidedByFramework(r.Key, ctx.DialectOfRef(r), result.ThemePacksInUse)
                        || ctx.IsXamarinFormsDeviceStyle(r)))
                { result.FrameworkProvided++; continue; }
                // 程式自己讀、也在別處以字串寫進資源的鍵（dnSpy 的 ToolTipBackground）：同 DynamicResource 的放寬
                if (!ctx.DefinedNames.Contains(r.Key) && ctx.IsNamedInCode(r.Key))
                { result.DynamicKeysNamedInCode++; continue; }
                if (!ctx.DefinedNames.Contains(r.Key) && result.ExternalSources.Count == 0
                    && !ctx.InLibrary(r.Location.File))
                    result.Findings.Add(Make(FindingKind.DanglingDynamic, r, ThemeSide.Neutral, cfg,
                        $"'{r.Key}' is looked up from code but no XAML in this tree defines it"));
                continue;
            }

            // ⚠ 引用如果本身就在某一側的字典裡（ThemeDictionaries 的 Dark／Light／HighContrast），
            //   只用**那一側**判定。拿深色字典裡的引用去問淺色側，答案沒有意義。
            var ownSide = ctx.DictOfRef(r)?.Side ?? ThemeSide.Neutral;
            var evaluate = ownSide == ThemeSide.Neutral ? sides : [ownSide];

            // ⚠ 專案由**引用所在的檔案**決定,不是鏈的第一個字典 ——
            //   畫面檔常常沒有自己的 <X.Resources>,鏈是空的。
            var refProject = ctx.ProjectOfFile(r.Location.File);

            var failures = new List<(ThemeSide Side, LookupResult Res)>();
            foreach (var side in evaluate)
            {
                var res = ctx.Engine.Lookup(r.Key, r.ScopeChain, side, refProject);
                if (res.Status != LookupStatus.Found) failures.Add((side, res));
                else if (res.Definition is { } def)
                {
                    ctx.Reached.Add(def);
                    if (r.Kind == RefKind.Static) ctx.ReachedByStatic.Add(def);
                }
            }

            if (failures.Count == 0) continue;
            ctx.OpenNames.Add(r.Key);

            // C# 在執行期把這個鍵加進資源（Resources.Add(nameof(X), …) 之類）：有定義，只是不在 XAML 裡
            if (!ctx.DefinedNames.Contains(r.Key) && ctx.IsAddedInCode(r.Key, refProject))
            {
                result.KeysAddedInCode++;
                continue;
            }
            if (!ctx.DefinedNames.Contains(r.Key) && ctx.IsAddedInCodeByPrefix(r.Key, refProject))
            {
                result.KeysMatchingComposedWrites++;
                continue;
            }

            // {x:Static …Key}／{ComponentResourceKey …}（見 MarkupKeys）：
            // 框架的鍵由框架提供；專案自己的鍵找不到就照舊算 unresolved —— 它可能在 C#（Resources.Add(Keys.X, …)）
            // 或別的組件裡定義，靜態判不出「不存在」。定義在樹裡別處的，照字串鍵的規則走（out-of-scope）。
            if (r.IsMarkupKey)
            {
                if (r.IsFrameworkKey) { result.FrameworkProvided++; continue; }
                if (!ctx.DefinedNames.Contains(r.Key)) { result.UnresolvedSites.Add(r.Location); continue; }
            }
            var allSidesFailed = failures.Count == evaluate.Count;

            // ⚠ 框架提供的鍵（WinUI 的 TextFillColorPrimaryBrush 之類）不是懸空。
            //    這一條必須排在查找**之後**：排在前面會把本來解析得到的引用也短路掉 ——
            //    實測 wpfui（WPF 專案，自己定義了同名的鍵）有 3021 筆被誤判成「框架提供」。
            if (FrameworkKeys.IsProvidedByFramework(r.Key, ctx.DialectOfRef(r), result.ThemePacksInUse)
                || ctx.IsXamarinFormsDeviceStyle(r))
            { result.FrameworkProvided++; continue; }

            // ⚠ 函式庫專案：它的字典是給**使用者**合併的，我們看不到使用者的作用域。
            //   只要鍵在同一個專案裡找得到，就當作它解析得到 —— 否則 wpfui 會冒出 1339 筆假 out-of-scope。
            if (ctx.InLibrary(r.Location.File)
                && ctx.DefinedSomewhereInProjectOf(r.Location.File, r.Key)) continue;

            // 程式在執行期把鍵寫進資源（dnSpy、wpfui、SukiUI）：XAML 沒定義、名字出現在 C# 字串裡的
            // DynamicResource 不報懸空。排在 external 前面：「C# 寫進去的」比「也許在看不到的那本」準。
            // ⚠ 只放寬 DynamicResource：它本來就是「執行期才有」的寫法、而且只到 warn；
            //   StaticResource 是 gate 擋的那一級，語料裡也沒有看到這種情形，不碰。
            if (r.Kind is not (RefKind.Static or RefKind.Theme) && !ctx.DefinedNames.Contains(r.Key) && ctx.IsNamedInCode(r.Key))
            {
                result.DynamicKeysNamedInCode++;
                continue;
            }

            var unknown = failures.FirstOrDefault(f => f.Res.Status == LookupStatus.Unknown);

            // ⚠ 2026-11-16 第十八輪 Unigram：InstantPage／InstantContent 的 ChannelItemTemplate 定義被註解掉了，
            //   兩個樣式還在用 {StaticResource ChannelItemTemplate} —— 舊版因為 App 合併了 <common:Theme/> 報成 external。
            // ⚠ 要看作用域裡**所有**讀不到的合併，不是查找回報的那一個：同時合併了函式庫的字典時，鍵可能在那裡
            var codeBuiltOnly = unknown.Res is { Status: LookupStatus.Unknown }
                && !ctx.DefinedNames.Contains(r.Key) && !ctx.IsNamedInCode(r.Key)      // 同 NoCodeBuiltSourceCanSupply，
                && ctx.Engine.AllExternalsIn(r.ScopeChain, refProject, ctx.CodeBuiltSources); // 但來源那一半照鏈記住（PR #44 審查）
            if (codeBuiltOnly) result.KeysNoCodeBuiltDictionaryNames++;

            if (unknown.Res is { Status: LookupStatus.Unknown } && !codeBuiltOnly)
            {
                result.Findings.Add(new Finding
                {
                    Kind = FindingKind.External,
                    Severity = cfg.SeverityFor(FindingKind.External),
                    Key = r.Key,
                    Location = r.Location,
                    Side = allSidesFailed ? ThemeSide.Neutral : unknown.Side,
                    ExternalSource = unknown.Res.ExternalSource,
                    // ⚠ 鍵在樹裡別處有定義時，不能說「這棵樹沒有定義」（Uno Chefs 的 ChefsLogoWithIcon 在一本沒接上的字典裡）
                    Message = $"'{r.Key}' is " + (ctx.DefinedNames.Contains(r.Key)
                                  ? "not in the scope of this reference"
                                  : "not defined in this tree") + ", but the scope merges " +
                              $"'{unknown.Res.ExternalSource}' which could not be read -- not reported as dangling",
                });
                continue;
            }

            var side0 = allSidesFailed ? ThemeSide.Neutral : failures[0].Side;

            // 合併我的上層合併了看不到的字典 → 鍵可能在那裡（見 Context.ExternalAbove）
            if (!ctx.DefinedNames.Contains(r.Key) && ctx.ExternalAbove(r.ScopeChain, refProject) is { } above
                && !ctx.NoCodeBuiltSourceCanSupply(ctx.ExternalsAbove(r.ScopeChain, refProject), r.Key))
            {
                result.Findings.Add(new Finding
                {
                    Kind = FindingKind.External,
                    Severity = cfg.SeverityFor(FindingKind.External),
                    Key = r.Key,
                    Location = r.Location,
                    Side = side0,
                    ExternalSource = above,
                    Message = $"'{r.Key}' is not defined in this tree, but a dictionary that merges this one also merges " +
                              $"'{above}' which could not be read -- not reported as dangling",
                });
                continue;
            }

            // 規則 100：UWP 專案 —— 平台內建的佈景資源（Windows SDK 的 generic.xaml）不在樹裡，我們沒看到，不能說「沒有」
            // ⚠ 2026-11-16 第十六輪 Windows-universal-samples：InkToolbarButtonBackgroundThemeBrush 等 8 筆，
            //   ThemeResource 改成跟 StaticResource 一樣擋 CI（規則 99）時浮出來 —— SDK 的 generic.xaml 裡都有。
            //   不打包 SDK 的鍵清單（授權），也不在執行時讀本機的 SDK（結果會因機器而異）。
            if (!ctx.DefinedNames.Contains(r.Key) && ctx.InUwp(r.Location.File)
                && UwpInboxOnlyControls.Any(c => r.Key.StartsWith(c, StringComparison.OrdinalIgnoreCase)))
            {
                result.Findings.Add(new Finding
                {
                    Kind = FindingKind.External,
                    Severity = cfg.SeverityFor(FindingKind.External),
                    Key = r.Key,
                    Location = r.Location,
                    Side = side0,
                    ExternalSource = UwpPlatformResources,
                    Message = $"'{r.Key}' is not defined in this tree; in a UWP project it may be one of the platform's own theme resources " +
                              "(Windows.UI.Xaml generic.xaml in the Windows SDK), which are not available here -- not reported as dangling",
                });
                if (!result.ExternalSources.Contains(UwpPlatformResources)) result.ExternalSources.Add(UwpPlatformResources);
                continue;
            }

            if (ctx.DefinedNames.Contains(r.Key))
            {
                // ⚠ 鍵定義在**別的專案**裡：那是「應用程式引用它相依的函式庫」的正常形狀，
                //   而使用者的 App 用什麼方式把那本字典合併進來（pack URI、generic.xaml、
                //   或在程式裡組路徑載入）我們追不完。實測 wpfui 的範例 App 因此冒出 289 筆假 out-of-scope。
                //   out-of-scope 的價值在「同一個專案裡用錯了別的畫面的區域資源」,跨專案不要猜。
                if (!ctx.DefinedSomewhereInProjectOf(r.Location.File, r.Key))
                {
                    result.CrossProjectReferences++;
                    continue;
                }

                var failedSides = failures.Select(f => f.Side).ToList();

                // 寫在自訂控制項元素上的引用，鍵在那個控制項自己的資源裡（MVVM-Samples 的 InteractiveSample）
                if (ctx.ControlResourcesProvide(r, failedSides, refProject))
                {
                    result.KeysFromControlResources++;
                    continue;
                }

                // UserControl 的 DynamicResource：每一個放置它的地方都有這個鍵（AvalonDock 的 SearchView）
                ElementUse? missingHost = null;
                if (r.Kind == RefKind.Dynamic && ctx.HostsProvide(r, failedSides) is { } hosts)
                {
                    if (hosts.All)
                    {
                        result.KeysResolvedThroughHosts++;
                        continue;
                    }
                    missingHost = hosts.Missing;
                }

                // 鍵存在，只是不在這條鏈上。本工具的作用域是靜態近似 -- 可能是我們看漏。
                // ⚠ 一定要講出它定義在哪：只說「在別處」等於要使用者自己去全專案搜尋。
                //   而且要先找**同一個專案**的定義（見 FirstDefinitionInProjectOf）。
                var where = ctx.FirstDefinitionInProjectOf(r.Location.File, r.Key) ?? ctx.FirstDefinitionOf(r.Key);
                result.Findings.Add(new Finding
                {
                    Kind = FindingKind.OutOfScope,
                    Severity = cfg.SeverityFor(FindingKind.OutOfScope),
                    Key = r.Key,
                    Location = r.Location,
                    Side = side0,
                    Related = where?.Location,
                    Message = $"'{r.Key}' is defined at {where?.Location.ToString() ?? "another place in the tree"} " +
                              $"but that is not in the scope of this reference" +
                              (allSidesFailed ? "" : $" on the {Finding.SideSlug(side0)} side") +
                              (missingHost is null ? "" : $"; this control is placed at {missingHost.Location}, " +
                                                          "whose scope does not have it either"),
                });
                continue;
            }

            // 規則 99：WinUI／UWP 的 {ThemeResource} 找不到鍵跟 StaticResource 一樣丟 XAML 剖析例外 —— 不是 DynamicResource 那種退回預設值。
            // ⚠ 2026-11-16 第十六輪：Microsoft Learn 的 ThemeResource 頁寫明「Attempting to specify a ThemeResource to a key that cannot resolve
            //   throws a XAML parse exception at run time」。舊版把它當 dangling-dynamic（warn），CommunityToolkit.Windows 的
            //   {ThemeResource Transparent} 因此只被報成 info。
            var kind = r.Kind is RefKind.Static or RefKind.Theme ? FindingKind.DanglingStatic : FindingKind.DanglingDynamic;
            var consequence = r.Kind == RefKind.Theme
                ? "ThemeResource throws a XAML parse exception at runtime, like StaticResource"
                : kind == FindingKind.DanglingStatic
                // ⚠ 不是一律「載入時」：寫在 Style 的 Setter 裡時，要等那個屬性第一次被讀才丟錯。
                //   2026-11-14 以編譯過的 WPF App 實測：FocusVisualStyle 的 Setter 要等鍵盤焦點才會讀，
                //   視窗能正常開，焦點一到就當掉 —— 舊訊息說「載入時」會讓人以為沒當就是沒事。
                ? "StaticResource throws at runtime -- on load, or for a Style setter the first time the property is used"
                : "DynamicResource silently falls back to the default value";

            // ⚠ 函式庫／外掛專案：它的字典是給**別人**合併的,而那個「別人」會先合併什麼
            //   我們不可能知道。ModernWpf、MaterialDesignThemes.MahApps、Wpf.Ui、
            //   Flow Launcher 的外掛都靠這個模式（實測這一類佔了 190 筆）。
            //
            //   **不隱藏,只降級**：還是報出來、還是進 JSON,但不進 gate，
            //   因為在函式庫裡這件事本來就證不出來。
            //   DynamicResource 降到 info（那是「讓使用者覆寫」的標準寫法）、
            //   StaticResource 只降到 warn（它會在載入期丟例外,風險實在不同 ——
            //   實測 wpfui 的 TreeViewItemFocusVisual 就是這樣的真 bug）。
            //   ⚠ 這兩個等級是**固定的**，不看設定檔的 severities（docs/config-schema.md 照這個寫）。
            var inLibrary = ctx.InLibrary(r.Location.File);
            if (inLibrary) result.LibraryUnresolvedReferences++;
            Finding Build(string hint) => inLibrary
                ? new Finding
                {
                    Kind = kind,
                    Severity = kind == FindingKind.DanglingStatic ? Severity.Warn : Severity.Info,
                    Key = r.Key,
                    Location = r.Location,
                    Side = side0,
                    Message = $"'{r.Key}' is not defined anywhere in this library project; {consequence}. " +
                              $"A library's consumer may supply it, so this is not gated{hint}",
                }
                : Make(kind, r, side0, cfg, $"'{r.Key}' is not defined anywhere in this tree; {consequence}{hint}");

            // 懸空的鍵絕大多數是打錯字或改名留下的 —— 講出最接近的那個名字,
            // 使用者才看得懂發生了什麼事（實測 QuillNest 的 InverseBoolToVis）。
            // 建議在迴圈之後一次算（見下面），這裡先放沒有建議的那一版、記下位置。
            result.Findings.Add(Build(""));
            needHint.Add((result.Findings.Count - 1, r.Key, Build));
        }

        // 同一個鍵只找一次（2026-12-25 資安掃描 F22：以前每一個懸空的引用都對全部定義過的名字比一輪）。
        // ⚠ 2026-12-26 攻擊面分析 F101：鍵數 × 名字數仍是平方，而兩個數字都是被掃的 XAML 決定的。
        //   所以在迴圈之後**一次**決定：總工作量在預算內就全部算，超過就這一類全部不給建議、計數（NearMissHintsSkipped）。
        //   全有或全無而不是算到預算用完為止：那樣哪幾個鍵拿得到建議會跟著檔案列舉的順序變。只動建議那半句，finding 照舊。
        var near = NearMiss.SuggestAll(needHint.Select(h => h.Key).Distinct(StringComparer.Ordinal).ToList(),
                                       ctx.DefinedNames, ctx.HintBudget);
        foreach (var (index, key, build) in needHint)
            if (near.TryGetValue(key, out var n) && n is not null)
                result.Findings[index] = build($". Did you mean '{n}'?");
        result.NearMissHintsSkipped = ctx.HintBudget.Skipped;
    }

    private static Finding Make(FindingKind kind, KeyReference r, ThemeSide side, Config cfg, string message) => new()
    {
        Kind = kind,
        Severity = cfg.SeverityFor(kind),
        Key = r.Key,
        Location = r.Location,
        Side = side,
        Message = message,
    };

    /// <summary>合併順序造成的覆蓋。</summary>
    private static void EmitShadowed(Context ctx, AnalysisResult result)
    {
        var cfg = ctx.Config;
        var reported = new HashSet<string>(StringComparer.Ordinal);
        var variantPairs = new HashSet<(int, int)>();
        var overridden = new HashSet<string>(StringComparer.Ordinal);
        var layered = new HashSet<string>(StringComparer.Ordinal);
        var staticallyResolved = new HashSet<string>(StringComparer.Ordinal);
        // 只經由「執行期挑一本」的子字典才進得來的字典（含它合併的）
        var optional = new HashSet<int>();
        var pending = new Stack<int>(ctx.ById.Values.Where(d => d.IsSelectedAtRuntime).Select(d => d.Id));
        while (pending.TryPop(out var oid))
            if (optional.Add(oid))
                foreach (var m in ctx.ById[oid].Merged)
                    if (m.ResolvedDictionaryId is { } child) pending.Push(child);

        foreach (var rootDict in ctx.Engine.RootDictionaries)
        {
            foreach (var (key, winner, losers) in ctx.Engine.DuplicatesIn(rootDict.Id))
            {
                // 沒人引用的鍵被蓋掉不重要 —— 那種情形由 Unused 覆蓋，兩邊都報只是噪音。
                if (!ctx.ReferencedNames.Contains(key) && !ctx.UsedByCodeNames.Contains(key)) continue;

                foreach (var loser in losers)
                {
                    if (loser.SuppressedReason is not null) { result.Suppressed++; continue; }

                    // ⚠ 同一個 ThemeDictionaries 群組裡的兩本字典本質上互斥（執行期只選中一本），
                    //   所以它們之間永遠不是覆蓋。這條比用鍵名去推穩健 ——
                    //   實測 Files 的 GridSplitter.xaml 是 Default ＋ HighContrast,靠鍵名會判錯。
                    if (MutuallyExclusive(ctx, winner.DictionaryId, loser.DictionaryId)) continue;
                    // 規則 82：條件互補的兩個定義不是覆蓋（計數在 EmitDuplicateKeys）
                    if (KeyDefinition.Complementary(winner, loser)) continue;

                    // 使用者的 App 刻意蓋掉函式庫的預設值（輕量樣式覆寫）：函式庫那份在**別的**使用者那裡照樣會贏，
                    // 報在函式庫的檔上說「永遠贏不了」是錯的。
                    // ⚠ 2026-11-15 實測 FluentAvalonia：範例 App 的 Resources.axaml 刻意覆寫 NavigationViewContentMargin。
                    var loserDict = ctx.ById[loser.DictionaryId];
                    var winnerDict = ctx.ById[winner.DictionaryId];
                    if (ctx.InLibrary(loserDict.File)
                        && !string.Equals(loserDict.ProjectDir, winnerDict.ProjectDir, StringComparison.OrdinalIgnoreCase))
                    {
                        overridden.Add(key);
                        continue;
                    }

                    // ⚠ 語系檔／主題檔**刻意**定義同一組鍵，執行期才換。
                    //   實測：ScreenToGif 用 XAML 做在地化（四十種語言、各約 1200 個鍵），
                    //   不認這條會報出 28,704 筆 shadowed —— 整份報告直接變成垃圾。
                    if (AreVariants(ctx, winner.DictionaryId, loser.DictionaryId))
                    {
                        variantPairs.Add((Math.Min(winner.DictionaryId, loser.DictionaryId),
                                          Math.Max(winner.DictionaryId, loser.DictionaryId)));
                        continue;
                    }

                    // 規則 67：分層主題 —— Windows11/ColorsDark 先 include Windows10/ColorsDark 再覆寫一部分，
                    // 而 Windows10 主題直接用 Windows10/ColorsDark。被蓋掉的那份在**別的**主題裡是贏家，不是「永遠贏不了」。
                    // ⚠ 2026-11-15 第八輪 WoWDatabaseEditor：33 筆假 shadowed。
                    if (WinsInAnotherRoot(ctx, key, loser))
                    {
                        layered.Add($"{loser.Location}|{key}");
                        continue;
                    }
                    // 蓋掉它的那本是**選用**的（有 x:Key、程式挑了才合併）：沒挑的時候這份就是贏家。
                    // ⚠ 2026-11-15 第十三輪 Avalonia：FluentTheme 的 <ResourceInclude x:Key="CompactStyles">，
                    //   DensityStyle=Compact 才加進來 —— 59 筆假 shadowed 報在 BaseResources 上。
                    if (optional.Contains(winner.DictionaryId) && !optional.Contains(loser.DictionaryId))
                    {
                        layered.Add($"{loser.Location}|{key}");
                        continue;
                    }

                    // 規則 88：有 {StaticResource} 解析到這份 —— 載入時它就是贏家（同一個字典檔裡的引用），不是「永遠贏不了」
                    // ⚠ 2026-11-15 第十四輪 Material.Avalonia：Button.axaml 與 ToggleButton.axaml 各自定義 ButtonHoveredOpacity、
                    //   各自用 StaticResource 引用自己那份。DynamicResource 不算：它在執行期從元素往上找，拿到的是合併後的贏家。
                    if (ctx.ReachedByStatic.Contains(loser))
                    {
                        staticallyResolved.Add($"{loser.Location}|{key}");
                        continue;
                    }

                    var sig = $"{loser.Location}|{key}";
                    if (!reported.Add(sig)) continue;

                    // 被一個**一模一樣**的定義蓋掉：結果是對的，只是多餘。
                    var identical = loser.ContentHash is not null
                                 && string.Equals(loser.ContentHash, winner.ContentHash, StringComparison.Ordinal);

                    var kind = identical ? FindingKind.ShadowedIdentical : FindingKind.Shadowed;
                    // ⚠ 用**這本字典自己的**方言（一棵樹裡可以混著 WPF、WinUI、Avalonia），不是整次掃描的設定
                    var how = loserDict.Dialect != XamlDialect.Wpf
                        ? "WinUI resolves in the inverse of declaration order"
                        : ctx.AvaloniaFiles.Contains(ctx.Abs(loserDict.File))
                            ? "Avalonia resolves to the last merged dictionary"
                            : "WPF resolves to the last merged dictionary";

                    result.Findings.Add(new Finding
                    {
                        Kind = kind,
                        Severity = cfg.SeverityFor(kind),
                        Key = key,
                        Location = loser.Location,
                        Related = winner.Location,
                        Message = identical
                            ? $"'{key}' is also defined at {winner.Location} with identical content; " +
                              $"this declaration is redundant ({how})"
                            : $"'{key}' is shadowed by a different definition at {winner.Location} ({how}); " +
                              $"this definition never wins",
                    });
                }
            }
        }

        result.VariantDictionaryGroups = variantPairs.Count;
        result.LibraryKeyOverrides = overridden.Count;
        result.LayeredOverrides = layered.Count;
        result.ShadowedButResolvedByStatic = staticallyResolved.Count;
    }

    /// <summary>這份定義在另一個根字典（沒被任何人合併的那層）的作用域裡是贏家嗎？</summary>
    /// <remarks>目前這個根不用排除：在那裡贏的是別份，Lookup 不會回傳 loser（mutation 測過，排除那行是多餘的）。</remarks>
    private static bool WinsInAnotherRoot(Context ctx, string key, KeyDefinition loser)
    {
        foreach (var other in ctx.Engine.RootDictionaries)
        {
            var res = ctx.Engine.Lookup(key, [other.Id], ThemeSide.Neutral, other.ProjectDir);
            if (res.Status == LookupStatus.Found && ReferenceEquals(res.Definition, loser)) return true;
        }
        return false;
    }

    /// <summary>
    /// 「執行期才挑一本」的字典家族 —— 同一個目錄底下、沒有人合併、而且鍵集合幾乎一樣的那一批。
    ///
    /// ⚠ 實測（Flow Launcher）：`Languages/` 底下 289 個語系檔，**每一個都剛好 606 個鍵**，
    /// 全部沒有被任何 MergedDictionaries 合併 —— 程式用完全組出來的路徑
    /// （`Path.Combine(directory, name + ".xaml")`）在執行期挑一本，而那行程式還在
    /// 預設被排除的測試專案裡。靜態追不到，但 289 個鍵集合一模一樣的檔案擺在同一個目錄，
    /// 沒有別的合理解釋。
    ///
    /// 門檻刻意訂得保守（同目錄、至少三本、重疊度與變體判定同一條線），
    /// 而且家族的檔案數要進 summary —— 這是一條會讓結果變寬鬆的路徑。
    /// </summary>
    private static HashSet<int> RuntimeSelectedFamilies(Context ctx, HashSet<int> merged)
    {
        const int MinFamilySize = 3;
        var result = new HashSet<int>();

        var candidates = ctx.Dicts
            .Where(d => d.IsStandaloneFile && !merged.Contains(d.Id)
                     && !d.IsRuntimeLoaded && d.OwnKeys.Count >= VariantMinKeys)
            .GroupBy(d => Path.GetDirectoryName(d.File) ?? "", StringComparer.OrdinalIgnoreCase);

        foreach (var dir in candidates)
        {
            var list = dir.ToList();
            if (list.Count < MinFamilySize) continue;

            // 以第一本為基準，數有幾本跟它是變體
            var family = list.Where(d => d.Id == list[0].Id || AreVariants(ctx, list[0].Id, d.Id)).ToList();
            if (family.Count < MinFamilySize) continue;

            foreach (var d in family) result.Add(d.Id);
        }

        return result;
    }

    /// <summary>
    /// 這兩本字典在執行期互斥嗎？
    ///
    /// 判準：存在某一個 ThemeDictionaries 群組，兩者**分別**從它的不同入口被合併進來。
    /// 同一組裡執行期只會選中一個入口，所以兩邊的鍵不可能同時在場 —— 那不是覆蓋。
    ///
    /// ⚠ 不能只比「同一個群組 id」。實測（Semi.Avalonia）：同一套 ThemeDictionaries
    /// 在 `SemiTheme.axaml` 與 `Index.axaml` 各宣告了一次，於是 `Themes/Dark/_index.axaml`
    /// 是從**兩個**群組被合併到的 —— 用單一群組 id 判會整批漏掉，66 筆假 shadowed。
    /// </summary>
    private static bool MutuallyExclusive(Context ctx, int a, int b)
    {
        if (!ctx.ThemeEntriesOf.TryGetValue(a, out var ea)) return false;
        if (!ctx.ThemeEntriesOf.TryGetValue(b, out var eb)) return false;

        foreach (var ta in ea)
            foreach (var tb in eb)
            {
                if (ta == tb) continue;
                if (ctx.ById.TryGetValue(ta, out var na) && ctx.ById.TryGetValue(tb, out var nb)
                    && na.ThemeGroupId is { } ga && nb.ThemeGroupId is { } gb && ga == gb)
                    return true;
            }

        return false;
    }

    /// <summary>兩本字典是不是「同一組的替代品」（語系檔、深淺主題檔）？
    /// 判準是鍵集合的重疊度：刻意的變體會幾乎一模一樣，意外的覆蓋只會撞到幾個。
    ///
    /// ⚠ 鍵集合與兩兩的判定結果都要快取。ScreenToGif 有 40 本語系字典、各約 1,200 個鍵，
    /// 不快取的話每一個重複鍵都會重建兩份 HashSet —— 實測整個掃描 8.5 秒，這裡佔絕大部分。
    /// </summary>
    private static bool AreVariants(Context ctx, int a, int b)
    {
        if (a == b) return false;

        var pair = a < b ? (a, b) : (b, a);
        if (ctx.VariantVerdict.TryGetValue(pair, out var cached)) return cached;

        var verdict = Compute();
        ctx.VariantVerdict[pair] = verdict;
        return verdict;

        bool Compute()
        {
            var sa = ctx.KeySetOf(a);
            var sb = ctx.KeySetOf(b);
            if (sa.Count < VariantMinKeys || sb.Count < VariantMinKeys) return false;

            var (small, large) = sa.Count <= sb.Count ? (sa, sb) : (sb, sa);
            var shared = 0;
            foreach (var k in small) if (large.Contains(k)) shared++;

            return (double)shared / small.Count >= VariantOverlap;
        }
    }

    /// <summary>
    /// 沒人用。
    ///
    /// ⚠ 刻意採用最保守的定義：**全專案（XAML＋C#）沒有任何地方引用過這個鍵名**。
    /// 不看作用域。理由：作用域是靜態近似，而這一類 finding 的後果是使用者去刪檔案。
    /// 代價是少報，但少報只是沒幫上忙，多報會害人。
    /// </summary>
    private static void EmitUnused(Context ctx, AnalysisResult result)
    {
        var cfg = ctx.Config;
        var candidates = new List<KeyDefinition>();

        foreach (var d in ctx.Definitions)
        {
            if (ctx.ReferencedNames.Contains(d.Key)) continue;
            if (ctx.UsedByCode.Contains(d)) continue;

            // 規則 73：WinUI 的 TeachingTip 放在 Resources 裡是官方的掛法（不佔版面），用自己的 IsOpen 打開 —— 不是被人用鍵查找的。
            // ⚠ 2026-11-15 第八輪重跑 Files：BulkRenameDialog 的 InvalidNameWarning 綁 IsOpen="{x:Bind …}"，被報成沒人用。
            if (IsPlacedUi(d)) { result.PlacedTeachingTips++; continue; }
            if (ctx.ById[d.DictionaryId].IsInlineCollectionItem) { result.InlineDictionaryKeys++; continue; }   // 規則 79

            // 規則 71：<Storyboard x:Name="Fade"/> —— code-behind 用欄位（Fade.Begin()）或 C++/WinRT 的存取函式（Fade().Begin()）取，
            // 不是 FindResource，所以不是字串。
            // ⚠ 2026-11-15 第八輪 Windows App SDK 範例：AnimationPage.cpp 的 myStoryBoard().Begin()。
            if (d.FieldName is { } field && ctx.CodeBehindMentions(ctx.ById[d.DictionaryId].File, field))
            {
                result.KeysUsedAsFields++;
                continue;
            }

            // markup 鍵：框架的鍵是框架的樣板在讀（同輕量樣式覆寫）；專案的鍵，C# 提到成員名就算有人用
            //（FindResource(Keys.Accent)、Resources.Add(Keys.Accent, …) 都是用變數，看不出讀或寫）。
            if (d.IsMarkupKey)
            {
                if (d.IsFrameworkKey) { ctx.FrameworkOverrideNames.Add(d.Key); continue; }
                // 型別不在這棵樹的 C# 裡 = 別的組件（函式庫）的鍵，那個函式庫的樣板會讀它。
                // ⚠ 2026-11-15 實測 dnSpy：{x:Static SharpTreeView.DefaultItemContainerStyleKey}（ICSharpCode.TreeView 套件）
                if (!ctx.MarkupTypeInTree(d))
                {
                    if (ctx.ExternalLibraryKeyNames.Add(d.Key)) result.LibraryKeyOverrides++;
                    continue;
                }
                if (d.MemberName is { } member && ctx.MarkupMembersInCode.Contains(member)) continue;
            }

            var dict = ctx.ById[d.DictionaryId];

            // 規則 103：有 x:Key 的子字典的名字 —— 程式挑一本用，平常沒有人在 XAML 裡引用它
            if (d.IsSelectableDictionary) continue;

            // Caliburn.Micro：App.xaml 的資源裡放 <local:Bootstrapper x:Key="bootstrapper"/>，沒有人引用 ——
            // 它存在的目的就是在啟動時被建立。刪掉 App 就不會啟動。
            // ⚠ 2026-11-15 第七輪 AvalonDock 的 CaliburnDockTestApp。
            if (d.ElementName?.EndsWith("Bootstrapper", StringComparison.Ordinal) == true
                && ctx.AppScopeFiles.Contains(dict.File))
            {
                result.StartupResources++;
                continue;
            }

            // ⚠ 函式庫的鍵是它的公開 API：使用者的專案才會引用。
            //   不認這條，MaterialDesignInXamlToolkit 的 3372 個鍵會被報掉 1767 個。
            if (ctx.InLibrary(dict.File)) { result.LibraryKeysNotChecked++; continue; }

            if (d.SuppressedReason is not null) { result.Suppressed++; continue; }

            if (cfg.UsedAtRuntime.Any(p => Config.MatchesGlob(d.Key, p))) { result.Suppressed++; continue; }

            // ⚠ 重新定義框架內建的鍵 = 改框架樣板的外觀（WinUI 的 lightweight styling）。
            //   框架的樣板在執行期用 {ThemeResource ButtonBackground} 讀它 —— 那個引用在框架裡，
            //   不在使用者的原始碼樹。實測 Files 的 80 筆 unused 有 33 筆是這種、WinUI Gallery 42 筆裡 16 筆，
            //   全部是「叫人刪掉有用的東西」。
            if (FrameworkKeys.IsProvidedByFramework(d.Key, dict.Dialect, result.ThemePacksInUse))
            { ctx.FrameworkOverrideNames.Add(d.Key); continue; }

            candidates.Add(d);
        }
        result.FrameworkKeyOverrides = ctx.FrameworkOverrideNames.Count;

        // ⚠ 一個鍵名只報一筆，不管它被定義了幾次。
        //   實測：ScreenToGif 用 XAML 做在地化,同一個字串鍵在四十個語系檔各定義一次,
        //   逐一報的話是 14,468 筆 —— 背後其實只有 362 個真正沒人用的鍵名。
        //   一萬四千行的報告沒有人會讀,等於工具沒做事。
        var groups = candidates.GroupBy(d => d.Key, StringComparer.Ordinal).ToList();

        // 改名留下的孤兒：另一半通常就在旁邊,而且**有人在用**。
        // 只在「被引用過的鍵名」裡找,才不會拿另一個同樣沒人用的鍵去誤導。
        // ⚠ 2026-12-26 攻擊面分析 F101：跟懸空那一處共用同一份預算，全有或全無（理由見 EmitReferenceFindings 的結尾）。
        var renamedTo = NearMiss.SuggestAll(groups.Select(g => g.Key).ToList(), ctx.ReferencedNames, ctx.HintBudget);
        result.NearMissHintsSkipped = ctx.HintBudget.Skipped;

        foreach (var group in groups)
        {
            var all = group.OrderBy(d => d.Location.File, StringComparer.Ordinal)
                           .ThenBy(d => d.Location.Line).ToList();
            result.UnusedDefinitions += all.Count;

            var where = all.Count == 1
                ? ""
                : $" ({all.Count} definitions, e.g. also {all[1].Location})";

            var renamed = renamedTo.TryGetValue(group.Key, out var other) && other is not null
                ? $". A similarly named key '{other}' is referenced -- was this renamed?" : "";

            result.Findings.Add(new Finding
            {
                Kind = FindingKind.Unused,
                Severity = cfg.SeverityFor(FindingKind.Unused),
                Key = group.Key,
                Location = all[0].Location,
                // ⚠ 執行期組出來的鍵名那條提醒刻意**不**放在每一筆 finding 上：
                //   它會在每一行重複一次，使用者只會學會忽略它。位置在 summary 與 console 結尾。
                Message = $"'{group.Key}' is defined but never referenced in XAML or code{where}{renamed}",
                Definitions = all.Count,
            });
            ctx.UnusedDefs.UnionWith(all);
        }
    }

    /// <summary>
    /// 視窗、控制項自己的 &lt;X.Resources&gt; 裡，**名字別處有人用、這一份卻誰都碰不到**的定義。
    /// </summary>
    /// <remarks>
    /// EmitUnused 是「整棵樹以名字算一次」—— 這是為了在地化（同一個鍵在四十個語系檔各一份），
    /// 但它有一個盲點，是在 QuillNest 上第一次真的拿來用時看到的：
    /// 各個視窗複製貼上同一組樣式（DarkComboBoxStyle、DarkComboBoxItemStyle…），
    /// 只要其中一個視窗在用，其他視窗裡死掉的副本就全部隱形。
    /// AppLabelManagerDialog 根本沒有下拉選單，它的 DarkComboBoxStyle 卻從沒被報過。
    /// <para>
    /// 元素底下的資源只有兩條路會被用到：(1) 靜態作用域裡的引用解析到它 ——
    /// 這個我們算得出來（Reached）；(2) 執行期沿著樹往上找。第 (2) 條看不到，所以保守處理，
    /// 下面每一個 continue 都是語料裡實際踩到的一種「執行期找得到」。
    /// </para>
    /// 只看 &lt;X.Resources&gt;：獨立字典檔與應用程式層級的資源可以被整個 App 看到，不適用這條。
    /// </remarks>
    private static void EmitDeadLocalCopies(Context ctx, AnalysisResult result)
    {
        var cfg = ctx.Config;

        // 名字 → 有 {DynamicResource}／{ThemeResource} 引用它的檔
        var dynamicRefFiles = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var r in ctx.References)
            if (r.Kind is RefKind.Dynamic or RefKind.Theme)
            {
                if (!dynamicRefFiles.TryGetValue(r.Key, out var files))
                    dynamicRefFiles[r.Key] = files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                files.Add(r.Location.File);
            }


        foreach (var d in ctx.Definitions)
        {
            // 整個名字都沒人用 → EmitUnused 已經報過了
            if (!ctx.ReferencedNames.Contains(d.Key)) continue;
            if (ctx.Reached.Contains(d)) continue;
            // 框架的鍵（MenuItem.SeparatorStyleKey）在視窗資源裡重新定義：框架在那個作用域裡讀它
            if (d.IsFrameworkKey) continue;

            var dict = ctx.ById[d.DictionaryId];
            if (dict.Owner is null || dict.IsApplicationScope || dict.IsStandaloneFile) continue;
            if (!dict.Owner.EndsWith(".Resources", StringComparison.Ordinal)) continue;
            if (ctx.InLibrary(dict.File)) continue;

            // ⚠ 根元素是 Application 的子類別（MAUI 的 <local:App>）：那是整個 App 的資源，不是某個畫面的。
            //   實測 maui-samples 的 TestHarnessApp。
            var ownerType = dict.Owner[..dict.Owner.IndexOf('.')];
            if (ownerType == "App" || ownerType.EndsWith("Application", StringComparison.Ordinal)) continue;

            // ⚠ 上面「只看 X.Resources」同時排除了主題字典（擁有者是 ThemeDictionaries[Default]…）。
            //   主題字典執行期只會選中一本，而我們只用深、淺兩側去解析 —— HighContrast 那一份
            //   永遠「沒被解析到」。放進來的話，WinUI Gallery 每一組主題資源的高對比版本都會被報成死的。

            // 別處有靜態解析不到的同名引用（例如樣板裡的 {StaticResource K}：樣板套用時才沿樹往上找）
            if (ctx.OpenNames.Contains(d.Key)) continue;

            // ⚠ 輕量樣式覆寫：主題或共用樣式裡的 {DynamicResource K}，執行期從**被套用的那個控制項**往上找，
            //   所以畫面自己的 <X.Resources> 裡同名的 K 會蓋過主題的值 —— 那一份是有人用的。
            //   實測 Avalonia ControlCatalog 的 TabbedPage* 與 MahApps 的 MahApps.Sizes.ScrollBar.*。
            //   別的檔裡只要有同名的動態引用就不報。
            var rel = dict.Location.File;
            if (dynamicRefFiles.TryGetValue(d.Key, out var dynFiles)
                && dynFiles.Any(f => !string.Equals(f, rel, StringComparison.OrdinalIgnoreCase))) continue;

            // C# 可以對任何元素呼叫 FindResource
            if (ctx.CSharpNames.Contains(d.Key)) continue;

            // ⚠ code-behind 有兩種命名：X.xaml.cs，以及 WPF-Samples 的 HexSphereDemo 那種 X.cs
            var codeBehind = Context.CodeBehindCandidates(rel);
            if (codeBehind.Any(ctx.DynamicSiteFiles.Contains)) continue;
            // x:Name 給的鍵會變成欄位，code-behind 直接用名字取（不是 FindResource）
            if (ctx.CodeBehindMentions(rel, d.Key)) continue;
            if (IsPlacedUi(d)) { result.PlacedTeachingTips++; continue; }

            if (d.SuppressedReason is not null) { result.Suppressed++; continue; }
            if (cfg.UsedAtRuntime.Any(p => Config.MatchesGlob(d.Key, p))) { result.Suppressed++; continue; }

            // ⚠ 先找同一個專案的那份：AvalonDock 的 BoolToVisibilityConverter 指到了另一個範例專案
            var defProject = ctx.Projects.ProjectDirOf(ctx.Abs(dict.File));
            var usedCopy = ctx.Definitions.FirstOrDefault(o => o.Key == d.Key && ctx.Reached.Contains(o)
                               && string.Equals(ctx.Projects.ProjectDirOf(ctx.Abs(ctx.ById[o.DictionaryId].File)), defProject,
                                                StringComparison.OrdinalIgnoreCase));
            var where = usedCopy is null ? "" : $"; the copy in {usedCopy.Location.File} is the one in use";

            result.UnusedDefinitions++;
            result.Findings.Add(new Finding
            {
                Kind = FindingKind.Unused,
                Severity = cfg.SeverityFor(FindingKind.Unused),
                Key = d.Key,
                Location = d.Location,
                Related = usedCopy?.Location,
                Message = $"'{d.Key}' is defined in {dict.Owner} but nothing that can see this copy uses it{where}",
            });
            ctx.UnusedDefs.Add(d);
        }

    }

    /// <summary>放在 Resources 裡、靠自己的 IsOpen 顯示的 UI（WinUI 的 TeachingTip）。</summary>
    private static bool IsPlacedUi(KeyDefinition d) => d.ElementName == "TeachingTip";

    private static bool MentionsWord(string text, string word)
    {
        for (var i = text.IndexOf(word, StringComparison.Ordinal); i >= 0;
             i = text.IndexOf(word, i + 1, StringComparison.Ordinal))
        {
            var before = i == 0 ? ' ' : text[i - 1];
            var after = i + word.Length >= text.Length ? ' ' : text[i + word.Length];
            if (!IsWordChar(before) && !IsWordChar(after)) return true;
        }
        return false;

        static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
    }

    /// <summary>
    /// 只被「沒人用的資源」引用的鍵，其實也沒人用。
    /// </summary>
    /// <remarks>
    /// QuillNest 實測：<c>AccentColor</c> 只被 <c>AccentBrush</c> 的定義引用，<c>AccentBrush</c> 本身沒人用。
    /// 舊版只報 <c>AccentBrush</c>；使用者刪掉它、下一次執行才冒出 <c>AccentColor</c> —— 清一次債要跑好幾輪，
    /// 而且每一輪之間的報告都是「看起來清完了」。
    /// <para>
    /// ⚠ 這條會讓 unused 多報，而 unused 的第一失敗模式就是叫人刪掉有用的東西。所以：
    /// (1) 只從「已經被報出來的」沒人用的定義往下推 —— 它們已經通過了函式庫、ignore、usedAtRuntime、
    ///     框架鍵、C# 查找這些例外；(2) 只要有任何一個引用不在死資源裡（畫面本體、活的資源、C#、
    ///     被 ignore 的引用）就不算；(3) 訊息裡講出是被誰拖下水的，讓使用者有得覆核。
    /// </para>
    /// </remarks>
    private static void EmitUnusedOnlyViaUnused(Context ctx, AnalysisResult result)
    {
        var cfg = ctx.Config;

        var refsByName = ctx.References.Where(r => r.Kind != RefKind.CSharp)
                                       .GroupBy(r => r.Key, StringComparer.Ordinal)
                                       .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var defsByName = ctx.Definitions.GroupBy(d => d.Key, StringComparer.Ordinal)
                                        .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var reported = new HashSet<string>(result.Findings.Where(f => f.Kind == FindingKind.Unused).Select(f => f.Key),
                                           StringComparer.Ordinal);

        bool changed;
        do
        {
            changed = false;
            foreach (var (name, refs) in refsByName)
            {
                if (reported.Contains(name)) continue;
                if (!defsByName.TryGetValue(name, out var defs)) continue;
                if (ctx.CSharpNames.Contains(name) || ctx.FrameworkOverrideNames.Contains(name)) continue;

                // 每一個引用都要在一個已經判死的資源裡面
                if (!refs.All(r => r.SuppressedReason is null && r.Owner is { } o && ctx.UnusedDefs.Contains(o))) continue;

                var live = defs.Where(d => !ctx.InLibrary(ctx.ById[d.DictionaryId].File)).ToList();
                if (live.Count == 0) continue;
                if (live.Any(d => d.SuppressedReason is not null)
                    || cfg.UsedAtRuntime.Any(p => Config.MatchesGlob(name, p))) { result.Suppressed++; reported.Add(name); continue; }

                var all = live.OrderBy(d => d.Location.File, StringComparer.Ordinal).ThenBy(d => d.Location.Line).ToList();
                var via = refs.Select(r => r.Owner!).OrderBy(o => o.Location.File, StringComparer.Ordinal)
                              .ThenBy(o => o.Location.Line).First();
                var others = refs.Select(r => r.Owner!.Key).Distinct(StringComparer.Ordinal).Count() - 1;
                var also = others > 0 ? $" (and {others} other unused resource(s))" : "";

                result.UnusedDefinitions += all.Count;
                result.UnusedOnlyViaUnused++;
                result.Findings.Add(new Finding
                {
                    Kind = FindingKind.Unused,
                    Severity = cfg.SeverityFor(FindingKind.Unused),
                    Key = name,
                    Location = all[0].Location,
                    Related = via.Location,
                    Message = $"'{name}' is only referenced by '{via.Key}' at {via.Location}{also}, " +
                              $"which is itself unused -- removing that leaves this with no references",
                    Definitions = all.Count,
                });
                ctx.UnusedDefs.UnionWith(all);
                reported.Add(name);
                changed = true;
            }
        } while (changed);
    }

    /// <summary>沒有被任何人合併、也沒有被程式載入的獨立字典檔。</summary>
    private static void EmitOrphanDictionaries(Context ctx, AnalysisResult result)
    {
        var cfg = ctx.Config;

        var merged = new HashSet<int>();
        foreach (var d in ctx.Dicts)
            foreach (var m in d.Merged)
                if (m.ResolvedDictionaryId is { } id) merged.Add(id);

        var families = RuntimeSelectedFamilies(ctx, merged);
        result.RuntimeSelectedFamilyFiles = families.Count;

        foreach (var d in ctx.Dicts)
        {
            if (!d.IsStandaloneFile) continue;
            if (d.IsStylesFile) continue;   // Avalonia 樣式檔不是字典，見 ResourceDictionaryNode.IsStylesFile
            if (merged.Contains(d.Id)) continue;
            if (d.OwnKeys.Count == 0) continue;
            // 程式在執行期載入的、以及框架隱含載入的主題字典，都不是孤兒（MarkRuntimeLoaded 標過）
            if (d.IsRuntimeLoaded) continue;
            // 規則 66：x:Class 字典在 C# 裡被 new 出來 —— 有人載入它，只是不知道放進哪裡
            if (d.IsCreatedInCode) continue;
            // 執行期才挑一本的家族（語系檔、主題檔）：見 RuntimeSelectedFamilies
            if (families.Contains(d.Id)) continue;

            // ⚠ 函式庫的字典本來就靠**使用者**合併。不認這條，HandyControl 會報 140 筆、
            //   MaterialDesign 103 筆，全部是假的。
            if (ctx.InLibrary(d.File)) continue;

            result.Findings.Add(new Finding
            {
                Kind = FindingKind.OrphanDictionary,
                Severity = cfg.SeverityFor(FindingKind.OrphanDictionary),
                Key = Path.GetFileName(d.File),
                Location = d.Location,
                Message = $"this ResourceDictionary ({d.OwnKeys.Count} key(s)) is never merged by another dictionary " +
                          $"and is not loaded from code -- nothing in it can be resolved",
            });
        }
    }

    // ── 輔助 ───────────────────────────────────────────────────────────────

    /// <summary>
    /// WPF 會**自動**載入的主題字典 —— 它們不會出現在任何 MergedDictionaries 裡。
    ///
    /// <c>Themes/Generic.xaml</c> 是自訂控制項的預設樣式來源（由組件的 ThemeInfo 屬性指定），
    /// 其餘幾個是作業系統佈景主題對應的檔名。
    /// ⚠ 實查（ScreenToGif）：不認這條會把 <c>Themes/Generic.xaml</c> 報成孤兒 ——
    /// 而那是整個專案最重要的一本字典。
    /// </summary>
    private static bool IsImplicitThemeDictionary(string file)
    {
        var name = Path.GetFileName(file);
        var dir = Path.GetFileName(Path.GetDirectoryName(file) ?? "");

        if (!dir.Equals("Themes", StringComparison.OrdinalIgnoreCase)) return false;

        if (name.Equals("Generic.xaml", StringComparison.OrdinalIgnoreCase)) return true;

        // 經典 OS 佈景主題檔名：Aero2.NormalColor.xaml、Luna.NormalColor.xaml、Classic.xaml…
        foreach (var prefix in (ReadOnlySpan<string>)["Aero", "Luna", "Royale", "Classic", "Zune"])
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;

        return false;
    }

    /// <summary>程式碼裡出現過的 .xaml 路徑 -> 那本字典在執行期會被合併進 Application.Resources。
    /// 比對用檔名（程式裡寫的是 pack URI 或相對路徑，形式不一定對得起來）。</summary>
    /// <summary>
    /// 程式碼裡組出來的字典路徑 → (開頭, 結尾)。例：<c>$"Themes/{name}.xaml"</c> → (<c>Themes/</c>, <c>.xaml</c>)；
    /// <c>pack://application:,,,/App;component/Themes/{t}Theme.xaml</c> → (<c>Themes/</c>, <c>Theme.xaml</c>)。
    /// 不是組出來的、或固定部分太短（扣掉副檔名不到 3 個字）回傳 null。
    /// </summary>
    /// <remarks>
    /// ⚠ 2026-11-14 量過 17 個外部專案有 24 處這種寫法（主題、語系依名稱載入）。舊版拿檔名
    ///   <c>{name}.xaml</c> 去比，永遠對不上，那些字典全被報成沒人合併。
    /// ⚠ 門檻：<c>$"{name}.xaml"</c> 只剩副檔名，會把整個專案的字典都算成「程式會載入」，等於關掉檢查。
    /// </remarks>
    /// <summary>pack URI 寫明的組件名（<c>/Name;component/…</c>、<c>pack://application:,,,/Name;component/…</c>）。
    /// 組件名是組出來的（<c>{asm}</c>）就對不到任何專案，照舊比程式所在的專案。</summary>
    internal static string? AssemblyOfPath(string path)
    {
        var p = path.Replace('\\', '/');
        var component = p.IndexOf(";component/", StringComparison.OrdinalIgnoreCase);
        if (component <= 0) return null;
        var start = p.LastIndexOf('/', component - 1) + 1;
        return p[start..component];
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"[>""]\{\{[A-Za-z][\w.]*\}\}[<""]")]
    private static partial System.Text.RegularExpressions.Regex ThemeTemplatePlaceholder();

    private const string UwpPlatformResources = "<UWP platform theme resources/>";

    /// <summary>規則 100：只有 UWP 系統內建、WinUI 沒有的控制項（文件上公開的型別名）—— 它們的資源在 Windows SDK 的 generic.xaml。</summary>
    /// <remarks>只認這幾個開頭：一般的錯字（NoSuchStyle）在 UWP 專案裡照樣是懸空。名單只放查過的。</remarks>
    private static readonly string[] UwpInboxOnlyControls = ["InkToolbar", "Handwriting", "ContentLink"];

    /// <summary>框架本身的 Application 類別，與已知不加資源的框架基底（規則 92 不把它們當成看不到的來源）。</summary>
    /// <remarks>PrismApplication：Prism 只接管啟動流程（Dopamine）。MauiApplication：MAUI 在 Android／iOS 的宿主類別（egmaui）。
    ///   名單只放查過的，不要猜。</remarks>
    private static readonly HashSet<string> ResourceFreeApplicationBases = new(StringComparer.Ordinal)
    {
        "Application", "PrismApplication", "MauiApplication",
    };

    internal static (string Prefix, string Suffix)? ComposedPathPattern(string path)
    {
        var first = path.IndexOf('{');
        var last = path.LastIndexOf('}');
        if (first < 0 || last < first) return null;

        var p = path.Replace('\\', '/');
        // pack URI 只看 ;component/ 之後（專案內的相對路徑）。
        // 規則 105：組件名也可能是組出來的（/{assemblyName};component/Presets/{name}.xaml）—— 所以先切再找 {
        // ⚠ 2026-11-16 第十七輪 iNKORE Gallery：舊版從第一個 { 切，開頭變成 "pack://application:,,,"，什麼都比不到
        var afterComponent = p.LastIndexOf(";component/", StringComparison.OrdinalIgnoreCase);
        if (afterComponent >= 0)
        {
            p = p[(afterComponent + ";component/".Length)..];
            if (p.IndexOf('{') < 0) return null;
        }
        first = p.IndexOf('{'); last = p.LastIndexOf('}');
        var prefix = p[..first];
        var suffix = p[(last + 1)..];

        // 開頭去掉 avares／ms-appx 的部分，只留專案內的相對路徑（pack URI 上面已經切過）
        if (prefix.StartsWith("avares://", StringComparison.OrdinalIgnoreCase))
        {
            var slash = prefix.IndexOf('/', "avares://".Length);
            prefix = slash >= 0 ? prefix[(slash + 1)..] : "";
        }
        // 規則 97：ms-appx:///AppThemes/{name}.xaml —— 套件根目錄，等於專案裡的相對路徑
        // ⚠ 2026-11-15 第十五輪 Wino Mail：PreDefinedAppTheme 這樣讀六套主題，舊版把它們全報成孤兒
        else if (prefix.StartsWith("ms-appx:///", StringComparison.OrdinalIgnoreCase)) prefix = prefix["ms-appx:///".Length..];
        prefix = prefix.TrimStart('/');
        if (prefix.StartsWith("./", StringComparison.Ordinal)) prefix = prefix[2..];

        var ext = Path.GetExtension(suffix);
        var meaningful = prefix.Length + suffix.Length - ext.Length;
        return meaningful >= DynamicKeySite.MinPatternLength ? (prefix, suffix) : null;
    }

    private static void MarkRuntimeLoaded(IReadOnlyList<ResourceDictionaryNode> dicts,
                                          IReadOnlyList<(string Path, string? Project)> loadedPaths,
                                          AnalysisResult result, Func<string, IReadOnlyList<string>> projectDirsOfAssembly)
    {
        // ⚠ 檔名比對要**限定在同一個專案裡**。
        //   實測（dotnet/maui-samples，231 個範例專案）：只比檔名的話，
        //   任何一個範例的 C# 提到 "Colors.xaml"，其餘 230 份 Colors.xaml 都會被
        //   當成「程式會載入」而豁免孤兒檢查 —— 一次跨專案的大赦。
        var byProject = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var composed = new List<(string Prefix, string Suffix, string Project)>();
        foreach (var (path, project) in loadedPaths)
        {
            // 組出來的路徑（$"Themes/{name}.xaml"）：當成「開頭…結尾」的樣式，下面另外比對
            if (ComposedPathPattern(path) is { } pattern)
            {
                // 規則 89：寫明組件名（/Dopamine;component/…）而那個組件就在樹裡 —— 比那個專案的字典，不是程式所在的專案
                // ⚠ 2026-11-15 第十四輪 Dopamine：Dopamine.Services 的 AppearanceService 載入 /Dopamine;component/Resources/Themes/{themeName}.xaml
                var owners = AssemblyOfPath(path) is { } asm ? projectDirsOfAssembly(asm) : [];
                if (owners.Count == 0) composed.Add((pattern.Prefix, pattern.Suffix, project ?? ""));
                else foreach (var owner in owners) composed.Add((pattern.Prefix, pattern.Suffix, owner));
                continue;
            }

            var name = Path.GetFileName(path.Replace('\\', '/'));
            if (name.Length == 0 || name.Contains('{')) continue;

            var key = project ?? "";
            if (!byProject.TryGetValue(key, out var set))
                byProject[key] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            set.Add(name);
        }

        foreach (var d in dicts)
        {
            if (!d.IsStandaloneFile) continue;

            var loaded = byProject.TryGetValue(d.ProjectDir ?? "", out var names)
                      && names.Contains(Path.GetFileName(d.File));

            if (!loaded && composed.Count > 0)
            {
                var rel = Path.GetRelativePath(d.ProjectDir ?? Path.GetDirectoryName(d.File) ?? ".", d.File).Replace('\\', '/');
                loaded = composed.Any(c => string.Equals(c.Project, d.ProjectDir ?? "", StringComparison.OrdinalIgnoreCase)
                                        && rel.EndsWith(c.Suffix, StringComparison.OrdinalIgnoreCase)
                                        && rel.Length >= c.Prefix.Length + c.Suffix.Length
                                        && (c.Prefix.Length == 0
                                            || rel.StartsWith(c.Prefix, StringComparison.OrdinalIgnoreCase)
                                            || rel.Contains("/" + c.Prefix, StringComparison.OrdinalIgnoreCase)));
            }
            var implicitTheme = IsImplicitThemeDictionary(d.File);
            if (!loaded && !implicitTheme) continue;

            d.IsRuntimeLoaded = true;
            if (implicitTheme) result.ImplicitThemeDictionaries++;
            else result.RuntimeLoadedDictionaries++;
        }
    }

    /// <summary>
    /// 把主題字典的「側」與「群組」往下傳給它合併進來的字典。
    ///
    /// ⚠ 實測（Semi.Avalonia）：主題常常是用**目錄**分的 ——
    /// <c>Themes/_index.axaml</c> 的 ThemeDictionaries 裡，`Dark` 這一本只放一行
    /// <c>&lt;ResourceInclude Source="Dark/_index.axaml"/&gt;</c>，真正的鍵在那個檔裡。
    /// 側別不往下傳的話，Dark 與 HighContrast 兩整套鍵會被判成互相覆蓋 —— 66 筆假 shadowed。
    ///
    /// 被**多個**不同側合併到的字典（兩側共用的那些）維持中性：
    /// 它本來就同時屬於兩邊，不能硬塞一個側別給它。
    /// </summary>
    private static Dictionary<int, HashSet<int>> PropagateThemeSides(IReadOnlyList<ResourceDictionaryNode> dicts)
    {
        var byId = dicts.ToDictionary(d => d.Id);

        // 字典 Id -> 它是從哪幾個「主題入口」被合併到的（入口 = ThemeDictionaries 裡的一本）
        var reachedFrom = new Dictionary<int, HashSet<int>>();

        foreach (var theme in dicts.Where(d => d.ThemeGroupId is not null))
        {
            var stack = new Stack<int>();
            var seen = new HashSet<int> { theme.Id };

            foreach (var m in theme.Merged)
                if (m.ResolvedDictionaryId is { } id && seen.Add(id)) stack.Push(id);

            while (stack.Count > 0)
            {
                var id = stack.Pop();
                if (!reachedFrom.TryGetValue(id, out var set)) reachedFrom[id] = set = [];
                set.Add(theme.Id);

                if (!byId.TryGetValue(id, out var node)) continue;
                foreach (var m in node.Merged)
                    if (m.ResolvedDictionaryId is { } child && seen.Add(child)) stack.Push(child);
            }
        }

        // 側別：所有入口都是同一側時才指派（兩側共用的檔案維持中性）
        foreach (var (id, entries) in reachedFrom)
        {
            if (!byId.TryGetValue(id, out var node)) continue;
            if (node.Side != ThemeSide.Neutral) continue;

            var sides = entries.Select(e => byId[e].Side).Distinct().ToList();
            if (sides.Count == 1 && sides[0] != ThemeSide.Neutral) node.Side = sides[0];
        }

        // 入口自己也要在表裡，互斥判定才問得到
        foreach (var theme in dicts.Where(d => d.ThemeGroupId is not null))
        {
            if (!reachedFrom.TryGetValue(theme.Id, out var set)) reachedFrom[theme.Id] = set = [];
            set.Add(theme.Id);
        }

        return reachedFrom;
    }

    /// <summary>逐本字典決定方言（見 Run 裡的註解）。順便把「整棵樹的代表值」寫回 config，
    /// 因為報告與訊息還是需要一個可以印的值。</summary>
    private static void AssignDialects(IReadOnlyList<ResourceDictionaryNode> dicts, ProjectIndex projects,
                                       Config cfg, List<KeyReference> allRefs)
    {
        if (!cfg.DialectAutoDetected)
        {
            foreach (var d in dicts) d.Dialect = cfg.Dialect;
            return;
        }

        // 連一個 csproj 都沒有（資源資料夾、sparse clone）→ 只好看 XAML 的寫法
        if (projects.ProjectCount == 0)
        {
            var guess = allRefs.Any(x => x.Kind == RefKind.Theme) ? XamlDialect.WinUi : XamlDialect.Wpf;
            foreach (var d in dicts) d.Dialect = guess;
            cfg.Dialect = guess;
            return;
        }

        foreach (var d in dicts)
            d.Dialect = projects.IsInWinUi(d.File) || LooksWinUi(d.File)
                        || (d.ProjectDir is null && d.LinkedProjects.Any(projects.IsWinUiDir))   // 規則 77：連結進 WinUI 專案的檔
                                                                                                 // 規則 91：不屬於任何專案、也沒被連結的字典照附近的專案判（Uno.Toolkit 的 samples/…/Styles/*.xaml）
                        || (d.ProjectDir is null && d.LinkedProjects.Count == 0 && projects.NearestProjectsAreWinUi(d.File))
                ? XamlDialect.WinUi : XamlDialect.Wpf;

        // 報告要印一個值：以「字典數比較多的那一邊」為代表。
        // summary 另外帶 dialectMixed，讓混合的情形看得出來。
        var winui = dicts.Count(d => d.Dialect == XamlDialect.WinUi);
        cfg.Dialect = winui * 2 > dicts.Count ? XamlDialect.WinUi : XamlDialect.Wpf;
        cfg.DialectMixed = winui > 0 && winui < dicts.Count;
    }

    /// <summary>
    /// 不在 WinUI 專案裡、但本身是 WinUI XAML 的檔。
    /// </summary>
    /// <remarks>
    /// ⚠ 2026-11-15 第六輪語料（CommunityToolkit.Maui）：MediaElement 的 <c>ResourceDictionary.windows.xaml</c>
    ///   是 WinUI 字典（<c>using:Microsoft.UI.Xaml.Controls</c>），放在 MAUI 專案裡；Windows 平台資料夾的
    ///   <c>Platforms/Windows/App.xaml</c> 也是 WinUI。以專案判方言的話，它們引用的 WinUI 內建鍵
    ///   （<c>UseSystemFocusVisuals</c>、<c>MTCMediaButtonWidth</c>、<c>NavigationViewContentBackground</c>）
    ///   被報成懸空 —— 其中 6 筆是 gate 擋的那一級。
    /// </remarks>
    internal static bool LooksWinUi(string file)
    {
        lock (WinUiFileCache)
            if (WinUiFileCache.TryGetValue(file, out var cached)) return cached;

        var unix = file.Replace('\\', '/');
        var result = unix.Contains("/Platforms/Windows/", StringComparison.OrdinalIgnoreCase);
        if (!result)
        {
            try
            {
                using var reader = new StreamReader(file);
                var buffer = new char[8192];
                var head = new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length));
                result = head.Contains("using:Microsoft.UI.Xaml", StringComparison.Ordinal)
                      || head.Contains("using:Windows.UI.Xaml", StringComparison.Ordinal)
                      // 規則 75：WPF 的命名空間寫法只有 clr-namespace:，using: 是 UWP／WinUI／Uno 的（Avalonia 也有，但它的預設命名空間不同）。
                      // ⚠ 2026-11-15 第九輪 dotnet/maui：src/Controls/src/Core/Platform/Windows/ 的樣式檔（xmlns:uwp="using:Microsoft.Maui.Controls.Platform"）
                      //   引用 WinUI 的 TitleTextBlockStyle、InfoBadgeBackground，被當成 WPF 檔。
                      || (head.Contains("\"using:", StringComparison.Ordinal)
                          && head.Contains("\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"", StringComparison.Ordinal));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        lock (WinUiFileCache) WinUiFileCache[file] = result;
        return result;
    }

    private static readonly Dictionary<string, bool> WinUiFileCache = new(StringComparer.OrdinalIgnoreCase);

    private static void ApplyThemeSides(IReadOnlyList<ResourceDictionaryNode> dicts, Config cfg)
    {
        if (cfg.DarkFiles.Count == 0 && cfg.LightFiles.Count == 0) return;

        foreach (var d in dicts)
        {
            if (d.Side != ThemeSide.Neutral) continue;   // ThemeDictionaries 已經分過側
            var rel = d.Location.File;
            if (cfg.DarkFiles.Any(p => rel.Contains(p, StringComparison.OrdinalIgnoreCase))) d.Side = ThemeSide.Dark;
            else if (cfg.LightFiles.Any(p => rel.Contains(p, StringComparison.OrdinalIgnoreCase))) d.Side = ThemeSide.Light;
        }
    }

    /// <summary>要逐一判定的側。HighContrast 不在預設清單裡：大多數 App 只在那本字典裡
    /// 覆寫少數幾個鍵，把它當成一個完整主題去評，會把其餘每一個鍵都報成缺漏。
    /// 它自己字典裡的引用仍然會用 HighContrast 側判定（見 EmitReferenceFindings）。</summary>
    private static List<ThemeSide> DetermineSides(IReadOnlyList<ResourceDictionaryNode> dicts) =>
        dicts.Any(d => d.Side is ThemeSide.Dark or ThemeSide.Light)
            ? [ThemeSide.Dark, ThemeSide.Light]
            : [ThemeSide.Neutral];

    /// <summary>重複鍵的偵測要涵蓋**所有**出現過的側，HighContrast 也要 ——
    /// 否則它自己那本字典裡的重複鍵會沒人檢查。</summary>
    private static List<ThemeSide> SidesPresent(IReadOnlyList<ResourceDictionaryNode> dicts)
    {
        var present = dicts.Select(d => d.Side).Distinct().Where(s => s != ThemeSide.Neutral).ToList();
        return present.Count == 0 ? [ThemeSide.Neutral] : present;
    }

    internal static IEnumerable<string> EnumerateFiles(string root, string pattern, Config cfg,
                                                       Action? onTestFileSkipped = null)
    {
        if (!Directory.Exists(root)) yield break;

        foreach (var f in Directory.EnumerateFiles(root, pattern, new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            MatchCasing = MatchCasing.CaseInsensitive,
            // ⚠ 跳過重解析點（符號連結、目錄接合點）。.NET 的遞迴列舉預設會跟著走，
            //   指回祖先的接合點會讓掃描永遠跑不完 —— 掃到別人的 repo 時這不是假設性風險。
            //   代價是連結進來的原始碼會被略過，這一條寫進 README 的已知盲區。
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
        }))
        {
            var verdict = Classify(f, root, cfg);
            if (verdict == Exclusion.Test) { onTestFileSkipped?.Invoke(); continue; }
            if (verdict != Exclusion.Keep) continue;
            yield return f;
        }
    }

    private enum Exclusion { Keep, Hard, Test }

    private static Exclusion Classify(string file, string root, Config cfg)
    {
        var rel = Path.GetFullPath(file);
        if (rel.StartsWith(root, StringComparison.OrdinalIgnoreCase)) rel = rel[root.Length..];
        rel = rel.Replace('\\', '/').TrimStart('/');

        var isTest = false;

        foreach (var seg in rel.Split('/'))
        {
            // ⚠ 點開頭的目錄一律排除。實查教訓：.claude/worktrees/ 底下有整份專案副本，
            //    不排除的話每個鍵都會被數三次，重複定義也會整批假警報。
            if (seg.StartsWith('.') && seg.Length > 1) return Exclusion.Hard;

            foreach (var d in DefaultExcludes)
                if (seg.Equals(d, StringComparison.OrdinalIgnoreCase)) return Exclusion.Hard;

            if (!cfg.IncludeTests && IsTestSegment(seg)) isTest = true;
        }

        foreach (var ex in cfg.Exclude)
            if (rel.Contains(ex, StringComparison.OrdinalIgnoreCase)) return Exclusion.Hard;

        return isTest ? Exclusion.Test : Exclusion.Keep;
    }

    /// <summary>
    /// <paramref name="directory"/> 底下的檔會不會**整批**被列舉略過 —— 規則同 <see cref="Classify"/>
    /// （點開頭的資料夾、內建排除、測試路徑、<c>exclude</c> 片段），只看資料夾那一段。
    /// 只做字串運算、不碰檔案系統：呼叫端拿它檢查設定檔的 <c>externalDictionaries</c>，而那個值可能是被掃的 repo 寫的。
    /// </summary>
    /// <returns>略過的理由；不在掃描根底下、或不會整批略過，就是 null。</returns>
    /// <remarks>
    /// ⚠ externalDictionaries 指到這種資料夾時，SourceResolver 照樣把組件對到那裡、檔案也查得到，
    ///   但那裡的字典從來沒被掃（XamlScanner 的 _standaloneByPath 沒有它們），合併邊永遠接不上：
    ///   照舊是 external、覆蓋率不動，而原因（ExternalReason）哪裡都不印 —— 設定靜靜地沒有作用。
    /// </remarks>
    public static string? SkippedDirectoryReason(string root, string directory, Config cfg)
    {
        string fullRoot, rel;
        try
        {
            fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            rel = Path.GetFullPath(directory);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
        if (!SourceResolver.IsUnder(fullRoot, rel)) return null;
        rel = rel[fullRoot.Length..].Replace('\\', '/').Trim('/');

        foreach (var seg in rel.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg.StartsWith('.') && seg.Length > 1)
                return $"'{seg}' is a folder whose name starts with a dot, which the scan always skips";
            foreach (var d in DefaultExcludes)
                if (seg.Equals(d, StringComparison.OrdinalIgnoreCase)) return $"'{seg}' is a folder the scan always skips";
            if (!cfg.IncludeTests && IsTestSegment(seg))
                return $"'{seg}' is a test folder, which is skipped unless includeTests is set";
        }

        // Classify 比的是整條「根相對、正斜線」路徑；這個資料夾底下每一個檔的路徑都以 rel + "/" 開頭
        foreach (var ex in cfg.Exclude)
            if ((rel + "/").Contains(ex, StringComparison.OrdinalIgnoreCase)) return $"it matches the exclude fragment '{ex}'";

        return null;
    }

    /// <summary>測試素材的目錄名。
    /// ⚠ 實查（ILSpy）：BamlDecompiler 的測試案例資料夾裡放著**刻意寫壞的** XAML
    ///   （同一本字典裡重複的 x:Key、不被任何人合併的字典）。那是測試資料，不是產品程式碼，
    ///   報出來只會讓使用者學會忽略這個工具。用 includeTests 可以關掉這個排除。</summary>
    private static bool IsTestSegment(string seg)
    {
        if (seg.Equals("TestData", StringComparison.OrdinalIgnoreCase)
            || seg.Equals("Fixtures", StringComparison.OrdinalIgnoreCase)
            || seg.Equals("TestCases", StringComparison.OrdinalIgnoreCase)) return true;

        // Tests / Test / Foo.Tests / Foo.Tests.Windows
        // ⚠ 2026-11-15 第六輪語料：CommunityToolkit.Maui.UnitTests、Snoop 的 TestHarnesses/（刻意寫壞的
        //   MissingDynamicResource、BlahStyle）沒被認出來。UnitTests／DeviceTests／UITests 這種「…Tests」：
        //   大寫 T 才算，免得 Contests 之類的普通名字被當成測試。
        foreach (var part in seg.Split('.'))
            if (part.Equals("Test", StringComparison.OrdinalIgnoreCase)
                || part.Equals("Tests", StringComparison.OrdinalIgnoreCase)
                || (part.Length > 5 && part.EndsWith("Tests", StringComparison.Ordinal))
                || part.StartsWith("TestHarness", StringComparison.OrdinalIgnoreCase)) return true;

        return false;
    }

    private static int CompareFindings(Finding a, Finding b)
    {
        var s = b.Severity.CompareTo(a.Severity);           // Fail 先
        if (s != 0) return s;
        var k = a.Kind.CompareTo(b.Kind);
        if (k != 0) return k;
        var f = string.CompareOrdinal(a.Location.File, b.Location.File);
        if (f != 0) return f;
        var l = a.Location.Line.CompareTo(b.Location.Line);
        return l != 0 ? l : string.CompareOrdinal(a.Key, b.Key);
    }
}
