using System.Text.RegularExpressions;

namespace XamlKeys.Core;

/// <summary>
/// 繁體中文的訊息。形狀跟 XamlA11y 的 `Zh` 一致：**翻譯不進規則** —— 訊息只在 `Analyzer` 組一次，
/// 這裡照著樣式翻。認不得的樣式照英文印（`TryX` 回 false），而**漏翻由測試擋**：
/// `ChineseTests` 把每個計數器都設成非零跑一次主控台輸出（所以 35 條 note 全部會被印出來），
/// 再逐條要求翻得到；訊息那一半拿 demo 與測試案例實跑收集。
///
/// ⚠ **JSON、SARIF、MSBuild 與用法錯誤訊息不經過這裡**（見 <see cref="Lang"/>）：那些是給程式讀的，
/// 而且 `OutputContractTests` 把它們釘在 ASCII。
/// </summary>
public static class Zh
{
    /// <summary>樣式比對的上限：比這個長的不是規則寫的，一段一段剝會是平方。</summary>
    private const int Longest = 2000;

    /// <summary>
    /// `note:` 那幾行。左邊是 `Report.WriteConsole` 實際印出來的英文（`@` 是一個洞），右邊是中文。
    /// ⚠ 兩邊的洞要一樣多，`Built` 會在第一次使用時檢查 —— 少一個洞等於把一個數字吃掉。
    /// </summary>
    private static readonly (string En, string Zh)[] NoteText =
    [
        ("note: @ key(s) in library projects were not checked for usage -- a library's keys are its public API and are referenced by its consumers",
         "note: 函式庫專案裡的 @ 個鍵沒有查有沒有人用 —— 函式庫的鍵就是它的公開介面，引用它的是別人的專案"),

        ("note: the @ unused finding(s) cover @ definition(s) -- a key name defined in several dictionaries is reported once",
         "note: 那 @ 筆 unused 其實涵蓋 @ 處定義 —— 同一個鍵名在好幾本字典裡定義時只報一次"),

        ("note: @ reference(s) in library projects resolve to nothing in their own project; a consumer may supply them, so they are not gated",
         "note: 函式庫專案裡有 @ 筆引用在自己的專案裡查不到；用它的人可能會提供，所以不擋版"),

        ("note: @ unmerged dictionar(ies) look like a runtime-selected family (same directory, near-identical key sets) and were not reported as orphans",
         "note: 有 @ 本沒被合併的字典看起來是執行期才選一本的那種（同一個目錄、鍵幾乎一樣），所以沒報成孤兒"),

        ("note: @ dictionary pair(s) look like locale/theme variants (near-identical key sets) and were not reported as shadowing",
         "note: 有 @ 對字典看起來是語系／主題的不同版本（鍵幾乎一樣），所以沒報成互相遮蔽"),

        ("note: @ reference(s) resolve to keys the UI framework or a bundled theme list provides",
         "note: 有 @ 筆引用查到的是 UI 框架自己、或內建的那份主題鍵清單提供的鍵"),

        ("note: this tree contains both WPF and WinUI projects, whose merge order is opposite; each dictionary was resolved with its own project's rules",
         "note: 這棵樹裡同時有 WPF 與 WinUI 專案，而這兩邊的合併順序是相反的；每本字典都照它自己專案的規則解"),

        ("note: @ reference(s) point at keys defined in another project in this tree -- their scope was not checked",
         "note: 有 @ 筆引用指向這棵樹裡**別的專案**定義的鍵 —— 它們的作用範圍沒有查"),

        ("note: @ XAML file(s) under test paths were skipped (set includeTests in the config to scan them)",
         "note: 有 @ 個 XAML 檔在測試路徑底下，跳過了（要掃就在設定檔打開 includeTests）"),

        ("note: @ merged theme(s) are read from bundled key lists (@) -- counted as resolved; keys not on a list are still external",
         "note: 有 @ 個合併進來的主題是讀內建的鍵清單（@）—— 算成解得開；清單上沒有的鍵照舊算外部的"),

        ("note: @ merged dictionar(ies) could not be read -- 'unused' results are incomplete for keys they may define",
         "note: 有 @ 本合併進來的字典讀不到 —— 它們可能定義的鍵，unused 的結果就是不完整的"),

        ("note: @ runtime-composed resource lookup(s) in C# -- keys they reach cannot be seen statically (see 'usedAtRuntime' in the config)",
         "note: C# 裡有 @ 處資源查找的鍵是執行期拼出來的 —— 它們查得到哪些鍵，靜態看不出來（設定檔的 usedAtRuntime）"),

        ("note: @ key(s) redefine a key the framework itself reads (lightweight styling) -- not reported as unused",
         "note: 有 @ 個鍵重新定義了框架自己會去讀的鍵（輕量樣式）—— 沒報成 unused"),

        ("note: @ of the unused key(s) are referenced only from inside other unused resources",
         "note: 那些 unused 的鍵裡有 @ 個，只被其他同樣沒人用的資源引用"),

        ("note: @ dangling or unused key(s) got no 'did you mean' suggestion -- this tree has too many of them to compare every name (the findings themselves are complete)",
         "note: 有 @ 個懸空或沒人用的鍵沒有附「是不是要寫…」的建議 —— 這棵樹裡這種鍵太多，沒辦法每個名字都比一遍（finding 本身是完整的）"),

        ("note: @ key(s) were counted as used because they match a key that C# composes at runtime (for example $\"Icon{name}\")",
         "note: 有 @ 個鍵算成有人用，因為它們對得上 C# 在執行期拼出來的鍵（例如 $\"Icon{name}\"）"),

        ("note: @ key(s) were counted as used because their name appears as a string in a C# file that looks resources up by variable",
         "note: 有 @ 個鍵算成有人用，因為它們的名字以字串出現在一個「用變數查資源」的 C# 檔裡"),

        ("note: @ more key(s) were counted as used because their name appears as a string elsewhere in the same project's C# (for example passed to a helper method)",
         "note: 另外有 @ 個鍵算成有人用，因為名字以字串出現在同一個專案的 C# 其他地方（例如傳給某個輔助方法）"),

        ("note: @ DynamicResource reference(s) name a key no XAML defines but C# names as a string (a key added to resources at runtime) -- not reported as dangling",
         "note: 有 @ 筆 DynamicResource 指的鍵沒有任何 XAML 定義，但 C# 裡以字串出現（執行期才塞進資源的鍵）—— 沒報成懸空"),

        ("note: @ key(s) belong to a library and are redefined to restyle it -- not reported as shadowed or unused",
         "note: 有 @ 個鍵屬於某個函式庫，重新定義是為了改它的樣式 —— 沒報成遮蔽或 unused"),

        ("note: @ reference(s) start with a prefix that C# composes keys from when it writes resources (Resources[\"Language_\" + key] = ...) -- not reported as dangling",
         "note: 有 @ 筆引用的開頭，正是 C# 寫入資源時用來拼鍵的前綴（Resources[\"Language_\" + key] = ...）—— 沒報成懸空"),

        ("note: @ reference(s) name a key that C# adds to resources (Resources.Add) -- not reported as dangling",
         "note: 有 @ 筆引用指的鍵是 C# 自己加進資源的（Resources.Add）—— 沒報成懸空"),

        ("note: @ DynamicResource reference(s) in a UserControl resolve in every place the control is put in XAML -- not reported as out-of-scope",
         "note: UserControl 裡有 @ 筆 DynamicResource，在 XAML 裡每個放這個控制項的地方都查得到 —— 沒報成作用範圍外"),

        ("note: @ key(s) are defined twice under complementary conditional-XAML namespaces (IsApiContractPresent / NotPresent) -- only one exists at runtime, not reported as duplicates",
         "note: 有 @ 個鍵在互補的條件式 XAML 命名空間下各定義一次（IsApiContractPresent／NotPresent）—— 執行期只會存在一個，沒報成重複"),

        ("note: @ key(s) sit in a ResourceDictionary outside any Resources (a chart palette) -- read by that control, not reported as unused",
         "note: 有 @ 個鍵待在一本不屬於任何 Resources 的 ResourceDictionary 裡（圖表色盤那種）—— 由那個控制項自己讀，沒報成 unused"),

        ("note: @ TeachingTip(s) placed in Resources open through their own IsOpen -- not reported as unused",
         "note: 有 @ 個放在 Resources 裡的 TeachingTip 是靠自己的 IsOpen 打開的 —— 沒報成 unused"),

        ("note: @ x:Class dictionar(ies) are created in C# (new X()) -- not reported as orphans; where they are merged is not known, so their keys are not added to any scope",
         "note: 有 @ 本帶 x:Class 的字典是 C# 自己 new 出來的 —— 沒報成孤兒；但合併到哪裡不知道，所以它們的鍵不加進任何作用範圍"),

        ("note: @ x:Name'd resource(s) are used as fields in their code-behind -- not reported as unused",
         "note: 有 @ 個帶 x:Name 的資源在它自己的 code-behind 裡當欄位用 —— 沒報成 unused"),

        ("note: @ definition(s) are overridden only by a layered theme or an optional keyed dictionary and win where that is not applied -- not reported as shadowed",
         "note: 有 @ 處定義只被一個分層主題、或一本選用的具名字典蓋過，沒套用那一層的地方它就是贏的 —— 沒報成遮蔽"),

        ("note: @ definition(s) are overridden by merge order but a StaticResource in their own dictionary resolves to them at load time -- not reported as shadowed",
         "note: 有 @ 處定義按合併順序是被蓋掉的，但它自己那本字典裡的 StaticResource 在載入時就查到它了 —— 沒報成遮蔽"),

        ("note: @ App.xaml resource(s) exist to be created at startup (a Caliburn.Micro bootstrapper) -- not reported as unused",
         "note: App.xaml 裡有 @ 個資源的存在就是為了在啟動時被建出來（Caliburn.Micro 的 bootstrapper）—— 沒報成 unused"),

        ("note: @ reference(s) on a custom control resolve in that control's own resources -- not reported as out-of-scope",
         "note: 自訂控制項上有 @ 筆引用在那個控制項自己的資源裡查得到 —— 沒報成作用範圍外"),

        ("note: @ keyed ResourceDictionar(ies) inside a dictionary were treated as alternatives the app picks at runtime -- their keys count as defined",
         "note: 一本字典裡有 @ 本帶鍵的 ResourceDictionary，當成 App 在執行期挑一本的那種 —— 它們的鍵算有定義"),

        ("note: @ file(s) failed to parse and were skipped",
         "note: 有 @ 個檔解析失敗，跳過了"),

        ("note: @ finding(s) suppressed by ignore comments or config",
         "note: 有 @ 筆被 ignore 註解或設定檔壓掉"),

        ("note: @ known finding(s) hidden by the baseline",
         "note: 有 @ 筆已知的被 baseline 收起來"),

        // ⚠ 這兩條不是 note，但走同一條路（`Report.WriteConsole` 的 `Say`）。
        ("warning: @ ignore comment(s) have no reason, or a commented-out element or text after them, and were ignored themselves -- write '<!-- xamlkeys-ignore: why -->' right before the element (see summary.invalidIgnoreDetails)",
         "warning: 有 @ 個 ignore 註解沒有寫理由，或者後面接的是被註解掉的元素或純文字，所以它們自己被忽略了 —— 寫成 '<!-- xamlkeys-ignore: 理由 -->' 並緊接在元素前面（細節看 summary.invalidIgnoreDetails）"),

        ("tip: @ findings is a lot for a first run. Record them once with --write-baseline <path>, then use --baseline <path> so that only new findings fail.",
         "tip: 第一次跑就 @ 筆算多。用 --write-baseline <檔> 先把它們記下來，之後用 --baseline <檔> —— 這樣只有新增的才會讓 CI 紅。"),
    ];

    /// <summary>
    /// 一筆 finding 的訊息。這些是 `Analyzer` 組出來的片段 —— 一條訊息可以是「頭 + 尾」，
    /// 所以尾段單獨列，照順序一段一段換。⚠ 列在前面的先換，所以長的片段要排在短的前面
    /// （`is defined but never referenced in XAML or code` 要贏過 `is defined`）。
    /// </summary>
    private static readonly (string En, string Zh)[] Pieces =
    [
        // ── 完整的訊息（含那些自己就是一整句的） ──
        ("key '@' is defined more than once in the same dictionary; XAML requires keys to be unique within one dictionary and the parser throws at load time",
         "鍵 '@' 在同一本字典裡定義了不止一次；XAML 要求同一本字典裡的鍵唯一，剖析器在載入時就會丟例外"),

        ("'@' is defined but never referenced in XAML or code",
         "'@' 有定義，但 XAML 與程式碼裡都沒有人引用"),

        ("'@' is not defined anywhere in this tree",
         "'@' 在這棵樹裡哪裡都沒有定義"),

        ("'@' is not defined anywhere in this library project",
         "'@' 在這個函式庫專案裡哪裡都沒有定義"),

        ("'@' is not defined in this tree, but a dictionary that merges this one also merges",
         "'@' 在這棵樹裡沒有定義，但有一本合併了這一本的字典同時也合併了"),

        // ⚠ 這兩句是同一個 Setter 組出來的二選一（`ctx.DefinedNames.Contains` 那個三元），
        //   兩邊都要列 —— 只列一邊就是一半的專案看到半中半英。
        ("'@' is not defined in this tree, but the scope merges",
         "'@' 在這棵樹裡沒有定義，但這個作用範圍合併了"),

        ("'@' is not in the scope of this reference, but the scope merges",
         "'@' 不在這筆引用的作用範圍裡，但這個作用範圍合併了"),

        ("'@' is not defined in this tree; in a UWP project it may be one of the platform's own theme resources",
         "'@' 在這棵樹裡沒有定義；在 UWP 專案裡它可能是平台自己的主題資源之一"),

        ("'@' is shadowed by a different definition at @ (@);",
         "'@' 被 @ 的另一個定義遮蔽了（@）；"),

        ("'@' is also defined at @ with identical content;",
         "'@' 在 @ 也定義了一次，內容完全相同；"),

        ("'@' is looked up from code but no XAML in this tree defines it",
         "'@' 是從程式碼查的，但這棵樹裡沒有任何 XAML 定義它"),

        ("'@' is defined in @ but nothing that can see this copy uses it",
         "'@' 定義在 @，但看得到這一份的地方沒有人用它"),

        ("'@' is only referenced by '@' at @",
         "'@' 只被 @ 的 '@' 引用"),

        ("this ResourceDictionary (@ key(s)) is never merged by another dictionary and is not loaded from code -- nothing in it can be resolved",
         "這本 ResourceDictionary（@ 個鍵）沒有被任何別的字典合併，也不是從程式碼載入的 —— 裡面的東西一個都查不到"),

        ("the application class derives from '@', which is not in this tree; a library base class can add resources in code",
         "App 這個類別繼承自 '@'，而它不在這棵樹裡；函式庫的基底類別可以在程式碼裡加資源"),

        ("no resource keys were defined in the @ XAML file(s) that were scanned -- either this project defines none, or the scan root points at a folder that has views but not the dictionaries that define their keys",
         "掃到的 @ 個 XAML 檔裡沒有定義任何資源鍵 —— 可能這個專案本來就沒有，也可能掃描根目錄指到了只有畫面、沒有定義那些鍵的字典的那一層"),

        ("no XAML files were found under the scan root -- @ file(s) were skipped because they sit under test paths (set includeTests in the config to scan them)",
         "掃描根目錄底下找不到任何 XAML 檔 —— 有 @ 個檔因為在測試路徑底下而跳過了（要掃就在設定檔打開 includeTests）"),

        ("@ of @ XAML file(s) could not be parsed (minimum @% must parse) -- references inside them were not seen",
         "@ 個 XAML 檔裡有 @ 個剖析不了（至少要有 @% 剖析得過）—— 裡面的引用都沒看到"),

        ("only @% of merged dictionaries could be resolved (minimum @%) -- 'unused' cannot be trusted",
         "合併進來的字典只有 @% 解得開（至少要 @%）—— unused 的結果不能信"),

        ("A library's consumer may supply it, so this is not gated",
         "用這個函式庫的人可能會提供它，所以這一筆不擋版"),

        // ── 尾段（接在上面某一句後面的補充） ──
        // ⚠ **分隔符要含在片段裡**（開頭的「; 」「 (」），不要只翻後半句：
        //   不含的話中文句子中間會留著半形分號與多餘空白（`遮蔽了（…）； 這個定義…`）。
        //   想靠「換完之後把全角標點後面的空白收掉」收尾也不行 —— 只翻到一半的句子會被改得更難讀。
        (" but that is not in the scope of this reference",
         "，但那不在這筆引用的作用範圍裡"),

        ("; StaticResource throws at runtime -- on load, or for a Style setter the first time the property is used",
         "；StaticResource 在執行期會丟例外 —— 載入時就丟，或者寫在 Style 的 setter 裡的話，是第一次用到那個屬性的時候"),

        ("; DynamicResource silently falls back to the default value",
         "；DynamicResource 會默默退回預設值"),

        ("WPF resolves to the last merged dictionary",
         "WPF 查到的是最後合併進來的那一本"),

        ("WinUI resolves to the first merged dictionary",
         "WinUI 查到的是最先合併進來的那一本"),

        (" this definition never wins",
         "這個定義永遠贏不了"),

        (" this declaration is redundant (@)",
         "這個宣告是多餘的（@）"),

        (" the copy in @ is the one in use",
         "實際用到的是 @ 那一份"),

        (" which is itself unused -- removing that leaves this with no references",
         "，而那個本身也沒人用 —— 把它刪掉，這一個就一筆引用都沒有了"),

        (" which could not be read -- not reported as dangling",
         "，而那一本讀不到 —— 沒報成懸空"),

        (" (first defined at @)",
         "（第一次定義在 @）"),

        (" (@ definitions, e.g. also @)",
         "（@ 處定義，例如還有 @）"),

        (" (and @ other unused resource(s))",
         "（另外還有 @ 個沒人用的資源）"),

        (". Did you mean '@'?",
         "。你是不是要寫 '@'？"),

        (". A similarly named key '@' is referenced -- was this renamed?",
         "。有一個名字很像的鍵 '@' 被引用 —— 這個是不是改名了？"),

        (" on the @ side",
         "在 @ 這一側"),

        ("; this control is placed at @",
         "；這個控制項放在 @"),

        ("is defined at",
         "定義在"),

        ("(base class of @)",
         "（@ 的基底類別）"),
    ];

    /// <summary>摘要的那三行（檔數／解析率／各類計數）。判定代號（`dangling-static` 那些）刻意不翻 —— 那是識別字。</summary>
    private static readonly (string En, string Zh)[] SummaryText =
    [
        ("@ XAML file(s), @ dictionar(ies), @ key(s), @ reference(s)",
         "@ 個 XAML 檔、@ 本字典、@ 個鍵、@ 筆引用"),

        ("merged dictionaries resolved: @/@ (@%)",
         "合併進來的字典解得開的：@/@（@%）"),

        ("no findings",
         "沒有發現任何問題"),
    ];

    /// <summary>
    /// Markdown 報告（`--md`，Action 貼成 PR 留言）。
    /// ⚠ 它對同一件事有**自己一套比較短的說法**，跟主控台那 35 條不是同一組字 ——
    /// 看起來重複，但那是產品裡真的存在的三種措辭（主控台、Markdown、HTML），
    /// 要收斂成一種是改英文輸出，不是改翻譯（而英文輸出被 `verify-readme-sample.ps1`
    /// 與 `MarkdownReportTests` 釘著）。所以三套都列，一處一條，漏翻由測試擋。
    ///
    /// 判定代號（`fail`／`warn`／`info`／`dangling-static` 那些）與表格欄名刻意不翻：識別字。
    /// </summary>
    private static readonly (string En, string Zh)[] MarkdownText =
    [
        ("## XamlKeys - resource key audit\n\n", "## XamlKeys 資源鍵稽核\n\n"),

        (":white_check_mark: **PASS**", ":white_check_mark: **通過**"),
        // 「沒通過」「結果不能信（exit 3）」跟 XamlFit 同一套字（2026-12-24 稽核：以前這支寫「不通過」）
        (":warning: **NOT TRUSTWORTHY** (exit 3)", ":warning: **結果不能信**（exit 3）"),
        (":x: **FAIL**", ":x: **沒通過**"),

        ("@ &middot; **@ fail**, @ warn, @ info &middot; @ XAML file(s), @ dictionar(ies), @ key(s), @ reference(s); merged dictionaries resolved @/@ (@%)\n\n",
         "@ &middot; **@ 筆 fail**、@ 筆 warn、@ 筆 info &middot; @ 個 XAML 檔、@ 本字典、@ 個鍵、@ 筆引用；合併進來的字典解得開 @/@（@%）\n\n"),

        ("### What this run could not see\n\n", "### 這一次沒看到的東西\n\n"),

        ("> :warning: **Result is not trustworthy** - @\n\n",
         "> :warning: **結果不能信** —— @\n\n"),

        ("> :warning: **@ merged dictionar(ies) could not be read** - 'unused' is incomplete for keys they may define:\n",
         "> :warning: **有 @ 本合併進來的字典讀不到** —— 它們可能定義的鍵，unused 的結果就是不完整的：\n"),

        ("> :warning: **@ file(s) failed to parse** - references inside them were not seen:\n",
         "> :warning: **有 @ 個檔剖析失敗** —— 裡面的引用都沒看到：\n"),

        ("**@ runtime-composed resource lookup(s) in C#** - the keys they reach cannot be seen statically (see `usedAtRuntime` in the config):\n",
         "**C# 裡有 @ 處資源查找的鍵是執行期拼出來的** —— 它們查得到哪些鍵，靜態看不出來（設定檔的 `usedAtRuntime`）：\n"),

        ("**@ ignore comment(s) have no reason, or a commented-out element or text after them,** and were ignored themselves (write `<!-- xamlkeys-ignore: why -->` right before the element):\n",
         "**有 @ 個 ignore 註解沒寫理由，或者後面接的是被註解掉的元素或純文字，** 所以它們自己被忽略了（寫成 `<!-- xamlkeys-ignore: 理由 -->` 並緊接在元素前面）：\n"),

        ("<details><summary>Counted as used, not gated or suppressed</summary>\n\n",
         "<details><summary>算成有人用、不擋版、或被壓掉的</summary>\n\n"),

        ("No findings.\n\n", "沒有發現任何問題。\n\n"),

        ("<details><summary>info (@) - not gated</summary>\n\n",
         "<details><summary>info（@ 筆）—— 不擋版</summary>\n\n"),

        ("| Location | Kind | Key | Message |\n", "| 位置 | 類別 | 鍵 | 說明 |\n"),

        ("_... and @ more @ finding(s), not listed here. The full list is in the JSON report (`--json`; the GitHub Action uploads it as a workflow artifact)._\n\n",
         "_……另外還有 @ 筆 @，這裡沒列。完整清單在 JSON 報告裡（`--json`；GitHub Action 會把它當 artifact 上傳）。_\n\n"),

        ("@- ... and @ more (see the JSON report)\n",
         "@- ……另外還有 @ 筆（看 JSON 報告）\n"),

        ("<sub>Generated by XamlKeys @ - static scope audit for XAML resource keys</sub>\n",
         "<sub>由 XamlKeys @ 產生 —— XAML 資源鍵的靜態作用域稽核</sub>\n"),

        // ── Markdown 自己那 17 條計數（`Note(int, string)` 的第二個參數） ──
        ("key(s) in library projects were not checked for usage (a library's keys are its public API)",
         "個鍵在函式庫專案裡，沒有查有沒有人用（函式庫的鍵就是它的公開介面）"),
        ("reference(s) in library projects resolve to nothing in their own project and are not gated",
         "筆引用在函式庫專案裡，在自己的專案中查不到任何東西，不擋版"),
        ("reference(s) point at keys defined in another project in this tree; their scope was not checked",
         "筆引用指向這棵樹裡別的專案定義的鍵；它們的作用範圍沒有查"),
        ("key(s) counted as used because they match a key C# composes at runtime",
         "個鍵算成有人用，因為它們對得上 C# 在執行期拼出來的鍵"),
        ("key(s) counted as used because their name appears as a string in a C# file that looks resources up by variable",
         "個鍵算成有人用，因為名字以字串出現在一個「用變數查資源」的 C# 檔裡"),
        ("more key(s) counted as used because their name appears as a string in the same project's C#",
         "個鍵也算成有人用，因為名字以字串出現在同一個專案的 C# 裡"),
        ("DynamicResource reference(s) not reported as dangling because C# names the key (added at runtime)",
         "筆 DynamicResource 沒報成懸空，因為 C# 裡有那個鍵名（執行期才加進去的）"),
        ("reference(s) name a key that C# adds to resources; not reported as dangling",
         "筆引用指的鍵是 C# 自己加進資源的；沒報成懸空"),
        ("reference(s) match a prefix C# composes keys from when it writes resources; not reported as dangling",
         "筆引用對上了 C# 寫入資源時用來拼鍵的前綴；沒報成懸空"),
        ("keyed dictionar(ies) treated as runtime-selected alternatives",
         "本帶鍵的字典當成執行期才選一本的那種"),
        ("unmerged dictionar(ies) look like a runtime-selected family and were not reported as orphans",
         "本沒被合併的字典看起來是執行期才選一本的那種，沒報成孤兒"),
        ("dictionary pair(s) look like locale/theme variants and were not reported as shadowing",
         "對字典看起來是語系／主題的不同版本，沒報成互相遮蔽"),
        ("reference(s) resolve to keys the UI framework or a bundled theme list provides",
         "筆引用查到的是 UI 框架自己、或內建主題鍵清單提供的鍵"),
        ("key(s) redefine a key the framework itself reads; not reported as unused",
         "個鍵重新定義了框架自己會去讀的鍵；沒報成 unused"),
        ("XAML file(s) under test paths were skipped (set includeTests in the config to scan them)",
         "個 XAML 檔在測試路徑底下，跳過了（要掃就在設定檔打開 includeTests）"),
        ("finding(s) suppressed by ignore comments or config",
         "筆被 ignore 註解或設定檔壓掉"),
        ("known finding(s) hidden by the baseline",
         "筆已知的被 baseline 收起來"),
    ];

    /// <summary>
    /// HTML 報告（`--html`）。又是同一件事的第三套說法 —— 卡片上的標籤只有一兩個字，
    /// 而「沒看到的東西」那幾句比 Markdown 更短。
    /// ⚠ 這些字會跟掃描來的內容一起進瀏覽器，所以**翻譯不碰跳脫**：
    /// 掃描來的字照舊只經 `E()`，這裡翻的全是工具自己的句子。
    /// </summary>
    private static readonly (string En, string Zh)[] HtmlText =
    [
        ("XamlKeys report", "XamlKeys 報告"),

        // 卡片的標籤
        ("XAML files", "XAML 檔"),
        ("dictionaries", "字典"),
        ("keys", "鍵"),
        ("references", "引用"),
        ("merges resolved", "合併解得開"),

        ("Result is not trustworthy", "結果不能信"),
        ("What this run could not see", "這一次沒看到的東西"),
        ("No findings.", "沒有發現任何問題。"),

        // 表頭
        ("line", "行"),
        ("severity", "等級"),
        ("kind", "類別"),
        ("key", "鍵"),
        ("what", "說明"),

        // 「沒看到的東西」那幾句
        ("@ merged dictionar(ies) could not be read, so <strong>'unused' is incomplete</strong> for keys they may define",
         "有 @ 本合併進來的字典讀不到，所以它們可能定義的鍵，<strong>unused 的結果不完整</strong>"),
        ("@ resource lookup(s) in C# build the key at runtime",
         "C# 裡有 @ 處資源查找的鍵是執行期拼出來的"),
        ("@ key(s) redefine a key the framework itself reads, so they are not graded as unused",
         "有 @ 個鍵重新定義了框架自己會去讀的鍵，所以不判成 unused"),
        ("@ key(s) counted as used because they match a key C# composes at runtime",
         "有 @ 個鍵算成有人用，因為它們對得上 C# 在執行期拼出來的鍵"),
        ("@ key(s) counted as used because their name appears as a string in a C# file that looks resources up by variable",
         "有 @ 個鍵算成有人用，因為名字以字串出現在一個「用變數查資源」的 C# 檔裡"),
        ("@ more key(s) counted as used because their name appears as a string in the same project's C#",
         "另外有 @ 個鍵算成有人用，因為名字以字串出現在同一個專案的 C# 裡"),
        ("@ DynamicResource reference(s) not reported as dangling because C# names the key (added to resources at runtime)",
         "有 @ 筆 DynamicResource 沒報成懸空，因為 C# 裡有那個鍵名（執行期才加進資源的）"),
        ("@ keyed dictionar(ies) treated as runtime-selected alternatives",
         "有 @ 本帶鍵的字典當成執行期才選一本的那種"),
        ("@ key(s) in library projects were not checked for usage (a library's keys are its public API)",
         "有 @ 個鍵在函式庫專案裡，沒有查有沒有人用（函式庫的鍵就是它的公開介面）"),
        ("@ reference(s) in library projects resolve to nothing in their own project and are not gated",
         "有 @ 筆引用在函式庫專案裡，在自己的專案中查不到任何東西，不擋版"),
        ("@ reference(s) point at another project in this tree",
         "有 @ 筆引用指向這棵樹裡別的專案"),
        ("@ unmerged dictionar(ies) look like a runtime-selected family",
         "有 @ 本沒被合併的字典看起來是執行期才選一本的那種"),
        ("@ dictionary pair(s) look like locale/theme variants",
         "有 @ 對字典看起來是語系／主題的不同版本"),
        ("@ reference(s) resolve to framework or bundled theme keys",
         "有 @ 筆引用查到的是框架、或內建主題清單裡的鍵"),
        ("@ file(s) failed to parse and were skipped",
         "有 @ 個檔剖析失敗，跳過了"),
        ("@ finding(s) suppressed by ignore comments, config or a baseline",
         "有 @ 筆被 ignore 註解、設定檔或 baseline 壓掉"),
        ("@ XAML file(s) under test paths were skipped",
         "有 @ 個 XAML 檔在測試路徑底下，跳過了"),
    ];

    /// <summary>
    /// 畫面查找紀錄的入口（`--screen`，`Recorded.cs`）。0.5.0 加那個入口時**整個忘了接翻譯**，
    /// 所以 `--lang zh-Hant` 配 `--screen` 被靜靜忽略（2026-12-15 實跑確認：整份輸出照樣英文、exit 0）。
    /// 認不得的語言 id 是 exit 2，而認得的語言在某個入口不生效卻什麼都不說 —— 同一類毛病。
    ///
    /// ⚠ **exit 2 那幾句刻意留英文**（讀不了檔、情境配錯對、清單點名這個版本沒有的規則）：
    /// 那是用法／輸入錯誤，跟 JSON／SARIF／MSBuild 同一條規矩（見 <see cref="Lang"/>）。
    /// 這裡收的是**稽核的結論**：報告本體，加上三句 exit 3 的「結果不能信」。
    ///
    /// ⚠ **判定代號、欄名與位置那幾行不翻**，所以表裡也沒有它們：
    /// `?? lookup-disagrees K [theme] id`、`- 檔:行 (kind)`、`reported-unknown  7`、`info …`
    /// 整行都是識別字與位置，一個字的散文都沒有。
    /// `The_screen_entry_prints_chinese_line_by_line` 用「兩種語言長得一樣的行必須全部是這幾種」
    /// 來守（同規則目錄那條的形狀）—— 加一句英文而忘了中文，那一句在兩邊會一模一樣，於是它紅。
    /// </summary>
    private static readonly (string En, string Zh)[] ScreenText =
    [
        ("scenario: @  (the list names no required controls, so nothing here checks for a short recording)",
         "情境：@  （清單沒有點名必要控制項，所以這裡沒有東西在擋「紀錄交得不全」）"),

        ("scenario: @  (@ required control(s) present in every recording)",
         "情境：@  （@ 個必要控制項每一份紀錄裡都在）"),

        ("screens: @ theme(s) recorded (@)",
         "畫面：錄到 @ 個主題（@）"),

        ("recorded lookups: @ decided, @ reported unknown",
         "紀錄到的查找：判定了 @ 次，另有 @ 次匯出端說它不知道"),

        ("  !! FAIL @  not found at runtime  [@]  @",
         "  !! FAIL @  執行期查不到  [@]  @"),

        ("      no static reference to this key (the name is built at runtime)",
         "      靜態掃不到任何地方引用這個鍵（鍵名是執行期組出來的）"),

        ("      @ possible reference site(s), not narrowed down:",
         "      有 @ 處可能的引用位置，縮不到一處："),

        ("      the recording resolved it, but this tool says @",
         "      紀錄說它解得開，而這支工具說它是 @"),

        ("  not decided:",
         "  沒有判定的："),

        ("decided: @% of the recorded lookups (@ of @)",
         "判定了：紀錄到的查找有 @%（@/@）"),

        ("cross-checked: @% of the decided lookups (@ of @) had a static reference to compare against",
         "對帳了：判定到的查找有 @%（@/@）有靜態引用可以拿來比對"),

        ("result is not trustworthy: the fingerprint in @ does not match @",
         "結果不能信：@ 裡的指紋跟 @ 對不上"),

        ("result is not trustworthy: @ is missing @ control(s) that @ requires: @",
         "結果不能信：@ 少交了 @ 個控制項，而 @ 指名要有它們：@"),

        ("result is not trustworthy: @ lookup(s) that the recording resolved but this tool reports as dangling",
         "結果不能信：有 @ 次查找紀錄說解得開，而這支工具把它報成懸空"),

        ("result is not trustworthy: no recorded lookup could be decided (every one was reported unknown or could not be evaluated)",
         "結果不能信：紀錄到的查找一次都沒能判定（全部是匯出端說不知道，或評不了）"),
    ];

    private static readonly Lazy<(Regex Re, string Zh)[]> Notes =
        new(() => [..Build(NoteText, whole: true), ..Build(SummaryText, whole: true),
                   ..Build(MarkdownText, whole: true), ..Build(HtmlText, whole: true),
                   ..Build(ScreenText, whole: true)]);
    private static readonly Lazy<(Regex Re, string Zh)[]> Fragments = new(() => Build(Pieces, whole: false));

    /// <summary>`note:`、`warning:`、`tip:` 與摘要那幾行。翻不到就照英文印。</summary>
    public static string Note(string n) => TryNote(n, out var zh) ? zh : n;

    public static bool TryNote(string n, out string zh)
    {
        zh = n;
        if (n.Length > Longest || TooCostly(n)) return false;
        try
        {
            foreach (var (re, text) in Notes.Value)
                if (re.Match(n) is { Success: true } m)
                {
                    zh = m.Result(text);
                    return true;
                }
        }
        catch (RegexMatchTimeoutException)
        {
            // 逾時 = 翻不到，照英文印（2026-12-25 資安掃描 F15：以前這個例外沒人接，整支 CLI 當掉、退出碼不在 0–3）
            GaveUpOnce();
            zh = n;
        }
        return false;
    }

    /// <summary>
    /// 這條執行緒上已經逾時幾次。到了 <see cref="MaxTimeouts"/> 就不再翻**長的**句子（照英文印）：
    /// 片段樣式有八十幾條、各有一秒，一份報告裡每一筆都塞了會逾時的鍵名的話，逐筆各等上一分鐘也是卡住
    /// （F15 的建議：整次執行的翻譯時間要有上限）。短句（不可能逾時的那種）照翻，所以正常的報告不受影響。
    /// </summary>
    /// <remarks>
    /// ⚠ 記在執行緒上、不記在整個行程：CLI 印報告是一條執行緒從頭印到尾，效果一樣；
    ///   而測試是好幾個類別同時跑的，整個行程共用一個計數的話，逾時那條測試會讓旁邊的中文測試開始印英文。
    /// </remarks>
    [ThreadStatic] private static int _timeouts;

    internal const int MaxTimeouts = 3;

    /// <summary>放棄之後，多長的句子就不翻。正常的訊息遠短於這個長度。</summary>
    internal const int LongAfterGivingUp = 300;

    private static void GaveUpOnce() => _timeouts++;

    /// <summary>測試用：把這條執行緒的逾時次數歸零。</summary>
    internal static void ForgetTimeouts() => _timeouts = 0;

    /// <summary>測試用：這條執行緒上逾時過幾次。</summary>
    internal static int TimeoutsSoFar => _timeouts;

    private static bool TooCostly(string s) => s.Length > LongAfterGivingUp && _timeouts >= MaxTimeouts;

    /// <summary>
    /// 一筆 finding 的訊息。片段照順序一段一段換 —— **一段都沒換到就算翻不到**，
    /// 照英文印（不要交出一句半中半英的話）。
    /// </summary>
    public static string Message(string m) => TryMessage(m, out var zh) ? zh : m;

    public static bool TryMessage(string m, out string zh)
    {
        zh = m;
        if (m.Length > Longest || TooCostly(m)) return false;
        var text = m;
        var hit = false;
        try
        {
            foreach (var (re, piece) in Fragments.Value)
                if (re.IsMatch(text))
                {
                    text = re.Replace(text, piece);
                    hit = true;
                }
        }
        catch (RegexMatchTimeoutException)
        {
            // 逾時 = 翻不到，整句照英文印 —— 不要交出換到一半的句子（同上，F15）
            GaveUpOnce();
            return false;
        }
        if (!hit) return false;
        zh = text;
        return true;
    }

    /// <summary>
    /// 把「英文模板裡的 `@`」換成擷取群組。`whole` 為真時整行要對得上（note 只有一種寫法），
    /// 為假時當片段比對（訊息是組出來的）。
    /// </summary>
    private static (Regex Re, string Zh)[] Build((string En, string Zh)[] table, bool whole)
    {
        var made = new (Regex, string)[table.Length];
        for (var i = 0; i < table.Length; i++)
        {
            var (en, zh) = table[i];
            var holes = en.Count(c => c == Hole);
            if (holes != zh.Count(c => c == Hole))
                throw new InvalidOperationException(
                    $"the English and Chinese text do not have the same number of '{Hole}' holes: {en}");

            var pattern = string.Join("(.+?)", en.Split(Hole).Select(Regex.Escape));
            // ⚠ 用 \A…\z 而不是 ^…$：`$` 在結尾的換行之前也成立，而 Markdown 那些句子本身帶 \n，
            //   拿 `$` 比會讓「同一句但多一個換行」也算對上，然後把那個換行吃掉。
            // Singleline 讓 `.` 也吃換行（同上，Markdown 的句子跨行）。
            var options = RegexOptions.CultureInvariant;
            if (whole)
            {
                pattern = @"\A" + pattern + @"\z";
                options |= RegexOptions.Singleline;
            }
            // ⚠ **不要加 `RegexOptions.NonBacktracking`。** 它在這種樣式下
            //   （整段都是跳脫過的字面值 + `(.+?)`）會回報 `Success == true` 而**擷取群組是空的**
            //   —— 2026-12-10 實測，貪婪、惰性、有無 Singleline 都一樣。
            //   那個失敗不會丟例外，只會讓每個數字從中文訊息裡消失（`**有  本字典讀不到**`），
            //   所以靠的是 `Timeout`。
            // ⚠ 2026-12-25 資安掃描 F15 更正：以前這裡寫「這裡的樣式不可能災難性回溯」，**那是錯的**。
            //   片段樣式沒有錨點、最多三個 `(.+?)`，回溯量大約是「分隔字串出現的次數」相乘再乘上長度 ——
            //   鍵名裡塞幾百個 `'` 與幾十個分隔句就碰得到逾時。逾時由 TryNote／TryMessage 接住、當成翻不到。
            made[i] = (new Regex(pattern, options, Timeout),
                       string.Join("", zh.Split(Hole).Select((p, k) => k == 0 ? p : "${" + k + "}" + p)));
        }
        return made;
    }

    private const char Hole = '@';

    /// <summary>比對一條樣式的上限。掃描來的鍵名可以很長，而翻譯失敗絕不能變成當掉。</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
}
