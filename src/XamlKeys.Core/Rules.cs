namespace XamlKeys.Core;

/// <summary>
/// <c>--only</c> 之後的那一項四件套對齊：<c>--rules</c>（0.5）印的規則目錄。
/// 四支都要能一行問出「你到底在檢查什麼」。
///
/// 做成旗標而不是子指令，是因為裸的 <c>rules</c> 關鍵字會跟專案裡同名的資料夾撞
/// （第一個位置參數是掃描根），另外三支同一個理由。
///
/// ⚠ 三個真相源都已經在別的地方了，這裡只能**引用**，不能抄：
///   <see cref="Report.RuleId"/>（SARIF 與 MSBuild 的代號）、
///   <see cref="Finding.KindSlug"/>（JSON、baseline 鍵、CI 腳本在 match 的名字）、
///   <see cref="Config.DefaultSeverity"/>（預設判定）。
///   抄一份就會在某一次改名之後靜靜地跟報告對不上。<c>RulesTests</c> 釘著這件事。
///
/// ⚠ 目錄是**雙語**的（0.5 只有英文，那個缺口 2026-12-10 補掉了），而它**不走 <see cref="Zh"/>
///   的樣式表** —— 刻意跟報告不一樣，照 XamlA11y 的 `rules` 那個形狀：英文與中文並排寫在
///   同一個 <c>Lang.T</c> 呼叫裡。
///   理由是那張表存在的前提在這裡不成立：報告裡大半的句子**只在某個計數器非零時才印**，
///   所以要掃原始碼才問得到它們；而目錄**每一次都整份印出來**，一跑就全看得到。
///   並排寫換到的是：加一行英文時中文的位置就在眼前（漂不開），而且兩種語言各自折行 ——
///   中文是雙寬字，跟英文同一個折點的話每一行都是半句話。
///   ⚠ 對齊的那幾欄（代號、slug、判定、框架名）**刻意不翻**：那是識別字，而且翻了欄就歪了。
///   <c>ChineseTests.The_rule_catalogue_is_translated_line_by_line</c> 釘住「兩種語言長得一樣的
///   行只能是那幾欄」—— 加一行英文而忘了中文，那一行會在兩邊一模一樣，於是紅。
/// </summary>
public static class Rules
{
    /// <summary>
    /// 一行的「這會怎樣」。比 SARIF 的 shortDescription 多講後果 —— 使用者要決定
    /// 「這條要不要擋 CI」，而那個決定取決於後果，不取決於定義。
    /// 長篇的理由與實查證據在 README 與 enum 的 XML 註解裡（故意不抄：兩份會漂）。
    /// </summary>
    public static string Consequence(FindingKind k, Lang lang) => k switch
    {
        FindingKind.DanglingStatic => lang.T(
            "the app throws XamlParseException at load; the compiler does not catch it",
            "App 一載入就丟 XamlParseException；編譯器不會擋"),
        FindingKind.DuplicateKey => lang.T(
            "illegal XAML: a dictionary in its own file throws at load; inline, the compiler stops it (MC3020)",
            "不合法的 XAML：獨立的字典檔一載入就丟例外；寫在同一個檔裡的話編譯器會擋（MC3020）"),
        FindingKind.DanglingDynamic => lang.T(
            "no throw: the property falls back to its default, so the screen is wrong but running",
            "不丟例外：那個屬性退回自己的預設值，所以畫面是錯的、但 App 跑得起來"),
        FindingKind.OutOfScope => lang.T(
            "may throw at runtime, but the scope here is a static approximation, so it may be ours to miss",
            "執行期可能會丟例外，但這裡的作用域是靜態近似的，所以也可能是這支工具看漏了"),
        FindingKind.Shadowed => lang.T(
            "merge order silently wins: the screen uses a definition other than the one you are reading",
            "合併順序靜靜地贏了：畫面上生效的不是你正在讀的那一份定義"),
        FindingKind.ShadowedIdentical => lang.T(
            "correct but redundant: every copy says the same thing",
            "正確但多餘：每一份複本講的都是同一件事"),
        FindingKind.Unused => lang.T(
            "dead weight, and a name nobody will notice going wrong",
            "沒有人在用，而且它哪天壞掉不會有人發現"),
        FindingKind.OrphanDictionary => lang.T(
            "a whole file that never loads: nothing in it takes effect",
            "一整個檔從來沒被載入：裡面的東西一個都不生效"),
        FindingKind.External => lang.T(
            "NOT a problem: the key may come from a dictionary this tool could not read",
            "「不是」問題：那個鍵可能來自這支工具讀不到的字典"),
        _ => "",
    };

    /// <summary>
    /// 這條有沒有「工具可能看漏」的成分。使用者要分得開「你寫錯了」與「我看不到」——
    /// 憲法第 2 條。⚠ 標了這個不代表可以忽略，代表**在怪自己之前先看一下工具的視野**。
    /// </summary>
    public static bool MayBeOurBlindSpot(FindingKind k) => k is
        FindingKind.OutOfScope or FindingKind.External or FindingKind.Unused;

    /// <summary>
    /// ⚠ 一段散文寫成**一個** <c>Lang.T</c>，裡面用 <c>\n</c> 自己斷行 —— 中文是雙寬字，
    /// 折點跟英文不一樣，一行一個 <c>T</c> 的話每一行都是半句話，翻出來會散掉
    /// （XamlContrast 的覆蓋率提示踩過同一件事）。
    /// ⚠ 用 <c>"\n"</c> 跳脫，**不要用 raw string literal**：這個 repo 的 `.gitattributes` 釘了 LF，
    /// 但工作區照樣可能是 CRLF，raw string 的內容會因此在本機與 CI 上不一樣（PolyMigrate 踩過）。
    /// </summary>
    public static void Print(TextWriter o, Config cfg, Lang lang)
    {
        void Para(string text, string indent = "  ")
        {
            foreach (var line in text.Split('\n')) o.WriteLine(line.Length == 0 ? "" : indent + line);
        }
        void Head(string title) { o.WriteLine(); o.WriteLine($"── {title} ──"); }

        Para(lang.T(
            "xamlkeys follows every x:Key from where it is defined to where it is used, through\n"
            + "merged dictionaries and the C# that loads them, and reports what does not line up.\n"
            + "It never starts your app: https://github.com/HSU-YU-MING/cornhsu-xamlkeys",
            "xamlkeys 把每一個 x:Key 從定義它的地方追到用它的地方，穿過合併字典與載入它們的 C#，\n"
            + "然後報出對不起來的那些。它不會啟動你的 App：\n"
            + "https://github.com/HSU-YU-MING/cornhsu-xamlkeys"), indent: "");

        Head(lang.T("what it reports", "它會報什麼"));
        Para(lang.T(
            "(?) marks a kind where the tool itself may be the one not seeing enough.",
            "(?) 標的是「可能是這支工具自己看得不夠」的那幾種。"));
        o.WriteLine();
        foreach (FindingKind k in Enum.GetValues<FindingKind>())
        {
            var dflt = Config.DefaultSeverity(k);
            var now = cfg.SeverityFor(k);
            // ⚠ 設定檔改過判定就要兩個都印。只印生效的那個，使用者會以為 unused 本來就不擋；
            //   只印預設的那個更糟 —— 目錄會跟這次實際的 gate 不一樣
            // ⚠ 這一列一個字都不翻（含 "default"）：代號、slug、判定都是識別字，JSON／SARIF／
            //   baseline 鍵與 CI 腳本 match 的是它們，而且中文是雙寬字、翻了欄就歪了
            var sev = now == dflt ? Finding.SeveritySlug(now) : $"{Finding.SeveritySlug(now)} (default {Finding.SeveritySlug(dflt)})";
            // ⚠ 不要補到固定寬度再接空字串：行尾會留一片空白，而 OutputContractTests
            //   這類逐行比對的測試看不出來，貼進 issue 的人卻會帶著它
            var blind = MayBeOurBlindSpot(k) ? "  (?)" : "";
            o.WriteLine($"  {Report.RuleId(k)}  {Finding.KindSlug(k),-19} {sev}{blind}");
            o.WriteLine($"        {Consequence(k, lang)}");
        }

        Head(lang.T("the trust gate", "可信度那道門"));
        Para(lang.T(
            $"At least {cfg.MinCoverage:0.#}% of merged dictionary edges must resolve, and at least\n"
            + $"{cfg.MinCoverage:0.#}% of the XAML files must parse, or the run exits 3.\n"
            + "A pass over a project the tool did not understand is not a pass: unreadable\n"
            + "dictionaries turn real dangling references into 'external', which reports nothing.\n"
            + "--min-coverage 0 opts out. Three loosening paths are always counted in the summary\n"
            + "(keys named near dynamic lookups, keys matching a composed pattern, keys named in code):\n"
            + "each one is a reason a key counts as used without this tool having seen a real lookup.",
            $"合併字典的邊至少要解得開 {cfg.MinCoverage:0.#}%、XAML 檔至少要有 {cfg.MinCoverage:0.#}% 讀得進來，\n"
            + "否則這一跑 exit 3。\n"
            + "在一個工具沒看懂的專案上「通過」不算通過：讀不到的字典會把真正的死引用變成\n"
            + "external，而那一類什麼都不報。--min-coverage 0 可以關掉這道門。\n"
            + "摘要裡一律會數三條放寬的路（鍵名出現在動態查找附近、鍵名對上組合出來的樣式、\n"
            + "鍵名出現在程式碼裡）：每一條都是「這個鍵算有人用，而這支工具沒看到真的查找」。"));

        Head(lang.T("frameworks", "框架"));
        // ⚠ 框架名與下面那張小表的左欄不翻：那是識別字。左欄補到 19 欄寬，右欄才對得齊 ——
        //   「WPF、Avalonia」用全角頓號剛好也是 13 欄，所以兩種語言同一個補法
        Para(lang.T(
            "reads   WPF, WinUI/UWP, Avalonia, Xamarin.Forms, .NET MAUI\n"
            + "Both .xaml and .axaml are scanned.",
            "讀取    WPF、WinUI/UWP、Avalonia、Xamarin.Forms、.NET MAUI\n"
            + ".xaml 與 .axaml 都會掃。"));
        o.WriteLine();
        Para(lang.T(
            "It is the only tool in the set that reads Xamarin.Forms (the other three read more\n"
            + "than WPF too, each with its own gaps). It can, because a resource key is resolved by\n"
            + "rules this tool can read out of the XAML itself. Where those rules differ, it follows\n"
            + "the dialect of the dictionary it is looking at, not of the run — one tree can mix them:",
            "四件套裡只有這一支連 Xamarin.Forms 都讀（另外三支也讀得比 WPF 多，各有各的缺口）。\n"
            + "讀得到，是因為資源鍵怎麼解析，規則就寫在 XAML 本身，這支工具讀得出來。規則有差別的\n"
            + "地方，它照「正在讀的那本字典」的方言走，不是照整跑的方言 —— 同一棵樹裡可以混著用："));
        Para(lang.T(
            "WPF, Avalonia      a merged key resolves to the LAST dictionary merged\n"
            + "MAUI               the LAST one too — checked against the framework's own\n"
            + "                   source, not assumed from the family resemblance\n"
            + "WinUI/UWP          resolves in the INVERSE of declaration order\n"
            + "Xamarin.Forms      its device styles are keys the framework defines, so a\n"
            + "                   reference to one is not dangling",
            "WPF、Avalonia      合併進來的鍵，解析到「最後」合併的那一本\n"
            + "MAUI               也是最後那一本 —— 對著框架自己的原始碼查過的，\n"
            + "                   不是看它長得像 WPF 就當成一樣\n"
            + "WinUI/UWP          照宣告順序的「反序」解析\n"
            + "Xamarin.Forms      它的 device style 是框架自己定義的鍵，所以引用它\n"
            + "                   不算死引用"), indent: "    ");
        o.WriteLine();
        Para(lang.T(
            ".NET MAUI's merged order was checked against the framework's own source (dotnet/maui,\n"
            + "at the commit this tool's corpus pins): merged dictionaries are walked BACKWARDS, so\n"
            + "the last one merged wins — WPF's rule — and a dictionary's own keys are checked before\n"
            + "anything it merges. What is still not modelled is not MAUI-specific: a dictionary\n"
            + "carrying BOTH a Source and its own MergedDictionaries. MAUI ranks that Source above\n"
            + "every merged dictionary; this tool ranks it below them. No project in the corpus\n"
            + "writes that shape (0 of 3,666 MAUI XAML files), so no rule claims it either way.",
            ".NET MAUI 的合併順序對著框架自己的原始碼查過了（dotnet/maui，語料釘的那個 commit）：\n"
            + "合併字典是「反向」走的，所以最後合併的那一本贏 —— 跟 WPF 同一條；字典自己的鍵也\n"
            + "排在它合併進來的任何一本前面。還沒模型化的那一層「不是 MAUI 專屬的」：同一個字典\n"
            + "既寫了 Source、又有自己的 MergedDictionaries 時，MAUI 把那個 Source 排在所有合併\n"
            + "字典「之上」，這支工具把它排在「之下」。語料裡沒有任何專案這樣寫（3,666 個 MAUI\n"
            + "XAML 檔裡 0 個），所以兩邊都不下判斷。"));

        Head(lang.T("exit codes", "退出碼"));
        // 退出碼的數字與旗標名不翻：識別字
        Para(lang.T(
            "0 pass   1 findings at or above --fail-on   2 usage, config or input error\n"
            + "3 result not trustworthy: nothing found, or below --min-coverage (too many merged\n"
            + "  dictionaries unreadable, or too many XAML files that fail to parse)",
            "0 通過   1 有達到 --fail-on 的發現   2 用法、設定或輸入檔錯誤\n"
            + "3 結果不能信：什麼都沒掃到，或低於 --min-coverage（讀不到的合併字典太多、\n"
            + "  或解析失敗的 XAML 檔太多）"));
        o.WriteLine();
        Para(lang.T(
            "Suppress one finding with a comment right before the line (the reason is required):",
            "要壓掉某一筆，在那一行前面加一行註解（理由是必填的）："), indent: "");
        // 註解的語法不翻（照抄的那一段），理由的示範照語言寫 —— 讀中文的人會寫中文的理由
        o.WriteLine(lang.T(
            "  <!-- xamlkeys-ignore: BrandBlue is read by the plugin host -->",
            "  <!-- xamlkeys-ignore: BrandBlue 是外掛主程式在讀的 -->"));
        Para(lang.T(
            "With --msbuild the ids above go to the Visual Studio Error List: error when the gate\n"
            + "stops them, warning when it does not, and one more error, XK0100, when the result is\n"
            + "not trustworthy (exit 3).",
            "加 --msbuild 的話，上面那些代號會進 Visual Studio 的錯誤清單：gate 擋的是 error、\n"
            + "不擋的是 warning；結果不能信（exit 3）時再多一筆 error XK0100。"), indent: "");
    }
}
