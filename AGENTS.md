# XamlKeys — 工作規則

XAML 資源鍵的靜態作用域稽核。CLI + 函式庫，純 `System.Xml.Linq`，不依賴 WPF runtime。

**`schemas/screen.schema.json` 與 `samples/shared-screens/` 是別人的檔案，不要在這裡改。**
共用畫面格式的真相源在 `cornhsu-xaml-audit`，這些是逐位元組相同的副本，
`scripts/verify-shared-format.sh`（CI 會跑）拿上游的 main 比對，漂了就紅。
要改格式就去那個 repo 改，四個消費者一起換。

`--screen` 入口真的拿那些樣本跑判定，而且答案來自 `expectations.json` 的 XamlKeys 那一欄，
不是自己寫一份。2026-12-09 抓到的那次漂移就是這樣對出來的：上游那張表有五格要求消費端拿
`control.foreground`／`background` 評分，而格式自己明寫那對欄位「一律當未解析」。
**消費端的答案跟表對不上的時候，先確認是哪一邊錯，不要改副本讓測試變綠。**

## 三條憲法

1. **靜態分析 + 全量掃描 + CI 退出碼。** 三者缺一就退回成既有工具的樣子。
2. **「工具沒看到」與「看到了沒問題」必須分得開。**
   本工具最嚴重的失敗模式不是漏報，是**叫人刪掉其實有用的東西**。
   每一條會讓結果變寬鬆的路徑，都要在 summary 留下計數。
3. **每條規則來自實查，而且實查的樣本必須包含非作者的專案。**
   自家三個專案全是 WPF 應用程式 —— 函式庫、pack URI、ThemeDictionaries、WinUI
   那幾類缺陷在它們身上**一條都測不到**。第一版在七個公開專案上吐出約 36,000 筆假警報；
   後來擴到十七個公開專案（四輪），每一輪都還找得到新的 —— 動規則前先想「這在別人的專案上長怎樣」。

## 改動時最容易踩的坑

- **`ProjectIndex` 收絕對路徑，finding 帶相對路徑。** 相對路徑直接丟 `Path.GetFullPath`
  會對著行程的工作目錄解析 → 每個引用都比對不到專案 → 整批被當成「函式庫、跨專案」靜默跳過。
  用 `Context.Abs()`。這個 bug 曾經讓一整類檢查被關掉，而且**看起來像修好了**。
- **框架鍵的檢查要排在查找之後。** 排在前面會把本來解析得到的引用短路
  （wpfui 3,021 筆）。
- **外部字典解析不到 → `Unknown`，不是 `NotFound`。** 這是第一不變量。
- **方言（WPF／WinUI）由 csproj 判定，不是 XAML 寫法。** 判錯會把合併優先序整個倒過來，
  `shadowed` 的贏家與輸家對調。
- **給程式讀的輸出一律 ASCII**（JSON、SARIF、MSBuild，以及英文的主控台與 Markdown／HTML）。
  `OutputContractTests.All_console_and_report_text_is_ascii` 守英文那一半，
  `ChineseTests.The_machine_readable_outputs_stay_ascii_in_chinese` 守「開了 `--lang zh-Hant` 之後那三種也沒變」。
  ⚠ **原本的理由（「cp950 會把 `——` 印成亂碼」）2026-12-10 查過，不成立**：cp950 來回轉中文與破折號都好好的。
  所以這條規矩留在它真的有用的地方 —— 給程式讀的那三種（消費端不該需要先知道使用者挑了哪個語言），
  不要再拿它當「不能做中文輸出」的理由。
  ⚠⚠ **但同一天寫下的「輸出一旦重導向，.NET 不管主控台碼頁都寫 UTF-8」是錯的，已經推翻**：
  `chcp 437` 之後**導進管線也導進檔案**各量一次，中文全部是 `?`（0x3F）。Windows 上 .NET 連重導向的
  輸出都用**主控台**的字碼頁編碼。所以 CLI 自己要設 `Console.OutputEncoding`（見下一條）。

- **中文輸出（`--lang en|zh-Hant`，`Lang.cs` + `Zh.cs`）只動主控台、Markdown、HTML。**
  形狀與 id 跟 XamlA11y 一樣（四支要站在同一個位子）。認不得的 id 是 exit 2，不是默默退回英文。
  - **漏翻由測試擋，不靠人看。** 主控台有 35 條 `note:`，而且多半只在某個計數器非零時才印 ——
    `ChineseTests` 把**每一個** `int` 計數器都用反射設成非零再跑一次，拿印出來的英文逐行去問翻譯表。
    加一條 note 忘了翻就紅。少了這道，只有讀中文的人會看到，而他們會以為那行本來就是英文。
  - ⚠ **`Zh.cs` 的樣式不要加 `RegexOptions.NonBacktracking`。** 2026-12-10 實測：這種樣式
    （跳脫過的字面值 + `(.+?)`）它會回報 `Success == true` 而**擷取群組是空的**，貪婪／惰性、
    有無 `Singleline` 都一樣。不丟例外，只是每個數字從中文句子裡消失（`**有  本字典讀不到**`）。
    改用比對逾時。⚠ XamlA11y 的 `Zh.cs` 用 NonBacktracking 是**好的**（具名群組，實測擷取得到），
    不要照抄它那一行過來。
  - ⚠ **Windows 上要自己把輸出編碼設成 UTF-8，不然中文整片變 `?`。** 挑了非英文時 CLI 設
    `Console.OutputEncoding`（無 BOM），設不起來就吞掉 —— 印得醜不能改退出碼。Windows 的主控台預設是
    OEM 字碼頁（GitHub 的 runner 是 437），**翻譯全都對，是印出去那一刻掉的**，而看起來跟「沒做翻譯」
    一模一樣。只在非英文時設：英文那條路一個位元都不變，`verify-readme-sample.ps1` 凍著它。
    英文報告裡的 `—`、`→` 在那種主控台上照舊是 `?`（0.1 就在的事，不要夾帶）。
    ⚠ **掃原始碼與用反射設計數器的那兩道守不到這件事** —— 它們都在行程**裡面**跑，而亂碼發生在**印出去**
    那一刻。`CliContractTests.The_chinese_report_really_comes_out_in_chinese` 真的跑一次 CLI 再讀回來；
    拿掉那一行、重建、在 `chcp 437` 下跑確認會紅，還原之後綠。
    ⚠ 本機主控台印得出中文時這條測試兩種情況都綠 —— 真正守住它的是 CI 的 windows job。
    XamlContrast 同一條（它的 `Program.cs` 也有這一段）；XamlFit 與 XamlA11y 是**無條件**設，
    所以那兩支的英文破折號在 437 下也正常 —— 四支不完全一樣，刻意的（這兩支有凍結的示範輸出）。
  - **同一件事有三套英文說法**（主控台、Markdown、HTML 各自的措辭），所以翻譯表也是三張。
    看起來重複，但要收斂成一種是改**英文輸出**，而那被 `verify-readme-sample.ps1` 與
    `MarkdownReportTests` 釘著 —— 不要為了少打字去動它。
  - 判定代號（`dangling-static` 那些）、表格欄名以外的識別字刻意不翻。
- **`x:` 有兩個命名空間。** WPF／WinUI／Avalonia 是 `winfx/2006/xaml`，
  **.NET MAUI 是 `winfx/2009/xaml`**。寫死 2006 的那一版，MAUI 專案是 0 個鍵、
  19,157 筆假懸空。要取 `x:Key`／`x:Name` 一律走 `XamlAttr()`／`IsXamlDirective()`。
- **跨專案的比對一律要先限定專案。** 已經踩過三次：作用域鏈（wpfui）、
  方言（ModernWpf）、程式載入的字典（maui-samples）。只比檔名或只看「這棵樹裡有沒有」，
  在多專案的 repo 上就是一次大赦。
- **掃到的東西都是別人的輸入。** 這個工具在 CI 上掃 PR，鍵名、檔名、baseline 的內容都不可信。
  - 純文字輸出（主控台、`--msbuild`、`--stale`）裡只要有掃描來的字串，一律過 `Report.OneLine()`；
    放在行首的檔名用 `Report.LineStart()`。`x:Key="A&#10;::error::..."` 是合法的 XAML，
    不消毒的話鍵名可以偽造診斷、下 GitHub／Azure 的 CI 指令。JSON／SARIF／baseline **不要**消毒。
  - Markdown 報告（`--md`，Action 貼成 PR 留言）裡掃描來的字串（鍵名、路徑、訊息、合併來源、解析器訊息、C# 運算式）
    一律走 `ReportMarkdown.Code()`，沒有「一般文字版」：GitHub 只在 code span 裡不把 `[文字](網址)`、`@帳號`、`www.`
    渲染成連結與提及（Parity 2.3.1、XamlContrast 1.2.1 都因此出過安全修正）。`MarkdownReportTests` 照 CommonMark 拿掉 code span 再檢查。
  - `XamlScanner` 的走訪是遞迴的，靠 `MaxElementDepth`（串流階段就擋）保護。
    新增任何「對元素樹遞迴」的程式碼之前，確認它在那道檢查之後。
  - `action.yml` 的 input 一律走 `env`，不要在 `run:` 裡寫 `${{ inputs.x }}`。
  - **Run audit 那一步不准寫 `working-directory:`**：寫了的話 runner 在腳本開始之前就切進那個資料夾，連結檢查變成先用後查（連結指到網路分享時，Windows runner 在檢查前就連出去、交出憑證；XamlContrast 2.6.0 發版後的自動安全審查）。
    現在從 workspace 開始跑，從 `$GITHUB_WORKSPACE` 往內逐段問 `[ -L ]`、查完才 `cd`；連結或進不去都是 `::error` + `exit=2` 寫進 output、step 本身 `exit 0`（Enforce gate 才讓 job 紅），排在 `::stop-commands::` 之前。整段照 XamlContrast，改的時候兩邊一起改。
    0.8.0 那一道在 Validate inputs、照字面（分大小寫）比前綴，Windows 上寫成 `d:\…` 或 `/d/…` 就跳過 —— 已拿掉，只剩這一道。
    `ActionPathTests` 的三條守著（`The_audit_step_enters_the_working_directory_only_after_the_link_check` 釘寫法：harness 不照 `working-directory:` 切資料夾，行為上測不出先後）。
  - 合併路徑與 csproj Include 是被掃的 repo 寫的：**任何查檔案存不存在都要走 `SourceResolver.Exists`**
    （只認掃描根底下、或使用者 config 指名的目錄）。對 `\\主機\分享` 查一次 File.Exists，Windows 就會發 SMB 連線、
    送出 NTLM 認證。新增任何碰檔案系統的解析路徑之前，先確認它在這道檢查之後。
    這道檢查：只認掃描根底下、根之後沒有冒號、每一段都不是連結（讀不到屬性就**當成是**，fail closed）、
    路徑比較跟檔案系統走（Linux 分大小寫）。`externalDictionaries` 也只收根底下的目錄（config 是從被掃的 repo 撿的）。
    這四條是自動安全審查連續三輪指出的 —— 改這一段之前先想「被掃的 repo 能不能讓它碰到根外面」。
  - `HostileInputTests` 守這四條（範圍外路徑那條用 `Probe` 記錄器確認「從來沒被查過」，不是只看結果）。
- **C# 的查找要同時認「字面」與「變數」兩種寫法。** 只加了字面版本、沒加變數版本的話，
  那類查找連動態查找點都算不到，summary 不會警告。`CSharpScannerTests` 兩邊各有一組。
  `Resources[k] = v` 是寫入，不能算成查找（否則主題服務的色盤會讓整排鍵都「有人用」）。
  ⚠ 「不是字面」指**整個參數**不是單一字串字面，不是「不以引號開頭」：`FindResource("Pic01" + n)`
  曾經兩邊都不算，完全隱形（`DynamicLookupRegex` 的註解有經過）。
- **組出來但有固定開頭／結尾的鍵名與字典路徑會比對**（`$"Icon{n}"`、`"Icon" + n`、
  `$"Themes/{name}.xaml"`）。這是放寬，三道保險缺一不可：固定部分至少 3 個字
  （`DynamicKeySite.MinPatternLength`）、只比同一個專案、計數（`keysMatchingComposedLookups`、
  `runtimeLoadedDictionaries`）。`ComposedLookupTests` 的每一條都以變異測試確認過。
  **測整條流程，不要只測解析函式**：第一版的單元測試全綠，語料一跑才發現字串開頭的串接根本沒進到解析。
- **`unused` 有兩條路**：`EmitUnused` 以名字算一次（為了在地化），`EmitDeadLocalCopies` 抓畫面裡
  死掉的同名副本。後者的每一個 `continue` 都是一種「執行期找得到」，拿掉任何一個，
  `DeadLocalCopyTests` 都會紅 —— 新增例外時也要照這個標準補測試。
- **`baseline` 的比對鍵不含行號。** 含了的話一次格式化就讓整份失效。
- **ignore 註解按行比對定義** —— 同一行有兩個 `x:Key` 時會一起壓掉（已知盲區）。
- **連帶的「沒人用」只從已經報出來的定義往下推**（`EmitUnusedOnlyViaUnused`）。
  每個引用都記著它寫在哪個有鍵的資源裡（`KeyReference.Owner`）；一個鍵的**每一個**引用都在
  已判死的資源裡才算。它會讓 `unused` 多報，所以：起點必須已經通過全部例外、訊息一定要講出
  是被誰拖下水的。這原本是 README 的已知盲區（死掉的別名把目標養著），2026-11-14 補上。
- **「C# 讓它算有人用」只標定義，不加名字**（規則 31／35／43，`ctx.UsedByCode`）。`unused` 是以**名字**算的，
  把名字加進 `ReferencedNames` 等於全樹同名的定義一起赦免（maui-samples 一個範例的 `"Success"` 曾經藏掉另一個範例的）。
  範圍是 `ProjectIndex.Related`：同一個專案、或以 `<ProjectReference>` 連著的 —— 只認自己會漏掉
  Flow Launcher（主題在 App、讀它的 Theme.cs 在 Core）。用變數**寫入**資源的檔裡的字串是定義、不是使用。
- **「名字出現在 C#」只放寬 DynamicResource 與 C# 查找的懸空**，StaticResource 不碰（那是 gate 擋的那一級）。
  組法的樣式一定要有固定開頭（至少 3 個字）：只有結尾的 `$"{x}Background"` 會吃掉全樹每個 …Background。
- **找不到的鍵先看「合併我的上層」有沒有看不到的東西**（`ExternalAbove`），而且只看同一個專案的上層 ——
  別的專案（使用函式庫的 App）合併了什麼，不代表函式庫自己找得到。
- **`{x:Static …}`／`ComponentResourceKey` 的鍵換成身分字串**（`MarkupKeys`，例如 `{x:Static MyApp.Keys.A}`）。
  框架的鍵：引用算框架提供、定義不算沒人用也不算死副本。專案的鍵找不到時**不報懸空**（可能在 C# 或別的組件）。
  「型別在不在這棵樹」要找**宣告**（`class X`），只是用到不算。
- **方言逐檔判**（`Analyzer.LooksWinUi`、`Context.DialectOfRef`）：MAUI 專案裡的 WinUI 檔、混了 WPF 與 WinUI 的樹，
  用整棵樹的多數決都會判錯 —— 而且錯的時候會「誤打誤撞」蓋掉別的問題（PowerToys 的 FancyZonesEditor）。
- **「相關專案」是上下游，不含兄弟**（`ProjectIndex.Related`）。用無向連通塊的話，monorepo 裡大家都參考同一個
  共用函式庫，整棵樹都變成相關。
- **UserControl 的宿主**（`Analyzer.Context.HostsProvide`、`XamlScanner.UsesOfClass`）：只給 DynamicResource，
  而且要**每一個**放置處都有。StaticResource 在控制項被放進宿主之前就解析了，不能放寬。
  C# 也會建立那個控制項的話（`CSharpScanner.ClassesCreatedInCode`）宿主看不全，也不放寬。
- **「定義在哪」的指路一律先找同一個專案**（out-of-scope、死副本）。整棵樹的第一個常常是別的範例專案。
- **「有人載入它」不等於「知道它在哪個作用域」**：x:Class 字典在 C# 裡被 new 出來（規則 66）只豁免孤兒。
  第一版把它加進 Application 作用域，Avalonia 的 `new FluentTheme()`、SukiUI 的主題類別整本進了全專案的作用域，
  已回報上游的真 bug 被降級成 external —— 是舊語料逐筆比對抓到的。
- **C++/WinRT**：`.vcxproj` 一律 WinUI；只讀有 XAML 的 vcxproj 底下的 `.cpp`／`.h`（Windows Terminal 有上千個）。
- **連結進專案的檔屬於連它的專案**（`SourceResolver.LinkedInto`、`Analyzer.Context.ProjectOfFile`）：根目錄路徑、App.xaml 作用域、
  方言、應用程式或函式庫、code-behind 位置**全部**要跟著改 —— 只改一半，Windows-universal-samples 的 391 筆 external 會變成 314 筆假懸空。
- **外部專案比對用 `docs/corpus.tsv` ＋ `scripts/corpus-run.sh` ＋ `scripts/corpus-compare.mjs`**，不要再手抓。
  改了要讀的副檔名，`corpus-run.sh` 的 PATTERNS 要加，tsv 的計數要整批重算（第十四輪踩過：早期 clone 少抓檔）。
  ⚠ **語料表凍的不只 finding 的筆數**：2026-12-16 起還凍 `mergeEdges`、`mergeEdgesResolved` 與**退出碼**。
  原因是量出來的 —— 一條規則讓工具多看懂一種 `Source=` 的寫法時，邊與解析到的數一起變多，
  「解析不到的」那個差沒動，所以 **finding 的筆數、種類與 gate 數可以一筆都不變，coverage 卻從 0 跳到 50**
  （同一棵樹只多一本解析得到的字典，實際量過：findings 兩邊都是 1 筆 `external`、gated 都是 0）。
  而 coverage 是 exit 3 那道門的輸入 —— 那是「門動了、語料表說沒事」。
  凍兩個整數而不是 `summary.coverage`：JSON 裡那個值已捨入到小數一位，同向的移動會湊出同一個數字
  （435/441 與 436/442 都印 98.6）。退出碼**在報告裡**（`exitCode`，0.5 之後），
  欄位不在算缺漏、不是「沒有差異」。⚠ 以前它是 `corpus-run.sh` 另外寫的一個 `.exit` 檔，
  那樣有個假綠燈的洞：這一輪跑掛掉時舊的 `.exit` 會留在原地，比對照樣拿它來比然後說「沒有差異」。
  放進報告就沒有那個洞 —— 跑掛了就沒有報告，比對會說 `no output`，那才是實話。
  （XamlFit 的 `budget` 報告一直都是這樣，兩支現在一致。）
- **程式寫內容的字典**（規則 108）：只有「類別在樹裡、直接繼承 ResourceDictionary、沒從樹外組件載入 XAML」才算讀得完；而且要看作用域裡**所有**讀不到的合併，查找只回報第一個。
- **App 不一定叫 Application**：根元素可能是自己寫的子類別（Unigram 的 `<navigation:BootStrapper>`），靠 `<Application.Resources>` 這個屬性元素認（規則 102）。
- **ThemeResource 找不到 = 剖析例外**（規則 99，Microsoft Learn 明寫），跟 StaticResource 同一級；只有 DynamicResource 與程式查找是「默默退回」。
- **UWP 系統的佈景資源不在樹裡**：不要打包 Windows SDK 的 generic.xaml 衍生清單（授權），也不要在執行時讀本機 SDK（結果會因機器而異）。
- **看不到的來源會讓程式查找不再報懸空**（`result.ExternalSources` 是整棵樹的）：任何新增 external 來源的規則都要跑全語料，
  確認沒有把別的專案的真懸空遮掉（第十五輪規則 92 第一版就遮掉了 egmaui 的 ColorToBrushConverter）。
- **shadowed 要問「有沒有引用解析到輸家」**（`ctx.ReachedByStatic`）：StaticResource 載入時拿同檔那份；DynamicResource、ThemeResource 不算。
- **C# 加進 Application.Resources 的字典**（`CSharpScanner.DictionariesAddedToApplication`）只認宣告 `: Application`
  的那個檔，而且要同專案 —— 一般地方 `new` 出來的字典不知道放進哪裡（規則 66），不要放寬成「看到 new 就算」。
- **專案設定可能在 Directory.Build.props**（`ProjectIndex.IsWinUiProject`）：只看**最近的**那一個（MSBuild 也是），
  專案檔自己寫明 UseWPF 的優先。AssemblyName 是 `$(…)` 時退回檔名，不要照字面記。
- **條件式 XAML**（命名空間「?IsApiContractPresent(...)」）：同一個鍵寫兩次、條件互補是合法的二選一（Microsoft Calculator）。
  判互補要「同一個 API、同一個版本、一正一反」—— 只看有沒有問號會把真的重複鍵也放過。
- **UWP 應用程式的 OutputType 是 AppContainerExe**。漏認它，UWP App 全部被當成函式庫（懸空降級、unused 不判）——
  mutation 測試拿掉守門還是綠，就是被這個蓋掉的。
- **作用域的放寬要看「會不會藏 bug」**：不屬於任何專案的 App.xaml 以前會接進每個專案（`ScopeEngine.EffectiveChain`），
  它合併的一本看不到的字典讓整個 repo 的真懸空都變成 external。「保守」是對**推不出專案的引用**保守，不是對別人的 App.xaml。
- **主題套件的鍵名清單是選用的**（`FrameworkKeys.Packs`）：只有樹裡真的合併了那個主題才算。
  清單可以限定方言（`ThemePack.Dialect`）：不同生態系的主題元素會撞名（Uno／Avalonia 的 `SimpleTheme`）。
  新增清單照 `scripts/regenerate-framework-keys.mjs` 的表加一列、`.csproj` 加 EmbeddedResource、
  **THIRD-PARTY-NOTICES 加一節（授權全文從上游 `git show` 拿，不要手抄）**。內容已知的主題在覆蓋率裡算解析得到，
  但查找時仍是看不到的合併 —— 清單外的鍵照舊 external，別改成懸空（清單只收 XAML 裡寫出來的鍵，C# 產生的不在裡面）。
- **重新定義框架內建鍵不是沒人用**（WinUI 輕量樣式覆寫）。框架的樣板在執行期讀它，
  引用不在原始碼樹裡。計數在 `frameworkKeyOverrides`。

- **`--only` 之下不要算 stale，也不要讓它寫 baseline。** finding 被縮到一個資料夾之後，
  baseline 裡**其他地方**的每一條都會看起來「不再出現」，而那段訊息會叫人跑
  `--write-baseline` 收緊 —— 照做就把真實的債刪掉了。所以 `--only` 搭 `--write-baseline`
  直接 exit 2，搭 `--baseline --stale` 則不算、並且印一句為什麼不算。
  `CliContractTests` 的兩條釘著；把它們改成「跟著縮」會紅。
- **`--only` 不能改成「只掃那幾個檔」。** 字典的合併邊、鍵的定義處與引用處散在整個專案，
  只掃一個檔會把它裡面的每個鍵都判成 dangling —— 靜默誤報，比沒有這個旗標糟。
  所以是全部分析完、只縮**有檔案歸屬**的那幾項（`AnalysisResult.KeepOnly`）。
  計數器與解析率**不**跟著縮：解析率是 exit 3 那道門，分母縮到一個資料夾那道門就沒意義了。
  因此摘要的數字會大於報告涵蓋的範圍，CLI 一定要把 `--only` 印到 stderr 說明。
- **加 CLI 旗標會動到 `FrozenContractTests.Flags`。** 那是窮舉的陣列，不是文件 ——
  不補上去測試就紅。這是刻意的：加旗標要有意識，而且 `--help` 與兩個 README 也會被檢查。

## 畫面查找紀錄的入口

`--screen <檔> --expect-fingerprint <檔> --expectations <檔>`，讀共用格式的 `controls[].resourceLookups`。
**根目錄照樣必填** —— 靜態引用是把紀錄接回原始碼位置用的（開工指令 2.2）。

- **第一不變量在這裡只有一種寫法：只有匯出端明寫 `NotFound` 的那一次查找會擋版。**
  其他全部進 `LookupGap`，而 Gaps 一條都不擋。四種 gap 刻意分開，因為要修的東西不一樣：
  `ReportedUnknown`（匯出端自己說不知道）、`KeyNeverObserved`（靜態有人引用、這次執行沒走到，
  例如沒打開過的對話框）、`NoLookupSection`（這個匯出端不記查找）、`NoLookupReached`（有那一段但是空的）。
  **收斂成一種就看不出該修哪一邊。**
- **單位是「某一個畫面、某一個主題、某一次查找」，不是那個鍵。** 同一個鍵在淺色查到、深色查不到時，
  報告指著深色那一次 —— 指著鍵名會讓人去改一個在淺色下完全正常的定義（開工指令 §8 第一案）。
  ⚠ 這跟 XamlContrast 的顏色入口相反：顏色要跨主題合併才取得到「最糟的一側」，查找合併會把
  「哪一個主題壞了」這個答案弄掉。
- **同名鍵有多個引用位置就列候選，不挑一個。** 靜態掃不到任何引用時（鍵名是執行期組出來的）
  照樣報那次失敗，只是沒有位置可以指 —— 不要為了有個位置而挑一個。
- **`--fail-on` 在這個入口沒有作用，而且是刻意的。** 一次量到的查找失敗只有 fail 一級：
  「畫面用了備援值、看起來正常」不是減輕的理由，原始的失敗要保留（開工指令 2.1）。
- **情境清單（`--expectations`）也必填，而它擋的是指紋擋不到的那件事。**
  畫面資料是匯出端交的，而交幾個控制項也是匯出端決定的。少交一個，這支只會看到
  「沒有那個控制項的查找紀錄」—— 也就是什麼都沒看到，然後 0 筆違規、exit 0。
  2026-12-09 實跑證實過：把示範紀錄的兩個控制項砍掉一個，**指紋照樣對得上**（指紋記的是
  commit、匯出器與輸入檔的雜湊，跟交了幾個控制項無關），exit 0。所以必要控制項由版本控制裡
  的清單指名，不是由被稽核的資料自己指名（共用格式文件的關卡 5）。
  - **少交必要控制項 = exit 3**，而且逐一點名。⚠ 這**不走**「Gaps 一條都不擋版」那條規矩：
    那四種是「這一次查找評不了」，這一種是「版本控制裡指名要有的控制項根本沒出現」。
    單位是那張清單（少一個就是真的沒收到），同 XamlA11y 的 recording 入口。
  - **情境對不上 = exit 2**（檔案都讀得起來，只是配錯對）；**清單點名這個版本沒有的規則 = exit 2**。
    別支工具那幾欄刻意不碰 —— 讀不懂就拒收的話，一張表四支共用就不可能（加一條別支的規則，
    這支就整個不跑了）。
  - **清單缺 `requiredControls`、缺 `scenarioFormatVersion`、或版本不是 1 = exit 2**（2026-12-24 起，四件套一致；
    上游綱要的 required 就是這三欄加 `scenario`）。0.6.0 以前缺 `requiredControls` 是 exit 0 加一句說明，
    理由是「上游沒宣告它必填」—— 上游 2026-12-15 的綱要宣告了。
  - ⚠ **明寫 `"requiredControls": []` 不能做成 exit 2 或 3。** 綱要的 minItems 是 0，那是一個寫出來的決定；
    每天紅的閘門會被關掉（憲法第 4 條）。做法是**報告第一行直接說出來**：沒有東西在擋短紀錄。
  - ⚠ 用法檢查的順序是「連 `--screen` 都沒給」→ 缺指紋 → 缺清單。把缺清單排前面的話，
    只給 `--expect-fingerprint` 會被回「你忘了清單」，而該講的是「這旗標配不上這個入口」。
- **指紋必填，對不上是 exit 3 不是 exit 2。** 檔案讀得起來、格式也對，但說不出「數字變了是因為
  工具改了還是 App 改了」。一次都沒判定到（`Decided == 0`）也是 exit 3 —— 那時候 violations 必然
  是空的，綠燈放行就是謊報健康。⚠ 每一條 exit 3 都要在 stderr 印理由（`Decided == 0` 那條以前沒印）。
- **報告旗標（`--json`／`--sarif`／`--html`／`--md`／`--msbuild`／baseline 那三個）配 `--screen`
  一律 exit 2，不是悄悄忽略。** 那些是凍結面，每一筆都要一個原始碼位置，而這裡有兩種情況沒有唯一位置
  （同名鍵多個位置、鍵名執行期組出來）。附帶的好處是惡意鍵名連產生 Markdown 或 MSBuild 診斷的機會都沒有。
- **格式自己擋掉大部分惡意輸入**：`control.id` 與 `combination.theme` 的樣式只收字母數字與 `.` `_` `-`
  （連空白、冒號、方括號、小老鼠都進不來），`resourceLookup.key` 只擋換行。
  所以真正要靠程式守的只有鍵名這一個欄位 —— `RecordedLookupHostileInputTests` 每一條都指明是誰擋的。
- **每個控制項至少要有一段量測**（格式第 1.9 條），所以「完全沒有任何一段」的控制項不合法 ——
  寫測試樣本時只給一個 id 會被綱要擋掉，要補一段（例如 `accessibility`）。
- **`Analyzer.Run` 的 `collectReferences` 預設關**。大專案上那是幾萬筆引用，每次掃描都留著等於白佔記憶體。
- **手寫的綱要驗證器沒有實作 `allOf`／`if`／`then`／`not`**，用那些關鍵字寫的規則在這裡等於沒有
  （三份副本都一樣：XamlA11y、XamlContrast、這裡）。

## 判定規則的來源

每一條規則在 `tests/XamlKeys.Tests/CorpusLessonTests.cs` 都有對應的測試，
測試註解寫明「來源專案」與「不做會怎樣」。完整歸因在
`docs/實查歸因-2026-11-14.md`。**新增規則時照這個形狀做**：先有實查，再有測試，再有規則。

## 框架：這支讀四種，所以差異是判定的一部分

`FrameworkNamespaces`（`XamlScanner.cs`）認得 WPF、WinUI／UWP、Avalonia、Xamarin.Forms 與 .NET MAUI，
而且 `*.xaml` 與 `*.axaml` 都掃（`Analyzer.Run`）。這支讀得到四種不是野心，是因為「一個資源鍵
怎麼解析」的規則就寫在 XAML 裡面 —— 不用算版面、不用開視窗。

- ⚠ **解析順序跟的是「正在看的那本字典」的方言，不是整次執行的方言**（`loserDict.Dialect`）。
  一棵樹裡可以混著 WPF、WinUI 與 Avalonia，所以不能在入口決定一次就套到底。
- ⚠ `XamlDialect` 只有 `Wpf` 與 `WinUi` 兩個值。**Avalonia 走的是 `Wpf`**（兩者都是「最後合併的那本贏」），
  訊息措辭靠 `ctx.AvaloniaFiles` 分開；**MAUI 也走 `Wpf`，而那是 2026-12-15 對著框架原始碼查過的**
  （`dotnet/maui` 語料釘的那個 commit，`src/Controls/src/Core/ResourceDictionary.cs`：
  `TryGetMergedDictionaryValue` 是 `for (i = Count - 1; i >= 0; i--)`，所以最後合併的那一本贏；
  `_innerDictionary` 排在它前面，等於「字典自己的鍵贏過它合併進來的」）。
  `MauiResolutionOrderTests` 釘住這個**對應**：把 MAUI 改對到 `WinUi` 會紅（實際變異過，4 條裡 2 條紅 ——
  另外 2 條本來就跟方言無關，刻意留著當分辨器）。
  ⚠ **還沒模型化的那一層不是 MAUI 專屬的**：同一個字典既有 `Source=` 又有自己的 `MergedDictionaries` 時，
  這支工具把 `Source` 當成 `Merged[0]`、WPF 方言反轉之後它變成**最低**優先；MAUI 的 `_mergedInstance`
  卻排在所有 `MergedDictionaries` **之上**。要判誰對得先知道 WPF 對同一種寫法做什麼 —— 那是執行期語意，
  這支工具沒有任何能跑真的 WPF 的東西（四件套工作清單第 4 項）。**量過才決定不做**：MAUI 家族七個語料專案、
  3,666 個 XAML 檔裡這種寫法 0 個（3 筆是 `Source=` 配自己的鍵，那一種兩邊都是自己的鍵贏，沒有分歧）。
  沒有語料證據說它卡住了誰 → 不加規則（憲法第 3 條），但也不假裝查過。
  ⚠ **順序這條規則在語料裡還沒有真的判過誰輸誰贏。** 合併 ≥2 本的清單有 169 份、字典 355 本
  （路徑解析得開 350 本，98.6%），但**沒有一份**裡面有同一個鍵定義在兩本以上。所以這次查核拿掉的是
  一個**潛在**的錯答案，不是一個正在開火的 —— 這也是為什麼一筆 finding 都不會變。
  別把它讀成「查了也沒用」：規則沒開火跟規則是錯的，是完全不同的兩件事。
- ⚠ `EnumerateFiles` **完全沒有排序**（直接 `yield` 檔案系統給的順序），所以 `*.xaml` 與
  `*.axaml` 各列舉一次再 `Concat` 在這裡是無害的。**這跟另外三支不是同一個形狀** —— 它們的列舉
  自己會排序，接起來會得到兩段各自排好的清單，所以它們收的是「一組副檔名、走一趟」。
  對齊四件套的時候不要把那邊的寫法硬搬過來、也不要把這邊的無排序當成那邊可以照抄。
  （輸出的順序由 `result.Findings.Sort(CompareFindings)` 在最後統一決定，所以列舉順序不會漏到報告上。）
- ⚠ **「這個檔屬於哪個框架」要看宣告的預設命名空間，不是根元素自己的**（2026-12-16 修，`RootedIn`）。
  `<local:HomeBasePage xmlns="http://xamarin.com/schemas/2014/forms" xmlns:local="clr-namespace:Demo">`
  的根元素住在 `clr-namespace:` 裡，所以只比 `root.Name.NamespaceName` 的話
  `XamarinFormsFiles`／`AvaloniaFiles` 都收不到它 → `IsXamarinFormsDeviceStyle` 把框架自備的六個
  裝置樣式報成懸空（**假紅燈**），Shadowed 的說明也會把 Avalonia 的解析順序寫成 WPF 的。
  **兩個都要看**：沒有預設命名空間、框架靠前綴綁上去的檔（`<fw:Window xmlns:fw="…avaloniaui">`）
  只讀預設命名空間就會反過來漏掉。`DeclaredDefaultNamespaceTests` 兩個方向都變異過
  （退回舊寫法紅 3 條、簡化成只讀預設命名空間紅 2 條）。
  ⚠ **語料補了一個樣本才守得住這條（2026-12-16）。** 原本 109 個專案對它是**瞎的**：
  21,506 個檔裡有 **337 個**是這個形狀（Avalonia 318、Xamarin.Forms 19），但 19 個 Xamarin 檔
  **沒有一個**引用那六個鍵，而 Avalonia 那 318 個跟語料裡 127 筆 Shadowed 的**交集是空的**。
  修正前後 109 份報告（連人讀的 `.txt`）**逐位元組相同** —— 全量證實過，不是推論。
  **補的是 `secondopinion`（felipetozato/SecondOpinion）**：`LoginPage.xaml` 的根元素是
  `<ui:ContentPageBase xmlns="…forms">`，而 `SecondOpinion/` 這層**沒有任何 `.csproj`**
  （只有 Droid／iOS 兩個），所以 `ProjectDirOf` 回 null、`_xfProjects` 是空的、
  **專案層級退路救不到**。修正前它報 2 筆假的 `dangling-dynamic`（`TitleStyle`、`SubtitleStyle`），
  修正後 0 筆（`frameworkProvided` 0 → 2）。
  ⚠ 實證過它真的擋得住：拿修正前的版本跑 110 列的表 → **exit 1、`secondopinion: findings 0 -> 2`**
  （同一個版本跑 109 列的舊表是 exit 0 —— 這就是補之前跟補之後的差別）。
  ⚠ **這個形狀很稀有，而稀有的原因就是那條退路**：照這個條件在 GitHub 上撈、實際 clone 跑過
  **19 個**根元素帶前綴又引用 device style 的公開專案，**只有這 1 個**新舊版不同；
  其餘 18 個的專案目錄裡都有一個沒前綴的 Xamarin 檔，退路就把它們救回來了。
  `One_plain_root_in_the_project_rescues_the_prefixed_ones` 凍的就是那條退路。
  ⚠ **Avalonia 那一半還是沒有語料樣本。** 它只改 Shadowed 那筆發現的措辭
  （`"Avalonia resolves to the last merged dictionary"` 對 `"WPF …"`），要有樣本就得找到
  「根元素帶前綴的 Avalonia 檔**又正好是**某個鍵被蓋掉的那一邊」。撈了 300 個含 `x:Key` 的
  `.axaml`，符合根元素形狀的只有 4 個、每個只定義 1～2 個鍵，實際跑**都沒有差異**。
  擋著這一半的只有單元測試。
  ⚠ **第一版的測試是假綠燈**：只讓 `Page.xaml` 帶前綴，`App.xaml` 判對了就把它一起救回來，
  打壞修改之後 7 條裡只紅 2 條才發現 —— 要讓那條端對端測試真的踩到洞，**整個專案的根元素都得帶前綴**。
  （同一個形狀 XamlContrast #91、XamlFit #57、XamlA11y `793ccc4` 都修過，但那三支改的是方言判定、
  有 `ForeignDialects` 那張表；這裡是兩個檔案集合，**不是同一份 diff**，不要照抄。）

## 不可信的理由要講得出下一步

⚠ `KeysDefined == 0` 這一條以前說「the scan root may be wrong」，而它**唯一會觸發的情況是工具找到了
XAML 檔也讀完了**（真的指錯路徑由上面那條 `XamlFiles == 0` 接住）。那句話把使用者送去改路徑，
而正確的下一步可能是「這個專案本來就沒有字典」。現在兩種可能都說，並且報出掃了幾個檔。

⚠ **翻譯覆蓋率測試走的是 fixture 真的印出來的句子**（`ChineseTests`），所以沒有 fixture 會踩到的
理由不會被抓到沒翻 —— 上面那條舊句子就是這樣一直沒有中文。改或加一條不可信的理由時，
`Zh.cs` 要自己記得補，然後兩種語言各實跑一次確認。


## 兩條 fail 級規則說的框架事實，2026-12-15 查過了

這支工具唯二會擋別人 PR 的判定是 `dangling-static` 與 `duplicate-key`，而它們**憑什麼是 fail**
全靠兩句關於 WPF 的話。那兩句話在那之前**沒有任何東西撐著** —— 判定本身有引擎的單元測試，
但那測的是這支工具自己的邏輯。四件套工作清單第 4 項（Fail 級的規則有沒有真值撐著）查到這裡。

拿**真的編譯過的 WPF App** 量的（`dotnet new wpf` + 真的 build 真的跑，不是 `XamlReader.Parse`）：

| 寫法 | 編譯 | 執行期 |
|---|---|---|
| `{StaticResource NoSuchKey}` | **0 errors** | `XamlParseException` → 內層 `System.Exception`「找不到名為 'NoSuchKey' 的資源」 |
| `FindResource("NoSuchKey")` | — | `ResourceReferenceKeyNotFoundException` |
| `TryFindResource("NoSuchKey")` | — | 回 `null`，不丟 |
| `{DynamicResource NoSuchKey}` | 0 errors | **不丟**，退回預設值 |
| 重複的鍵，寫在**獨立的 `ResourceDictionary` 檔**（照樣編成 `Dict.baml`） | **0 errors** | 合併進來那一刻 `XamlParseException` → `ArgumentException`「Item has already been added」 |
| 重複的鍵，寫在**同一個編譯的 XAML 檔**裡（`<Window.Resources>`） | **`error MC3020`** | 跑不到 |

兩句話都錯，而且錯法不一樣：

1. ⚠ **`dangling-static` 寫的是 `ResourceReferenceKeyNotFoundException`，那是 `FindResource` 丟的，
   不是 XAML 裡的 StaticResource。** 後果（「App 一載入就掛」）沒說錯，錯的是例外名稱 ——
   而那正是使用者會拿去搜自己當機記錄的那個字，搜了會找不到。現在寫 `XamlParseException`。
2. ⚠ **`duplicate-key` 寫的「編譯器不擋」只對一半。** 獨立的字典檔確實不擋（那是這條規則真正在守的
   那一種，也是真實專案放資源的常態寫法）；寫在同一個編譯的 XAML 檔裡則是 **MC3020、建置直接失敗**。
   目錄與兩份 README 現在都把兩種形狀分開講。

⚠ **判定一條都沒改，改的全是說明。** 跟 XamlFit 坑 187、XamlA11y 坑 96 同一類：規則抓的東西是對的，
講出來的話是錯的。`RulesTests.The_two_fail_level_rules_name_what_WPF_really_does` 釘住這兩句
（正反都釘：`XamlParseException` 要在、`ResourceReferenceKeyNotFoundException` 不准在）。

⚠ **per-finding 的那句話本來就是對的，所以 README 的凍結樣本沒有被動到。**
`dangling-static` 的訊息寫「StaticResource throws at runtime -- on load, or for a Style setter the
first time the property is used」（2026-11-14 那一輪就實測過了），它**沒有**點名例外。
錯的只有 `--rules` 的目錄、SARIF 的 fullDescription 與兩份 README 的表。


## 畫面查找紀錄真的對帳了（2026-12-15）

在這之前這個入口**收了靜態引用，卻只拿來當「鍵 → 原始碼位置」的索引** —— 靜態的判定跟紀錄的
狀態從來沒有被比過。等於這個入口整個是匯出端的一面之詞：匯出端說 Found 就 Found，而這支工具
對同一個鍵的判定（包含 fail 級的 `dangling-static`）放在旁邊沒人看。

四件套裡只有 XamlFit 的量測入口在對帳（`measurement-disagrees` + `CrossChecked`）。現在這支跟上了。

**對的方向只有一個，而且是挑過的**：

| 靜態說 | 紀錄說 | 判定 | 為什麼 |
|---|---|---|---|
| 整棵樹都沒有定義它（dangling） | **Found** | **打架 → exit 3** | 那個判定是 fail 級、會擋別人的 PR。它說沒有、App 卻查到了 = 靜態有盲點，整份報告不能信 |
| 整棵樹都沒有定義它 | NotFound | 一致 | 兩邊同意。照樣是 violation（exit 1） |
| 定義得到 | NotFound | **刻意不算打架** | 鍵存在、但那個控制項的作用域看不見它 —— 那正是 `out-of-scope` 在講的事，兩邊都對 |

⚠ **反方向做成打架的話，每一個真的 out-of-scope 都會變成 exit 3** —— 而一天到晚亮紅燈的閘門
會被關掉（憲法第 4 條）。`A_key_the_recording_missed_but_this_tool_can_define_is_not_a_disagreement`
釘住這個「刻意」，而且它**把鍵真的放進懸空集合**才釘得住：傳空集合的話條件寫成什麼樣子都不會
有 disagreement，那個測試就是綠的假象。第一版就是那樣寫的。

⚠ **退出碼照 XamlFit 的形狀，不要發明第五種**：對不上是 **3（結果不能信）**，不是多一筆 fail，
而且排在 violations **前面** —— 靜態有盲點的時候，那幾筆 FAIL 自己也可能是錯的。

⚠ **`CrossChecked` 兩臂都要算。** 第一版只在 Found 那一臂加，於是一份滿是查找失敗的報告會印
「對帳率 0%」—— 而它其實是**完全對過帳的**（靜態說懸空、紀錄也說找不到，兩邊真的比過，只是一致）。
那個數字反而會誤導人。是上面那條測試抓到的。
⚠ 分母是 `Decided` 不是 `Decided + ReportedUnknown`：「說不知道」的那些本來就沒有要判。

⚠ **`staticallyDangling` 刻意沒有預設值。** 給空集合等於關掉對帳，而那要是一個看得見的決定，
不是漏傳一個參數的副作用。測試裡用具名的 `NoDangling` 常數，不要在呼叫點寫裸的 `[]`。

### 這個入口的中文（`Recorded.cs` + `Zh.ScreenText`）

0.5.0 加這個入口的時候**整個忘了接翻譯**：`Recorded.cs` 一個 `L.` 都沒有、`Zh.cs` 裡也沒有它的
任何一句，所以 `--lang zh-Hant` 配 `--screen` **被靜靜忽略**（整份英文、exit 0）。認不得的語言 id
是 exit 2，而認得的語言在某個入口不生效卻什麼都不說 —— 同一類毛病再往前一步。

- **翻的是稽核的結論**：報告本體，加上三句 exit 3 的「結果不能信」（14 行，表在 `Zh.ScreenText`）。
- ⚠ **exit 2 那幾句刻意留英文**：讀不了輸入檔、情境配錯對、清單點名這個版本沒有的規則。
  那是用法／輸入錯誤，跟 JSON／SARIF／MSBuild 同一條規矩（見 `Lang`）。
- ⚠ **判定代號、欄名與位置那幾行不翻**，所以表裡也沒有它們：`?? lookup-disagrees K [主題] id`、
  `- 檔:行 (kind)`、`reported-unknown  7`、`info …` 整行都是識別字與位置，一個字的散文都沒有。
- ⚠ **靜態入口那幾個「不可信的理由」不要在這裡再翻一次**：最後那一句照 `Program.cs` 的寫法
  （前綴走 `lang.T`、理由本身走 `lang.Message`），兩個入口共用同一張訊息表。
- **兩條測試，而且分工是量出來的、不是推的**：
  - `ChineseTests.Every_line_the_screen_entry_prints_has_chinese` **掃原始碼**，因為這些句子大半
    只在某個分支才印（多個候選位置、鍵名執行期組出來、兩邊打架、三種 exit 3）—— 版控裡那份示範
    資料只印得出 14 行裡的 9 行。B 段另外釘住「刻意不翻的就那 5 行」，所以新增一行 `o.WriteLine`
    一定要二選一：走 `Say`，或者明寫進那張清單。
  - `CliContractTests.The_screen_entry_prints_chinese_line_by_line` **真的跑一次 CLI**，兩種語言
    逐行比（形狀同規則目錄那條：兩邊長得一樣的行必須全部是識別字那幾種）。
    ⚠ **0.5.0 真的壞掉的是接線**，而掃原始碼與問翻譯表那兩道都在行程**裡面**跑 —— 實際變異過：
    把呼叫點的 `lang` 換回 `Lang.En`，掃原始碼那條照樣綠，只有這一條紅。
- ⚠ **抽取器是從 XamlContrast 的 `ChineseTests` 抄來的**（三元運算子的兩支、`+` 串起來的多段字面值、
  插值洞裡自己的引號 —— 那幾個邊界是在那邊踩出來的）。兩個 repo 之間沒有共用的測試組件，
  所以是抄一份，不是漏抽。

## 凍結面（1.0 之後不能破）

CLI 旗標與位置參數、退出碼四碼的語意、JSON `schemaVersion`、SARIF 規則 ID（`XK00xx`）、
`xamlkeys.config.json` schema、baseline 檔格式（`keyVersion`）、`action.yml` 的 inputs、
ignore 註解語法、稽核範圍的硬規則。

**目前在 0.x，還沒凍結。** 0.x 期間 README 要明寫「請 pin 確切版本」。

## 驗證

```bash
dotnet format XamlKeys.slnx --verify-no-changes   # CI 的一關，不過直接紅
dotnet test XamlKeys.slnx                    # 單元 + CLI 契約 + 語料教訓
./scripts/verify-readme-sample.ps1           # README 的示範輸出沒走鐘
./scripts/verify-screen-sample.ps1           # 兩份 README 的畫面查找示範輸出沒走鐘
bash scripts/verify-readme-facts.sh          # README 的 Action 範例釘的版本 = CHANGELOG 最新版（--update 重貼）
bash scripts/verify-shared-format.sh         # 共用格式的綱要與樣本跟上游逐位元組相同
./scripts/verify-baselines.ps1               # CI 不跑：自家三個專案的結果沒有無聲變動
```
⚠ 這份清單跟 CONTRIBUTING、RELEASING 與 `ci.yml` 對齊（`VerifyScriptTests` 檢查 ci.yml 跑的每一支都列在三份文件裡）。

## `dotnet format` 是 CI 的一關（2026-12-10 起）

**送 PR 前跑一次 `dotnet format XamlKeys.slnx`**，不然會為了縮排來回一趟。XamlContrast 從一開始
就有這個 job，另外三支沒有，於是風格一路漂 —— 這一關是把四支拉到同一個位子。

⚠ 它守的是**既有一致的排版**：縮排、空白，以及**初始化一行一個元素**。主觀的風格規則
（`var`、大括號、this 限定）在 `.editorconfig` 裡留 suggestion，刻意不強制改寫。

⚠ **一行塞多個元素的查表會被攤開成一行一個。** 補這一關的時候真的攤了幾張
（最明顯的是對照表那一類），讀起來比原本鬆 —— 那是這一關的代價，不是誰寫錯了。
XamlContrast 早就是這個樣子（實查：它一個一行多元素的初始化都沒有），所以攤開才叫對齊。
⚠ **本機（Windows）的抱怨數：2026-12-15 在 HEAD 上實測 45 處** —— `RulesTests.cs` 21、
`RecordedLookupTests.cs` 11、`CliContractTests.cs` 10、`Program.cs` 3。**全部都是本機的假紅燈。**
判斷方法照舊（`git stash` 之後在 HEAD 上量一次，多出來的才是自己弄的）。
⚠ 其中一大類的原因查出來了，跟 SDK 版本無關：**本機的 `dotnet format` 在續行上要 `\r\n`**
（抱怨長這樣：`將 17 字元取代為 '\r\n\s\s…'`），而 `.gitattributes` 把整個 repo 釘成 `eol=lf`、
`.editorconfig` 又刻意不設 `end_of_line` —— 所以 format 去猜，在 Windows 上猜 CRLF。
CI 的 format job 跑在 Linux 上，猜 LF，所以是綠的。
⚠ **不要為了讓本機變綠去把那些行改成 CRLF**，那會在 CI 上變成反方向的漂移；
也不要在 `.editorconfig` 補 `end_of_line = lf`（那會逼出一次全 repo 的行尾重寫，第 4 行講的就是這件事）。
⚠ **本機的 SDK 比 CI 新的時候，這一關會在本機假紅。** 本機 `dotnet format` 是 SDK 11.0.100、CI（`ci.yml`）釘 `dotnet-version: 10.0.x`。
上面那 21 處 `RulesTests.cs` 裡有一批是這個形狀：`[Fact] // 註解` 後面接對齊的續行 ——
它們全在 `main` 上，而 CI 是綠的。**不要為了讓本機變綠去改那些註解**，那會在 CI 的 SDK 上
變成反方向的漂移。判斷方法：拿 `git checkout HEAD -- <檔>` 先數一次 HEAD 的抱怨數，多出來的才是自己弄的。
（本機只裝得到新的 SDK、repo 也沒有 `global.json`，所以 SDK 10 的答案只能靠 CI。）
⚠ 想把那種表留成一行的話，`.editorconfig` 裡**沒有**關得掉它的那一格（實測加了沒用）。
要留就得整個不要這一關，而那就是回到風格繼續漂。


`verify-baselines.ps1` **只守自家專案**。動到解析或判定規則時，
`RELEASING.md` 的「外部專案比對」那一節值得再跑一次。

## 不做

- 自動刪除未使用的資源（見規劃書第 3 節）
- 解析第三方套件 DLL 裡的 BAML
- 猜執行期組出來的鍵名
- `.resx`（那是別的工具的地盤）
