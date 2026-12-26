using System.Reflection;
using XamlKeys.Core;

// XamlKeys CLI —— XAML 資源鍵的靜態作用域稽核，退出碼給 CI 當守門員。
//
// 退出碼契約（1.0 凍結；判定順序見 DecideExit）：
//   0 通過
//   1 找到違規（達到 gate 的 finding）
//   2 用法、設定或輸入檔錯誤
//   3 結果不可信 —— 掃到 0 個鍵、或合併字典的解析率低於下限
//     （「工具沒看到」與「看到了有問題」在 CI 上的處置不同：前者要修設定，
//      後者要修程式碼。比照 Parity 與 XamlContrast 的 exit 3）

string? root = null;
string? jsonPath = null;
string? sarifPath = null;
string? htmlPath = null;
string? mdPath = null;
Lang lang = Lang.En;
string? configPath = null;
string? baselinePath = null;
string? writeBaselinePath = null;
string? failOnFlag = null;
string? dialectFlag = null;
double? minCoverage = null;
var msbuild = false;
var showInfo = false;
var listStale = false;
var includeTests = false;
var excludes = new List<string>();
var onlys = new List<string>();
// --rules（0.5，四件套對齊）：印規則目錄就走，不掃任何東西
var rules = false;
var screens = new List<string>();
string? fingerprintPath = null;
string? expectationsPath = null;

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--show-info": showInfo = true; break;
        case "--msbuild": msbuild = true; break;
        case "--stale": listStale = true; break;
        case "--include-tests": includeTests = true; break;

        case "--json":
            if (Value(args, ref i, "--json") is not { } jp) return 2;
            jsonPath = jp; break;

        case "--sarif":
            if (Value(args, ref i, "--sarif") is not { } sp) return 2;
            sarifPath = sp; break;

        case "--html":
            if (Value(args, ref i, "--html") is not { } hp) return 2;
            htmlPath = hp; break;

        case "--md":
            if (Value(args, ref i, "--md") is not { } mdp) return 2;
            mdPath = mdp; break;

        case "--lang":
            if (Value(args, ref i, "--lang") is not { } langId) return 2;
            // 認不得的 id 是用法錯誤，不是默默退回英文 —— 那會讓使用者以為翻譯沒做。
            if (Lang.ById(langId) is not { } picked)
            {
                Console.Error.WriteLine($"--lang must be one of: {Lang.Ids}");
                return 2;
            }
            lang = picked; break;

        case "--config":
            if (Value(args, ref i, "--config") is not { } cp) return 2;
            configPath = cp; break;

        case "--baseline":
            if (Value(args, ref i, "--baseline") is not { } bp) return 2;
            baselinePath = bp; break;

        case "--write-baseline":
            if (Value(args, ref i, "--write-baseline") is not { } wp) return 2;
            writeBaselinePath = wp; break;

        case "--screen":
            if (Value(args, ref i, "--screen") is not { } scr) return 2;
            screens.Add(scr); break;

        case "--expect-fingerprint":
            if (Value(args, ref i, "--expect-fingerprint") is not { } efp) return 2;
            fingerprintPath = efp; break;

        case "--expectations":
            if (Value(args, ref i, "--expectations") is not { } exp) return 2;
            expectationsPath = exp; break;

        case "--exclude":
            if (Value(args, ref i, "--exclude") is not { } ex) return 2;
            // ⚠ 比對是「路徑含有這段」：空字串含在每一個路徑裡（整個專案被排除），空白含在每一個帶空格的路徑裡
            //   —— 一個看不見的值把稽核範圍縮掉。四件套一致：exit 2（2026-12-24 稽核）。
            if (string.IsNullOrWhiteSpace(ex))
            {
                Console.Error.WriteLine("--exclude takes a non-empty path fragment (an empty one would match every path)");
                return 2;
            }
            excludes.Add(ex); break;

        // --rules（四件套對齊）：印規則目錄就走。刻意是旗標不是子指令 ——
        // 裸的 rules 關鍵字會跟同名資料夾撞（第一個位置參數是掃描根）
        case "--rules":
            rules = true; break;

        // --only（四件套對齊）：全專案照舊分析，只報這些檔。可重複。
        // 刻意不做成 config 欄位：「這次只看哪裡」是當下的意圖，寫進設定檔會變成
        // 一個長期生效、而且在報告裡看不出來的縮水
        case "--only":
            if (Value(args, ref i, "--only") is not { } on) return 2;
            onlys.Add(on); break;

        case "--fail-on":
            if (i + 1 >= args.Length || args[i + 1] is not ("warn" or "fail"))
            { Console.Error.WriteLine("--fail-on takes 'warn' or 'fail'"); return 2; }
            failOnFlag = args[++i]; break;

        case "--dialect":
            if (i + 1 >= args.Length || args[i + 1] is not ("wpf" or "winui"))
            { Console.Error.WriteLine("--dialect takes 'wpf' or 'winui'"); return 2; }
            dialectFlag = args[++i]; break;

        case "--min-coverage":
            if (i + 1 >= args.Length ||
                !double.TryParse(args[i + 1], System.Globalization.NumberStyles.Float,
                                 System.Globalization.CultureInfo.InvariantCulture, out var mc) ||
                // ⚠ NaN 對任何比較都是 false：範圍檢查擋不住它，之後「覆蓋率 < NaN」
                //   也永遠不成立 → 下限靜默失效。IsFinite 一併擋掉 Infinity。
                !double.IsFinite(mc) || mc is < 0 or > 100)
            { Console.Error.WriteLine("--min-coverage takes a number between 0 and 100"); return 2; }
            minCoverage = mc; i++; break;

        // 旗標到此為止：之後的字一律是位置參數。
        // ⚠ 沒有這個出口的話，一個叫 --version 的目錄會被當成旗標（印版本、exit 0，什麼都沒稽核）。
        case "--":
            for (i++; i < args.Length; i++)
            {
                if (root is null) { root = args[i]; continue; }
                Console.Error.WriteLine($"unknown argument: {args[i]}");
                return 2;
            }
            break;

        case "-h" or "--help":
            PrintUsage(Console.Out);
            return 0;

        case "--version":
            Console.WriteLine(ToolVersion());
            return 0;

        default:
            if (args[i].StartsWith('-'))
            {
                Console.Error.WriteLine($"unknown option: {args[i]}");
                PrintUsage(Console.Error);
                return 2;
            }
            if (root is not null)
            {
                Console.Error.WriteLine($"unknown argument: {args[i]} (only one root path is accepted)");
                return 2;
            }
            root = args[i];
            break;
    }
}

// ⚠ 中文要印得出來得自己把輸出編碼設成 UTF-8。Windows 的主控台預設是 OEM 字碼頁
//   （GitHub 的 runner 是 437），中文整片變成 `?` —— **翻譯沒掉，是印的時候掉的**，
//   而且看起來像翻譯壞了。2026-12-10 實測：`chcp 437` 之後 `--lang zh-Hant` 一個中文字都印不出來。
//   只在真的挑了非英文時才動，英文那條路的輸出一個位元都不變（示範輸出的把關腳本凍著它）。
//   ⚠ 英文報告裡的 `—`、`→` 在那種主控台上照舊會變成 `?` —— 那是 0.1 就在的事，不要夾帶在這裡修。
//   設不起來（輸出被導向、控制代碼關了）就吞掉：印得醜不能讓稽核失敗。
//   XamlContrast 同一條（它的 Program.cs 也有這一段）；XamlFit 與 XamlA11y 是無條件設。
if (lang != Lang.En)
{
    try { Console.OutputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false); }
    catch (Exception) { /* 印得醜，但不改退出碼 */ }
}

// --rules：什麼都不掃，印完就走。放在「要掃描根」之前 —— 會打這個的人就是還不知道
// 要掃什麼，叫他先給一個路徑才能看規則表很沒道理。
// ⚠ 判定會被設定檔覆寫，所以指了 --config 就照那份印（並同時印出預設值），
//   不然目錄會跟這次實際的 gate 不一樣。
if (rules)
{
    // ⚠ 只收 --config 與 --lang（四件套定的）。其他每一個稽核旗標都要在這張表上 ——
    //   2026-12-24 稽核前漏了下面第二段那七個：`--rules --min-coverage 50` 是 exit 0、照印「At least 80%」，
    //   目錄就跟同一組旗標實際跑出來的 gate 不一樣。加新旗標時記得也加進來
    //   （RulesTests.It_rejects_every_analysis_flag_rather_than_ignoring_it）。
    var other = new (bool Given, string Name)[]
    {
        (root is not null, "a path to scan"), (jsonPath is not null, "--json"), (sarifPath is not null, "--sarif"),
        (htmlPath is not null, "--html"), (mdPath is not null, "--md"), (baselinePath is not null, "--baseline"),
        (writeBaselinePath is not null, "--write-baseline"), (listStale, "--stale"), (msbuild, "--msbuild"),
        (excludes.Count > 0, "--exclude"), (onlys.Count > 0, "--only"), (screens.Count > 0, "--screen"),
        (minCoverage is not null, "--min-coverage"), (failOnFlag is not null, "--fail-on"),
        (dialectFlag is not null, "--dialect"), (includeTests, "--include-tests"), (showInfo, "--show-info"),
        (fingerprintPath is not null, "--expect-fingerprint"), (expectationsPath is not null, "--expectations"),
    }.Where(x => x.Given).Select(x => x.Name).ToArray();
    if (other.Length > 0)
    {
        // 悄悄忽略更糟：打 `. --rules --json r.json` 的人會以為報告寫出來了
        Console.Error.WriteLine($"--rules prints the rule catalogue and analyses nothing -- drop {string.Join(", ", other)}");
        return 2;
    }

    // Config.Load 自己把讀不到（不存在、是資料夾）轉成 ConfigException，所以這裡只要接那一種。
    Config rulesConfig;
    try { rulesConfig = configPath is not null ? Config.Load(configPath) : new Config(); }
    catch (ConfigException ex) { Console.Error.WriteLine(Report.OneLine(ex.Message)); return 2; }

    // ⚠ ── 在 OEM 字碼頁的主控台上是亂碼（CI 的 runner 是 437）。這條路印完就 return，
    //   所以在這裡設 UTF-8 不會動到任何既有輸出的位元組；設不起來就吞掉，印得醜不改退出碼。
    try { Console.OutputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false); }
    catch (Exception) { /* 印得醜，但照舊 exit 0 */ }

    Rules.Print(Console.Out, rulesConfig, lang);
    return 0;
}

if (root is null)
{
    Console.Error.WriteLine("a path to scan is required");
    PrintUsage(Console.Error);
    return 2;
}

// ⚠ 2026-12-26 攻擊面分析 F304：掃描根自己是連結、或它上面有一段是連結，而那個連結在目前目錄或 checkout 裡面時，
//   PR 可以把 `root: src/MyApp` 換成指到 runner 上別處的連結 —— 列舉跟著走，鍵名、路徑、解析器訊息、C# 查找運算式
//   就從 checkout 外面進了註記、報告與 PR 留言。以前只在報告要寫進根底下時才查根（Action 從不那樣寫）。
//   放在 Directory.Exists 之前：那一下就會穿過連結。連結都在目前目錄與 checkout 外面的（本機掃一個連結過去的資料夾）照舊。
if (RootLinkProblem(root) is { } rootLink)
{
    Console.Error.WriteLine($"cannot scan '{Report.OneLine(root)}': {rootLink}");
    return 2;
}

if (!Directory.Exists(root))
{
    Console.Error.WriteLine($"not a directory: {root}");
    return 2;
}

// ⚠ 旗標組合不成立時要出聲。靜靜什麼都不做,使用者會以為自己檢查過了。
if (listStale && baselinePath is null)
{
    Console.Error.WriteLine("--stale lists baseline entries that no longer occur, so it needs --baseline <path>");
    return 2;
}

Config config;
var autoDiscoveredConfig = (string?)null;
try
{
    if (configPath is null && DefaultConfigIn(root) is { } found) autoDiscoveredConfig = found;

    // 指名的檔不存在或是資料夾：Config.Load 丟 ConfigException（「cannot read config …」），下面接。
    var effective = configPath ?? autoDiscoveredConfig;
    config = effective is not null ? Config.Load(effective) : new Config();
}
catch (ConfigException ex)
{
    Console.Error.WriteLine(Report.OneLine(ex.Message));
    return 2;
}

// ⚠ 「設定檔有沒有改東西」要在旗標合進來**之前**判斷。之後再看的話，使用者自己下的
//   `--exclude`、`--min-coverage` 會被算到設定檔頭上 —— 一個 `{}` 的設定檔加上 `--exclude zzz`
//   就印出「它改了設定」，而那個檔什麼都沒改（2026-12-24 稽核）。
var configFileOverrides = config.HasOverrides;

// 旗標覆寫 config
if (failOnFlag is not null) config.FailOn = failOnFlag == "warn" ? Severity.Warn : Severity.Fail;
if (minCoverage is { } m) config.MinCoverage = m;
if (dialectFlag is not null)
{
    config.Dialect = dialectFlag == "winui" ? XamlDialect.WinUi : XamlDialect.Wpf;
    config.DialectAutoDetected = false;
}
config.Exclude.AddRange(excludes);
if (includeTests) config.IncludeTests = true;

// ⚠ externalDictionaries 指到一個列舉會略過的資料夾（exclude 或 --exclude 的片段、內建排除、點開頭的資料夾、
//   測試路徑）時，那裡的字典一本都不會被掃到，合併邊永遠接不上：照舊是 external、覆蓋率不動，
//   而原因哪裡都不印 —— 兩個都寫了的設定靜靜地少了一個。所以在旗標合進來之後、分析之前拒收（exit 2，
//   跟設定檔其他錯誤同一碼）。只做字串運算，不碰檔案系統（那個值可能是被掃的 repo 寫的）。
foreach (var (asmName, dictPath) in config.ExternalDictionaries)
{
    var dictDir = Path.IsPathRooted(dictPath) ? dictPath : Path.Combine(Path.GetFullPath(root), dictPath);
    if (Analyzer.SkippedDirectoryReason(root, dictDir, config) is not { } why) continue;
    Console.Error.WriteLine(Report.OneLine(
        $"externalDictionaries path for '{asmName}' is never scanned: {why}. Its dictionaries would stay " +
        "unresolved; drop the exclusion for that folder, or point the entry at a folder that is scanned"));
    return 2;
}

// ⚠ 自動撿到的設定檔**來自被掃描的那棵樹**。在 CI 上掃一個 PR 的時候，
//   那個檔案就是 PR 的內容 —— 它可以把 severities 全部降成 info、
//   或用 usedAtRuntime 把整批鍵壓掉，把守門員靜靜關掉。
//   不禁止（本地使用者就是靠它設定），但**一定要講出來**，而且只在它真的放寬了結果時講。
//   ⚠ 列出來的要跟 Config.HasOverrides 一樣多（2026-12-26 攻擊面分析 D6）：以前只講「severities、suppressions、
//   thresholds、dialect、theme files」，而只寫了 exclude、includeTests 或 externalDictionaries 的檔也會觸發這一句 ——
//   讀的人會去找一個不存在的嚴重度設定，而真正縮掉稽核範圍的 exclude 沒被點名。
if (autoDiscoveredConfig is not null && configFileOverrides)
    Console.Error.WriteLine(
        $"note: using '{Report.OneLine(autoDiscoveredConfig)}' found in the scanned tree; it changes severities, " +
        $"suppressions, thresholds, which files are scanned (exclude, includeTests), externalDictionaries, the dialect " +
        $"or theme files. Pass --config explicitly to control which file is used.");

// ── 畫面查找紀錄的入口 ────────────────────────────────────────────────────
// ⚠ 放在這裡（設定讀完、靜態掃描之前）是刻意的：它要用同一份設定，但不跑靜態報告。
//   一次執行只做一種稽核 —— 兩種結果共用一個退出碼的話，使用者看不出擋版的是哪一邊。
if (screens.Count > 0 || fingerprintPath is not null || expectationsPath is not null)
{
    if (screens.Count == 0)
    {
        Console.Error.WriteLine("--expect-fingerprint and --expectations only apply to --screen <path>");
        return 2;
    }
    if (fingerprintPath is null)
    {
        // ⚠ 指紋不是選填。沒有它就說不出「數字變了是因為工具改了，還是因為 App 改了」。
        Console.Error.WriteLine("--screen needs --expect-fingerprint <path> (the fingerprint is what makes the numbers comparable)");
        return 2;
    }
    if (expectationsPath is null)
    {
        // ⚠ 情境清單不是選填。沒有它，匯出端少交一個控制項就是這支什麼都沒看到 -> 0 筆違規、exit 0。
        //   必要控制項必須由版本控制裡的清單指定，不是由被稽核的資料自己指定。
        Console.Error.WriteLine("--screen needs --expectations <path> (the version-controlled list says which controls must be there)");
        return 2;
    }

    // 同一個檔案給兩次會讓計數變兩倍，而且看起來像「兩個主題都量過了」。
    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var s in screens)
    {
        if (seen.Add(Path.GetFullPath(s))) continue;
        Console.Error.WriteLine($"--screen was given the same file twice: {Report.OneLine(s)}");
        return 2;
    }

    // 凍結面的報告旗標配不上這個入口的結果（理由寫在 Recorded.cs）—— 悄悄忽略更糟。
    foreach (var (flag, given) in new (string, bool)[]
             {
                 ("--json", jsonPath is not null), ("--sarif", sarifPath is not null),
                 ("--html", htmlPath is not null), ("--md", mdPath is not null),
                 ("--baseline", baselinePath is not null), ("--write-baseline", writeBaselinePath is not null),
                 ("--stale", listStale), ("--msbuild", msbuild),
                 ("--only", onlys.Count > 0),   // 畫面紀錄沒有 XAML 路徑可篩
             })
    {
        if (!given) continue;
        Console.Error.WriteLine($"{flag} is not supported with --screen (it reports recorded lookups to the console only)");
        return 2;
    }

    // ⚠ 2026-12-26 攻擊面分析 F202：情境清單本來就放在版控裡，畫面資料與指紋也可能在 checkout 裡 ——
    //   被稽核的分支可以把它們換成連結，讓這一步去開 runner 上別的檔（讀不讀得到、JSON 的第一個壞字元與
    //   scenarioFormatVersion 都會印進 log；連到 /dev/zero 會一路讀到記憶體耗盡）。
    //   規則跟報告輸出同一道（LinkContainer + IsPlainPathUnder）：連結在掃描根、目前目錄或 checkout 裡面就 exit 2；
    //   全部在那三者外面的（別處放的紀錄檔）照舊跟著走。
    foreach (var (flag, path) in screens.Select(s => ("--screen", s))
                                        .Append(("--expect-fingerprint", fingerprintPath))
                                        .Append(("--expectations", expectationsPath)))
    {
        if (InputLinkProblem(path, root) is not { } link) continue;
        Console.Error.WriteLine($"cannot read '{Report.OneLine(path)}' ({flag}): {link}");
        return 2;
    }

    return XamlKeys.Cli.Recorded.Run(root, screens, fingerprintPath, expectationsPath, config, showInfo, lang);
}

// --only 搭 --write-baseline 會寫出一份**只含那個資料夾**的 baseline，而 baseline 是進版控的檔案：
// 其他地方的已知債從此沒人記得，下一次完整掃描會把它們全部報成新的。
// 兩個方向都糟，所以直接拒收（XamlA11y 同一條規則）。
if (onlys.Count > 0 && writeBaselinePath is not null)
{
    Console.Error.WriteLine("--only cannot be combined with --write-baseline: the baseline would record only " +
                            "that part of the project, and the debt everywhere else would be forgotten");
    return 2;
}

// 輸出路徑先檢查，在分析之前：分析大專案要好一陣子，跑完才說「寫不出去」很糟。
// ⚠ 資料夾不存在是 exit 2，**不替人建**（四件套一致，XamlFit 坑 46）：路徑寫錯時安靜地生一個資料夾，
//   報告落在沒人去看的地方，比報錯更難查。0.6.0 以前這裡會 Directory.CreateDirectory。
foreach (var (flag, path) in new (string, string?)[]
         {
             ("--json", jsonPath), ("--sarif", sarifPath), ("--html", htmlPath), ("--md", mdPath),
             ("--write-baseline", writeBaselinePath),
         })
{
    if (path is null || OutputProblem(path, root) is not { } problem) continue;
    Console.Error.WriteLine($"cannot write {(flag == "--write-baseline" ? "baseline " : "")}'{Report.OneLine(path)}' ({flag}): {problem}");
    return 2;
}

// ⚠ 2026-12-26 攻擊面分析 F201：Action 要求 baseline 進版控，所以那個位置放什麼是被掃的分支決定的 ——
//   換成連結就讓這支去開 runner 上別的檔（存不存在、JSON 的第一個壞字元會印進 log）。跟報告輸出同一道檢查，
//   分析之前先擋一次（跑完才說讀不了很糟），讀之前再擋一次（分析那段時間裡可能被換掉，同 WriteAll）。
//   連結全在掃描根、目前目錄與 checkout 外面的（放在機器別處的 baseline）照舊。
if (baselinePath is not null && InputLinkProblem(baselinePath, root) is { } baselineLink)
{
    Console.Error.WriteLine($"cannot read baseline '{Report.OneLine(baselinePath)}' (--baseline): {baselineLink}");
    return 2;
}

var result = Analyzer.Run(root, config);
var version = ToolVersion();

// --only：分析完才篩。只掃那幾個檔不行 —— 字典的合併邊、鍵的定義處與引用處散在整個專案，
// 只掃一個檔會把所有鍵都判成 dangling（靜默誤報，比沒有這個旗標糟）。
if (onlys.Count > 0)
{
    result.KeepOnly(onlys, out var unmatchedOnly);
    if (unmatchedOnly.Count > 0)
    {
        // 對不到任何**有掃到的**檔是**輸入錯誤**：路徑打錯會得到 0 條 finding、exit 0 —— 一個綠燈的假通過。
        // 有掃到、只是裡面沒東西可報的檔不在這裡（KeepOnly 拿 ScannedFiles 對過；2026-12-26 攻擊面分析 F303）
        // ⚠ 訊息的字面（「matched no file」）照舊：CliContractTests 與使用者的 CI 可能認這幾個字
        Console.Error.WriteLine($"--only matched no file under {root}: " +
                                string.Join(", ", unmatchedOnly.Select(o => $"'{Report.OneLine(o)}'")));
        return 2;
    }

    // ⚠ 必要的一行：摘要的檔數、鍵數與解析率照舊是全專案的（解析率是 exit 3 那道門，
    //   分母縮到一個資料夾那道門就沒意義了），而 finding 只來自 --only 的那幾個檔。
    //   兩邊擺在一起會看起來自相矛盾，不說的話使用者會以為全部都報過了。
    Console.Error.WriteLine($"only: {string.Join(", ", onlys.Select(Report.OneLine))} " +
                            "(the whole project is still analysed; the counts and coverage below are project-wide)");
}

// ⚠ --write-baseline 要記的是「現在全部的 finding」，不是「扣掉舊 baseline 之後剩下的」。
//   `--baseline b.json --write-baseline b.json`（更新基準線最自然的打法）
//   在舊版會把那個檔清成 0 條 —— 而它是進版控的檔案。所以先把完整清單留一份。
var allFindings = result.Findings.ToList();

// baseline 在輸出之前套用：報告裡不該出現已知債
Baseline? baseline = null;
if (baselinePath is not null)
{
    if (InputLinkProblem(baselinePath, root) is { } link)
    {
        Console.Error.WriteLine($"cannot read baseline '{Report.OneLine(baselinePath)}' (--baseline): {link}");
        return 2;
    }

    if (!File.Exists(baselinePath))
    {
        Console.Error.WriteLine($"baseline not found: {baselinePath} (create it with --write-baseline)");
        return 2;
    }

    try
    {
        baseline = Baseline.Load(baselinePath);
        baseline.Apply(result);
    }
    catch (ConfigException ex)
    {
        Console.Error.WriteLine(Report.OneLine(ex.Message));
        return 2;
    }
}

// 退出碼先算好（純函式，不印東西）：Markdown 的 PASS／FAIL 要跟真的退出碼一致，不能各說各話，
// 而 JSON 報告也要帶著它 —— 以前只有 Markdown 拿得到，JSON 的消費端（語料比對）只好另外
// 寫一個 .exit 檔，那個檔在這一輪跑掛掉時會留著上一輪的值，然後比對說「沒有差異」。
// ⚠ 一定要在寫 baseline **之前**算（2026-12-24 稽核）：以前 baseline 先寫、之後才判定，
//   不可信的結果照樣被凍成 baseline —— 「工具沒看到」變成「沒有債」，之後每一筆都會被當成新的。
var exit = DecideExit(result, writeBaselinePath is not null);

// ⚠ 全部的輸出一起寫：先把每一個目標都打開（拿到寫入權），全部拿到了才寫。任何一個拿不到就一份都不寫 ——
//   以前是一份一份寫，後面的 --sarif 寫不出去時，前面的 JSON 已經記著 exitCode 1 落地了，而行程是 exit 2
//   （2026-12-24 稽核）。報告裡的退出碼跟行程的退出碼各說各話，語料比對就是假的。
//   不用「暫存檔再改名」：那樣在改名那一步失敗時，前面已經換上去的檔一樣收不回來；先拿寫入權擋得住實際會遇到的
//   幾種（唯讀、被別的程式開著、權限），而且不會在使用者的資料夾留下暫存檔。拿到之後才失敗的（磁碟滿）不在這裡擋。
var outputs = new List<(string Label, string Path, Func<string> Content)>();
if (writeBaselinePath is not null && exit != 3)
    outputs.Add(("baseline", writeBaselinePath, () => Baseline.FromFindings(allFindings).ToJson(version)));
if (jsonPath is not null) outputs.Add(("json", jsonPath, () => Report.ToJson(result, version, exit)));
if (sarifPath is not null) outputs.Add(("sarif", sarifPath, () => ReportSarif.ToSarif(result, version)));
if (htmlPath is not null) outputs.Add(("html", htmlPath, () => ReportHtml.ToHtml(result, version, lang)));
if (mdPath is not null) outputs.Add(("md", mdPath, () => ReportMarkdown.ToMarkdown(result, version, exit, lang)));
if (!WriteAll(outputs, root)) return 2;

if (writeBaselinePath is not null && exit == 3)
{
    // 理由印在最後一行（下面），這裡只講「沒寫」—— 不講的話使用者會以為 baseline 已經更新了
    Console.Error.WriteLine($"baseline not written: the result is not trustworthy, so {Report.OneLine(writeBaselinePath)} was left as it was");
}
else if (writeBaselinePath is not null)
{
    // 收緊（--baseline b --write-baseline b）時講出丟掉了幾條 —— 那才是這次動作的結果
    var dropped = baseline?.Stale(allFindings).Count() ?? 0;
    Console.WriteLine($"wrote baseline with {allFindings.Count} entr(ies) to {Report.OneLine(writeBaselinePath)}" +
                      (dropped > 0 ? $" ({dropped} entr(ies) that no longer occur were dropped)" : ""));
}

Report.WriteConsole(Console.Out, result, showInfo, lang);

// --msbuild：判定之後才印 —— 哪一筆是 error 要看 gate 與這次是不是在寫 baseline，exit 3 還要多一行（XK0100）
if (msbuild) Report.WriteMsBuild(Console.Out, result, exit, writeBaselinePath is not null);

// 棘輪只有在會「收緊」的時候才有意義。債還掉了卻沒人去縮 baseline,
// 那份清單就會一直把將來的新債一起蓋住 —— 所以即使沒下 --stale 也要提一句。
// ⚠ --only 之下不算 stale：finding 只剩那個資料夾的，於是 baseline 裡**其他地方**的每一條
//   都會看起來「不再出現」，而訊息會叫人跑 --write-baseline 收緊 —— 照做就把真實的債刪掉了。
//   這是這個旗標最危險的互動，所以寧可不講，而且講一句為什麼不講。
if (baseline is not null && onlys.Count > 0)
{
    Console.WriteLine("baseline entries outside --only are not checked for staleness this run " +
                      "(they would all look stale); run without --only before tightening the ratchet");
}
else if (baseline is not null)
{
    var stale = baseline.Stale(allFindings).ToList();

    if (listStale)
    {
        if (stale.Count > 0)
        {
            Console.WriteLine($"{stale.Count} baseline entr(ies) no longer occur -- regenerate with --write-baseline:");
            // ⚠ baseline 檔是 PR 的內容，項目可以是任何字串。GitHub Actions 會先去掉行首空白
            //   再判斷 `::` 指令，所以只縮排不夠 —— 前面要有一個固定的非空白字元。
            foreach (var s in stale) Console.WriteLine($"  - {Report.OneLine(s)}");
        }
        else Console.WriteLine("every baseline entry still occurs; nothing to tighten");
    }
    // ⚠ 這一次就在重寫 baseline 的話不提：在 QuillNest 收緊的那一次，結尾還印著
    //   「18 條過期，請用 --write-baseline 收緊」—— 而使用者剛剛就是在做這件事。
    else if (stale.Count > 0 && writeBaselinePath is null)
    {
        Console.WriteLine($"tip: {stale.Count} baseline entr(ies) no longer occur. " +
                          $"Run with --stale to list them, then --write-baseline to tighten the ratchet.");
    }
}

// 原因放在最後一行印（跟 0.2.0 一樣）：它是這一次執行的結論
if (exit == 3 && result.Untrustworthy(out var untrustworthyReason))
    Console.Error.WriteLine(lang.T("result is not trustworthy: ", "結果不能信：") +
                            lang.Message(untrustworthyReason));
return exit;

// ── 判定 ───────────────────────────────────────────────────────────────────

static int DecideExit(AnalysisResult r, bool wroteBaseline)
{
    // ⚠ 順序有意義：「不可信」排在「有違規」前面。
    //   一次重構讓所有路徑失效時，findings 會是空的 —— 綠燈放行就是謊報健康。
    if (r.Untrustworthy(out _)) return 3;

    // 剛寫完 baseline 的那一次不擋：使用者是在建立清單，不是在驗收
    if (wroteBaseline) return 0;

    var gate = r.Config.FailOn;
    var offending = r.Findings.Count(f => f.Severity >= gate && f.Severity != Severity.Info);
    return offending > 0 ? 1 : 0;
}

/// <summary>輸出路徑寫不進去的明顯原因（資料夾不存在、路徑本身是資料夾、不是合法路徑）；沒有就是 null。</summary>
static string? OutputProblem(string path, string? root)
{
    string full;
    try { full = Path.GetFullPath(path); }
    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
    { return "not a valid path"; }

    if (LinkProblem(full, root) is { } link) return link;
    if (Directory.Exists(full)) return "it is a folder, not a file";
    var dir = Path.GetDirectoryName(full);
    if (string.IsNullOrEmpty(dir) || Directory.Exists(dir)) return null;
    return File.Exists(dir)
        ? $"'{Report.OneLine(dir)}' is a file, not a folder"
        : $"the folder '{Report.OneLine(dir)}' does not exist (it is not created for you)";
}

/// <summary>
/// 全部寫，或一份都不寫：先把每一個目標打開（不截斷），全部拿到了才清空、寫入。
/// 任何一個打不開就把已經拿到的放掉、把這一次新建出來的空檔刪掉，回 false（呼叫端 exit 2）。
/// </summary>
static bool WriteAll(List<(string Label, string Path, Func<string> Content)> outputs, string? root)
{
    var opened = new List<(FileStream Stream, string Path, bool Created, Func<string> Content)>();
    try
    {
        foreach (var (label, path, content) in outputs)
        {
            var existed = File.Exists(path);
            try
            {
                // 分析跑了一陣子，那段時間裡路徑可能被換成連結：打開之前再看一次（F4，見 LinkProblem）
                if (LinkProblem(Path.GetFullPath(path), root) is { } link) throw new IOException(link);
                opened.Add((new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None),
                            path, !existed, content));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                Console.Error.WriteLine($"cannot write {(label == "baseline" ? "baseline " : "")}'{Report.OneLine(path)}': " +
                                        Report.OneLine(ex.Message));
                foreach (var o in opened)
                {
                    o.Stream.Dispose();
                    if (o.Created) TryDelete(o.Path);
                }
                opened.Clear();
                return false;
            }
        }

        foreach (var o in opened)
        {
            var bytes = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(o.Content());
            o.Stream.SetLength(0);
            o.Stream.Write(bytes);
        }
        return true;
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        // 拿到寫入權之後才失敗（磁碟滿）：照樣 exit 2，訊息講出來
        Console.Error.WriteLine($"cannot write the reports: {Report.OneLine(ex.Message)}");
        return false;
    }
    finally
    {
        foreach (var o in opened) o.Stream.Dispose();
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// 掃描根底下自動撿到的設定檔。
/// </summary>
/// <remarks>
/// ⚠ 2026-12-25 資安掃描 F31（與 F43）：這個檔是被掃的 repo 放的，PR 可以把它做成連結 —— 以前 File.Exists 與
///   ReadAllText 都跟著連結走（Windows 上指到 \\主機\分享 會送出 NTLM；解析錯誤的訊息還會帶出目標檔的片段）。
///   現在跟合併路徑走同一道檢查（<see cref="SourceResolver.IsPlainPathUnder"/>）：是連結、或根到它之間有一段是連結，
///   就 exit 2 並說明 —— 不是默默不用：設定檔可能在收緊門檻，默默跳過會讓結果變寬（憲法第 2 條）。
///   用 <c>--config</c> 指名的檔照舊（那是使用者自己的決定）。
/// </remarks>
static string? DefaultConfigIn(string root)
{
    var fullRoot = Path.GetFullPath(root);
    var p = Path.Combine(fullRoot, Config.DefaultFileName);
    if (!SourceResolver.IsPlainPathUnder(fullRoot, p))
        throw new ConfigException(
            $"'{Config.DefaultFileName}' in the scanned folder is a symbolic link or junction (or sits under one); " +
            "it is not read through links. Pass the file with --config if you mean to use it");
    return File.Exists(p) ? p : null;
}

/// <summary>報告不能經過連結寫出去的理由；沒有就是 null。<see cref="OutputProblem"/> 先問一次，開檔之前再問一次。</summary>
/// <remarks>
/// ⚠ 2026-12-25 資安掃描 F4：README 的 CI 範例把報告寫在 checkout 裡（`xamlkeys . --sarif xamlkeys.sarif`），
///   PR 可以在那個位置放一個連結，寫進去就是寫到連結指的地方 —— 截斷別的檔、或在別處生一個新檔。
/// - **在掃描根底下**：那些資料夾是被掃的 repo 放的，所以從根到檔的**每一段**都查（同一道 <see cref="SourceResolver.IsPlainPathUnder"/>：
///   由外往內、讀不到屬性就拒絕、根之後不能有冒號）。只查最後一段的話，PR 把 `reports/` 換成接合點就繞過去了。
/// - **在掃描根外面**：中間的資料夾是使用者自己指定的（macOS 的 /tmp 本身就是連結），只查最後一段，不然會誤傷。
/// </remarks>
static string? LinkProblem(string full, string? root)
{
    var (outer, where, fullRoot) = LinkContainer(full, root);
    if (outer is not null)
    {
        // ⚠ 第四輪的審查：外層是掃描根的時候（目前目錄不在 checkout 裡、也找不到 `.git`），逐段查是從根「之後」開始的，
        //   根自己（PR 可以把它換成接合點）沒人查。根的上層照舊不查。
        if (string.Equals(outer, fullRoot, PathComparison()) && IsLinkItself(fullRoot!))
            return "the scanned folder is itself a symbolic link or junction (reports are not written through links; write the report outside it)";
        return SourceResolver.IsPlainPathUnder(outer, full)
            ? null
            : where + " and goes through a symbolic link or junction, or names a ':' stream (reports are not written through links)";
    }

    return IsLinkItself(full) ? "it is a symbolic link or junction (reports are not written through links)" : null;
}

/// <summary>
/// 包含 <paramref name="full"/> 的「被掃的分支放得進東西」的容器裡最外層的那一個（掃描根、目前目錄、checkout），
/// 與給人看的說法；三者都不包含就是 null。報告輸出（<see cref="LinkProblem"/>）與操作者指名的輸入檔（<see cref="InputLinkProblem"/>）共用。
/// </summary>
static (string? Outer, string Where, string? FullRoot) LinkContainer(string full, string? root)
{
    // ⚠ 第六輪的審查：三個路徑一開始就去掉結尾的分隔符號。`xamlkeys link/` 的掃描根留著結尾的 `\` 時，
    //   下面「外層是不是掃描根」的比較與長度比較都對不上，根自己是連結那一道就被跳過了。
    string? fullRoot = null;
    if (root is not null)
    {
        try { fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { }
    }
    var cwd = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Directory.GetCurrentDirectory()));
    var checkout = fullRoot is null ? null : OutermostCheckout(fullRoot);

    // 掃描根底下、目前目錄底下（CI 的 checkout：掃 src/、報告寫在 checkout 根的 reports/）、或 checkout 底下 ——
    // 那些資料夾都是被掃的分支放的，從**包含這個路徑的最外層那一個**開始逐段查。
    // ⚠ 提交後的審查六輪：第一版只把掃描根當成不可信；第二版兩個都看了，但在掃描根底下就只從根開始查；
    //   第四輪補「根自己是連結」；第五輪補 checkout 的根（往上**最外層**有 `.git` 的那一個 —— 不取最近的：
    //   最近的那個可能是 PR 自己放的 `.git` 檔，把邊界往下拉）；第六輪：報告寫在 checkout 底下、卻不在掃描根也不在目前目錄底下
    //   （`cd /; xamlkeys /co/src --json /co/reports/r.json`）時也要查，所以 checkout 是第三個容器，不是只用來把外層往上拉。
    // 三者外面：報告照舊只查最後一段（不知道是誰放的，例如 macOS 的 /tmp），輸入檔完全照舊。
    string? outer = null;
    foreach (var c in new[] { fullRoot, cwd, checkout })
        if (c is not null && SourceResolver.IsUnder(c, full) && (outer is null || c.Length < outer.Length))
            outer = c;

    var where = outer is null ? ""
              : string.Equals(outer, fullRoot, PathComparison()) ? "it is inside the scanned folder"
              : string.Equals(outer, cwd, PathComparison()) ? "it is inside the working directory"
              : "it is inside the checkout";
    return (outer, where, fullRoot);
}

/// <summary>
/// 操作者指名的輸入檔（<c>--baseline</c>、<c>--screen</c>、<c>--expect-fingerprint</c>、<c>--expectations</c>）
/// 不能經過連結讀的理由；沒有就是 null。
/// </summary>
/// <remarks>
/// ⚠ 2026-12-26 攻擊面分析 F201／F202：這幾個檔常常放在 checkout 裡（baseline 與情境清單本來就該進版控），
///   被稽核的分支可以把它們、或它們上面的資料夾換成連結。規則跟報告輸出同一道（<see cref="LinkContainer"/> +
///   <see cref="SourceResolver.IsPlainPathUnder"/>）：在掃描根、目前目錄或 checkout 裡面，就從包含它的最外層那一個逐段查。
///   跟輸出不一樣的只有兩處，都是刻意的：
///   - 三者外面**完全照舊**（輸出會查最後一段）：維護者決定的 —— 放在機器別處、經過連結的 baseline 是使用者自己的安排；
///   - 掃描根**自己**是連結不算在這裡：根本身由 <see cref="RootLinkProblem"/> 管（連結在目前目錄或 checkout 裡才擋），
///     兩邊各擋一半的話，一個在 checkout 外面、本機連過去的資料夾會「掃得了、讀不了自己的 baseline」。
/// </remarks>
static string? InputLinkProblem(string path, string root)
{
    string full;
    try { full = Path.GetFullPath(path); }
    catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }   // 開檔那一步自己會報

    var (outer, where, _) = LinkContainer(full, root);
    if (outer is null || SourceResolver.IsPlainPathUnder(outer, full)) return null;
    return where + " and goes through a symbolic link or junction, or names a ':' stream " +
           "(inputs there are not read through links; pass the file the link points to)";
}

/// <summary>
/// 掃描根不能經過連結走進去的理由；沒有就是 null。
/// </summary>
/// <remarks>
/// ⚠ 2026-12-26 攻擊面分析 F304：根在目前目錄或 checkout 裡面時，從包含它的最外層那一個逐段查到根（含根自己），
///   規則同 <see cref="LinkContainer"/>。根自己不是容器（「在根裡面」對根沒有意義），所以只看那兩個。
///   checkout 從根的**上一層**往上找：從根自己開始的話，第一下 `Directory.Exists(root/.git)` 就穿過了根這個連結
///   （上層的 `.git` 探測跟報告輸出那一道一樣，只問有沒有那個名字）。
///   兩者外面照舊（本機掃一個連結過去的資料夾是正常用法）。
///   ⚠ Action 的 `working-directory` 本身是連結時，行程的目前目錄已經是連結**指到的地方**（作業系統給的是實體路徑），
///   這裡看不到 —— 那一段由 action.yml 的 Validate inputs 擋。
/// </remarks>
static string? RootLinkProblem(string root)
{
    string fullRoot;
    try { fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)); }
    catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }   // Directory.Exists 會說不是資料夾

    var cwd = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Directory.GetCurrentDirectory()));
    var parent = Path.GetDirectoryName(fullRoot);
    var checkout = string.IsNullOrEmpty(parent) ? null : OutermostCheckout(parent);

    string? outer = null;
    foreach (var c in new[] { cwd, checkout })
        if (c is not null && SourceResolver.IsUnder(c, fullRoot) && (outer is null || c.Length < outer.Length))
            outer = c;
    if (outer is null || SourceResolver.IsPlainPathUnder(outer, fullRoot)) return null;

    var where = string.Equals(outer, cwd, PathComparison()) ? "it is inside the working directory" : "it is inside the checkout";
    return where + " and is, or sits under, a symbolic link or junction (the scanned folder is not followed through links " +
           "there; pass the folder the link points to)";
}

/// <summary>路徑比較跟著檔案系統走（同 SourceResolver）：Windows／macOS 不分大小寫，其他分。</summary>
static StringComparison PathComparison() =>
    OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

/// <summary>這一段自己是不是連結（符號連結或目錄接合點）—— 只讀它自己的連結資料，不跟過去。讀不到就當成不是（交給開檔去報錯）。</summary>
/// <remarks>
/// ⚠ 看 <c>LinkTarget</c>，不看 ReparsePoint 屬性：OneDrive「需要時下載」的檔也帶那個屬性，但它不是指到別處的連結 ——
///   用屬性判的話，報告寫在 OneDrive 資料夾裡的人每一次都會被擋。
/// </remarks>
static bool IsLinkItself(string full)
{
    try
    {
        return new FileInfo(full).LinkTarget is not null || new DirectoryInfo(full).LinkTarget is not null;
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
    {
        return false;
    }
}

/// <summary>掃描根（含）往上**最外層**有 <c>.git</c>（資料夾或檔）的那一個；沒有就是 null。</summary>
/// <remarks>只問路徑上的每一層有沒有那個名字，不往下讀、不跟連結以外的東西走；讀不到的那一層當成沒有。</remarks>
static string? OutermostCheckout(string fullRoot)
{
    string? found = null;
    try
    {
        for (var dir = new DirectoryInfo(fullRoot); dir is not null; dir = dir.Parent)
        {
            var git = Path.Combine(dir.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git)) found = Path.TrimEndingDirectorySeparator(dir.FullName);
        }
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { }
    return found;
}

/// <summary>旗標的值：必填，且不得以 - 開頭 —— 否則 `--json --msbuild` 會把下一個旗標吃成路徑。</summary>
static string? Value(string[] args, ref int i, string flag)
{
    if (i + 1 >= args.Length || args[i + 1].StartsWith('-'))
    {
        Console.Error.WriteLine($"{flag} takes a path");
        return null;
    }
    return args[++i];
}

static string ToolVersion() =>
    Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?.Split('+')[0] ?? "unknown";

static void PrintUsage(TextWriter o)
{
    o.WriteLine("""
        XamlKeys — static scope audit for XAML resource keys.

        Usage:
          xamlkeys [options] <path>

        Finds, across the whole project without launching the app:
          - {StaticResource} references whose key is defined nowhere   (throws at runtime)
          - the same x:Key defined twice in one dictionary             (throws at load time)
          - definitions that merge order makes unreachable
          - keys that nothing references
          - ResourceDictionaries that nothing merges

        Options:
          --json <path>            write the JSON report
          --sarif <path>           write a SARIF 2.1.0 report (fail/warn only)
          --html <path>            write a self-contained HTML report (no scripts, no external files)
          --md <path>              write a Markdown summary (for a pull request comment)
          --lang en|zh-Hant        language of the console, Markdown and HTML (default: en).
                                   JSON, SARIF and MSBuild output stay English: they are read by programs
          --msbuild                also print MSBuild diagnostics for the VS error list
                                   (error = gated, warning = not gated, XK0100 = not trustworthy)
          --config <path>          config file (default: xamlkeys.config.json in <path>)
          --baseline <path>        only report findings that are not in this baseline
          --write-baseline <path>  write the current findings as a baseline
          --stale                  with --baseline, list entries that no longer occur
          --fail-on warn|fail      gate level (default: fail)
          --dialect wpf|winui      merge-order dialect (default: detected from the project files)
          --min-coverage <0-100>   minimum share of merged dictionaries that must resolve, and of
                                   XAML files that must parse (default 80)
          --screen <path>          audit the resource lookups recorded in this screen file
                                   (repeatable: one file per theme; needs --expect-fingerprint
                                   and --expectations)
          --expect-fingerprint <path>
                                   the independently supplied fingerprint the screen files must match
          --expectations <path>    the version-controlled scenario list: which scenario this is and
                                   which controls every recording must contain
          --rules                  print what this tool reports: every finding kind with its id,
                                   slug, default severity and what happens if you ignore it, plus
                                   the trust gate. Analyses nothing, needs no path, and takes only
                                   --config and --lang (any other option is exit 2). With --config
                                   it prints that file's severities and coverage floor
          --exclude <fragment>     skip paths containing this fragment (repeatable)
          --only <file|folder>     report only these (repeatable). The whole project is still
                                   analysed - dictionaries, definitions and references are spread
                                   across it - so the counts and the coverage stay project-wide.
                                   A value naming no scanned file or folder is exit 2, not an
                                   empty run (a clean scanned file reports nothing, exit 0).
                                   Cannot be combined with --write-baseline
          --include-tests          also scan test projects and fixture folders
          --show-info              also print info-level findings
          --version                print the tool version
          -h, --help               this text

        With --screen the tool audits what the running app actually looked up, and reports to the
        console only: a lookup the app reported as NotFound is a violation, and everything it could
        not decide is counted but never gates. The report flags are rejected rather than ignored.

        Exit codes:
          0  clean
          1  findings at or above the gate
          2  usage, config or input error
          3  result is not trustworthy (nothing found, too many dictionaries unreadable,
             or too many XAML files that fail to parse)
        """);
}
