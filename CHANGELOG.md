# Changelog

All notable changes to this project are documented here.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/);
versions follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

**This project is on 0.x: pin an exact version.** Interfaces are not frozen until 1.0 —
see [ROADMAP.md](ROADMAP.md) for the freeze checklist.

## [0.9.0] - 2026-12-28

### 共用畫面格式
- 副本換成上游第 1.12 條那一版：`combination.platform` 多收 `linux`，控制項可以帶 `enabled`（量的時候停不停用）。
  這支工具讀到 `enabled` 就略過（名稱、字寬、資源查找跟能不能按無關），判定不變；沒有這兩樣的畫面資料結果完全相同。

### Upgrading
- **Action：`working-directory` 進不去（資料夾不存在）改成錯誤註記，最後的 Enforce gate 那一步 exit 2**，
  跟穿過連結同一條路。以前是 runner 自己切不進去、Run audit 那一步直接失敗。
- **Action：`working-directory` 穿過 checkout 裡的連結，改在 Run audit 那一步拒絕**（錯誤註記、不跑稽核、
  Enforce gate exit 2），不再是 Validate inputs 那一步 exit 2。註記的字也換了：
  `working-directory goes through a symbolic link or junction (<那一段>)`。沒有連結的 working-directory 什麼都不變。

### Security
- **Action 先查 `working-directory` 有沒有穿過連結、查完才進去。** 0.8.0 的 Run audit 寫了 `working-directory:`，
  runner 在那一步的腳本開始之前就已經切進那個資料夾 —— 跟著連結走，連結指到網路分享時，Windows runner
  就連過去、交出這台機器的憑證。0.8.0 的檢查放在前面的 Validate inputs，但只認相對路徑與照字面落在 workspace
  底下的絕對路徑：在 Windows 上大小寫寫得不一樣（`d:\a\…` 對 `D:\a\…`）、或寫成 Git Bash 的 `/d/a/…`，
  整段就跳過，runner 照樣跟著連結切進去。現在那一步從 workspace 開始，逐段問每一段是不是連結
  （`..`、重複斜線、反斜線、絕對路徑都照實際走到的那一段算；Windows、macOS 比對不分大小寫），查完才自己 `cd`。
  形狀與 XamlContrast 的 Action 相同。

## [0.8.0] - 2026-12-26

2026-12-26 攻擊面分析找到的問題。

### Upgrading
- **`externalDictionaries` 指到掃描會略過的資料夾是 exit 2**：`exclude`（或 `--exclude`）比對得到的、內建排除的
  （`bin`、`obj`、`node_modules`、`packages`、`artifacts`、`TestResults`）、點開頭的、沒開 `includeTests` 時的測試資料夾。
  以前設定照收、那裡的字典一本都沒讀、合併照舊是 external —— 而原因哪裡都沒印。
  訊息會點名是哪一格、哪一條規則：把那個資料夾從 `exclude` 拿掉，或把 `externalDictionaries` 指到會被掃的地方。
- **設定檔 `exclude` 裡空字串或只有空白的項目是 exit 2**，跟 0.7.0 的 `--exclude ""` 同一條。
  `" "` 以前會把每個路徑帶空格的檔靜靜排出稽核；`""` 以前被默默丟掉（沒有作用），現在也是 exit 2 —— 刪掉那一項就好。
- **連結（符號連結、目錄接合點）在掃描根、目前目錄或 git checkout 裡面時，這幾個路徑經過它就是 exit 2**：
  掃描根本身（它或它上面的資料夾是那種連結）、`--baseline`、`--screen`、`--expect-fingerprint`、`--expectations`。
  Action 的 `working-directory` 是（或穿過）checkout 裡的連結時，Validate inputs 那一步 exit 2。
  在 CI 上那三個資料夾就是 PR 的內容，被稽核的分支可以把進版控的 baseline 或情境清單換成連結，讓工具去讀 runner 上別的檔。
  **連結在那三者外面的照舊**（例如放在機器別處、經過連結的 baseline，或從 checkout 外面指向一個連結過去的資料夾）。
  靠 repo 裡的連結指到 baseline 或掃描根的，改傳連結指到的真實路徑。

### Fixed
- **`--only` 點名一個有掃到、只是乾淨的檔（或只裝著這種檔的資料夾）是 exit 2「matched no file」**。
  比對看的是「有沒有東西報出來」，不是「有沒有掃到」—— 一個乾淨的檔被當成打錯字。現在 exit 0、什麼都不報；
  真的打錯字、或點名的是被排除而沒掃的檔，照舊 exit 2。
- **一個刻意做大的檔可以讓「Did you mean」的建議花上平方的時間**（N 個懸空鍵 × 全樹的鍵名，沒人用的鍵再一次）。
  現在一次分析有固定的工作量上限：超過就整批不附建議，主控台印一句 `note:` 說幾筆沒附。
  finding、等級與退出碼都不變，只少了那半句建議；真實專案用到的是上限的零頭。JSON 沒有加欄位。
- **自動撿到設定檔時 stderr 那句 note 漏講了它能改什麼**：現在點名嚴重度、壓制、門檻、掃哪些檔（`exclude`、`includeTests`）、
  `externalDictionaries`、方言與主題檔，不只「嚴重度、壓制、門檻」。
- **Action：`upload-report: false` 時，PR 留言被截短的那一句還是叫人去 artifact 看全文**。現在說全文沒有留下、要開 `upload-report`。
- 文件：`docs/config-schema.md` 說函式庫裡解析不到的引用「再降一級」—— 其實是固定的 warn／info、不看 `severities`；
  兩份 README 說設定檔放在掃描資料夾「旁邊」—— 自動撿的是資料夾**裡面**那一份；
  `docs/audit-2026-12-24-surface.md` 是當時的快照，開頭補了一段列出已經不成立的幾條。

### Security
- **進版控的輸入檔與掃描根不再跟著 checkout 裡的連結走**（見上面 Upgrading）。以前被稽核的分支把 baseline、情境清單
  或 `root:` 那個資料夾換成連結，工具就去讀 runner 上別的檔或資料夾：檔存不存在、JSON 解析器卡住的頭幾個字、
  別的資料夾裡的鍵名與路徑，會進到 log、註記、報告 artifact 與 PR 留言；連到一個讀不完的裝置會讓整次執行掛掉。
  檢查從包含它的那三個資料夾裡最外面的一個開始，一段一段看；讀不到屬性就當成是連結（fail closed）。

## [0.7.0] - 2026-12-26

2026-12-24 全面稽核找到的問題，一次修完。

### Upgrading
- **Action 沒寫 `version` 時，裝的是跟這一版 Action 一起發的那一版工具，不再是 NuGet 上最新的。**
  以前 `uses: …@vX.Y.Z` 而沒寫 `version:` 的 workflow，今天跑和下個月跑可能裝到不同版的工具 ——
  什麼都沒改，判定卻自己變了，新工具也可能不認得這一版 Action 傳的旗標。
  寫了 `version:` 的照舊裝你寫的那一版。要跟著最新的走，寫 `version: '0.*'` 這種範圍。
  `scripts/verify-readme-facts.sh` 多守一件事：`action.yml` 的預設版本 = CHANGELOG 最新的已發佈版本（`--update` 一起改）。


- **`summary.configOverrides` 會比以前常是 `true`。** 設定檔（或命令列）寫了 `dialect`、`failOn`、`themeFiles`
  的話，它現在也算「有非預設設定」。被掃的樹裡自動撿到的設定檔寫了這幾個欄位，stderr 也會印那句
  `note: using '…' found in the scanned tree`。結果（finding 與退出碼）不變。
- **壞掉的 baseline 現在是 exit 2，不再默默當成空的。** `entries` 缺了、不是陣列、或裡面有不是字串的
  東西（以及根本不是 JSON 物件的 baseline）以前一條都不壓、exit 1；現在是 exit 2 並說
  「regenerate it with --write-baseline」。`--write-baseline` 寫出來的檔一直都是對的形狀，手改過的才會碰到。
- **`themeFiles` 裡不認得的鍵現在是 exit 2**（例如打錯字的 `"drak"`），跟頂層不認得的屬性同一條規矩。
- **`--rules` 只收 `--config` 與 `--lang`。** `--min-coverage`、`--fail-on`、`--dialect`、`--include-tests`、
  `--show-info`、`--expect-fingerprint`、`--expectations` 以前被靜靜忽略（exit 0），現在是 exit 2
  （四件套一致）。想在目錄裡看別的門檻，用 `--config`。
- **結果不可信（exit 3）時 `--write-baseline` 不再寫檔**，改印 `baseline not written`（四件套一致）。
  以前照寫、然後 exit 3 —— 把「工具沒看到」凍成「沒有債」，下一次每一筆都被當成新的。
  CI 上如果你靠 exit 3 那一次產 baseline，先讓結果可信（或明寫 `--min-coverage`）再產。
- **輸出路徑的資料夾不存在是 exit 2，不再替你建**（`--json`、`--sarif`、`--html`、`--md`、`--write-baseline`；
  四件套一致）。`--json out/r.json` 而 `out/` 不存在的話，先建好資料夾。檢查在分析之前，所以很快就失敗。
- **報告檔全部一起寫、或一份都不寫。** 任何一份拿不到寫入權（唯讀、被別的程式開著）就 exit 2、
  其他的也不寫。以前前面的 JSON 已經落地（記著 `exitCode: 1`），行程卻是 exit 2。
- **`--msbuild`：error／warning 跟著 gate 走**（`--fail-on warn` 擋下的 warn 級是 error），寫 baseline 的那一次
  沒有 error，exit 3 時最後多一行 `XamlKeys : error XK0100: the result is not trustworthy (exit 3)`
  （另外三支的 XC0003／XF0003／XA0003；這支的 XK0003 早就是 dangling-dynamic，所以挑了 `XK00xx` 之外的號碼）。
  在 VS 錯誤清單或建置 log 上 match 診斷的，要認得這一行。
- **`--screen` 的情境清單：缺 `requiredControls`、缺 `scenarioFormatVersion`、或版本不是 1 都是 exit 2**
  （照共用的 `schemas/scenario.schema.json`；四件套一致）。以前缺 `requiredControls` 是 exit 0 加一句
  「沒有東西在擋短紀錄」，`scenarioFormatVersion` 根本不讀。舊清單補上 `"scenarioFormatVersion": 1`；
  真的什麼控制項都不要求的話，明寫 `"requiredControls": []`（照舊 exit 0，第一行照舊說出來）。
- **Action 在 `$RUNNER_TEMP` 底下的空資料夾裡安裝工具，不再讀 repo 裡的 `nuget.config`。** 靠 repo 的 `nuget.config`
  指到私有來源裝工具的，改放到 runner 的使用者層級 NuGet 設定（`~/.nuget/NuGet/NuGet.Config`、
  `%APPDATA%\NuGet\NuGet.Config`）。理由見下面 Security。
- **設定檔 `externalDictionaries` 的路徑是網路或裝置路徑時是 exit 2**（開頭是分隔符、第二個字是分隔符或 `?`：
  `\\host\share`、`//host/share`、`\\?\UNC\…`、`\\.\…`、`\??\…`；四件套同一條規則）。以前這些被忽略（維持 external）——
  也從來沒碰到網路：組合後的完整路徑在任何檔案系統呼叫之前就被「只收掃描根底下」那道白名單擋掉，這一點沒變。
- **`--exclude ""`（與只有空白的值）是 exit 2**（四件套一致）。比對是「路徑含有這段」，空字串會排除整個專案。

### Fixed

- **被掃的樹裡的設定檔寫 `dialect`，工具一句都不講**（`Config.HasOverrides`）。
  WPF 專案引用 WinUI 才有的框架鍵（`{StaticResource TextFillColorPrimaryBrush}`）是 fail 級的
  `dangling-static`；PR 自帶一份只寫 `{ "dialect": "winui" }` 的 `xamlkeys.config.json`，
  那個鍵就變成「框架提供」、exit 1 變 exit 0 —— 而「found in the scanned tree」那句 note 與
  `summary.configOverrides` 都看不到它（`failOn`、`themeFiles` 也一樣漏了）。
  `docs/config-schema.md` 寫的「任何非預設值 → `configOverrides: true`」現在是實話。
- **那句 note 會把你自己的旗標算到設定檔頭上。** 一個 `{}` 的設定檔加上 `--exclude zzz`
  就印「它改了設定」。現在只看設定檔本身。
- **型別寫錯的設定檔或 baseline 會讓工具崩潰**（未處理例外，Windows 上退出碼 -532462766，不在 0–3 之內）：
  `{"severities":{"unused":1}}`、`{"externalDictionaries":[1]}`、`[]` 當 baseline、`--config` 指到資料夾……
  現在一律 exit 2、訊息指到欄位。自動撿到的設定檔來自被掃的 PR，所以以前 PR 作者可以讓稽核崩潰、
  一份報告都不出（閘門仍是紅的，不是假綠燈，但「2 = 設定或輸入錯誤」那條約定破了）。
- **`--rules --min-coverage 50` 照印「At least 80%」**：目錄跟同一組旗標實際跑出來的 gate 不一樣，
  README 卻說分析用的輸入一律拒收。見上面 Upgrading。
- **不可信的理由把門檻四捨五入成整數**：`--min-coverage 85.5` 印成「minimum 86%」，而 `--rules` 印 85.5%。
  現在兩邊都印 85.5%。
- **`--rules` 還說「四件套裡只有這一支讀得比 WPF 多」**（中英都是）。兩份 README 在 #41 就改掉了 ——
  另外三支現在也讀 WinUI／Avalonia／MAUI；這支是唯一連 Xamarin.Forms 都讀的。
- **中文的 `--rules` 印出字面的 Markdown `**`**（主控台不是 Markdown）。改用「」強調。
- **`--help`、`--rules` 把 exit 3 講得太窄**：漏了「XAML 檔讀不進來的太多」那一道（同一個 `--min-coverage`）。
  `--help`、`--rules`、兩份 README 的選項說明與 Action 的 `min-coverage` 說明都補上了。
- **JSON 報告記著 `exitCode: 1`，行程卻是 exit 2**（後面的 `--sarif`／`--html`／`--md` 寫不出去時）。見上面 Upgrading；
  `docs/report.schema.json` 的 `exitCode` 現在寫明只會是 0、1、3。
- **Markdown 報告第 3 行（XamlAudit 合併留言那張表的一格）跟另外三支不同形狀。** 現在是
  `:x: **FAIL** &middot; **1 fail**, 0 warn, 0 info &middot; …`，exit 3 寫 `:warning: **NOT TRUSTWORTHY** (exit 3)`，
  其他碼照實寫 `exit N`；中文跟 XamlFit 同一套字（「沒通過」「結果不能信（exit 3）」，以前寫「不通過」）。
  另外三支用 emoji 與 `·`；這支的輸出一律 ASCII，所以用 GitHub 短碼與 `&middot;`，在留言裡算繪出來一樣。
  拿 `:x: **FAIL**` grep 的照樣對得上；拿 ` - **` 當分隔切欄的要改。
- **`--screen` 一次都沒判定到時，exit 3 卻一個字理由都沒有。** 現在 stderr 印
  `result is not trustworthy: no recorded lookup could be decided (...)`（`--lang zh-Hant` 有中文）。
- **`--only` 之下 `summary.unusedDefinitions` 與結尾「the N unused finding(s) cover M definition(s)」還是全專案的數字**，
  `--only` 一個沒有 unused 的資料夾也會印「the 0 unused finding(s) cover 22 definition(s)」。現在跟著留下來的 finding 縮
  （同 baseline 濾掉時的算法）。解析率、檔數、鍵數這些計數器照舊不縮。
- **`--msbuild` 在 exit 3 時一行「不可信」都沒有，而且在判定退出碼之前就印**，VS 的錯誤清單是乾淨的。見上面 Upgrading。

### Security

- **PR 可以用自己的 `nuget.config` 換掉 Action 裝的工具。** 安裝那一步在 workspace（PR 的內容）裡跑
  `dotnet tool install`，NuGet 會讀到 PR 放的 `nuget.config`：指向自己的來源，就能裝上一支什麼都不稽核、
  exit 0 的同名同版號假工具（釘了 `version` 也一樣），而且是在你的 job 裡執行 PR 的程式碼。
  現在在 `$RUNNER_TEMP` 底下的空資料夾裡裝；CI 在 workspace 放一份壞的 `nuget.config` 照樣裝得起來。
- **發版 workflow 把 step output 直接貼進 `run:`**（版本字串、NuGet 臨時金鑰）。改成經由 `env:` 進 shell；
  `HostileInputTests` 現在連兩支 workflow 一起掃。job 沒有拆、步驟順序沒動。
- **專案檔（`.csproj`／`.vbproj`／`.projitems`）的 DTD 實體會被展開。** 讀 `<Link>` 與共用專案時用的是
  `XDocument.Load(path)` 的預設設定 —— XAML 早就鎖了，專案檔沒有。實測 `Link="&lnk;"` 真的被解成實體的值。
  現在跟 XAML 同一套：`DtdProcessing = Prohibit`、`XmlResolver = null`、同一個巢狀深度上限；有 DTD 或太深的
  專案檔跳過不讀（它連進來的字典變成解析不到的合併，覆蓋率那道門看得到）。SECURITY.md 一併寫明。
- **2026-12-25 資安掃描：PR 能讓稽核卡住、當掉，或跟著連結讀寫根外面的檔。** 一次修完：
  - **跟著連結走的四個地方**：code-behind 的候選檔、`Directory.Build.props`、掃描根裡自動撿到的
    `xamlkeys.config.json`、報告與 baseline 的輸出路徑。前三個現在跟合併路徑走同一道檢查
    （根底下、沒有任何一段是連結）—— code-behind 與 `Directory.Build.props` 是連結就當成沒有。
    ⚠ **兩種新的 exit 2**：自動撿到的設定檔是連結（或在連結底下）時 exit 2 並說明（不默默跳過：
    設定檔可能在收緊門檻）；要用它就 `--config` 明寫。`--json`／`--sarif`／`--html`／`--md`／`--write-baseline`
    的路徑**本身**是連結時 exit 2、不寫；路徑在**掃描根底下、或目前目錄底下**的話，從那裡到檔的每一段資料夾
    也都不能是連結（PR 可以把 checkout 裡的 `reports/` 換成連結 —— 掃的是 `src/`、報告寫在 checkout 根的情形也一樣）。
    掃描根**自己**是連結、或 checkout 的根（往上最外層有 `.git` 的資料夾）到掃描根之間有一段是連結時，
    報告也不寫在它底下（目前目錄不在 checkout 裡時也一樣）；報告寫在 checkout 底下別處時，從 checkout 的根開始逐段查。
    兩者外面的中間資料夾是連結照舊可以，例如 macOS 的 `/tmp`。
  - **讓行程直接死掉的**（退出碼不在 0–3）：合併鏈很長時查找一層一個 stack frame（現在用自己的堆疊）、
    屬性值裡幾萬層 `{StaticResource {StaticResource …}}`（超過 64 層的那一段算成看不懂的引用，有計數）、
    專案檔 `ProjectReference` 裡的 NUL 字元、`--lang zh-Hant` 時特製鍵名讓翻譯樣式逾時
    （逾時就照英文印）、專案檔屬性一層層互相展開成十億個字（超過上限就不展開，維持解析不到的合併）。
  - **平方以上的成長**（PR 寫得夠大就讓 CI 卡到逾時）：C# 掃描（行號、每個類別／型別／字一支樣式、
    未閉合的泛型）、XAML 掃描（自訂元素堆疊、XmlnsDefinition 清單、ignore 註解、扁平的子元素、
    有鍵資源的內容指紋）、作用域查找、組字樣式比對、相近鍵名建議、UserControl 宿主遞迴、專案歸屬查詢、
    `.projitems` 重複匯入。全部是換演算法，**判定沒有變** —— 沒有加檔案大小上限或逾時（那會默默改結果）。
    作用域查找不再替每本字典攤平一份它合併進來的全部鍵（長合併鏈會吃掉好幾 GB），找不到的鍵也不會每次都把合併圖走一遍；
    組字樣式的索引只在分岔處有節點，很長的開頭／結尾不再一個字一個節點。
  - 檔名裡的 `%41` 這種字以前被當成 URI 解碼，讀到的是另一個檔；現在讀的就是列舉到的那個。
  - 內部的 `KeyDefinition.ContentHash` 改成 SHA-256 的十六進位（以前是整段序列化的內容），
    只拿來比相等，報告裡沒有它；命名空間前綴不同、指的是同一個命名空間的兩份定義現在算一模一樣。

## [0.6.0] - 2026-12-17

### Added
- **`exitCode` 進 JSON 報告。** 工具回給 shell 的那個數字，現在也寫在它產的報告裡。
  以前只有 Markdown 報告拿得到它，JSON 的消費端只能自己從 `coverage` 跟 `--min-coverage`
  重算 —— 那是閘門規則的第二份副本，而兩份副本會漂開。
  新增欄位，`schemaVersion` 不變（消費端本來就要忽略不認得的欄位）。
  ⚠ 報告是在**退出碼算好之後**才寫的，順序不能反過來。
  （XamlFit 的 `budget` 報告一直都是這樣，兩支現在一致。）

### Fixed
- **語料腳本把網路斷線講成「這個 repo 不見了」**（維護者用，套件內容沒變）。
  `scripts/corpus-run.sh` 抓失敗時一律印
  `fetch failed (repository gone or commit unreachable)`。⚠ 2026-12-16 有一次 **15 個專案**
  同時這樣報，重試兩輪之後 109 個全部抓回來，**一個都沒真的消失** —— 那句話會讓人去改
  `docs/corpus.tsv`（把「不見的」專案刪掉），而那是把實話刪掉。
  現在先重試三次（斷線是暫時的），真的還是失敗就去問遠端：遠端答得出來就講
  「commit 抓不到（被 force-push 或分支刪了？）」，整個答不出來就講
  「網路，或者 repo 真的不見了 —— 動 `docs/corpus.tsv` 之前先重跑」。
  兩個分支都拿真的遠端驗過。
- **語料比對的退出碼改從報告讀，不再讀另外那個 `.exit` 檔**（維護者用）。
  舊做法有個假綠燈的洞：這一輪跑掛掉時舊的 `.exit` 會留在原地，
  `corpus-compare.mjs` 照樣拿它來比，然後印「沒有差異」。
  現在跑掛了就沒有報告，比對會說 `no output`。報告有但沒有 `exitCode` 也當缺漏
  （那代表報告是舊版產的）。兩種情形都變異驗過。
- **根元素帶前綴的檔不再被當成別的框架**（`XamlScanner`）。
  `<local:HomeBasePage xmlns="http://xamarin.com/schemas/2014/forms" xmlns:local="clr-namespace:Demo">`
  的根元素住在 `clr-namespace:` 那個命名空間裡，所以舊版只比根元素自己的命名空間時，
  這個檔不算 Xamarin.Forms 也不算 Avalonia。後果有兩個：Xamarin.Forms 框架自備的六個裝置樣式
  （`TitleStyle` 等）會被報成懸空（**假紅燈**），而 Avalonia 的 shadowed 說明會寫成 WPF 的解析順序
  （判定不變，只有措辭）。現在**宣告的預設命名空間**也會被讀。
  ⚠ 升級之後 **finding 可能會少**：如果你的 Xamarin.Forms 專案每一個 XAML 的根元素都帶前綴，
  那些裝置樣式的 `dangling-dynamic` 會消失 —— 它們本來就是假的。
  109 個公開專案（21,506 個 XAML／AXAML）裡這個形狀有 337 個檔，而修正前後**109 份報告**
  （連人讀的輸出）**逐位元組相同** —— 全量跑過，不是抽樣：那些專案的專案目錄裡都有至少一個
  根元素沒帶前綴的 Xamarin 檔，而 `IsXamarinFormsDeviceStyle` 有**專案層級的退路**。

### Added
- **語料補了一個真的會踩到上面那條的專案**（`docs/corpus.tsv`，109 → 110）。
  原本的語料對那條修正是**瞎的**（見上面那段：全量逐位元組相同），所以擋著它不回歸的只有單元測試。
  補的是 `secondopinion`（[felipetozato/SecondOpinion](https://github.com/felipetozato/SecondOpinion)）：
  `LoginPage.xaml` 的根元素是 `<ui:ContentPageBase xmlns="…forms">`，而共用程式碼那層
  **沒有任何 `.csproj`**（只有 Droid／iOS 兩個），所以 `ProjectDirOf` 回 null、專案層級的退路救不到。
  修正前它報 2 筆假的 `dangling-dynamic`（`TitleStyle`、`SubtitleStyle`），修正後 0 筆。
  ⚠ 這個樣本**實證過擋得住**：拿修正前的版本跑這張 110 列的表 → exit 1、`secondopinion: findings 0 -> 2`；
  同一個版本跑補之前那張 109 列的表 → exit 0。
  ⚠ 這個形狀**很稀有，而稀有的原因就是那條退路**：照條件在 GitHub 上撈、實際 clone 跑過 **19 個**
  根元素帶前綴又引用裝置樣式的公開專案，只有這 1 個新舊版不同。
  ⚠ **Avalonia 那一半還是沒有語料樣本**：它只改 shadowed 的措辭，要有樣本就得找到「根元素帶前綴的
  Avalonia 檔又正好是某個鍵被蓋掉的那一邊」。撈過 300 個含 `x:Key` 的 `.axaml`，符合根元素形狀的
  只有 4 個、每個只定義 1～2 個鍵，實跑都沒有差異。那一半仍然只有單元測試守著。

### Upgrading
- **Findings can disappear, and the ones that go were never real.** A XAML file whose root
  element carries a prefix is now classified by its **declared default namespace**, so a
  Xamarin.Forms project whose every root is prefixed stops having the framework's own six
  device styles (`TitleStyle` and friends) reported as `dangling-dynamic`.
  ⚠ Measured over 109 public projects (21,506 XAML/AXAML files): the shape occurs in **337
  files**, and **all 109 reports are byte-for-byte identical** before and after — every one of
  those projects has at least one unprefixed Xamarin root, and `IsXamarinFormsDeviceStyle` has
  a project-level fallback. So the drop only shows up in a project where *every* root is
  prefixed; we have not seen one in the wild.
  ⚠ With a baseline, the vanished entries show up as paid off. **Do not read the drop as
  progress — they were false alarms.**
- **The Avalonia `shadowed` explanation stops describing WPF's resolution order** on those
  files. The verdict does not change, only the wording.

## [0.5.0] - 2026-12-15

### Changed
- **The shared screen format moved, so the copies here moved with it** (upstream
  [cornhsu-xaml-audit#19](https://github.com/HSU-YU-MING/cornhsu-xaml-audit/pull/19)).
  `schemas/screen.schema.json` and `samples/shared-screens/expectations.json` are byte-identical
  copies of upstream's, and `scripts/verify-shared-format.sh` (CI runs it) compares them against
  upstream's `main` — so this change was **not optional**: all four consumers went red the moment
  upstream merged. What moved:
  - `text.availableHeight` (optional, new): the real vertical counterpart of `actualWidth` — the
    vertical intersection of every ancestor's bounds. `screenFormatVersion` stays **1** (an optional
    addition only). **No sample carries it**, so nothing this tool reads changed by a single bit.
  - `descriptions` on `requiredWidth` / `actualWidth` / `actualHeight` / `clipped`, which had none.
    ⚠ `actualWidth` and `actualHeight` are a **false pair**: the first is how wide the text can
    actually be seen (ancestor intersection), the second is the height the text itself laid out to —
    so `lineCount` × line height **equals** it, an identity, not two numbers to subtract.
  - `controls[id].textContrast` in the scenario list, and the same key **blocked** in the screen data
    so a recording cannot declare its own exemption. **This tool does not read it yet** — see below.
- **The drift gate now watches a third file**, `schemas/scenario.schema.json` (new upstream, the
  scenario list's own schema, `scenarioFormatVersion` 1). Upstream left that gap open on purpose;
  closing it meant editing all four scripts in the same change as copying the schema, which is this
  one. Proven by mutation: corrupting the local copy makes the gate report exactly one DRIFT.
- **The untrustworthy reason for a project with no resource keys no longer blames the scan root.** It
  used to read `no resource keys were found -- the scan root may be wrong`, which is misleading in the
  one case it fires: the tool found XAML files and read them. A genuinely wrong path is caught by the
  reason above it (`no XAML files were found`). It now says how many files it scanned and gives both
  real possibilities — this project defines no keys, or the scan root points at a folder that has views
  but not the dictionaries that define their keys. Those lead to different next steps.

  The old sentence had no Chinese translation, because the translation-coverage tests walk the
  sentences the fixtures actually print and nothing produced this one. Both languages are now verified
  by a real run.

### Added
- **`--rules` now says which frameworks it reads, and how they differ.** This is the one tool in the
  set that reads more than WPF — `WPF, WinUI/UWP, Avalonia, Xamarin.Forms, .NET MAUI` — and the reason
  it can is
  that a resource key is resolved by rules that are readable in the XAML itself. The section names the
  differences, because they are **part of the verdict** rather than a support table: WPF and Avalonia
  resolve a merged key to the *last* dictionary merged, WinUI/UWP resolves in the *inverse* of
  declaration order, and Xamarin.Forms' device styles are keys the framework itself defines, so a
  reference to one is not dangling. It follows the dialect of the dictionary it is reading, not of the
  run — one tree can mix them.

  **.NET MAUI's namespace is recognised, so its files are read rather than skipped — and as of
  2026-12-15 its resolution order has been checked against the framework** instead of inherited from
  `XamlDialect.Wpf` on a family resemblance. Checked against `dotnet/maui` at the commit
  `docs/corpus.tsv` pins (`src/Controls/src/Core/ResourceDictionary.cs`):
  `TryGetMergedDictionaryValue` walks the collection backwards, so the last dictionary merged wins —
  WPF's rule — and `_innerDictionary` is consulted before anything merged. **The behaviour was
  already correct, so no finding changes**; what changed is that it is now a verified claim rather
  than an assumption, pinned by `MauiResolutionOrderTests` (mutation-tested: mapping MAUI to `WinUi`
  turns two of its four red, and the other two are dialect-independent on purpose, to tell the two
  kinds of failure apart).

  One layer is still not modelled, and it is **not MAUI-specific**: a `ResourceDictionary` carrying
  both a `Source` and its own `MergedDictionaries`. MAUI ranks that `Source` above every merged
  dictionary; this tool ranks it below them. 0 of 3,666 XAML files across the seven MAUI-family
  corpus projects write that shape, so no rule claims it either way — and settling it would mean
  knowing what WPF does with the same shape, which is runtime semantics this tool cannot observe.

  **The order rule has not yet had to decide a winner anywhere in the corpus.** 169 merge lists hold
  355 dictionaries (350 of them readable, 98.6%), and not one list defines the same key in two of
  them. So what this check removes is a *latent* wrong answer rather than one that is firing — which
  is also why no finding changes. A rule that has not fired is not the same as a rule that is wrong.
- **`--rules`: print what this tool reports, without analysing anything.** The last of the four
  tools' CLI differences. Needs no path — someone typing it does not yet know what to scan — and it
  rejects every analysis input rather than ignoring it.

  Each kind carries its MSBuild id, its JSON slug, its default severity and **what happens if you
  ignore it**, because the decision being made is "should this stop CI" and that depends on the
  consequence, not the definition. `(?)` marks the kinds where the tool itself may be the one not
  seeing enough (`out-of-scope`, `unused`, `external`) — not "ignorable", but "check this tool's
  field of view before blaming the code".

  It then prints the trust gate (the coverage floor behind exit 3) and the three loosening paths that
  are always counted, each one a reason a key counts as used without a real lookup having been seen.

  With `--config` it prints that file's values, and an overridden severity shows both the effective
  and the default one: printing only the effective value would suggest `unused` always gates, and
  printing only the default would make the catalogue disagree with the gate this run applies.

  Every id, slug and default severity is read from `Report.RuleId`, `Finding.KindSlug` and
  `Config.DefaultSeverity` rather than copied, so a rename cannot leave the catalogue disagreeing
  with the JSON. 13 tests, one of which walks every enum value — a new kind without a consequence
  fails the build.

  **The catalogue is bilingual**: `--rules --lang zh-Hant` prints it in Traditional Chinese. The ids,
  slugs, severities and framework names stay English — they are identifiers, the JSON, SARIF, baseline
  keys and CI scripts match on them, and a double-width translation would break the columns.

  It deliberately does **not** go through `Zh`, the table this repo's report translation uses. That
  table exists because most of a report's sentences print only when some counter is non-zero, so
  finding them means scanning the source; the catalogue prints all of itself on every run. English and
  Chinese therefore sit side by side in the same `Lang.T` call, which keeps them from drifting apart
  and lets each language wrap its own way — Chinese is double-width, so wrapping it at the English
  line breaks leaves every line half a sentence. The gate is the other way round from the report's:
  a line that comes out **identical in both languages** must be one of the identifier rows, so adding
  English prose without Chinese fails the build. This brings it level with XamlA11y's `rules`.
- **`--only <file|folder>`: report only part of the project** (repeatable). The last path-filtering
  difference between the four tools in the set — `--exclude` was already here.

  The two are different mechanisms on purpose. `--exclude` keeps paths out of the **scan**; `--only`
  still analyses the whole project and narrows the **report**, because dictionaries, the places keys
  are defined and the places they are referenced are spread across it — analysing one file alone would
  report every key in it as dangling. So in an `--only` run the findings come from what you named while
  the counts and the merged-dictionary coverage stay project-wide (that coverage is the exit-3 gate;
  narrowing its denominator to one folder would leave it guarding nothing). The run prints the active
  `--only` and that caveat to stderr, so the two kinds of number do not look like a contradiction.

  `--only` is deliberately **not** a config key: "only look here this time" is a momentary intent, and
  in a config file it becomes a permanent shrinking of the report that nothing shows.

  Two interactions are blocked or suppressed, both because they would destroy real information:
  `--only` with `--write-baseline` is **rejected** (a baseline written from a partial run forgets the
  debt everywhere else, and it is a version-controlled file), and `--only` with `--baseline --stale`
  does **not** list stale entries — with findings narrowed to one folder, every entry elsewhere looks
  gone and the message would tell you to tighten the ratchet, which would delete real debt. It says why
  it is staying quiet instead. An `--only` that matches no file is **exit 2**, never a green run with
  no findings. `--screen` rejects it (no XAML paths to filter there).

  10 unit tests on `AnalysisResult.KeepOnly` and 4 CLI contract tests.
- **`--lang en|zh-Hant`: Traditional Chinese for the console, the Markdown summary and the HTML report.**
  Same flag, same two ids and the same three outputs as XamlA11y -- the four tools are meant to stand in
  the same place, so this is not a new idea, it is the one that was missing here.

  **JSON, SARIF and MSBuild output stay English, and stay ASCII.** Those are read by programs
  (CI, Visual Studio's error list); a consumer should not have to know which language the user picked.
  `ChineseTests.The_machine_readable_outputs_stay_ascii_in_chinese` guards that, next to the existing
  `OutputContractTests` which guards the English half.

  **A missing translation cannot be left to the eye.** The console can print 35 different `note:` lines,
  most of them only when some counter is non-zero, so the guard sets **every** counter and asks the
  translation table for each line that comes out (`ChineseTests.Every_note_the_console_can_print_has_chinese`).
  Add a note and forget to translate it and the build goes red -- otherwise only Chinese readers would see
  it, and they would assume that line was always English.

  Two things measured on the way (2026-12-10), both written into `Zh.cs` so they are not rediscovered:

  - `RegexOptions.NonBacktracking` **reports a successful match with empty capture groups** for these
    patterns (escaped literal text plus `(.+?)`), greedy or lazy, with or without `Singleline`. It throws
    nothing: every number simply disappears from the Chinese sentence. A match timeout is used instead.
  - The old rule "console output must be ASCII, because cp950 mangles an em dash" is about a different
    encoding: cp950 round-trips both Chinese and `--` fine here. So the ASCII rule now applies where it
    is load-bearing -- the machine-readable outputs -- and the English console text, which has no reason
    to leave ASCII.

    ⚠ **An earlier draft of this entry claimed that .NET writes UTF-8 whenever output is redirected,
    whatever the console code page is. That is wrong**, and it was corrected the same week: at
    `chcp 437`, with stdout going into a pipe, every Chinese character came out as `?`. On Windows .NET
    encodes redirected output with the **console** code page, so the CLI now sets
    `Console.OutputEncoding` to UTF-8 itself -- see the fix below.

  **The Chinese report now really comes out in Chinese on Windows.** Picking a language other than
  English makes the CLI set `Console.OutputEncoding` to UTF-8 without a BOM (failures are swallowed:
  output that looks ugly must never change an exit code). Without it, Windows uses the OEM code page --
  437 on GitHub's runners -- and the whole report came out as `?`: the **translation was fine, it was
  lost on the way out**, which reads exactly like a translation that was never done. The English path is
  untouched, so the frozen demo output is byte-for-byte the same; the em dash and arrows in the English
  report are still mangled on such a console, which has been true since 0.1 and is not bundled in here.

  `CliContractTests.The_chinese_report_really_comes_out_in_chinese` **runs the CLI** and reads what comes
  back. The source-scanning guards could not see this: they work inside the process, and the mangling
  happens on the way out. It was proved to bite by deleting the line, rebuilding and running the test at
  `chcp 437` (red), then restoring it (green). ⚠ On a console whose code page can print Chinese the test
  passes either way -- the Windows CI job is what actually holds this.

  *簡單說：多一個 `--lang zh-Hant`，主控台、Markdown 與 HTML 可以講中文；JSON／SARIF／MSBuild 不變，
  因為那是給程式讀的。漏翻會讓測試紅。Windows 的主控台還要自己設 UTF-8，不然中文整片變問號。*
- **A second entry that reads what the running app actually looked up.** `--screen <path>`
  (repeatable, one file per theme) with `--expect-fingerprint <path>` and `--expectations <path>`
  reads the shared screen format's
  `controls[].resourceLookups` and reports to the console only. A lookup the exporter recorded as
  `NotFound` is a violation and gates; everything else is counted and never gates:
  `reported-unknown` (the exporter could not tell), `key-never-observed` (something references the key
  statically but this run never reached it — a dialog nobody opened), `no-lookup-section` (this exporter
  does not record lookups) and `no-lookup-reached` (the section is there but empty).

  The report is per lookup, not per key: a key found in the light theme and missing in the dark one
  points at the dark lookup, because pointing at the key sends people to edit a definition that is
  perfectly fine in light. A key referenced from several places lists every candidate instead of
  picking one, and a key whose name is built at runtime still reports the failure, just without a
  source location.

  A scan root is still required — the static references are what link a recorded lookup back to source.
  `--fail-on` has no effect here (a recorded failure has one level), and the report flags
  (`--json`, `--sarif`, `--html`, `--md`, `--msbuild`, `--baseline`, `--write-baseline`, `--stale`)
  are a usage error with `--screen` rather than being silently ignored. A fingerprint that does not
  match, or a run that decided nothing at all, is exit 3.
- **`--expectations <path>`: the version-controlled scenario list, and it is required with `--screen`.**
  Reads `scenario`, `requiredControls` and `requiredRules.XamlKeys` from the shared format
  (upstream sample: `samples/screens/expectations.json`).

  **Why it is not optional.** The recording comes from the exporter, and the exporter also decides
  how many controls to put in it. Leave one out and this tool simply sees nothing for that control:
  no violations, exit 0. Verified on 2026-12-09 by dropping one of the two controls from the demo
  recording -- exit 0, with a **matching fingerprint**, because the fingerprint records the commit,
  the exporter and the hashes of the input files, not how many controls were handed over. So the
  controls that must be there are named in a version-controlled list, not by the data under audit.

  - A recording missing a required control is **exit 3** (the result cannot be trusted), and every
    missing id is named. The unit here is the version-controlled list -- one absent entry means it
    really was not handed over -- which is why this is exit 3 and not one of the `LookupGap` counters
    that never gate.
  - A list whose `scenario` does not match the recording is **exit 2**: the files are readable, they
    were just paired wrong.
  - A list that asks `requiredRules.XamlKeys` for a rule this version does not have is **exit 2**.
    Other tools' columns are ignored, so one table really can be shared by all four.
  - A list with no `requiredControls` at all is accepted (upstream has no schema for this file and
    does not declare the field required), but **the first line of the report says so**: nothing is
    checking for a short recording. It is deliberately not exit 3 -- a gate that fires every day for
    projects whose list omits the field is a gate that gets switched off.

  Only the console output changed (one new first line), gated by `scripts/verify-screen-sample.ps1`.
- `Analyzer.Run` takes an optional `collectReferences`; with it, `AnalysisResult.CollectedReferences`
  holds every reference. Off by default — on a large project that is tens of thousands of entries.
- Both READMEs document the new entry with a real pasted run, gated by
  `scripts/verify-screen-sample.ps1` (with `-Update`) so it cannot go stale, and
  `samples/demo-screens/` holds the two theme recordings it uses.
- `samples/shared-screens/` now vendors XamlAudit's own regression samples byte for byte, and the
  new tests take their expected verdicts from the vendored `expectations.json` rather than from a
  second hand-written copy. `scripts/verify-shared-format.sh` checks all eight files against upstream.

### Fixed
- **`--lang zh-Hant` did nothing at all on the `--screen` entry.** `Recorded.cs` had not a single
  `L.` call, and `Zh.cs` had not one of its sentences, so asking for Chinese on the recorded-lookup
  entry was **silently ignored**: the whole report came out in English and the run exited normally.
  An unknown language id is `exit 2`, but a language this version really does have, quietly not
  applying on one entry, said nothing at all — the same class of failure one step further along.

  Fourteen lines now go through the table: the report body, plus the three
  `result is not trustworthy` verdicts.

  ⚠ **The `exit 2` messages stay English on purpose**: unreadable input, the recording and the list
  not being the same scenario, and a list naming a rule this version does not have. Those are usage
  and input errors, which follow the same rule as JSON, SARIF and MSBuild. The verdict codes, the
  column names and the position lines are not translated either — `?? lookup-disagrees`,
  `- file:line (kind)`, `reported-unknown  7` and `info …` are identifiers and positions with not
  one word of prose in them.

  ⚠ **Two tests, and the split between them is measured rather than assumed.** One scans the source,
  because most of these lines print in one branch only (several candidate reference sites, a key
  built at runtime, the two sides disagreeing, the three `exit 3` paths) — the committed sample
  prints nine of the fourteen. The other really runs the CLI in both languages, because **what
  actually broke was the wiring**, and nothing running inside the process can see that: with the
  tables full and the argument reverted to `Lang.En`, the source scan still passes and only the real
  run goes red. Verified by mutation, in both directions.

  *簡單說：`--screen` 這個入口整個沒接翻譯，挑了中文等於沒挑（整份英文、照樣 exit 0）。*
  *現在報告本體與三句「結果不能信」都有中文；用法錯誤（exit 2）與判定代號刻意留英文。*

### Unchanged

The static audit gives exactly the same results: the three in-house baselines are byte for byte
identical and no existing test case was changed. `AnalysisResult.Untrustworthy` was split so that the
merge-resolution floor (which is only about `unused`) stays in it while the reference-completeness
checks are also callable on their own; the order the reasons are reported in is unchanged.

## [0.4.1] - 2026-11-24

**Upgrading**: only the GitHub Action changed; the tool gives the same results as 0.4.0.
If your workflow writes `root` in one of the ways below, or your XAML is in a folder whose name
needs encoding, code scanning alerts move to the right file: expect the ones at the old path to close and new ones
to open.

### Upgrading
- 原本 exit 0 或 1 的 `--screen` 執行，如果紀錄解析到了這支工具判為懸空的鍵，現在會是 **exit 3**。
  那是真的對不上，要先查是哪一邊錯 —— 多半是這支工具有盲點（外部字典、程式載入的字典、
  組出來的鍵名），修的地方在靜態那一側，不是把紀錄改掉。
- `LookupAudit.Run` 多了第三個必要參數 `staticallyDangling`（函式庫使用者才會碰到）。
  刻意沒有預設值：給空集合等於關掉對帳，而那要是一個看得見的決定。

### Fixed
- **`--screen` 入口真的拿靜態判定對帳了（之前是匯出端的一面之詞）。** 這個入口一直都收著靜態引用，
  但只拿來當「鍵 → 原始碼位置」的索引 —— 這支工具對同一個鍵的判定（包含 fail 級的 `dangling-static`）
  放在旁邊從來沒有被比過。現在紀錄說查到了、而這支工具說「整棵樹都沒有定義它」的時候，
  報告會印 `?? lookup-disagrees` 並 **exit 3（結果不能信）**，照 XamlFit 的
  `measurement-disagrees` 形狀 —— 不是多一筆 fail，因為錯的是這支工具不是使用者。
  ⚠ 反方向（紀錄說找不到、這支說定義得到）**刻意不算打架**：那正是 `out-of-scope` 在講的事，
  兩邊都對；做成打架的話每一個真的 out-of-scope 都會變成紅燈。
- **摘要多一行對帳率**：`cross-checked: N% of the decided lookups (x of y) had a static reference
  to compare against`，一律印、連 0% 都印。低的時候代表這份報告大多靠匯出端自己說
  （鍵名是執行期組出來的時候靜態一筆引用都沒有，那一次查找沒有第二個來源撐著）。

- **兩條 fail 級規則說的 WPF 事實改對了（判定沒變，只有說明）。** 它們是這支唯二會擋別人 PR 的判定，
  而憑什麼是 fail 全靠這兩句話 —— 2026-12-15 拿**真的編譯過的 WPF App** 量過之後兩句都要改：

  1. `dangling-static` 原本說 WPF 丟 `ResourceReferenceKeyNotFoundException`。**那是 `FindResource`
     丟的**，XAML 裡的 StaticResource 找不到鍵時丟的是 `XamlParseException`（內層「找不到名為 'K'
     的資源」）。後果沒說錯，錯的是例外名稱 —— 而那正是使用者會拿去搜當機記錄的那個字。
  2. `duplicate-key` 原本說「編譯器不擋」。**只對一半**：獨立的 `ResourceDictionary` 檔編得過
     （0 errors）、載入時才丟 `ArgumentException`「Item has already been added」；寫在同一個編譯的
     XAML 檔裡（`<Window.Resources>` 這類）則是 **`error MC3020`，建置直接失敗**。
     前者正是這條規則真正在守的那一種，也是真實專案放資源的常態寫法。

  改到的地方：`--rules` 的目錄（兩種語言）、SARIF 的 `fullDescription`、兩份 README 的規則表、
  `docs/config-schema.md`、`FindingKind` 的 XML 註解。
  ⚠ **每一筆 finding 自己的訊息本來就是對的**（`dangling-static` 的寫「on load, or for a Style
  setter the first time the property is used」，2026-11-14 實測過，而且沒點名例外），所以
  README 的凍結示範輸出一個字都沒動。

### Fixed

- **PR annotations and code scanning locations for more ways of writing `root`** (GitHub Action). The finding's
  path is relative to `root`, and the action puts the repository part in front of it. That part was wrong when
  `root` was an absolute path (`${{ github.workspace }}/src`), contained `..` (`../src` with a
  `working-directory`) or used backslashes (`src\App`), and when `working-directory` was an absolute path: the
  annotation and the code scanning alert then pointed at a file that does not exist, with no error.
- **Paths in the uploaded SARIF are URI-encoded** (GitHub Action): a folder such as `My App` is now
  `My%20App`. The CLI's own `--sarif` file did not change.

## [0.4.0] - 2026-11-24

**Upgrading**: a `xamlkeys-ignore` comment with a commented-out element or text between it and the next element
no longer suppresses that next element, and a marker without a reason right before an element is no longer
passed over in favour of an earlier one that has a reason. In both cases a finding that was hidden may come
back, and the comment is counted in `summary.invalidIgnores`: move it to the element it is meant for, or give
it a reason. A comment that only starts with the same letters, such as `xamlkeys-ignored by design`, no longer
counts as a marker. Everything else an ignore comment suppresses stays suppressed. The comment's syntax and the
JSON, SARIF and baseline formats did not change.

### Changed

- **An ignore comment stops at a commented-out element and at text.** Comments between a marker and its element are
  skipped, so that the markers of several tools can be stacked — but a commented-out element is a comment
  too. In `<!-- xamlkeys-ignore: r --><!-- <SolidColorBrush x:Key="Old" …/> --><SolidColorBrush x:Key="Next" …/>`
  the marker written for `Old` suppressed `Next`. A comment that starts with `<` now counts as an element, and
  the marker that stops there is reported with the ones that have no reason. Text between a marker and an
  element (`<!-- xamlkeys-ignore: r -->Hello<Run …/>`) is content too and stops it the same way; processing
  instructions are skipped, as before.
- **The marker has to be a whole word.** `<!-- xamlkeys-ignored by design -->` was read as a marker with the
  reason "d by design" and suppressed the next element.
- **With several `xamlkeys-ignore` markers on one element, the closest decides.** In
  `<!-- xamlkeys-ignore: r --><!-- xamlkeys-ignore --><Border/>` the second one was reported as having no
  effect while the first one still suppressed the element.

## [0.3.1] - 2026-11-19

### Fixed

- **The action installs the tool into its own folder.** It used `dotnet tool install --global`, which fails
  when the job already installed the tool globally, and on the second call in one job (which the
  `artifact-name` input says is supported). The tool now goes into `$RUNNER_TEMP/xamlkeys-tool`, cleared
  first, and that folder is put on the `PATH`. Inputs and outputs are unchanged.
- **Windows runners.** The annotations drop the carriage return that `jq` adds on Windows. The CI `action`
  job now runs on `ubuntu-24.04` and `windows-latest`, and calls the action twice in one job.

## [0.3.0] - 2026-11-19

**Upgrading**: if you use the GitHub Action, move `@v0.3.0` and `version: 0.3.0` together. The
0.3.0 action passes `--md` to the tool, which 0.2.0 and earlier reject (exit 2). The action now
comments on pull requests by default; give the job `permissions: pull-requests: write`, or set
`comment: false`. Without the permission the comment step gets a 403 and is skipped over
(`continue-on-error`); the gate is unaffected. The CLI's exit codes, JSON, SARIF and baseline
formats did not change.

### Added

- **`--md <path>`: a Markdown report for pull request comments**, shaped like XamlContrast's.
  It opens with the verdict (PASS / FAIL / NOT TRUSTWORTHY, matching the exit code), the counts per
  severity and the size of the scan; then **what the run could not see**, before any finding:
  the reason the result is not trustworthy, merged dictionaries that could not be read, files that
  failed to parse, runtime-composed lookups in C#, ignore comments without a reason, and the
  "counted as used / not gated / suppressed" counters. Then the findings grouped by severity
  (Location, Kind, Key, Message; info folded away), at most 50 rows per severity with a line saying
  how many more there are and that the full list is in the JSON report. Numbers use the invariant
  culture; the text is ASCII (GitHub's `:x:` short codes, no emoji); no timestamp.
  Every string that comes from the scanned repository (keys, file paths, messages, merge sources,
  parser messages, C# expressions) is a code span whose fence is longer than any backtick run in
  it, with `|` escaped in tables, line breaks collapsed and long values clipped, so a key named
  `[x](http://evil)`, `@someone` or `` a` [x](…) `b `` cannot become a link or a mention in the
  comment. Tests strip the code spans the way CommonMark does and check that nothing hostile is
  left, and that every table row still has four cells.
- **The Action's `comment` input** (default `true`): posts the Markdown report as a PR comment and
  updates the same comment on every push. The step is copied from the XamlContrast action: it runs
  only on `pull_request`, finds its previous comment by a marker made from `artifact-name` (each
  name keeps its own comment), pages through all comments and only edits one written by
  `github-actions[bot]`, truncates above 60,000 characters with a pointer to the artifact, and is
  `continue-on-error`. One fix over the XamlContrast step: truncation drops the last, partial line.
  Cutting at a byte count can end a line inside a code span (or a UTF-8 character), and the rest of
  that line, which is scanned text, would render as links and mentions; every line of the report
  closes its own code spans, so cutting at a line boundary is safe. The Markdown report is also
  uploaded with the JSON one.
- **CI runs the action itself** (`action` job, after XamlFit's): `uses: ./` on the demo with
  `min-coverage: 0` must fail the gate and leave a JSON report with findings and a Markdown report
  that says FAIL; `fail-on: Warn` must be refused. The tool it installs is this commit's CLI,
  packed into a local feed and pinned through `version` (the released 0.2.0 does not know `--md`),
  so the install step still runs for real.

## [0.2.0] - 2026-11-19

**Upgrading**: the GitHub Action's inputs changed; the CLI did not. `sarif` is now a switch
(`true` uploads to code scanning from inside the action, so drop your own `upload-sarif` step)
and `json` is gone: the JSON report is uploaded as a workflow artifact (`upload-report`,
`artifact-name`). The action installs .NET itself, so the `setup-dotnet` step before it can go.
`fail-on` and `min-coverage` no longer default to `fail` / `80` inside the action: left empty,
they are not passed, so the config file's `failOn` / `minCoverage` apply (the CLI's own defaults
are unchanged: `fail` and 80).

### Changed

- **The GitHub Action has the same shape as the XamlContrast and XamlFit actions** — the three
  are meant to be combinable later. Inputs: `root` (default `.`), `working-directory`, `version`,
  `config`, `baseline`, `fail-on`, `min-coverage`, `upload-report`, `sarif`, `artifact-name`.
  Every input is validated before anything is installed (a line break, a path starting with `-`,
  an unknown `fail-on`, a non-numeric `min-coverage`, an unsafe `artifact-name`, a non-boolean
  switch all exit 2, naming the input but not its value). The action installs .NET, installs the
  tool (pinned when `version` is set), runs it with the root after `--` and the output fenced in a
  one-time `::stop-commands::` token, annotates every finding on its line in the PR
  (fail → error, warn → warning, info → notice), rewrites SARIF paths to repository-relative and
  uploads the file to code scanning when `sarif: true`, uploads the JSON report as an artifact, and
  only then fails the job on the audit's exit code. Third-party actions are pinned to commit SHAs.
  Both READMEs carry the example and an input table; the frozen-contract tests cover the input
  list, the README tables, the SHA pins and the shape.

### Added

- **`scripts/verify-readme-facts.sh`**: the version the README's action example pins
  (`cornhsu-xamlkeys@vX.Y.Z` and `version: X.Y.Z`, both READMEs) must equal the latest released
  version in this file. The tag is the version's source of truth and the csproj stays at
  `0.0.0-dev`, so the README example is the only place that can drift — and did, in XamlFit. CI
  runs it; `--update` re-pins both READMEs after a new section is added here.

### Fixed

- **Corrected a count in the 0.1.0 notes.** They say the default gate fires on 50 findings in
  seven projects. That figure is from round fourteen and was never updated: round eighteen
  ("dictionaries filled in code no longer hide keys nobody mentions") raised Unigram's gated
  findings from 0 to 4, so the released corpus is **54 findings in eight projects**
  (maui-samples 40, Unigram 4, HandBrake 2, MauiSamplesVA 2, PicView 2, WPF-Samples 2,
  Telepathy 1, Weather21 1). Every one is still verified by hand. The 0.1.0 section is left as
  published; `docs/corpus.tsv` is the source of truth for these counts.

## [0.1.0] - 2026-11-17

First release.

**In one paragraph:** a static audit of XAML resource keys for WPF, WinUI, Avalonia and .NET MAUI.
It reports nine kinds of finding and gates CI on the two that throw at load time. It was built
against 112 real projects — 109 public ones and three of the maintainer's, about 19,600 XAML files —
in eighteen rounds; the sections below are in the order the work happened, so the first
"Validated against" section describes round one only. Across the final corpus the default gate
fires on 50 findings in seven projects, every one of them verified by hand; the public corpus is
listed with pinned commits and expected counts in `docs/corpus.tsv`.

### What it does

Parses every XAML file under a root, builds the resource **scope graph** (merge order included),
and reports nine kinds of finding: `dangling-static`, `duplicate-key`, `dangling-dynamic`,
`out-of-scope`, `shadowed`, `shadowed-identical`, `unused`, `orphan-dictionary`, `external`.
Outputs a console report, JSON (`--json`), SARIF 2.1.0 (`--sarif`) and MSBuild diagnostics
(`--msbuild`). Baseline/ratchet adoption (`--baseline` / `--write-baseline`) and
`<!-- xamlkeys-ignore: reason -->` comments.

Exit codes: `0` clean, `1` findings at or above the gate, `2` usage/config/input error,
`3` result is not trustworthy.

### Validated against

Three maintainer WPF applications and **seven public projects** — ScreenToGif, HandyControl,
MahApps.Metro, wpfui, MaterialDesignInXamlToolkit, WinUI Gallery and ILSpy, 1,593 XAML files in
total. The first working version produced roughly **36,000 false positives** on that corpus; none
of them could be reproduced on the maintainer's own projects. Every rule below came from that run
and has a regression test in `tests/XamlKeys.Tests/CorpusLessonTests.cs`. The full attribution is
in [docs/實查歸因-2026-11-14.md](docs/實查歸因-2026-11-14.md).

- **An unreadable merged dictionary makes a lookup `Unknown`, never "missing".** Treating it as
  missing reports every third-party theme key as dangling (HandyControl, MahApps).
- **`x:Name` is a resource key** when `x:Key` is absent (WinUI Gallery, wpfui).
- **A markup extension is only parsed at the start of a value** — `{ThemeResource Key}` inside a
  sentence is prose (WinUI Gallery).
- **WinUI framework keys are not dangling**: an embedded list of 3,573 keys generated from
  microsoft-ui-xaml. Without it, WinUI Gallery reported 975 false danglings.
- **Library projects are not checked for `unused` or `orphan-dictionary`** — a library's keys are
  its public API (MaterialDesignInXamlToolkit: 1,767 false positives).
- **Cross-project references are not scope-checked** (wpfui: 421 false positives).
- **Dictionaries with near-identical key sets are variants**, not shadowing — locale and theme
  files define the same keys on purpose (ScreenToGif: 28,704 false positives).
- **`unused` is reported once per key name**, not once per definition (ScreenToGif: 14,468 lines
  for 1,094 real keys).
- **`Themes/Generic.xaml` is loaded implicitly by WPF** and is never an orphan (ScreenToGif).
- **`HighContrast` is a third, mutually exclusive theme side**, and the meaning of `Default`
  depends on which siblings exist in the same `ThemeDictionaries` group (WinUI Gallery).
- **Test fixture paths are skipped by default** — they contain deliberately broken XAML (ILSpy).
- **Dictionaries loaded from C# join the application scope** (wpfui, QuillNest).
- **A definition shadowed by an identical copy is `info`**, not a warning (wpfui,
  MaterialDesignInXamlToolkit).
- **The dialect comes from the project files, not the XAML** — wpfui is a WPF library that borrows
  WinUI's key names and `{ThemeResource}` syntax; guessing from XAML flips the merge order and
  swaps the winner and loser of every `shadowed` finding.

### Known blind spots

Listed in the README with what the tool does about each. The short version: anything it cannot see
is **counted and printed**, and too much of it produces `exit 3` rather than a green tick.

### Hardening found by the post-build review

- **DTDs are refused, not expanded.** `XDocument.Load`'s default settings expand internal DTD
  entities — a probe confirmed a key declared through `<!ENTITY>` was resolved. External entities
  were only being blocked by the fact that resource *values* are never printed. This tool scans
  other people's repositories in CI, so `DtdProcessing` is now `Prohibit` and `XmlResolver` is
  null; a DOCTYPE becomes a visible parse error.
- **Too many unparsable files now produce `exit 3`.** A file that could not be read hides the
  references inside it, which turns the keys it uses into false `unused` findings. Previously this
  was a note at the end of the run and the exit code stayed 0 — another silent-degradation channel.
- **`THIRD-PARTY-NOTICES.md` is packed into the NuGet package.** It was not, and the package
  embeds data derived from microsoft-ui-xaml (MIT), whose licence requires the notice to travel
  with every copy.
- **Scope lookups are indexed and variant comparisons are cached.** ScreenToGif (121 files,
  45,054 keys) went from 8.5s to 1.1s with identical output.

### Using it for real: the first finding was wrong

Running the README's adoption steps on one of the author's own apps, the very first `unused`
finding was false. `Blue` was used — but through a variable:

```csharp
(string Glyph, string BrushKey)? icon = image switch { ... => ("glyph", "Blue"), ... };
IconText.SetResourceReference(TextBlock.ForegroundProperty, ic.BrushKey);
```

The C# scanner did not even count that line as a dynamic lookup, so the summary gave no warning
either. Deleting `Blue` as advised would have taken the colour off the information dialog's icon.

- **More lookup forms are recognised, literal and by variable.** Avalonia's
  `TryFindResource("K", out v)`, `TryGetResource`, `GetResourceObservable`,
  `DynamicResourceExtension`; MAUI's `SetDynamicResource` and `Resources.TryGetValue`; and the
  variable form of `SetResourceReference`. `typeof(X)` keys (implicit styles) and
  `Resources[k] = v` (a write) are no longer counted as lookups.
- **In a C# file that looks resources up by variable, a string that matches a key name counts as
  a use.** The key handed to the lookup is nearly always written in the same file — in a switch, a
  ternary, a table. This can only make `unused` report less, and the number of keys it applies to
  is printed (`keysNamedNearDynamicLookups`).

Across the seventeen corpus projects 168 `unused` findings disappeared and none appeared. Spot
checks found them to be real uses that the previous build reported wrongly (ScreenToGif's
localisation keys, ModernWpf's `p91`, MahApps' child windows); one (`Example` in MahApps) is a
coincidental name match.

- **A window's own dead copy of a shared name is now reported.** `unused` is counted once per key
  name, so a style copy-pasted into ten windows and wired up in only one looked fine. Cleaning up
  the same app turned up a `DarkComboBoxStyle` in a dialog that has no combo box. A copy in a
  `<X.Resources>` that no reference in its own scope reaches is now reported, unless something at
  runtime could still find it: a theme dictionary, a `{DynamicResource}` of that name elsewhere
  (lightweight-styling overrides), an `Application` subclass root, the code-behind (`X.xaml.cs`
  or `X.cs`) naming it or looking resources up by variable, or C# looking the name up. The first
  draft added 156 findings to the corpus; each exception removed a class of false ones, and the
  remaining 21 were checked by hand.

- **With `--baseline`, the summary now says what the baseline hid.** Following the README's
  adoption steps printed "19 finding(s) suppressed by ignore comments or config" (there were no
  ignore comments: it was the baseline) and "the 0 unused key name(s) cover 22 definition(s)"
  (a count taken before the baseline was applied). The baseline's share is a separate line and a
  separate summary field, `baselineSuppressed`.

- **Tightening the baseline says what it dropped.** `--baseline b --write-baseline b` used to end
  with "18 baseline entries no longer occur ... --write-baseline to tighten the ratchet" — the very
  thing that run had just done. It now reports `(18 entries that no longer occur were dropped)`,
  and the README shows the tighten step, which the adoption section had left out.

- **`unused` follows chains.** A key whose every reference sits inside resources that are themselves
  unused is reported too, naming the resource that holds it (`'AccentColor' is only referenced by
  'AccentBrush' ..., which is itself unused`). Before, cleaning up took several rounds and each one
  looked finished. This removes the "a dead alias keeps its target alive" known limitation. Across
  the corpus it adds 59 findings, each checked to have no live reference.
- **Redefining a framework key is not `unused`.** A WinUI app that sets `ButtonBackground` or
  `TeachingTipMinWidth` is restyling the framework's templates, which read the key at runtime. These
  were reported as unused — 33 of 80 findings in Files, 16 of 42 in WinUI Gallery. They are now
  counted in `frameworkKeyOverrides` instead.

- **Keys and dictionary paths composed around a fixed part are matched.** `FindResource($"Icon{name}")`,
  `"Icon" + name` and `name + "Brush"` make the keys in the same project that start or end that way
  count as used; the summary reports how many (`keysMatchingComposedLookups`). A fixed part shorter
  than three characters is ignored — it would match most of the project. Likewise
  `new Uri($"Themes/{name}.xaml", ...)` loads every dictionary under `Themes/` in that project;
  `$"{name}.xaml"`, which fixes only the extension, is ignored. Building this exposed an older gap:
  a lookup whose argument *starts* with a string (`FindResource("Pic01" + n)`) was neither a literal
  nor a dynamic site, so it was invisible and the summary gave no warning; the same was true of any
  lookup whose argument was split across lines. Across the corpus 21
  findings disappeared and none appeared, all of them real uses: WPF-Samples' PhotoFlipperDemo
  `Pic011`–`Pic016`, nine ScreenToGif strings and icons, and six MahApps menu strings that live in
  language dictionaries loaded by `$".../Languages/Strings.{language}.xaml"`.

- **A fifth corpus round: seven projects never run before** (EarTrumpet, dnSpy, WalletWasabi, SukiUI,
  Dev Home, dotnet-podcasts, PowerToys; 1,011 XAML files, all four frameworks). The first run produced
  2,160 findings, most of them false; nine new rules bring it to 448, each remaining one attributed in
  `docs/實查歸因-2026-11-14.md`. What the tool now understands:
  - a keyed `<ResourceDictionary x:Key="Compact">` inside a dictionary is one of a set of alternatives the
    app merges at runtime — its keys are visible and the alternatives never shadow each other
    (`keyedDictionaries`);
  - an Avalonia file whose root is `<Styles>` or `<Style>` is a dictionary (its `.Resources`, plus the
    `<StyleInclude>`s and theme objects at its root); on an element with both `.Resources` and `.Styles`,
    what the styles bring in has the lower priority, as in Avalonia;
  - in .NET MAUI, an unkeyed `<ResourceDictionary Source="…"/>` inside a dictionary merges it;
  - `ms-appx:///AssemblyName/…` and `/AssemblyName/…` resolve into that project (WinUI);
  - a theme element such as `<suki:SukiTheme/>` whose class is an `x:Class` in the tree resolves to that
    file, including through `[assembly: XmlnsDefinition]` (`classBackedDictionaries`);
  - a key no XAML defines but C# writes into resources at runtime (`Resources["K"] = …`, a string handed
    to a palette, `$"{name}75"`, `$"Prefix{name}Suffix"`) is not reported as a dangling `DynamicResource`
    or C# lookup (`dynamicKeysNamedInCode`). `StaticResource` is never loosened this way;
  - a key name handed to a helper method (`SetStyle("…")`, `BindBrush(…, "…")`) counts as used when it
    appears as a string in a related project — the same project or one connected by `<ProjectReference>` —
    but not in a file that writes resources by variable, where it is a definition (`keysNamedInCode`);
  - a key that cannot be found is `external`, not dangling, when a dictionary of the same project that
    merges this one also merges something unreadable;
  - an app overriding a library's key is counted (`libraryKeyOverrides`), not reported as shadowed.

  Three of these were wrong in their first version and the corpus caught it: names in code first rescued
  every same-named key in the tree (one maui-samples app's `"Success"` hid another's unused `Success`) —
  rules 31, 35 and 43 now mark definitions in related projects, not names; then they were limited to one
  project, which brought back ten false `unused` in Flow Launcher whose theme is read by the Core project
  it references; and the "merged above" rule first crossed projects. On the seventeen earlier projects
  1,615 findings disappeared and 10 appeared; the 42 gated findings are unchanged.

- **`{x:Static …Key}` and `ComponentResourceKey` keys are graded.** They were counted as unresolved and
  never looked at. Across the corpus 553 of 591 such references name a key the framework provides
  (`SystemColors.ControlTextBrushKey`, `MenuItem.SeparatorStyleKey`…): those are now framework-provided,
  and redefining one is never `unused`. A project's own markup keys get one identity however they are
  written (`Member=`, named or positional `ComponentResourceKey` arguments) and are graded like string keys
  for duplicates, shadowing, out-of-scope use and unused definitions. One that cannot be found anywhere
  stays an unresolved site rather than becoming dangling — it may be added from C# or defined in another
  assembly — and one whose type is not declared in the tree belongs to that library (`libraryKeyOverrides`).
  Unresolved sites across the corpus fell by 750; one finding appeared (a layered MahApps style set).

- **Key lists for Avalonia's themes and the Windows Community Toolkit; csproj `Link` items resolve.**
  Generated from upstream like the WinUI and WPF Fluent lists (MIT, notices included): Avalonia's
  Fluent, Fluent2, Simple, ColorPicker, DataGrid and TreeDataGrid themes, and CommunityToolkit for WinUI.
  Each applies only when the tree merges that theme (`themePacksInUse`). A merged theme whose key names are
  known — these, WinUI's `XamlControlsResources` and WPF Fluent — counts as resolved in the coverage figure
  (`knownThemeSources`) instead of unreadable; keys not on its list are still `external`. XAML linked into
  a project with `<Page Include="…" Link="…">` (attribute or element) now resolves at its linked path.
  PowerToys' coverage went from 73.6% to 98.6% (exit 3 → 0); 169 `external` and 5 false `unused`
  (CommunityToolkit lightweight-styling keys) disappeared. Two findings appeared: Avalonia's own Simple-theme
  TabbedPage references `ThemeForegroundMidColor` and `ThemeDisabledColor`, which nothing in Avalonia defines.

  **Upgrading:** `coverage` now counts known themes as resolved, so a tree that leaned on WinUI's
  `XamlControlsResources` or CommunityToolkit reports a higher figure and exits 3 less often.
  `externalSources` no longer lists those themes; they are in `knownThemeSources`.

- **A sixth corpus round: seven more projects** (Uno Gallery, Lively, PixiEditor, Ursa.Avalonia,
  CommunityToolkit.Maui, Snoop, WeatherTwentyOne): 4,385 findings on the first run, 303 after, each
  attributed in the evidence log. New:
  - a key C# adds with `Resources.Add("K", …)`, `Resources.Add(nameof(K), …)` or `Resources["K"] = …` is a
    definition, `StaticResource` included — adding before `InitializeComponent()` is valid. This removed a
    gated false `dangling-static` (`keysAddedInCode`);
  - the dialect is decided per file as well as per project: a WinUI dictionary inside a MAUI project
    (`using:Microsoft.UI.Xaml`, `Platforms/Windows/`) uses WinUI's key list, and a reference is judged by the
    dialect of its own file rather than the tree's majority. Six more gated false findings gone;
  - `…Tests` (`UnitTests`, `DeviceTests`) and `TestHarness…` directories are test material;
  - key lists for Semi.Avalonia, Uno Material, Uno Cupertino, Uno Toolkit and ModernWpf. A list can be
    limited to one dialect: Uno's apply only to WinUI dictionaries (Avalonia has a `<SimpleTheme/>` and
    Material.Avalonia a `<MaterialTheme/>` too), and in a WPF dictionary `<XamlControlsResources/>` is
    ModernWpf's;
  - a key read through a generated localization accessor (`Localize.GameMode()`) counts as used — 158 of
    Flow Launcher's 359 `unused` were these;
  - "related projects" means referenced or referencing, transitively — not siblings that merely share a
    library, which in a monorepo made nearly the whole tree related.

  The 42 gated findings across the earlier 24 projects are unchanged.

- **An eighteenth round: a dictionary class written in this tree no longer hides keys nobody names.**
  A `ResourceDictionary` subclass merged as an element (`<common:Theme/>`) whose class is declared in this tree,
  directly derives from `ResourceDictionary`, and loads no XAML from an assembly outside the tree, is filled by code
  we can read. A reference whose scope can only fall back on such dictionaries, and whose key is named nowhere in the
  tree (no XAML definition, no C# string, no composed name such as `prefix + "ButtonForeground"`), is reported as
  dangling instead of `external`; the count is in `keysNoCodeBuiltDictionaryNames`. Every unreadable merge in the
  scope is checked, not just the one the lookup reports. Across the 109 projects this turned exactly 4 `external`
  findings into gated ones, all in Unigram: `{StaticResource ChannelItemTemplate}` whose `DataTemplate` is commented
  out. `prefix + "Suffix"` concatenations now also count as composed key names.

- **A seventeenth corpus round: custom Application classes and dictionaries the tree can now see** (OpenUtau,
  ChocolateyGUI, iNKORE.UI.WPF.Modern, Panuon.WPF.UI, accessibility-insights-windows, FluentTerminal, Unigram):
  3,137 findings on the first run — 808 of them gated, all false — and 1,407 after; no new gated finding anywhere.
  New:
  - a root element whose resources are written `<Application.Resources>` is the application even when the class is
    a custom subclass (`<navigation:BootStrapper>`);
  - the name of a keyed sub-dictionary (`<ResourceInclude x:Key="themes-dark" Source="…"/>`) is a key code can
    look up, and is never reported unused;
  - a library `ResourceDictionary` subclass inside `MergedDictionaries` that carries its own content
    (`<ui:ThemeResources><ui:ThemeResources.ThemeDictionaries>…`) has that content read; this also clears
    264 false findings in Flow.Launcher;
  - a composed pack URI whose assembly name is composed too (`/{assemblyName};component/Presets/{name}.xaml`)
    is matched from `;component/` on;
  - a cross-assembly pack URI resolves to a file that assembly links in from a shared project (`.projitems`);
  - a `.xaml` path in any XAML attribute (`<pu:ApplicationTheme ResourceDictionary="/App;component/Themes/Dark.xaml"/>`)
    counts as loading that dictionary at run time.

- **A sixteenth corpus round, and ThemeResource is now as strict as StaticResource** (ControlzEx,
  XamlBehaviorsWpf, CommunityToolkit.Windows, Text-Grab, Avalonia.Controls.TreeDataGrid, NodeEditor): 186 findings
  on the first run, 132 after; no new gated finding anywhere. **Upgrading:** an unresolvable WinUI/UWP
  `{ThemeResource K}` is now `dangling-static` (fail in applications, warn in libraries) instead of
  `dangling-dynamic` — Microsoft's documentation says it throws a XAML parse exception at run time, exactly like
  StaticResource. Its "the name appears in code" relaxation no longer applies either. New:
  - a standalone dictionary that nobody merges and whose values are `{{Placeholder}}` tokens (the ControlzEx /
    MahApps `Theme.Template.xaml`) is loaded at run time into Application scope;
  - in UWP projects (`<TargetPlatformIdentifier>UAP`, or a C++ `Windows Store` project), undefined keys of the
    inbox-only controls (`InkToolbar…`, `Handwriting…`, `ContentLink…`) are `external`: their resources live in
    the platform's `generic.xaml`, which is not in the tree;
  - a XAML item a project includes from outside its folder without a `Link` (C++ projects do this) belongs to that
    project.

- **A fifteenth corpus round: library base classes and shared projects** (ULogViewer, NuGetPackageExplorer,
  Wino Mail, Uno.Extensions, BililiveRecorder, FluentHub): 2,613 findings on the first run, 2,100 after; the 232
  gated findings were all false. Of the earlier 90 projects only three changed, all from shared projects. New:
  - an application class deriving from a base class outside the tree (other than the framework's `Application`,
    `PrismApplication` or MAUI's `MauiApplication`; interfaces and `using` aliases are seen through) makes that
    base an unseen source in Application scope: missing keys there are `external`, not dangling;
  - `FindResourceOrDefault<T>("K")` / `TryFindResource<T>("K", out v)` are literal lookups;
  - `Resources[nameof(X)]` / `FindResource(nameof(X))` are references to `X`, not runtime-composed lookups;
  - XAML in a shared project (`<Import Project="….projitems"/>`) belongs to the importing project, at its path
    under the shared folder (or its `Link`);
  - keys may contain `/` when C# names or composes them (`"Image/Icon.Chat"`);
  - a composed `ms-appx:///Themes/{name}.xaml` matches dictionaries like `;component/` and `avares://` paths do.

- **A fourteenth corpus round, and the corpus made reproducible.** The public projects are now listed in
  `docs/corpus.tsv` with a pinned commit and their expected counts; `scripts/corpus-run.sh` re-clones them sparsely
  and runs the tool, `scripts/corpus-compare.mjs` checks the counts. Re-fetching with one consistent file set
  exposed files the early rounds had not fetched (HandyControl's Avalonia port, PowerToys' C++ WinUI project, the
  UWP samples' VB and C++ code); every resulting change was attributed. Seven new projects (Dopamine, Collapse
  Launcher, UniGetUI, Core2D, Screenbox, BetterGI, Uno.Toolkit): 1,529 findings on the first run, 266 after; the two
  gated findings were false and are gone; nothing appeared in the earlier projects. New:
  - a definition that a later merged dictionary overrides is not reported as shadowed when a `{StaticResource}`
    resolves to it -- StaticResource resolves at load time to the earlier definition in its own dictionary
    (counted in `shadowedButResolvedByStatic`). This also stops `shadowed-identical` from calling a local copy
    "redundant" when deleting it would break that file's StaticResource;
  - a composed pack URI that names an assembly in the tree (`/App;component/Themes/{name}.xaml`) loads that
    project's dictionaries, not the calling project's;
  - C# that writes keys composed from a fixed prefix (`Resources["Language_" + key] = value`) covers references
    starting with that prefix in the same or a related project (counted in `keysMatchingComposedWrites`);
  - a XAML file in no project takes the dialect of the nearest projects around it when they all agree;
  - the shadowed message says "Avalonia" for Avalonia dictionaries with a `.xaml` extension.

- **A thirteenth corpus round: keyed ResourceInclude and dictionaries added by a C# Application** (SourceGit,
  egvijayanand's MAUI samples, Material.Avalonia, StabilityMatrix, ScottPlot and two smaller repos): 1,492 findings
  on the first run, 296 after; no new gated finding; the earlier 76 projects are unchanged. New:
  - Avalonia's `<ResourceInclude x:Key="…" Source="…"/>` inside a dictionary is a runtime-selected alternative, like
    a keyed `<ResourceDictionary>` (counted in `keyedDictionaries`), not an opaque library subclass;
  - `Resources.Add(new X())` / `Resources.MergedDictionaries.Add(new X())` in the class that derives from
    `Application` puts the x:Class dictionary `X` of the same project in Application scope (counted in
    `runtimeLoadedDictionaries`); the same call in a page still adds it to no scope;
  - a definition overridden only by such an optional keyed dictionary (Avalonia's `CompactStyles` density include)
    is not reported as shadowed -- it wins whenever that dictionary is not selected (counted in `layeredOverrides`).

- **A twelfth corpus round: Directory.Build.props and property-valued assembly names** (DevWinUI, MAUIsland,
  Telepathy, Dots and three smaller apps): 1,345 findings on the first run, 189 after; the earlier 69 projects are
  unchanged; the one new gated finding is real (Telepathy). New:
  - when the project file declares no dialect, the nearest `Directory.Build.props` (the one MSBuild imports) is
    checked for WinUI markers, conditional `UseWinUI` included; an explicit `<UseWPF>true</UseWPF>` wins;
  - an `<AssemblyName>` that is an unexpandable property falls back to the project file name.

- **An eleventh corpus round: conditional XAML and ResourceDictionary subclasses as the resources root**
  (Microsoft Calculator, Stylophone, SyncTrayzor, Windows Community Toolkit, ModernFlyouts, Pixeval and four
  smaller apps): 448 findings on the first run, 278 after; the earlier 59 projects and their 49 gated findings are
  unchanged. New:
  - two definitions of one key under complementary conditional-XAML namespaces (`?IsApiContractPresent(X)` /
    `?IsApiContractNotPresent(X)`) are alternatives, not duplicate keys or shadowing (`conditionalAlternatives`) —
    Microsoft Calculator had 10 false gated duplicates;
  - when `X.Resources` holds a ResourceDictionary subclass (`<controls:XamlControlsResources>`, Stylet's
    `<s:ApplicationLoader>`), its `X.MergedDictionaries` and `X.ThemeDictionaries` are read.

- **A tenth corpus round: UWP shared content, native WinUI resources, chart palettes** (DesktopWidgets3, Uno.Samples,
  AvaloniaEdit, SteamTools, Windows-universal-samples, ImageGlass, PicView): 2,212 findings on the first run, 1,142 after;
  the earlier 52 projects are unchanged but for one false `external`; the 49 gated findings are unchanged (PicView's 2 are real).
  New:
  - a file linked into projects (`<Page Include="..\shared\X.xaml"><Link>…`) belongs to those projects: root-relative
    sources resolve from them, their App.xaml is in scope, and dialect, application-or-library and code-behind follow
    them. Project properties are expanded when they are literal, `$(MSBuildThisFileDirectory)` or
    `$([MSBuild]::GetDirectoryNameOfFileAbove(...))` (searched inside the scan root only). `.vbproj` projects are read;
  - `<OutputType>AppContainerExe</OutputType>` (UWP) is an application — UWP apps were being treated as libraries;
  - the WinUI key list also holds keys WinUI's own theme files use but never define (native resources such as
    `ScrollViewerScrollBarlessTemplate`);
  - a `<ResourceDictionary>` outside any Resources (a chart palette) is its own scope (`inlineDictionaryKeys`);
  - optional key lists for FluentAvalonia and AvaloniaEdit.

- **A ninth corpus round: popular WPF libraries** (HandBrake, Playnite, NETworkManager, Bloxstrap, v2rayN,
  VladislavAntonyuk/MauiSamples, dotnet/maui): 1,271 findings on the first run, 243 after; the earlier 45 projects
  went from 4,948 to 3,519. The 4 new gated findings are real (HandBrake, MauiSamples) and the 43 earlier ones are
  unchanged. New:
  - optional key lists for MahApps.Metro, MaterialDesignThemes and WPF-UI (WPF only, used only when the tree
    merges them);
  - a file in the WPF presentation namespace that maps any `using:` namespace is a WinUI file;
  - an App.xaml that belongs to no project no longer joins the scope of references inside a project — it was
    turning real dangling references anywhere in the repo into `external`.

- **An eighth corpus round: C++/WinRT, Xamarin.Forms and layered themes** (dnGrep, Prism-Samples-Wpf,
  WoWDatabaseEditor, Dock, Windows Terminal, Windows App SDK samples, xamarin-forms-samples): 506 findings on
  the first run, 214 after; 80 fewer and none added in the earlier 38 projects; the 43 gated findings unchanged.
  New:
  - `.vcxproj` projects are read: they are WinUI, `ConfigurationType` decides application or library, and their
    `.cpp`/`.h` files are scanned too (`L"Key"` counts as a string);
  - an `x:Name`d resource whose name appears in its own XAML file's code-behind (C# or C++/WinRT) is used
    (`keysUsedAsFields`); a WinUI `TeachingTip` placed in `Resources` is not unused (`placedTeachingTips`);
  - a composed string with a fixed head and tail of three characters or more (`$"Match.Group.{i}.Highlight.Background"`)
    counts as using matching keys even when it is stored in a variable before the lookup;
  - Xamarin.Forms device styles (`TitleStyle`, `BodyStyle`, …) are framework-provided in Xamarin.Forms files;
  - an x:Class dictionary that C# creates with `new` is not an orphan (`dictionariesCreatedInCode`) — it is not
    added to any scope, because where it is merged is unknown;
  - a definition overridden by a layered theme but winning in another root dictionary is not `shadowed`
    (`layeredOverrides`), and the shadowed message names the dictionary's own framework;
  - csproj wildcard links (`Include="..\X\**\*.axaml"` with `Link="X\%(RecursiveDir)%(Filename)%(Extension)"`) resolve;
  - `DarkSource`/`LightSource` attributes on an include element are merged as mutually exclusive sides.

- **A seventh corpus round, and a `UserControl`'s real parent** (Notepads, LiveCharts2, Avalonia.Samples,
  Uno Chefs, XamlFlair, MVVM-Samples, AvalonDock): 468 findings on the first run, 285 after; 15 fewer in the
  earlier 31 projects; the 43 gated findings unchanged. New:
  - a `DynamicResource` in a `UserControl` that its own scope lacks is resolved when **every** place the
    control is put in XAML (`<views:SearchView/>`, inside a `DataTemplate` too) has the key, following hosts
    that are themselves placed controls. Only placements in related projects count; a control C# also creates
    (`new X(`, `typeof(X)`, `<X>`) is not relaxed; if one placement lacks the key the finding stays and names
    it (`keysResolvedThroughHosts`). `StaticResource` is never resolved this way: it is looked up when the
    control loads, before it is placed;
  - a reference on (or inside) an element whose class is an x:Class file sees that class's own root
    resources, including a page whose root element is its XAML base page (`keysFromControlResources`);
  - `out-of-scope` and dead-copy messages point at a definition in the same project first;
  - two projects with the same assembly name: `/Asm;component/…` resolves in the referencing project first;
  - `<Project Sdk="Uno.Sdk">` is a WinUI project, so the Uno theme lists apply;
  - `{ComponentResourceKey}`/`{x:Static}` key types are matched with their namespace — a same-named class in
    another namespace no longer makes a library key look like the project's own;
  - a Caliburn.Micro `<local:Bootstrapper x:Key="…"/>` in App.xaml is not unused (`startupResources`);
  - Uno theme objects' `ColorOverrideSource`/`FontOverrideSource` dictionaries are merged.

  Wording: an `external` finding no longer says a key "is not defined in this tree" when it is defined
  elsewhere in the tree, and the summary note on framework keys no longer says "WinUI" for every framework.

- **Security: paths outside the scan root are never probed.** A merge path or a csproj `Include` comes from
  the repository being scanned. Checking whether `\\host\share\x.xaml` exists makes Windows open an SMB
  connection to that host and send NTLM credentials — on a CI runner, from a pull request. Every
  existence check now goes through one gate that accepts only paths under the scan root (or a directory the
  user names in `externalDictionaries`). XAML `Source` values had the same exposure since the first version;
  it was found by an automated review of the `Link` change. Content outside the root was never parsed, and no
  result changes on any of the 24 corpus projects. `HostileInputTests` records every path the resolver
  asks the file system about and asserts none is outside the root.
  A second automated review of that fix found two more ways out, both closed: `externalDictionaries` (the
  config file is also picked up from the scanned repository) now only accepts directories inside the scan
  root — outside ones never worked anyway, since only XAML under the root is read, and the documented
  example `../packages/…` is replaced; and a path whose string is under the root but passes through a
  symlink or directory junction is not probed (each component's own attributes are read, never followed).
  A third review tightened that check: it fails closed (a component whose attributes cannot be read counts
  as a link; only "does not exist" does not), a colon after the root is rejected (Windows alternate data
  streams, `::$INDEX_ALLOCATION`), and path comparison follows the file system — case-sensitive on Linux,
  where `/repo` and `/REPO` are different directories.

- **`dangling-static` no longer says "throws at load time".** A compiled WPF app was used to check:
  inside a Style setter, a missing `{StaticResource}` throws the first time the property is read.
  For `FocusVisualStyle` that is keyboard focus, so the window opens normally and crashes later — the
  old wording made "it opened fine" look like "it is fine".

### A security pass before release: the scanned content is hostile

The tool's main job is to run in CI against pull requests, so everything it reads — XAML, file
names, the baseline file — is somebody else's input. Three things were found by probing, and fixed:

- **A resource key could write its own lines into the log.** `x:Key="A&#10;::error::..."` is a
  valid attribute, and the character reference becomes a real newline in the key. In the console
  and `--msbuild` output that produced forged diagnostics, live GitHub Actions workflow commands
  (`::error::`, `::add-mask::`), and on Azure Pipelines a working `##vso[task.setvariable ...]`.
  Scanned text in plain-text output is now escaped to a single line (`\n`, `\u001B`, ...), `##vso[`
  and `##[` are defused, and a path that would start a line with `::` is printed as `./::...`.
  JSON, SARIF and baseline files keep the key exactly as it is — their serialisers already escape.
  The same applies to the two other places that echo file content: the `--stale` list (a baseline
  entry can be any string, and GitHub strips leading whitespace before looking for `::`, so each
  entry now follows a fixed `- `) and config/baseline error messages, which quote property names.
- **A deeply nested file crashed the whole run.** About 8,000 nested elements (100 KB) overflowed
  the stack: an uncatchable crash, an exit code outside the documented 0-3, and every other file's
  result lost with it. At 80,000 levels `XDocument.Load` alone took 18 seconds. Nesting is now
  measured while streaming, before the file is loaded; past 512 levels the file is skipped and
  counted as a parse error, so it still feeds the "is this result trustworthy" decision.
- **`action.yml` interpolated its inputs straight into shell scripts.** `${{ inputs.root }}` inside
  `run:` is substituted before the shell sees the script, so a caller wiring an input to anything
  a PR author controls would have executed it. Inputs now arrive through `env`.

Checked and found sound: the HTML report encodes every scanned string; a `Source` pointing outside
the scanned tree is never opened (it is counted as an external dictionary); merge cycles terminate;
the C# scanner's regular expressions have no nested quantifiers. All seventeen corpus projects
produce byte-identical findings before and after.

### A second corpus round: six more public projects, seven more rules

Added Files (WinUI 3), Flow.Launcher (WPF app plus plugin projects, 289 locale files), ModernWpf
(WPF library with a WinUI helper tool in the same repo), Fluent.Ribbon, microsoft/WPF-Samples
(dozens of separate projects) and QuickLook (plugin architecture) — bringing the corpus to twelve
public projects plus three maintainer applications, around 3,600 XAML files. They produced roughly
970 more false positives. Each fix has a test in `CorpusLessonTests.cs`.

- **A `ResourceDictionary` subclass inside `MergedDictionaries` is an external merge edge.**
  QuickLook and Flow.Launcher merge `<ui:ThemesDictionary />`, whose contents live in an assembly.
  They were being ignored entirely — an unreadable dictionary treated as if it did not exist, which
  is the exact inverse of the tool's first invariant. 717 false danglings.
- **The dialect is decided per project, not per tree.** ModernWpf is a WPF library, but a helper
  tool under `tools/` declares `<UseWinUI>true</UseWinUI>` — one project flipped the merge order for
  the whole scan, swapping the winner and loser of every `shadowed` finding.
- **Two dictionaries in one `ThemeDictionaries` group can never shadow each other.** They are
  mutually exclusive at runtime. This replaces guessing from the key names, which got Files'
  `Default` + `HighContrast` pair wrong.
- **`Application.Resources` belongs to its own project.** Appending every application scope in the
  tree let a sample app's unreadable dictionary poison the scope of every file in the library —
  and silently downgraded an already-verified real bug from `dangling-static` to `external`.
- **A family of unmerged, near-identical dictionaries in one directory is runtime-selected.**
  Flow.Launcher's `Languages/` holds 289 files of exactly 606 keys each, picked at runtime through a
  fully composed path. 289 false orphans.
- **A `ResourceKey` attribute can hold a markup extension.** `ResourceKey="{x:Static
  SystemColors.HighlightColorKey}"` was being read as a literal key name.
- **An unresolved reference in a library project is reported but not gated.** A library's
  dictionaries are merged by someone else, and what that someone merges first is unknowable.
  `{DynamicResource}` drops to `info` (it is the documented way to let a consumer override a value);
  `{StaticResource}` stays at `warn`, because it throws at load — wpfui's real bug is exactly that
  shape.

After this round, across all fifteen projects the gate fires on **two** findings, both in
`microsoft/WPF-Samples` and both verified by hand: `CustomNavWindowStyle` and
`NavButtonFocusVisualStyle` are referenced but defined nowhere in that repository.

### `--html`: a self-contained report

The console is a wall on a legacy project — 1,100 findings for ScreenToGif. `--html` writes a
single file with inline CSS, **no scripts**, no external resources and no timestamp, so it can be
opened straight from a CI artifact (a report with scripts renders blank under a strict CSP) and
diffed between runs. Severity filtering is pure CSS; a file section collapses when all of its rows
are filtered out. "What this run could not see" sits at the top of the page, not at the bottom,
because it is the precondition for trusting `unused`.

### Avalonia, with a guinea pig

The roadmap gated Avalonia on having a real project to validate against. Three arrived:
**AvaloniaUI/Avalonia itself, FluentAvalonia and Semi.Avalonia** — 1,172 `.axaml` files.

The merge order was not guessed. `Avalonia.Base/Controls/ResourceDictionary.cs` resolves merged
dictionaries with `for (var i = _mergedDictionaries.Count - 1; i >= 0; --i)` — reverse order, last
declared wins, **the same as WPF**. No third dialect is needed. The same method also settles
`ThemeVariant.Default`: it is the fallback consulted when the requested variant has no dictionary,
so `Default` is now treated as neutral in every dialect rather than being guessed from its
siblings — erring towards under-reporting instead of towards false positives.

- `<ResourceInclude Source="…"/>` (and the older `MergeResourceInclude`) is a real merge, not an
  unknown element.
- `avares://Assembly/Path.axaml` resolves against projects in the tree.
- `<X.Styles>` carries resources: a `<StyleInclude Source="…"/>` is a resolvable merge, and a
  library's theme object (`<semi:SemiTheme/>`) is an external one.
- **Platform-supplied keys (`SystemAccentColor…`, `SystemColor…`) count in every dialect**, not
  only WinUI. This alone removed 162 false danglings in Avalonia and 48 in ModernWpf.
- **A theme entry's side reaches the dictionaries it includes.** Themes are often split by
  directory, with the `Dark` entry holding a single `ResourceInclude`. And mutual exclusion is
  "two dictionaries reached from *different entries of the same group*", not "the same group id" —
  Semi.Avalonia declares the same `ThemeDictionaries` twice, in `SemiTheme.axaml` and
  `Index.axaml`, so every key was reached from two groups. 66 false `shadowed` findings.

All three Avalonia projects now report zero `fail`-level findings, and re-running the twelve
WPF/WinUI projects shows no finding lost or changed.

### .NET MAUI, and the namespace that made every key invisible

A probe of a fourth ecosystem — `dotnet/maui-samples` (1,238 XAML files across 231 separate sample
projects) and `dotnet/eShop` — found **zero keys** and **19,395 false danglings**. One cause:
MAUI's `x:` namespace is `http://schemas.microsoft.com/winfx/2009/xaml`, while WPF, WinUI and
Avalonia use `.../2006/xaml`. The 2006 URI was hard-coded, so every `x:Key` was invisible.

- **Both XAML language namespaces are recognised** for `x:Key` and `x:Name`.
- **"Loaded from code" is matched per project.** With 231 samples in one repository, matching a
  dictionary by filename alone meant that one sample mentioning `Colors.xaml` in C# exempted the
  other 230 from the orphan check.
- **Symlinks and directory junctions are skipped**, because following one that points at an
  ancestor never terminates. Noted in the README's limitations.

After the fix: 4,361 keys in maui-samples and 40 `fail`-level findings — **all of them real**;
`ThemePrimary`, `TextPrimaryColor` and the rest are defined nowhere in that repository. eShop goes
from 239 false danglings to zero. None of the fifteen existing projects changed by a single finding.

### The built-in WPF Fluent theme, and naming hints

- **`PresentationFramework.Fluent` keys are recognised** — 955 names generated from `dotnet/wpf`,
  the same way the WinUI list is generated. It is **opt-in**: the list is only consulted when the
  tree actually merges that theme, because WPF's Fluent theme is optional while WinUI's framework
  resources are always present. Excusing those names unconditionally would hide real danglings in
  every WPF project that does not use Fluent. `microsoft/WPF-Samples` goes from 448 `external`
  findings to 16, and no other project in the corpus changes by a single finding.
- **Dangling and unused findings name the closest key they can see.** Most of them are a typo or
  the leftover half of a rename — QuillNest's `InverseBoolToVis` sat next to an
  `InverseBoolToVisibilityConverter` that is referenced twelve times, and `microsoft/maui-samples`
  references `CardBackgroundColor` where it defines `CardBackground`.
  The comparison runs on the parts of the two names that actually differ, after the common prefix
  and suffix are stripped: without that, `Vector.Back` suggests `Vector.Clock` and
  `TextPrimaryColor` suggests `LightPrimaryColor`. A wrong suggestion is worse than none, so the
  tests for this feature are mostly about **staying quiet**.
- **`out-of-scope` now names where the key is defined** instead of saying "elsewhere in the tree".

### Getting the interfaces ready to freeze

1.0 means the interfaces stop changing, so this round was a last pass over them while they can
still be changed — plus tests that lock them.

Three traps found and fixed:

- **`--baseline b.json --write-baseline b.json` wiped the baseline to zero entries.** That is the
  natural way to re-record a ratchet, and the file is committed to the repository. `--write-baseline`
  now always records the full current set, not what is left after the old baseline is subtracted.
- **`--stale` without `--baseline` silently did nothing** — the exact sin this project complains
  about elsewhere. It is now a usage error.
- **An ignore comment with no reason suppressed findings anyway.** The design has always said the
  reason is required and a reasonless ignore is invalid; that was never implemented, so
  `<!-- xamlkeys-ignore -->` was an unaccountable silent-suppression channel. It now suppresses
  nothing, and the run prints a warning naming the lines.

Also: `--include-tests` (the option existed only in the config file), and a nudge when a baseline
has entries that no longer occur — a ratchet nobody tightens eventually hides new debt.

**The default gate is settled: it stays at `fail` only.** Across the twenty projects in the corpus,
gating on `fail` turns two of them red with 42 findings, every one verified by hand; gating on
`warn` would turn sixteen of them red with 2,536. A gate is worth having only if you believe it
when it fires, so the default stops at "your app will throw at load" and everything else is advice.

**Nine frozen surfaces, 37 tests.** CLI flags and positional arguments, the four exit codes and
their order, the JSON shape and `schemaVersion`, SARIF rule ids, the config schema and its default
severities, the baseline `keyVersion` and entry format, the action inputs, the ignore syntax, and
the default audit scope. Touching any of them turns CI red, so a change has to start by admitting
it is a change. Two more tests cross-check `docs/report.schema.json` and `docs/config-schema.md`
against what the tool actually writes and accepts — a spec nobody validates is decoration.
