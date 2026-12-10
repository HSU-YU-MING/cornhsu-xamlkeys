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
/// ⚠ 目錄是**英文**的。這個 repo 的中文是「比對印出來的英文再翻」（<see cref="Zh"/> 的
///   `NoteText`），不是每條規則存一份中文 —— 把目錄接進去會讓 `ChineseTests` 要求
///   一份這裡還沒寫的翻譯。所以 <c>--lang zh-Hant</c> 會照印英文並講一句，不是默默給英文。
///   這是刻意的缺口，記在 CHANGELOG 裡（XamlA11y 的 `rules` 是雙語的）。
/// </summary>
public static class Rules
{
    /// <summary>
    /// 一行的「這會怎樣」。比 SARIF 的 shortDescription 多講後果 —— 使用者要決定
    /// 「這條要不要擋 CI」，而那個決定取決於後果，不取決於定義。
    /// 長篇的理由與實查證據在 README 與 enum 的 XML 註解裡（故意不抄：兩份會漂）。
    /// </summary>
    public static string Consequence(FindingKind k) => k switch
    {
        FindingKind.DanglingStatic =>
            "the app throws at load: WPF raises ResourceReferenceKeyNotFoundException",
        FindingKind.DuplicateKey =>
            "illegal XAML: the parser throws when the dictionary loads. The compiler does not catch it",
        FindingKind.DanglingDynamic =>
            "no throw: the property falls back to its default, so the screen is wrong but running",
        FindingKind.OutOfScope =>
            "may throw at runtime, but the scope here is a static approximation, so it may be ours to miss",
        FindingKind.Shadowed =>
            "merge order silently wins: the screen uses a definition other than the one you are reading",
        FindingKind.ShadowedIdentical =>
            "correct but redundant: every copy says the same thing",
        FindingKind.Unused =>
            "dead weight, and a name nobody will notice going wrong",
        FindingKind.OrphanDictionary =>
            "a whole file that never loads: nothing in it takes effect",
        FindingKind.External =>
            "NOT a problem: the key may come from a dictionary this tool could not read",
        _ => "",
    };

    /// <summary>
    /// 這條有沒有「工具可能看漏」的成分。使用者要分得開「你寫錯了」與「我看不到」——
    /// 憲法第 2 條。⚠ 標了這個不代表可以忽略，代表**在怪自己之前先看一下工具的視野**。
    /// </summary>
    public static bool MayBeOurBlindSpot(FindingKind k) => k is
        FindingKind.OutOfScope or FindingKind.External or FindingKind.Unused;

    public static void Print(TextWriter o, Config cfg)
    {
        o.WriteLine("xamlkeys follows every x:Key from where it is defined to where it is used, through");
        o.WriteLine("merged dictionaries and the C# that loads them, and reports what does not line up.");
        o.WriteLine("It never starts your app: https://github.com/HSU-YU-MING/cornhsu-xamlkeys");
        o.WriteLine();

        o.WriteLine("── what it reports ──");
        o.WriteLine("  (?) marks a kind where the tool itself may be the one not seeing enough.");
        o.WriteLine();
        foreach (FindingKind k in Enum.GetValues<FindingKind>())
        {
            var dflt = Config.DefaultSeverity(k);
            var now = cfg.SeverityFor(k);
            // ⚠ 設定檔改過判定就要兩個都印。只印生效的那個，使用者會以為 unused 本來就不擋；
            //   只印預設的那個更糟 —— 目錄會跟這次實際的 gate 不一樣
            var sev = now == dflt ? Finding.SeveritySlug(now) : $"{Finding.SeveritySlug(now)} (default {Finding.SeveritySlug(dflt)})";
            // ⚠ 不要補到固定寬度再接空字串：行尾會留一片空白，而 OutputContractTests
            //   這類逐行比對的測試看不出來，貼進 issue 的人卻會帶著它
            var blind = MayBeOurBlindSpot(k) ? "  (?)" : "";
            o.WriteLine($"  {Report.RuleId(k)}  {Finding.KindSlug(k),-19} {sev}{blind}");
            o.WriteLine($"        {Consequence(k)}");
        }
        o.WriteLine();

        o.WriteLine("── the trust gate ──");
        o.WriteLine($"  At least {cfg.MinCoverage:0.#}% of merged dictionary edges must resolve, or the run exits 3.");
        o.WriteLine("  A pass over a project the tool did not understand is not a pass: unreadable");
        o.WriteLine("  dictionaries turn real dangling references into 'external', which reports nothing.");
        o.WriteLine("  --min-coverage 0 opts out. Three loosening paths are always counted in the summary");
        o.WriteLine("  (keys named near dynamic lookups, keys matching a composed pattern, keys named in code):");
        o.WriteLine("  each one is a reason a key counts as used without this tool having seen a real lookup.");
        o.WriteLine();

        o.WriteLine("── frameworks ──");
        o.WriteLine("  reads   WPF, WinUI/UWP, Avalonia, Xamarin.Forms");
        o.WriteLine("  Both .xaml and .axaml are scanned.");
        o.WriteLine();
        o.WriteLine("  This is the one tool in the set that reads more than WPF, and the reason is that a");
        o.WriteLine("  resource key is resolved by rules this tool can read out of the XAML itself. Where");
        o.WriteLine("  those rules differ, it follows the dialect of the dictionary it is looking at, not of");
        o.WriteLine("  the run — one tree can mix them:");
        o.WriteLine("    WPF, Avalonia      a merged key resolves to the LAST dictionary merged");
        o.WriteLine("    WinUI/UWP          resolves in the INVERSE of declaration order");
        o.WriteLine("    Xamarin.Forms      its device styles are keys the framework defines, so a");
        o.WriteLine("                       reference to one is not dangling");
        o.WriteLine();
        o.WriteLine("  .NET MAUI's own namespace is recognised, so its files are read rather than skipped,");
        o.WriteLine("  but its resolution order has not been checked against the framework — it is treated as");
        o.WriteLine("  WPF's. Claiming a framework without checking it is worse than not supporting it, so");
        o.WriteLine("  this is said here rather than in a support table.");
        o.WriteLine();
        o.WriteLine("── exit codes ──");
        o.WriteLine("  0 pass   1 findings at or above --fail-on   2 usage, config or input error");
        o.WriteLine("  3 result not trustworthy (coverage below --min-coverage)");
        o.WriteLine();
        o.WriteLine("Suppress one finding with a comment right before the line (the reason is required):");
        o.WriteLine("  <!-- xamlkeys-ignore: BrandBlue is read by the plugin host -->");
        o.WriteLine("With --msbuild the ids above go to the Visual Studio Error List.");
    }
}
