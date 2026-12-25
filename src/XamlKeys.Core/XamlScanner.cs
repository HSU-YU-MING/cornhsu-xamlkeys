using System.Xml;
using System.Xml.Linq;

namespace XamlKeys.Core;

/// <summary>一個檔案解析失敗的紀錄。⚠ 解析失敗要進 summary 並影響覆蓋率 ——
/// 靜默跳過一個檔，裡面的鍵就會全部變成「沒人用」。</summary>
public sealed record ParseError(string File, string Message);

/// <summary>
/// 走訪 XAML，建出字典節點、鍵定義與引用（含作用域鏈）。
///
/// 設計要點：
///   - 作用域鏈由內而外。元素底下的 &lt;X.Resources&gt; 對它自己與整棵子樹有效。
///   - 設計時命名空間（mc:Ignorable 宣告的，通常是 d:）整個跳過 —— 那些不會進到執行期。
///   - 註解 &lt;!-- xamlkeys-ignore: 理由 --&gt; 壓下一個元素**與它的子樹**。
/// </summary>
public sealed partial class XamlScanner
{
    public const string IgnoreMarker = "xamlkeys-ignore";

    /// <summary>
    /// XAML 語言命名空間（x:Key、x:Name、x:Type…）。
    ///
    /// ⚠ **有兩個**。WPF／WinUI／Avalonia 用 2006，**.NET MAUI 用 2009**
    /// （實測 dotnet/maui-samples 的 1,238 個檔裡有 1,122 個是 2009）。
    /// 只認 2006 的話，MAUI 專案的 x:Key 一個都看不到 —— 實測是 0 個鍵、19,157 筆假懸空。
    /// </summary>
    private static readonly XNamespace[] XamlNamespaces =
    [
        "http://schemas.microsoft.com/winfx/2006/xaml",
        "http://schemas.microsoft.com/winfx/2009/xaml",
    ];

    /// <summary>取 x: 指令屬性（Key／Name），兩個 XAML 命名空間都認。</summary>
    private static XAttribute? XamlAttr(XElement el, string local)
    {
        foreach (var ns in XamlNamespaces)
            if (el.Attribute(ns + local) is { } a) return a;
        return null;
    }

    private static bool IsXamlDirective(XName name, string local)
    {
        foreach (var ns in XamlNamespaces)
            if (name == ns + local) return true;
        return false;
    }
    private static readonly XNamespace McNs = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    private readonly string _root;
    private readonly SourceResolver _resolver;
    private readonly List<ResourceDictionaryNode> _dictionaries = [];
    private readonly List<KeyDefinition> _definitions = [];
    private readonly List<KeyReference> _references = [];
    private readonly List<ParseError> _errors = [];
    private readonly Dictionary<string, int> _standaloneByPath = new(StringComparer.OrdinalIgnoreCase);

    public XamlScanner(string root, SourceResolver resolver)
    {
        _root = Path.GetFullPath(root);
        _resolver = resolver;
    }

    public IReadOnlyList<ResourceDictionaryNode> Dictionaries => _dictionaries;
    public IReadOnlyList<KeyDefinition> Definitions => _definitions;
    public IReadOnlyList<KeyReference> References => _references;
    public IReadOnlyList<ParseError> Errors => _errors;

    /// <summary>獨立字典檔的路徑 → 字典 Id。合併解析完要用它接線。</summary>
    public IReadOnlyDictionary<string, int> StandaloneByPath => _standaloneByPath;

    /// <summary>元素巢狀的上限。超過的檔不載入也不走訪（見 ScanFile）。</summary>
    internal const int MaxElementDepth = 512;

    public void ScanFile(string file)
    {
        _digests.Clear();
        XDocument doc;
        try
        {
            // ⚠ 這個工具會在 CI 上掃**別人的** repo。XDocument.Load 的預設設定會展開
            //   內部 DTD 實體（實測：`<!ENTITY k "X">` 定義的鍵真的被解出來），
            //   外部實體的解析也只靠「我們剛好不印資源的值」擋著 ——
            //   哪天有人把值加進報告，這就變成任意讀檔。
            //   XAML 從來不用 DTD，所以直接禁掉，並把 XmlResolver 關死。
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreWhitespace = false,
                CloseInput = true,   // 交給它的是自己開的串流（見下面），讀完要關
            };

            // ⚠ 巢狀深度要在**載入之前**量，而且一超過就停。實測過兩種死法：
            //   - 8,000 層（約 100 KB）：後面的遞迴走訪 stack overflow，行程直接死掉，
            //     退出碼不在契約的 0–3 裡，其他檔的結果全部跟著消失
            //   - 80,000 層：XDocument.Load 本身就要 18 秒，而且是平方成長的
            //   真實的 XAML 不會超過幾十層，所以超過上限的檔當成「讀不了」：
            //   跳過、計入 parseErrors，照樣算進「結果可不可信」。
            // ⚠ 自己開檔、交給它串流，不要交路徑字串（2026-12-25 資安掃描 F32）：XmlReader.Create(string) 把路徑當 URI，
            //   檔名裡的 %2F、%5C 會被解碼 —— 開到的是另一個檔，而路徑檢查查的是字面上那一個。
            using (var probe = XmlReader.Create(File.OpenRead(file), settings))
            {
                while (probe.Read())
                {
                    if (probe.NodeType != XmlNodeType.Element || probe.Depth < MaxElementDepth) continue;

                    _errors.Add(new ParseError(Rel(file),
                        $"elements are nested more than {MaxElementDepth} levels deep; file skipped"));
                    return;
                }
            }

            using var reader = XmlReader.Create(File.OpenRead(file), settings);
            doc = XDocument.Load(reader, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            _errors.Add(new ParseError(Rel(file), ex.Message));
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _errors.Add(new ParseError(Rel(file), ex.Message));
            return;
        }

        if (doc.Root is not { } root) return;

        var ignorable = IgnorablePrefixes(root);
        if (XamlAttr(root, "Class")?.Value?.Trim() is { Length: > 0 } rootClass)
            _classOfFile[Path.GetFullPath(file)] = rootClass;
        // ⚠ 根元素**自己**的命名空間不一定說得出這個檔屬於哪個框架。
        //   <local:MyTabbedPage xmlns="http://xamarin.com/schemas/2014/forms" xmlns:local="clr-namespace:…">
        //   的根元素住在 clr-namespace: 那個命名空間裡，所以只比它的話兩道都不會中：
        //   檔案沒被收進集合，然後 IsXamarinFormsDeviceStyle 就把框架自備的鍵報成懸空（假紅燈），
        //   Shadowed 的說明也會把 Avalonia 的解析順序寫成 WPF 的。
        //   **宣告的預設命名空間**才是「這個檔裡沒有前綴的元素屬於哪個框架」。
        //   （XamlContrast #91、XamlFit #57、XamlA11y 793ccc4 修的是同一個形狀，
        //    但那三支有 ForeignDialects 那張表、修在方言判定裡，這裡是兩個檔案集合，不是同一份 diff。）
        if (RootedIn(root, "http://xamarin.com/schemas/2014/forms"))
            _xamarinFormsFiles.Add(Path.GetFullPath(file));
        if (RootedIn(root, "https://github.com/avaloniaui"))
            _avaloniaFiles.Add(Path.GetFullPath(file));

        if (root.Name.LocalName == "ResourceDictionary")
        {
            var dict = NewDictionary(file, owner: null, LineOf(root), standalone: true, appScope: false);
            _standaloneByPath[Path.GetFullPath(file)] = dict.Id;
            RegisterClass(root, dict);
            ReadDictionaryElement(root, dict, [dict.Id], ignorable, null);
        }
        else if (root.Name.LocalName is "Styles" or "Style")
        {
            // Avalonia 的樣式檔：根元素是 <Styles>，資源在 <Styles.Resources>，
            // 直接子層的 <StyleInclude>／主題物件（<SimpleTheme/>）也會帶資源進來。
            // ⚠ 2026-11-15 之前只認 <X.Styles> 屬性元素，根是 <Styles> 的檔整份不算字典 ——
            //   實測 WalletWasabi：App 用 <StyleInclude Source="avares://…/Styles.axaml"/> 合併它，
            //   被判成「不是字典、讀不到」，131 筆鍵降級成 external；
            //   SukiUI 的 SukiTheme.axaml 在根層放 <SimpleTheme/>，它帶的鍵被報成懸空。
            // 根是單一個 <Style> 的檔也能被 StyleInclude（SukiUI 的 ColorTheme/ColorsStyles.xaml），資源在 <Style.Resources>。
            var dict = NewDictionary(file, owner: null, LineOf(root), standalone: true, appScope: false);
            dict.IsStylesFile = true;
            _standaloneByPath[Path.GetFullPath(file)] = dict.Id;
            RegisterClass(root, dict);
            // <Style> 的子層是 Setter 之類，不是主題物件 —— 只有 <Styles> 才收 StyleInclude／主題物件
            if (root.Name.LocalName == "Styles") AddStyleSources(root, dict, ignorable);

            IReadOnlyList<int> chain = [dict.Id];
            foreach (var child in root.Elements())
            {
                if (IsIgnorable(child, ignorable)) continue;
                if (child.Name.LocalName == root.Name.LocalName + ".Resources")
                {
                    var wrapper = child.Elements().FirstOrDefault(e => IsDictionaryWrapper(e) && !IsIgnorable(e, ignorable));
                    if (wrapper is not null) ReadDictionaryElement(wrapper, dict, chain, ignorable, null);
                    else ReadDictionaryBody(child, dict, chain, ignorable, null);
                }
                else if (child.Name.LocalName is not ("StyleInclude" or "StyleIncludes"))
                {
                    WalkElement(child, file, chain, ignorable, null);
                }
            }
        }
        else
        {
            // 畫面檔（Window／UserControl／Page／Application）。Application.Resources 是最外層作用域。
            WalkElement(root, file, [], ignorable, null);
        }
    }

    // ── 走訪 ───────────────────────────────────────────────────────────────

    private void WalkElement(XElement el, string file, IReadOnlyList<int> chain,
                             HashSet<string> ignorable, string? suppressed)
    {
        if (IsIgnorable(el, ignorable)) return;

        // 規則 107：屬性值是一個 .xaml 路徑（<pu:ApplicationTheme ResourceDictionary="/Samples;component/Themes/Light.xaml"/>）——
        //   函式庫在執行期照這個路徑載入。跟 C# 裡提到的路徑一樣，只用來判斷「有人載入」，不合併進任何作用域。
        // ⚠ 2026-11-16 第十七輪 Panuon.WPF.UI 的 Samples：GlobalSettings 這樣登記淺色／深色主題，舊版報兩本孤兒。
        foreach (var a in el.Attributes())
        {
            var v = a.Value.Trim();
            if (v.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                _mentionedPaths.Add((v, file));
        }

        var chainHere = chain;
        var resProp0 = FindResourcesProperty(el);
        var stylesProp = FindStylesProperty(el);

        // Avalonia：<X.Styles> 底下的 <StyleInclude Source="…"/> 與函式庫主題元素
        // （<semi:SemiTheme/>、<FluentAvaloniaTheme/>…）都會把資源帶進這個作用域。
        // 它們不在 <X.Resources> 裡,不認的話那些資源等於不存在。
        if (stylesProp is not null && !IsIgnorable(stylesProp, ignorable) && resProp0 is null
            && stylesProp.Elements().Any(e => BringsResources(e)))
        {
            var sd = NewDictionary(file, $"{el.Name.LocalName}.Styles", LineOf(stylesProp),
                                   standalone: false,
                                   appScope: IsApplicationElement(el, stylesProp));
            AddStyleSources(stylesProp, sd, ignorable);
            chainHere = Prepend(sd.Id, chain);
        }

        // 這個元素自己的 <X.Resources>
        if (resProp0 is { } resProp && !IsIgnorable(resProp, ignorable))
        {
            var isApp = IsApplicationElement(el, resProp);
            var dict = NewDictionary(file, $"{el.Name.LocalName}.Resources", LineOf(resProp),
                                     standalone: false, appScope: isApp);

            // <X.Resources> 底下可能直接放資源，也可能包一層 <ResourceDictionary>
            var wrapper = resProp.Elements()
                                 .FirstOrDefault(e => IsDictionaryWrapper(e) && !IsIgnorable(e, ignorable));

            chainHere = Prepend(dict.Id, chainHere);
            if (el.Parent is null) _rootResourcesOfFile[Path.GetFullPath(file)] = dict.Id;

            if (wrapper is not null)
                ReadDictionaryElement(wrapper, dict, chainHere, ignorable, suppressed);
            else
                ReadDictionaryBody(resProp, dict, chainHere, ignorable, suppressed);

            // 同一個元素同時有 .Resources 與 .Styles 時，Styles 帶進來的資源也算這個作用域的。
            // ⚠ 但優先序**低於** .Resources：Avalonia 先查 Resources（含它合併的），查不到才查 Styles。
            //   所以放在合併清單的最前面（WPF 式「後宣告的贏」裡，最前面＝最後才輪到）。
            //   2026-11-15 實測 FluentAvalonia 的範例 App：Resources 裡刻意覆寫 NavigationViewContentMargin，
            //   放在後面的話被判成「被函式庫的主題蓋掉」—— 方向剛好相反。
            if (stylesProp is not null && !IsIgnorable(stylesProp, ignorable))
            {
                var before = dict.Merged.Count;
                AddStyleSources(stylesProp, dict, ignorable);
                var added = dict.Merged.GetRange(before, dict.Merged.Count - before);
                dict.Merged.RemoveRange(before, added.Count);
                dict.Merged.InsertRange(0, added);
            }
        }

        // 規則 79：不在 <X.Resources>／MergedDictionaries 裡的 <ResourceDictionary> 元素（圖表的 Palette：
        // <toolkit:ResourceDictionaryCollection><ResourceDictionary> 裡定義 Background 與用它的 DataPointStyle）。
        // 它自己就是一個作用域；裡面的鍵是給那個控制項照慣例讀的，不判 unused。
        // ⚠ 2026-11-15 第十輪 Uno.Samples（封存的 Silverlight 專案 TimeEntryRia）：16 筆假懸空 —— 在應用程式專案裡會是 gate 擋的那一級。
        if (el.Name.LocalName == "ResourceDictionary" && el.Parent is not null)
        {
            var inline = NewDictionary(file, "ResourceDictionary (inline)", LineOf(el), standalone: false, appScope: false);
            inline.IsInlineCollectionItem = true;
            ReadDictionaryElement(el, inline, Prepend(inline.Id, chainHere), ignorable, suppressed);
            return;
        }

        // 自訂型別的元素（<views:SearchView/>）：記下它被放在哪裡、當時的作用域 ——
        // 那是 SearchView.xaml 的 DynamicResource 在執行期往上找得到的地方（見 Analyzer.HostsProvide）。
        var custom = IsCustomTyped(el);
        if (custom)
        {
            _elementUses.Add((el.Name.NamespaceName, el.Name.LocalName,
                              new SourceLocation(Rel(file), LineOf(el)), chainHere));
            _typeTop = TypeNode.Push(_typeTop, _typeRoots, (el.Name.NamespaceName, el.Name.LocalName));
        }

        try
        {
            CollectRefs(el, file, chainHere, ignorable, suppressed);

            var pendingIgnore = new PendingIgnore();
            foreach (var node in el.Nodes())
            {
                if (node is not XElement child) { ReadIgnore(ref pendingIgnore, node, file); continue; }
                var own = TakeIgnore(ref pendingIgnore, file);
                // ⚠ 用迴圈外算好的 resProp0，不要在這裡再找一次：每個子元素都從頭掃一次兄弟，
                //   一個有 N 個子元素的元素就是 N² 次比對（2026-12-25 資安掃描 F16）
                if (ReferenceEquals(child, resProp0)) continue;

                WalkElement(child, file, chainHere, ignorable, suppressed ?? own);
            }
        }
        finally
        {
            if (custom) _typeTop = _typeTop!.Parent;
        }
    }

    /// <summary>框架自己的命名空間。其他命名空間的元素（clr-namespace:、using:、函式庫的 URL）可能是樹裡的類別。</summary>
    private static readonly HashSet<string> FrameworkNamespaces = new(StringComparer.Ordinal)
    {
        "http://schemas.microsoft.com/winfx/2006/xaml/presentation",
        "http://schemas.microsoft.com/winfx/2006/xaml",
        "http://schemas.microsoft.com/winfx/2009/xaml",
        "https://github.com/avaloniaui",
        "http://schemas.microsoft.com/dotnet/2021/maui",
        "http://xamarin.com/schemas/2014/forms",
        "http://schemas.openxmlformats.org/markup-compatibility/2006",
        "http://schemas.microsoft.com/expression/blend/2008",
    };

    /// <summary>這個檔是不是那個框架的：看根元素自己的命名空間，也看它宣告的預設命名空間。</summary>
    /// <remarks>⚠ **兩個都要看。** 只看前者，根元素帶前綴的檔會漏（語料上 337 個，2026-12-16 實數）；
    ///   只看後者，<c>&lt;av:Window xmlns:av="https://github.com/avaloniaui"&gt;</c> 這種沒宣告預設
    ///   命名空間、根元素直接寫在框架命名空間裡的檔會漏。根元素沒前綴時兩者本來就相同。</remarks>
    private static bool RootedIn(XElement root, string ns) =>
        root.Name.NamespaceName == ns || root.GetDefaultNamespace().NamespaceName == ns;

    private static bool IsCustomTyped(XElement el) =>
        el.Name.NamespaceName.Length > 0
        && !el.Name.LocalName.Contains('.')
        // 條件式 XAML 的命名空間是「框架命名空間?IsApiContractPresent(...)」—— 去掉問號後面再比
        && !FrameworkNamespaces.Contains(el.Name.NamespaceName.Split('?')[0]);

    /// <summary>讀一個 &lt;ResourceDictionary&gt; 元素：Source、MergedDictionaries、ThemeDictionaries、以及自己的鍵。</summary>
    private void ReadDictionaryElement(XElement rdEl, ResourceDictionaryNode dict,
                                       IReadOnlyList<int> chain, HashSet<string> ignorable, string? suppressed)
    {
        // <ResourceDictionary Source="…"/> 當成「把那本合併進來」
        if (rdEl.Attribute("Source")?.Value is { Length: > 0 } ownSource)
            AddMerged(dict, ownSource, dict.File, LineOf(rdEl));

        // 規則 83：ResourceDictionary 的子類別直接當 X.Resources 的根（<controls:XamlControlsResources>、Stylet 的 <s:ApplicationLoader>）。
        // 它自己帶的內容在組件裡（WinUI 的 XamlControlsResources 有清單），照主題物件記一筆；它的 X.MergedDictionaries 照常讀。
        var subclass = rdEl.Name.LocalName is not ("ResourceDictionary" or "ResourceInclude" or "MergeResourceInclude");
        if (subclass)
        {
            dict.Merged.Add(new MergedReference
            {
                RawSource = $"<{rdEl.Name.LocalName}/>",
                Location = new SourceLocation(Rel(dict.File), LineOf(rdEl)),
                ResolvedDictionaryId = null,
                ExternalReason = $"'{rdEl.Name.LocalName}' is a ResourceDictionary subclass supplied by a library; "
                               + "its own contents are not visible in the source tree",
            });
            LinkByClassLater(rdEl, dict.Merged[^1]);
        }

        List<XElement>? keyed = null;
        foreach (var child in rdEl.Elements())
        {
            if (IsIgnorable(child, ignorable)) continue;

            // 子類別的屬性元素寫成 XamlControlsResources.MergedDictionaries —— 當成 ResourceDictionary.* 讀
            var childName = subclass && child.Name.LocalName.StartsWith(rdEl.Name.LocalName + ".", StringComparison.Ordinal)
                ? "ResourceDictionary" + child.Name.LocalName[rdEl.Name.LocalName.Length..]
                : child.Name.LocalName;
            switch (childName)
            {
                case "ResourceDictionary.MergedDictionaries":
                    foreach (var m in child.Elements())
                    {
                        if (IsIgnorable(m, ignorable)) continue;

                        // ⚠ Avalonia 用 <ResourceInclude Source="…"/>（舊版是 MergeResourceInclude），
                        //    不是 <ResourceDictionary Source="…"/>。兩者語意一樣：
                        //    把那本合併進來,而且 Avalonia 的查找也是反向走合併清單（後宣告的贏）——
                        //    這點與 WPF 相同,查證自 Avalonia.Base/Controls/ResourceDictionary.cs。
                        if (m.Attribute("Source")?.Value is { Length: > 0 } s)
                            AddMerged(dict, s, dict.File, LineOf(m));
                        else
                        {
                            // Uno 的主題物件用屬性帶進覆寫字典：
                            //   <MaterialToolkitTheme ColorOverrideSource="ms-appx:///Styles/ColorPaletteOverride.xaml"
                            //                         FontOverrideSource="ms-appx:///Styles/MaterialFontsOverride.xaml"/>
                            // 覆寫的值蓋過主題，所以排在主題前面（WinUI 先宣告的贏）。
                            // ⚠ 2026-11-15 第七輪 Uno Chefs：舊版把這兩本報成孤兒，裡面的 ChefsLogoWithIcon 等鍵變成 external。
                            AddAttributeSources(m, dict);
                            // 行內合併：<ResourceDictionary> 直接寫在 MergedDictionaries 裡
                            InlineMerged(m, dict, chain, ignorable, suppressed);
                        }
                    }
                    break;

                case "ResourceDictionary.ThemeDictionaries":
                    {
                        var group = child.Elements().Where(t => !IsIgnorable(t, ignorable)).ToList();
                        var groupId = _nextThemeGroupId++;

                        foreach (var t in group)
                        {
                            var themeKey = XamlAttr(t, "Key")?.Value;
                            var themeDict = NewDictionary(dict.File, $"ThemeDictionaries[{themeKey}]",
                                                          LineOf(t), standalone: false, appScope: false);
                            themeDict.Side = SideOf(themeKey);
                            themeDict.ThemeGroupId = groupId;

                            if (t.Attribute("Source")?.Value is { Length: > 0 } ts)
                                AddMerged(themeDict, ts, dict.File, LineOf(t));

                            ReadDictionaryElement(t, themeDict, Prepend(themeDict.Id, chain), ignorable, suppressed);
                            dict.Merged.Add(new MergedReference
                            {
                                RawSource = $"ThemeDictionaries[{themeKey}]",
                                Location = new SourceLocation(Rel(dict.File), LineOf(t)),
                                ResolvedDictionaryId = themeDict.Id,
                            });
                        }
                        break;
                    }

                default:
                    // 規則 86：Avalonia 的 <ResourceInclude x:Key="en_US" Source="…"/> 跟 <ResourceDictionary x:Key> 一樣是執行期挑一本
                    // ⚠ 2026-11-15 第十三輪 SourceGit：語系檔這樣放在 Application.Resources，App.SetLocale 挑一本合併 —— 1,024 筆 external。
                    if (child.Name.LocalName is "ResourceInclude" or "MergeResourceInclude" && XamlAttr(child, "Key") is not null)
                    {
                        keyed ??= [];
                        keyed.Add(child);
                        break;
                    }
                    if (child.Name.LocalName == "ResourceDictionary")
                    {
                        if (XamlAttr(child, "Key") is { } k && !k.Value.TrimStart().StartsWith('{'))
                        {
                            keyed ??= [];
                            keyed.Add(child);
                            break;
                        }

                        // ⚠ .NET MAUI：沒有 x:Key 的 <ResourceDictionary Source="…"/> 直接放在字典裡，
                        //   等於合併（Xamarin.Forms 3.0 起的簡寫）。WPF 不允許這種寫法，所以照合併讀不會誤判。
                        //   2026-11-15 實測 dotnet-podcasts：整份主題這樣載入，舊版把它當成一個沒有鍵的項目 ——
                        //   83 筆 out-of-scope、8 筆假 unused、主題檔本身被報成孤兒。
                        if (XamlAttr(child, "Name") is null)
                        {
                            InlineMerged(child, dict, chain, ignorable, suppressed);
                            break;
                        }
                    }
                    ReadResourceEntry(child, dict, chain, ignorable, suppressed);
                    break;
            }
        }

        // 有 x:Key 的子字典（<ResourceDictionary x:Key="Compact">…）：程式在執行期挑一本合併，
        // 跟 ThemeDictionaries 同樣是互斥的一組。
        // ⚠ 2026-11-15 實測 SukiUI：Normal／Compact／SuperCompact／Big 四本各定義一份
        //   SmallCornerRadius、MediumCornerRadius，舊版只把外層的鍵（"Compact"）當成一個資源，
        //   裡面的鍵全部看不到 —— 41 筆假懸空。
        if (keyed is not null)
        {
            var groupId = _nextThemeGroupId++;
            foreach (var t in keyed)
            {
                var name = XamlAttr(t, "Key")!.Value.Trim();
                var sub = NewDictionary(dict.File, $"ResourceDictionary[{name}]", LineOf(t),
                                        standalone: false, appScope: false);
                sub.ThemeGroupId = groupId;
                sub.IsSelectedAtRuntime = true;
                ReadDictionaryElement(t, sub, Prepend(sub.Id, chain), ignorable, suppressed);

                // 規則 103：子字典的名字本身也是這個字典裡的一個鍵 —— 程式用 Resources["themes-dark"] 把整本拿出來。
                // ⚠ 2026-11-16 第十七輪 OpenUtau：App.SetTheme 這樣取 themes-light／themes-dark／themes-custom，
                //   舊版只讀子字典裡面的鍵，名字本身不算定義 —— 3 筆假 dangling-dynamic。
                var nameDef = new KeyDefinition
                {
                    Key = name,
                    Location = new SourceLocation(Rel(dict.File), LineOf(t)),
                    DictionaryId = dict.Id,
                    ElementName = t.Name.LocalName,
                    IsSelectableDictionary = true,
                    SuppressedReason = suppressed,
                };
                _definitions.Add(nameDef);   // 只進全域名單：程式查找比的是名字，XAML 不會用 {StaticResource} 取整本字典

                dict.Merged.Add(new MergedReference
                {
                    RawSource = $"ResourceDictionary[{name}] (selected at runtime)",
                    Location = new SourceLocation(Rel(dict.File), LineOf(t)),
                    ResolvedDictionaryId = sub.Id,
                });
                KeyedDictionaries++;
            }
        }

        // 註解壓制：直接子層的 <!-- xamlkeys-ignore --> 要對應到下一個資源項目
        ApplyIgnoreComments(rdEl, dict);
    }

    private void InlineMerged(XElement m, ResourceDictionaryNode parent, IReadOnlyList<int> chain,
                              HashSet<string> ignorable, string? suppressed)
    {
        // ⚠ MergedDictionaries 裡放的不一定是 <ResourceDictionary>：
        //    函式庫常提供 ResourceDictionary 的**子類別**，用元素寫法合併進來
        //    （Wpf.Ui 的 <ui:ThemesDictionary />、<ui:ControlsDictionary />）。
        //    它們的內容在組件裡，靜態看不到。
        //    舊版直接 return —— 等於把一本看不到的字典當成「不存在」，
        //    正好違反第一不變量。實測：QuillLook 因此多出 117 筆假 dangling-dynamic。
        // Avalonia 的 <ResourceInclude>／<MergeResourceInclude> 沒有 Source 時是空的,不是外部字典
        if (m.Name.LocalName is "ResourceInclude" or "MergeResourceInclude") return;

        // 規則 104：子類別元素自己帶著內容（<ui:ThemeResources><ui:ThemeResources.ThemeDictionaries>…）——
        //   那些照一般字典讀（ReadDictionaryElement 的子類別模式會另外記一筆「看不到的本體」）。
        // ⚠ 2026-11-16 第十七輪 iNKORE.UI.WPF.Modern 的 Gallery：主題字典整組寫在 ThemeResources 裡，
        //   舊版遇到子類別就整個跳過 —— 裡面定義的鍵看不到，它合併的 HighContrast.xaml 被報成孤兒。
        if (m.Name.LocalName != "ResourceDictionary" && m.HasElements)
        {
            var body = NewDictionary(parent.File, $"MergedDictionaries[{m.Name.LocalName}]", LineOf(m),
                                     standalone: false, appScope: false);
            ReadDictionaryElement(m, body, Prepend(body.Id, chain), ignorable, suppressed);
            parent.Merged.Add(new MergedReference
            {
                RawSource = "(inline)",
                Location = new SourceLocation(Rel(parent.File), LineOf(m)),
                ResolvedDictionaryId = body.Id,
            });
            return;
        }

        if (m.Name.LocalName != "ResourceDictionary")
        {
            parent.Merged.Add(new MergedReference
            {
                RawSource = $"<{m.Name.LocalName}/>",
                Location = new SourceLocation(Rel(parent.File), LineOf(m)),
                ResolvedDictionaryId = null,
                ExternalReason = $"'{m.Name.LocalName}' is a ResourceDictionary subclass supplied by a library; "
                               + "its contents are not visible in the source tree",
            });
            LinkByClassLater(m, parent.Merged[^1]);
            return;
        }

        var inline = NewDictionary(parent.File, "MergedDictionaries[inline]", LineOf(m),
                                   standalone: false, appScope: false);
        ReadDictionaryElement(m, inline, Prepend(inline.Id, chain), ignorable, suppressed);
        parent.Merged.Add(new MergedReference
        {
            RawSource = "(inline)",
            Location = new SourceLocation(Rel(parent.File), LineOf(m)),
            ResolvedDictionaryId = inline.Id,
        });
    }

    /// <summary>&lt;X.Resources&gt; 底下沒有包 ResourceDictionary 的情形：直接子元素就是資源項目。</summary>
    private void ReadDictionaryBody(XElement container, ResourceDictionaryNode dict,
                                   IReadOnlyList<int> chain, HashSet<string> ignorable, string? suppressed)
    {
        foreach (var child in container.Elements())
        {
            if (IsIgnorable(child, ignorable)) continue;
            ReadResourceEntry(child, dict, chain, ignorable, suppressed);
        }

        ApplyIgnoreComments(container, dict);
    }

    /// <summary>一個資源項目：登記 x:Key 定義，然後把它整棵子樹當一般元素走（裡面會有引用）。</summary>
    private void ReadResourceEntry(XElement el, ResourceDictionaryNode dict,
                                   IReadOnlyList<int> chain, HashSet<string> ignorable, string? suppressed)
    {
        // ⚠ 資源字典項目沒有 x:Key 時，x:Name 就是它的鍵（XAML 規格）。
        //   實查（WinUI Gallery、wpfui）：ImplicitAnimationSet、轉換器、Layout 常這樣寫 ——
        //   漏掉這條會把它們的引用全部報成懸空，而且定義端也會被算成「沒有鍵」。
        var keyAttr = XamlAttr(el, "Key") ?? XamlAttr(el, "Name");
        if (keyAttr is not null)
        {
            var raw = keyAttr.Value.Trim();

            // x:Key="{x:Static local:Keys.A}"／"{ComponentResourceKey …}"：換成可比對的身分（見 MarkupKeys）。
            // x:Key="{x:Type Button}" 之類（隱含樣式的顯式寫法）換不出來，照舊不是我們的單位。
            MarkupKeys.Canonical? markup = null;
            if (raw.StartsWith('{'))
            {
                markup = MarkupKeys.From(raw, p => NamespaceOf(el, p));
                if (markup is { } m) raw = m.Key;
            }

            if (!raw.StartsWith('{') || markup is not null)
            {
                // 資源別名：<StaticResource x:Key="A" ResourceKey="B"/>（Dynamic／Theme 同）
                string? alias = null;
                if (el.Name.LocalName is "StaticResource" or "DynamicResource" or "ThemeResource")
                    alias = el.Attribute("ResourceKey")?.Value?.Trim();

                // 別名指向的也可能是 markup extension（{x:Static …Key}）—— 那不是字串鍵
                if (alias is not null && alias.StartsWith('{')) alias = null;

                var def = new KeyDefinition
                {
                    Key = raw,
                    IsMarkupKey = markup is not null,
                    IsFrameworkKey = markup?.Framework ?? false,
                    MemberName = markup?.Member,
                    MarkupType = markup?.TypeName,
                    MarkupTypeNamespace = markup?.TypeNamespace,
                    Location = new SourceLocation(Rel(dict.File), LineOf(el)),
                    DictionaryId = dict.Id,
                    ElementName = el.Name.LocalName,
                    AliasTarget = alias,
                    FieldName = XamlAttr(el, "Name")?.Value?.Trim() is { Length: > 0 } fieldName ? fieldName : null,
                    Condition = el.Name.NamespaceName.IndexOf('?') is var q and > 0 ? el.Name.NamespaceName[(q + 1)..] : null,
                    SuppressedReason = suppressed,
                    ContentHash = ContentOf(el),
                };

                dict.OwnKeys.Add(def);
                _definitions.Add(def);

                if (alias is { Length: > 0 })
                    _references.Add(new KeyReference
                    {
                        Key = alias,
                        Location = def.Location,
                        Kind = el.Name.LocalName switch
                        {
                            "DynamicResource" => RefKind.Dynamic,
                            "ThemeResource" => RefKind.Theme,
                            _ => RefKind.Static,
                        },
                        ScopeChain = chain,
                        SuppressedReason = suppressed,
                        Owner = def,
                    });

                // 這個資源整棵子樹裡的引用，都屬於它（巢狀的有鍵資源會再往內換）
                var outer = _owner;
                _owner = def;
                try { WalkElement(el, dict.File, chain, ignorable, suppressed); }
                finally { _owner = outer; }
                return;
            }
        }

        WalkElement(el, dict.File, chain, ignorable, suppressed);
    }

    /// <summary>目前走訪位置所在的最內層「有鍵的資源」。見 KeyReference.Owner。</summary>
    private KeyDefinition? _owner;

    // ── 引用蒐集 ───────────────────────────────────────────────────────────

    private void CollectRefs(XElement el, string file, IReadOnlyList<int> chain,
                             HashSet<string> ignorable, string? suppressed)
    {
        // 屬性元素形式：<StaticResource ResourceKey="K"/>（沒有 x:Key 的那種，有的話已在上面當別名處理）
        if (el.Name.LocalName is "StaticResource" or "DynamicResource" or "ThemeResource"
            && XamlAttr(el, "Key") is null && XamlAttr(el, "Name") is null
            && el.Attribute("ResourceKey")?.Value is { Length: > 0 } rk)
        {
            // ⚠ ResourceKey 的值也可以是 markup extension：
            //    <StaticResource ResourceKey="{x:Static SystemColors.HighlightColorKey}"/>
            //    舊版把整串當成鍵名,於是報出 10 筆叫「{x:Static SystemColors.…}」的假懸空
            //    （實測 ModernWpf 的 HighContrast.xaml）。
            MarkupKeys.Canonical? markup = null;
            if (rk.TrimStart().StartsWith('{'))
            {
                markup = MarkupKeys.From(rk, p => NamespaceOf(el, p));
                if (markup is null)
                {
                    _unresolvedSites.Add(new SourceLocation(Rel(file), LineOf(el)));
                    return;
                }
            }

            _references.Add(new KeyReference
            {
                IsMarkupKey = markup is not null,
                IsFrameworkKey = markup?.Framework ?? false,
                Key = markup?.Key ?? rk.Trim(),
                Location = new SourceLocation(Rel(file), LineOf(el)),
                Kind = el.Name.LocalName switch
                {
                    "DynamicResource" => RefKind.Dynamic,
                    "ThemeResource" => RefKind.Theme,
                    _ => RefKind.Static,
                },
                ScopeChain = chain,
                SuppressedReason = suppressed,
                Owner = _owner,
            });
            RememberEnclosingTypes(_references[^1]);
        }

        foreach (var attr in el.Attributes())
        {
            if (attr.IsNamespaceDeclaration) continue;
            if (IsIgnorableName(attr.Name, ignorable)) continue;
            // x:Key 是定義不是引用；Source 由合併解析處理
            if (IsXamlDirective(attr.Name, "Key")) continue;

            foreach (var r in MarkupExtensions.Scan(attr.Value))
                AddExtensionRef(r, el, file, LineOf(attr), chain, suppressed);
        }

        // 文字節點也可能整段是 markup extension（<Setter.Value>{StaticResource K}</Setter.Value>）
        foreach (var text in el.Nodes().OfType<XText>())
        {
            var v = text.Value;
            if (v.Length == 0 || !v.Contains('{')) continue;
            foreach (var r in MarkupExtensions.Scan(v))
                AddExtensionRef(r, el, file, LineOf(el), chain, suppressed);
        }
    }

    private void AddExtensionRef(ExtensionRef r, XElement el, string file, int line,
                                 IReadOnlyList<int> chain, string? suppressed)
    {
        MarkupKeys.Canonical? markup = null;
        var key = r.Key;
        if (key is null && r.Nested is { } nested && MarkupKeys.From(nested, p => NamespaceOf(el, p)) is { } m)
        {
            markup = m;
            key = m.Key;
        }

        if (key is null)
        {
            // {StaticResource {x:Type Button}} 之類 —— 鍵不是字串，也換不出身分。
            // 不報任何東西，但要讓 summary 知道這裡有個看不懂的引用。
            _unresolvedSites.Add(new SourceLocation(Rel(file), line));
            return;
        }

        _references.Add(new KeyReference
        {
            IsMarkupKey = markup is not null,
            IsFrameworkKey = markup?.Framework ?? false,
            Key = key,
            Location = new SourceLocation(Rel(file), line),
            Kind = r.Kind,
            ScopeChain = chain,
            SuppressedReason = suppressed,
            Owner = _owner,
        });
        RememberEnclosingTypes(_references[^1]);
    }

    private void RememberEnclosingTypes(KeyReference r)
    {
        if (_typeTop is null) return;
        _enclosingOfRef[r] = _typeTop;            // 節點本身就記著由內而外的整條鏈，不拷貝
    }

    /// <summary>
    /// 自訂型別元素的堆疊，做成「指向上一層」的節點，而且同一個上層底下同一個型別只建一個節點。
    /// </summary>
    /// <remarks>
    /// ⚠ 2026-12-25 資安掃描 F14：以前每一個資源引用都把整個堆疊拷一份陣列留到最後（深 500 層時約 8 KB），
    ///   一個屬性值裡可以塞成千上萬個引用 —— 輸入的 20 個字元換 8 KB 記憶體。現在每個引用只記一個節點參考。
    ///   共用節點也讓 <see cref="ResolveElementTypes"/> 每個節點只解析一次（F5）。
    /// </remarks>
    private sealed class TypeNode((string Ns, string Name) type, TypeNode? parent)
    {
        public (string Ns, string Name) Type { get; } = type;
        public TypeNode? Parent { get; } = parent;
        private Dictionary<(string, string), TypeNode>? _children;

        /// <summary>解析好的作用域（由內而外、不重複）；<see cref="ResolveElementTypes"/> 才填。</summary>
        public List<int>? Scopes;
        public bool Resolved;

        public static TypeNode Push(TypeNode? top, Dictionary<(string, string), TypeNode> roots, (string Ns, string Name) type)
        {
            var children = top is null ? roots : top._children ??= [];
            if (!children.TryGetValue(type, out var node)) children[type] = node = new TypeNode(type, top);
            return node;
        }
    }

    private TypeNode? _typeTop;
    private readonly Dictionary<(string, string), TypeNode> _typeRoots = [];

    private readonly List<SourceLocation> _unresolvedSites = [];
    public IReadOnlyList<SourceLocation> UnresolvedSites => _unresolvedSites;

    // ── 工具 ───────────────────────────────────────────────────────────────

    private void AddMerged(ResourceDictionaryNode dict, string rawSource, string containingFile, int line)
    {
        var res = _resolver.Resolve(rawSource, containingFile);
        dict.Merged.Add(new MergedReference
        {
            RawSource = rawSource,
            Location = new SourceLocation(Rel(dict.File), line),
            Assembly = res.Assembly,
            ExternalReason = res.ExternalReason,
            // 真正的 Id 要等所有檔都掃完才接得起來（被合併的檔可能還沒掃到）
            ResolvedDictionaryId = null,
        });

        if (res.Path is not null)
            _pendingLinks.Add((dict.Merged[^1], res.Path));
    }

    private readonly List<(MergedReference Ref, string Path)> _pendingLinks = [];
    private int _nextThemeGroupId;

    /// <summary>所有檔掃完之後把合併參考接到實際的字典節點上。</summary>
    public void LinkMergedDictionaries()
    {
        foreach (var (mref, path) in _pendingLinks)
        {
            if (_standaloneByPath.TryGetValue(Path.GetFullPath(path), out var id))
                mref.ResolvedDictionaryId = id;
            else
                mref.ExternalReason ??= $"'{Rel(path)}' resolved to a file that is not a ResourceDictionary in scope";
        }

        foreach (var (mref, ns, name) in _pendingClassLinks)
        {
            foreach (var clr in ClrNamespacesOf(ns))
            {
                if (clr.Length == 0 || !_dictionaryByClass.TryGetValue($"{clr}.{name}", out var id)) continue;
                mref.ResolvedDictionaryId = id;
                mref.ExternalReason = null;
                ClassBackedDictionariesLinked++;
                break;
            }
        }
    }

    // ── 自訂控制項：它被放在哪裡、它自己帶的資源 ────────────────────────────

    private readonly Dictionary<string, string> _classOfFile = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _rootResourcesOfFile = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Ns, string Name, SourceLocation Location, IReadOnlyList<int> Chain)> _elementUses = [];
    private readonly Dictionary<KeyReference, TypeNode> _enclosingOfRef =
        new(ReferenceEqualityComparer.Instance);

    private readonly HashSet<string> _xamarinFormsFiles = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>根元素是 Xamarin.Forms 命名空間的檔（絕對路徑）。</summary>
    public IReadOnlySet<string> XamarinFormsFiles => _xamarinFormsFiles;

    /// <summary>根元素在 Avalonia 命名空間的檔（副檔名不一定是 .axaml —— Core2D 的主題檔是 .xaml）。</summary>
    public IReadOnlySet<string> AvaloniaFiles => _avaloniaFiles;
    private readonly HashSet<string> _avaloniaFiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>有 x:Class 的字典檔：類別全名 → 字典 Id。</summary>
    public IReadOnlyDictionary<string, int> DictionaryByClass => _dictionaryByClass;

    /// <summary>根元素的 x:Class：檔案（絕對路徑） → 類別全名。</summary>
    public IReadOnlyDictionary<string, string> ClassOfFile => _classOfFile;

    /// <summary>類別全名 → 它在 XAML 裡被當成元素放置的每一處（含當時的作用域鏈）。<see cref="ResolveElementTypes"/> 之後才有。</summary>
    public Dictionary<string, List<ElementUse>> UsesOfClass { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// 把元素名（命名空間＋名字）對回樹裡的 x:Class。要在 <see cref="XmlnsMap"/> 填好之後呼叫。
    /// 同時替每個寫在自訂元素裡面的引用，記下那些元素的類別自己的 &lt;X.Resources&gt;（由內而外）。
    /// </summary>
    public void ResolveElementTypes()
    {
        var filesOfClass = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (file, cls) in _classOfFile)
        {
            if (!filesOfClass.TryGetValue(cls, out var list)) filesOfClass[cls] = list = [];
            list.Add(file);
        }

        // ⚠ 2026-12-25 資安掃描 F6：以前每一次都把網址對到的 CLR 命名空間清單整條走一遍（清單長度由被掃的 C#
        //   寫幾個 XmlnsDefinition 決定），而它對每個自訂元素、每個（引用 × 外層元素）都要跑一次。
        //   現在反過來：類別短名 → 它可能在的命名空間（通常只有一個），再問那個命名空間在清單的第幾個；
        //   挑清單裡最前面的那個，跟以前「照清單順序第一個對上的」是同一個答案。每組 (命名空間, 名字) 只算一次。
        var namespacesOfName = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var full in filesOfClass.Keys)
        {
            var dot = full.LastIndexOf('.');
            var (clr, name) = dot < 0 ? ("", full) : (full[..dot], full[(dot + 1)..]);
            if (!namespacesOfName.TryGetValue(name, out var list)) namespacesOfName[name] = list = [];
            list.Add(clr);
        }
        var positionsOfUrl = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        var classOf = new Dictionary<(string, string), string?>();

        string? ClassOf(string ns, string name)
        {
            if (classOf.TryGetValue((ns, name), out var known)) return known;
            string? found = null;
            if (namespacesOfName.TryGetValue(name, out var candidates))
            {
                if (!XmlnsMap.TryGetValue(ns, out var urlList) || ns.StartsWith("clr-namespace:", StringComparison.Ordinal)
                                                               || ns.StartsWith("using:", StringComparison.Ordinal))
                {
                    // clr-namespace:／using: 只對到一個命名空間（或者這個網址不在對照表裡：一個都沒有）
                    foreach (var clr in ClrNamespacesOf(ns))
                    {
                        var full = clr.Length == 0 ? name : $"{clr}.{name}";
                        if (filesOfClass.ContainsKey(full)) { found = full; break; }
                    }
                }
                else
                {
                    if (!positionsOfUrl.TryGetValue(ns, out var positions))
                    {
                        positions = new Dictionary<string, int>(StringComparer.Ordinal);
                        for (var i = 0; i < urlList.Count; i++) positions.TryAdd(urlList[i], i);
                        positionsOfUrl[ns] = positions;
                    }
                    var best = int.MaxValue;
                    foreach (var clr in candidates)
                        if (positions.TryGetValue(clr, out var at) && at < best)
                        {
                            best = at;
                            found = clr.Length == 0 ? name : $"{clr}.{name}";
                        }
                }
            }
            return classOf[(ns, name)] = found;
        }

        foreach (var (ns, name, loc, chain) in _elementUses)
            if (ClassOf(ns, name) is { } cls)
            {
                if (!UsesOfClass.TryGetValue(cls, out var list)) UsesOfClass[cls] = list = [];
                list.Add(new ElementUse(cls, loc, chain));
            }

        // ⚠ 2026-12-25 資安掃描 F5：以前每個引用各自把整條外層元素鏈解析一次，而且同一個 x:Class 有 N 個檔時
        //   每一層都加 N 個 id、不去重 —— 500 層 × N 個檔 × 每一個引用。現在每個節點只解析一次（節點是共用的，
        //   見 TypeNode），id 不重複，沒有新 id 的那一層直接共用上一層的清單。
        //   清單只拿來當查找鏈（第一個找到的贏），去掉重複的 id 不改變任何查找的答案。
        List<int>? ScopesOf(TypeNode node)
        {
            if (node.Resolved) return node.Scopes;
            var outer = node.Parent is { } p ? ScopesOf(p) : null;   // 深度受 MaxElementDepth 限制
            List<int>? own = null;
            HashSet<int>? seen = null;
            if (ClassOf(node.Type.Ns, node.Type.Name) is { } cls)
                foreach (var f in filesOfClass[cls])
                    if (_rootResourcesOfFile.TryGetValue(f, out var id) && (seen ??= []).Add(id))
                        (own ??= []).Add(id);
            if (own is not null)
            {
                // 同一個 id 外層也有時，留內層那一個位置（以前的清單裡它第一次出現就在這裡）
                if (outer is not null)
                    foreach (var id in outer)
                        if (seen!.Add(id)) own.Add(id);
                node.Scopes = own;
            }
            else node.Scopes = outer;
            node.Resolved = true;
            return node.Scopes;
        }

        foreach (var (r, node) in _enclosingOfRef)
            if (ScopesOf(node) is { } ids) r.EnclosingClassScopes = ids;
    }

    /// <summary>以元素寫法（&lt;suki:SukiTheme/&gt;）載入、而類別就在這棵樹裡的字典數。</summary>
    public int ClassBackedDictionariesLinked { get; private set; }

    /// <summary>字典裡有 x:Key 的 &lt;ResourceDictionary&gt;（執行期由程式挑一本合併）的個數。</summary>
    public int KeyedDictionaries { get; private set; }

    private ResourceDictionaryNode NewDictionary(string file, string? owner, int line, bool standalone, bool appScope)
    {
        var d = new ResourceDictionaryNode
        {
            Id = _dictionaries.Count,
            File = file,
            Owner = owner,
            Location = new SourceLocation(Rel(file), line),
            IsStandaloneFile = standalone,
            IsApplicationScope = appScope,
        };
        _dictionaries.Add(d);
        return d;
    }

    /// <summary>
    /// 這個元素是不是 Application（它的資源是整個 App 的作用域）。
    /// 規則 102：根元素是自己寫的 Application 子類別、名字不以 Application 結尾時，
    /// 屬性元素照 XAML 的規矩寫擁有者的型別名 —— <c>&lt;navigation:BootStrapper&gt;&lt;Application.Resources&gt;</c>。
    /// 那個 <c>Application.</c> 就是語言本身在說「這是 Application」。
    /// ⚠ 2026-11-16 第十七輪 Unigram：舊版只認名字，App.xaml 的資源被當成一般頁面的，
    ///   1,690 筆假 out-of-scope，App 合併的 &lt;common:Theme/&gt; 帶的鍵也看不到 —— 808 筆假 gate。
    /// </summary>
    private static bool IsApplicationElement(XElement el, XElement? property) =>
        el.Name.LocalName.EndsWith("Application", StringComparison.Ordinal)
        || property?.Name.LocalName.StartsWith("Application.", StringComparison.Ordinal) == true;

    private static XElement? FindResourcesProperty(XElement el) =>
        el.Elements().FirstOrDefault(e =>
            e.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal));

    /// <summary>Avalonia 的 &lt;X.Styles&gt; 屬性元素。</summary>
    private static XElement? FindStylesProperty(XElement el) =>
        el.Elements().FirstOrDefault(e =>
            e.Name.LocalName.EndsWith(".Styles", StringComparison.Ordinal));

    /// <summary>這個放在 Styles 裡的元素會不會帶資源進來？
    /// &lt;Style&gt; 自己的資源由一般走訪處理；會帶「看不到的」資源進來的是
    /// &lt;StyleInclude Source="…"/&gt; 與函式庫的主題元素。</summary>
    private static bool BringsResources(XElement e) =>
        e.Name.LocalName is "StyleInclude" or "StyleIncludes"
        || (e.Name.LocalName is not ("Style" or "Styles") && !e.HasElements && e.Attribute("Source") is null);

    /// <summary>把 &lt;X.Styles&gt; 裡的 StyleInclude 與函式庫主題元素記成這個作用域的合併邊。</summary>
    private void AddStyleSources(XElement stylesProp, ResourceDictionaryNode dict, HashSet<string> ignorable)
    {
        foreach (var e in stylesProp.Elements())
        {
            if (IsIgnorable(e, ignorable)) continue;
            // 根是 <Styles> 時，<Styles.Resources> 這類屬性元素也是直接子層 —— 不是主題物件
            if (e.Name.LocalName.Contains('.')) continue;

            if (e.Name.LocalName is "StyleInclude" or "StyleIncludes")
            {
                if (e.Attribute("Source")?.Value is { Length: > 0 } src)
                    AddMerged(dict, src, dict.File, LineOf(e));
                continue;
            }

            if (e.Name.LocalName is "Style" or "Styles") continue;

            // 自訂的 include 元素（StyleInclude／ResourceInclude 的子類別，內容全部來自 *Source 屬性）：讀完就好，
            // 不再另外記成一本看不到的字典 —— 否則它會一直拉低覆蓋率，external 訊息也會指錯對象。
            if (AddAttributeSources(e, dict) > 0
                && (e.Name.LocalName.Contains("StyleInclude", StringComparison.Ordinal)
                    || e.Name.LocalName.Contains("ResourceInclude", StringComparison.Ordinal)))
                continue;

            // <semi:SemiTheme/>、<FluentAvaloniaTheme/> 之類：函式庫提供的主題物件，
            // 它帶的資源在組件裡,靜態看不到 -> external（絕不能當成不存在）
            dict.Merged.Add(new MergedReference
            {
                RawSource = $"<{e.Name.LocalName}/>",
                Location = new SourceLocation(Rel(dict.File), LineOf(e)),
                ResolvedDictionaryId = null,
                ExternalReason = $"'{e.Name.LocalName}' is a theme object supplied by a library; "
                               + "the resources it brings are not visible in the source tree",
            });
            LinkByClassLater(e, dict.Merged[^1]);
        }
    }

    /// <summary>X.Resources 底下當根的那一個元素：&lt;ResourceDictionary&gt;，或帶著自己的 X.MergedDictionaries 的子類別。</summary>
    /// <remarks>⚠ 2026-11-15 第十一輪 Stylophone（&lt;controls:XamlControlsResources&gt;）、SyncTrayzor（Stylet 的 &lt;s:ApplicationLoader&gt;）：
    ///   舊版只認 &lt;ResourceDictionary&gt;，子類別裡的 MergedDictionaries 從來沒被讀 —— 152 筆假 out-of-scope、假孤兒字典。</remarks>
    private static bool IsDictionaryWrapper(XElement e) =>
        e.Name.LocalName == "ResourceDictionary"
        || (!e.Name.LocalName.Contains('.')
            && e.Elements().Any(c => c.Name.LocalName == e.Name.LocalName + ".MergedDictionaries"
                                  || c.Name.LocalName == e.Name.LocalName + ".ThemeDictionaries"));

    /// <summary>
    /// 主題物件、自訂 include 元素用屬性帶進來的字典：屬性名以 Source 結尾（不含 Source 本身，那由呼叫端處理）。
    /// </summary>
    /// <remarks>
    /// - Uno：<c>&lt;MaterialToolkitTheme ColorOverrideSource="…" FontOverrideSource="…"/&gt;</c>（規則 63）。覆寫蓋過主題，排在主題前面。
    /// - Avalonia 自訂的 <c>&lt;StyleIncludeColorAware DarkSource="…" LightSource="…"/&gt;</c>（2026-11-15 第八輪 WoWDatabaseEditor，46 筆 external）：
    ///   前綴是 Dark／Light／HighContrast 的是**執行期二選一**，像 ThemeDictionaries 一樣做成同一群組的兩側，
    ///   兩本的同名鍵不會被判成互相覆蓋。
    /// 只收非命名空間的屬性、值不是 markup extension 的。
    /// </remarks>
    private int AddAttributeSources(XElement e, ResourceDictionaryNode dict)
    {
        int? groupId = null;
        var added = 0;
        foreach (var a in e.Attributes())
        {
            if (a.Name.Namespace != XNamespace.None) continue;
            var name = a.Name.LocalName;
            if (name == "Source" || !name.EndsWith("Source", StringComparison.Ordinal)) continue;
            if (a.Value.Trim() is not { Length: > 0 } src || src.StartsWith('{')) continue;

            var sideName = name[..^"Source".Length];
            var side = SideOf(sideName);
            if (sideName is "Dark" or "Light" or "HighContrast")
            {
                groupId ??= _nextThemeGroupId++;
                var sideDict = NewDictionary(dict.File, $"{e.Name.LocalName}.{name}", LineOf(e), standalone: false, appScope: false);
                sideDict.Side = side;
                sideDict.ThemeGroupId = groupId;
                AddMerged(sideDict, src, dict.File, LineOf(e));
                dict.Merged.Add(new MergedReference
                {
                    RawSource = $"{e.Name.LocalName}.{name}",
                    Location = new SourceLocation(Rel(dict.File), LineOf(e)),
                    ResolvedDictionaryId = sideDict.Id,
                });
                added++;
            }
            else if (name.EndsWith("OverrideSource", StringComparison.Ordinal))
            {
                AddMerged(dict, src, dict.File, LineOf(e));
                added++;
            }
        }
        return added;
    }

    /// <summary>根元素有 x:Class 的字典／樣式檔：記下類別全名，讓 &lt;local:SukiTheme/&gt; 這種元素接得回來。</summary>
    private void RegisterClass(XElement root, ResourceDictionaryNode dict)
    {
        if (XamlAttr(root, "Class")?.Value?.Trim() is { Length: > 0 } cls)
            _dictionaryByClass[cls] = dict.Id;
    }

    /// <summary>
    /// 主題物件或 ResourceDictionary 子類別寫成元素（&lt;suki:SukiTheme/&gt;、&lt;local:DefaultTheme/&gt;）時，
    /// 它的類別如果就是掃描範圍裡某個檔的 x:Class，那本字典其實看得到 —— 不是 external。
    /// ⚠ 2026-11-15 實測 SukiUI：示範 App 用 &lt;suki:SukiTheme/&gt; 載入主題，主題檔 SukiTheme.axaml
    ///   就在同一棵樹裡（x:Class="SukiUI.SukiTheme"），舊版一律當成函式庫的、看不到。
    /// 只接得到 clr-namespace:／using: 的命名空間；框架預設命名空間的（&lt;FluentTheme/&gt;）維持 external。
    /// </summary>
    private void LinkByClassLater(XElement e, MergedReference mref)
    {
        _pendingClassLinks.Add((mref, e.Name.NamespaceName, e.Name.LocalName));
    }

    /// <summary>XmlnsDefinition 對照：XML 命名空間 URL → CLR 命名空間（可多個）。由 Analyzer 從 C# 讀來。
    /// ⚠ 2026-11-15 實測 SukiUI：示範 App 寫 xmlns:suki="https://github.com/kikipoulet/SukiUI"，
    ///   靠 [assembly: XmlnsDefinition(…)] 對到 SukiUI 命名空間 —— 不認這個，&lt;suki:SukiTheme/&gt; 接不回主題檔。</summary>
    public Dictionary<string, List<string>> XmlnsMap { get; } = new(StringComparer.Ordinal);

    private IEnumerable<string> ClrNamespacesOf(string ns)
    {
        if (ns.StartsWith("clr-namespace:", StringComparison.Ordinal))
            yield return ns["clr-namespace:".Length..].Split(';')[0].Trim();
        else if (ns.StartsWith("using:", StringComparison.Ordinal))
            yield return ns["using:".Length..].Trim();
        else if (XmlnsMap.TryGetValue(ns, out var list))
            foreach (var n in list) yield return n;
    }

    private readonly List<(string Path, string File)> _mentionedPaths = [];
    /// <summary>XAML 屬性值裡出現的 .xaml 路徑（規則 107），跟它所在的檔。</summary>
    public IReadOnlyList<(string Path, string File)> MentionedPaths => _mentionedPaths;

    private readonly Dictionary<string, int> _dictionaryByClass = new(StringComparer.Ordinal);
    private readonly List<(MergedReference Ref, string Ns, string Name)> _pendingClassLinks = [];

    /// <summary>元素看得到的 xmlns 前綴 → 命名空間 URI。空字串是預設命名空間。</summary>
    private static string? NamespaceOf(XElement el, string prefix)
    {
        if (prefix.Length == 0) return el.GetDefaultNamespace().NamespaceName is { Length: > 0 } d ? d : null;
        return el.GetNamespaceOfPrefix(prefix)?.NamespaceName;
    }

    private static IReadOnlyList<int> Prepend(int id, IReadOnlyList<int> chain)
    {
        var list = new List<int>(chain.Count + 1) { id };
        list.AddRange(chain);
        return list;
    }

    /// <summary>
    /// ThemeDictionaries 的分側。
    ///
    /// ⚠ "Default" 不是固定的某一側 —— 它是「沒有對應主題時用這本」，
    /// 所以它代表哪一側要看同一組裡還有誰：
    ///   Default ＋ Dark（沒有 Light）→ Default 就是**淺色**那本
    ///   Default ＋ Light（沒有 Dark）→ Default 就是深色那本
    ///   只有 Default                  → 兩側共用
    ///   Default ＋ Light ＋ Dark      → Default 在執行期永遠輪不到（Fallback）
    ///
    /// 實查（WinUI Gallery，XamlResourcesPage）：一組 Default＋Dark，Default 裡寫的是
    /// 淺色值。把 Default 一律當深色的話，兩本會被判成互相覆蓋 —— 四筆假 shadowed。
    /// </summary>
    private static ThemeSide SideOf(string? themeKey) => themeKey switch
    {
        "Dark" => ThemeSide.Dark,
        "Light" => ThemeSide.Light,
        "HighContrast" => ThemeSide.HighContrast,

        // ⚠ "Default" 一律當**兩側共用**。
        //   它在兩個方言裡都是「要求的主題沒有對應字典時用這本」的退路 ——
        //   Avalonia 的原始碼寫得最清楚（ResourceDictionary.TryGetResource：
        //   先查要求的 variant、再沿 InheritVariant 往上、最後才查 ThemeVariant.Default）。
        //   早期版本依同組還有誰去推它代表哪一側，那會在「鍵只定義在 Default」時
        //   誤判成另一側缺漏。往少報的方向錯,不往害人的方向錯。
        //   同組字典之間不會互相覆蓋這件事，由 ThemeGroupId 負責，不靠這裡。
        "Default" => ThemeSide.Neutral,
        _ => ThemeSide.Neutral,
    };

    /// <summary>
    /// 解析 <c>&lt;!-- xamlkeys-ignore: 理由 --&gt;</c>。
    ///
    /// ⚠ **理由必填**。沒寫理由的 ignore 視為無效（不壓制任何東西），並記進
    /// <see cref="InvalidIgnores"/> 讓報告講出來 ——
    /// 否則 <c>&lt;!-- xamlkeys-ignore --&gt;</c> 就是一條沒有任何交代的靜默壓制通道，
    /// 而這個工具的第二條憲法正是「讓結果變寬鬆的每一條路徑都要留下痕跡」。
    /// 回傳 null = 不是標記；"" = 是標記但沒寫理由。
    /// </summary>
    private string? ParseIgnore(XComment c, string file)
    {
        var t = c.Value.Trim();
        if (!t.StartsWith(IgnoreMarker, StringComparison.OrdinalIgnoreCase)) return null;

        // 要是整個字：「xamlkeys-ignored by design」不是標記。只擋 ASCII 的字 —— 理由直接接中文的寫法一直有效
        var rest = t[IgnoreMarker.Length..];
        if (IsWord(rest, 0) || rest.StartsWith('-') && IsWord(rest, 1)) return null;

        rest = rest.TrimStart();
        if (rest.StartsWith(':')) rest = rest[1..].Trim();

        if (rest.Length == 0)
        {
            _invalidIgnores.Add(new SourceLocation(Rel(file), LineOf(c)));
            return "";
        }

        return rest;
    }

    private static bool IsWord(string s, int i) => i < s.Length && (char.IsAsciiLetterOrDigit(s[i]) || s[i] == '_');

    /// <summary>走到下一個元素之前讀到的標記。Stranded = 停在文字或被註解掉的元素前面、因此沒作用的那一個。</summary>
    private record struct PendingIgnore(string? Reason, XComment? Marker, XComment? Stranded);

    /// <summary>
    /// 讀元素之間的一個節點。自己的標記有好幾個時，最靠近元素的說了算（沒寫理由的也算，不會改用更前面那個）；
    /// 不相關的註解與處理指令跳過（四件套的 ignore 會疊在同一個元素上），內容 —— 文字、被註解掉的元素 —— 就停。
    /// </summary>
    private void ReadIgnore(ref PendingIgnore pending, XNode node, string file)
    {
        switch (node)
        {
            case XText t when !string.IsNullOrWhiteSpace(t.Value):
            case XComment c when IsCommentedOutElement(c):
                if (pending.Reason is not null) pending = new PendingIgnore(null, null, pending.Marker);
                break;
            case XComment c when ParseIgnore(c, file) is { } reason:
                pending = reason.Length > 0 ? new PendingIgnore(reason, c, null) : new PendingIgnore();
                break;
        }
    }

    /// <summary>走到一個元素：把讀到的標記交給它。停在文字或被註解掉的元素前面的沒作用，而且要講出來。</summary>
    private string? TakeIgnore(ref PendingIgnore pending, string file)
    {
        var (reason, _, stranded) = pending;
        pending = new PendingIgnore();
        if (stranded is not null) _invalidIgnores.Add(new SourceLocation(Rel(file), LineOf(stranded)));
        return reason;
    }

    private readonly List<SourceLocation> _invalidIgnores = [];

    /// <summary>沒作用的 ignore 註解：沒有寫理由，或停在文字、被註解掉的元素前面。</summary>
    public IReadOnlyList<SourceLocation> InvalidIgnores => _invalidIgnores;

    /// <summary>
    /// 被註解掉的元素（註解內容以 &lt; 開頭）。它前面的 ignore 管的是它：註解掉之後不能改壓下一個元素，
    /// 那會讓一個沒有人寫過理由的東西從報告消失。別的註解照樣跳過（四件套的 ignore 會疊在同一個元素上）。
    /// </summary>
    private static bool IsCommentedOutElement(XComment c) => c.Value.AsSpan().TrimStart().StartsWith("<");

    /// <summary>把直接子層的 ignore 註解套到緊接著的資源項目上。</summary>
    private void ApplyIgnoreComments(XElement container, ResourceDictionaryNode dict)
    {
        var pending = new PendingIgnore();
        // ⚠ 依行號分組一次（第一次用到才建），不要每個被標記的元素都把整本字典的鍵掃一遍：
        //   一本平的字典、每個項目前面都有 ignore 註解就是 N² （2026-12-25 資安掃描 F10）。
        ILookup<int, KeyDefinition>? byLine = null;
        foreach (var node in container.Nodes())
        {
            if (node is not XElement el) { ReadIgnore(ref pending, node, dict.File); continue; }
            if (TakeIgnore(ref pending, dict.File) is { } reason)
            {
                byLine ??= dict.OwnKeys.ToLookup(d => d.Location.Line);
                foreach (var d in byLine[LineOf(el)])
                    d.SuppressedReason = reason;
            }
        }
    }

    private static HashSet<string> IgnorablePrefixes(XElement root)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        var attr = root.Attribute(McNs + "Ignorable")?.Value;
        if (attr is null) return set;

        foreach (var prefix in attr.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var ns = root.GetNamespaceOfPrefix(prefix);
            if (ns is not null) set.Add(ns.NamespaceName);
        }

        return set;
    }

    private static bool IsIgnorable(XElement el, HashSet<string> ignorable) =>
        ignorable.Count > 0 && ignorable.Contains(el.Name.NamespaceName);

    private static bool IsIgnorableName(XName name, HashSet<string> ignorable) =>
        ignorable.Count > 0 && ignorable.Contains(name.NamespaceName);

    // ⚠ HasLineInfo 是方法不是屬性，不能寫成屬性模式
    private static int LineOf(XObject o) => o is IXmlLineInfo li && li.HasLineInfo() ? li.LineNumber : 0;

    /// <summary>資源內容的指紋：拿掉最外層的 x:Key／x:Name，最外層的屬性依名稱排序，空白壓成一格。
    /// 只用來比對「兩個定義是不是同一個東西」（<see cref="KeyDefinition.ContentHash"/> 只拿來比相等）。</summary>
    /// <remarks>
    /// ⚠ 2026-12-25 資安掃描 F7：以前是把整棵子樹**深拷貝**、序列化成字串、整串留到掃描結束。
    ///   有鍵的資源裡面還有有鍵的資源時，每一層都拷一份、留一份 —— 底下 10 MB、疊 500 層就是 10 GB。
    ///   現在留的是固定 64 個字的 SHA-256，而且每個元素的指紋只算一次（由下往上，見 <see cref="FullDigest"/>），
    ///   整個檔的工作量跟檔案大小成正比。
    ///   比對的規則照舊：最外層去掉鍵、屬性排序、直接的文字去頭尾空白；裡層的元素原樣（含它們的 x:Key）；
    ///   空白壓成一格。唯一的差別是命名空間用全名比（前綴叫 local 還是 l 不再算不一樣）。
    /// </remarks>
    private string ContentOf(XElement el)
    {
        using var h = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        AppendElement(h, el, top: true);
        return Convert.ToHexString(h.GetHashAndReset());
    }

    /// <summary>一個元素（含 x:Key、屬性照原順序）的指紋。同一個檔裡每個元素只算一次。</summary>
    private byte[] FullDigest(XElement el)
    {
        if (_digests.TryGetValue(el, out var known)) return known;
        using var h = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        AppendElement(h, el, top: false);
        return _digests[el] = h.GetHashAndReset();
    }

    /// <summary>每個檔掃之前清掉（元素只屬於那一個檔）。</summary>
    private readonly Dictionary<XElement, byte[]> _digests = new(ReferenceEqualityComparer.Instance);

    private void AppendElement(System.Security.Cryptography.IncrementalHash h, XElement el, bool top)
    {
        Feed(h, 'E', el.Name.NamespaceName);
        Feed(h, 'e', el.Name.LocalName);

        var attrs = el.Attributes().Where(a => !a.IsNamespaceDeclaration
                                            && (!top || !IsXamlDirective(a.Name, "Key") && !IsXamlDirective(a.Name, "Name")));
        if (top) attrs = attrs.OrderBy(a => a.Name.ToString(), StringComparer.Ordinal);
        foreach (var a in attrs)
        {
            Feed(h, 'A', a.Name.NamespaceName);
            Feed(h, 'a', a.Name.LocalName);
            Feed(h, 'v', WhitespaceRegex().Replace(a.Value, " "));
        }

        foreach (var n in el.Nodes())
            switch (n)
            {
                case XElement child:
                    h.AppendData([(byte)'C']);
                    h.AppendData(FullDigest(child));   // 深度受 MaxElementDepth 限制
                    break;
                case XText t:
                    var text = WhitespaceRegex().Replace(top ? t.Value.Trim() : t.Value, " ");
                    if (text.Length > 0) Feed(h, 'T', text);
                    break;
                case XComment c:
                    Feed(h, 'M', WhitespaceRegex().Replace(c.Value, " "));
                    break;
                case XProcessingInstruction pi:
                    Feed(h, 'P', pi.Target + " " + WhitespaceRegex().Replace(pi.Data, " "));
                    break;
            }
        h.AppendData([(byte)'/']);
    }

    /// <summary>標籤 + 長度 + 內容，前後兩段不會黏成另一種切法。</summary>
    private static void Feed(System.Security.Cryptography.IncrementalHash h, char tag, string s)
    {
        Span<byte> head = stackalloc byte[5];
        head[0] = (byte)tag;
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(head[1..], s.Length);
        h.AppendData(head);
        h.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(s.AsSpan()));
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\s+")]
    private static partial System.Text.RegularExpressions.Regex WhitespaceRegex();

    private string Rel(string file)
    {
        var full = Path.GetFullPath(file);
        return full.StartsWith(_root, StringComparison.OrdinalIgnoreCase)
            ? full[_root.Length..].TrimStart(Path.DirectorySeparatorChar, '/').Replace('\\', '/')
            : full.Replace('\\', '/');
    }
}
