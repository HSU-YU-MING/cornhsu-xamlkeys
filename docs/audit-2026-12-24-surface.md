# 公開介面清冊（2026-12-24 全面稽核）

> ⚠ **這是 2026-12-24、`47e746a` 那一刻的快照，不會跟著程式碼更新。** 現在的行為以 README、`--help`、
> `docs/config-schema.md` 與 SECURITY.md 為準。2026-12-26 的攻擊面分析（D8）點出這幾處已經不成立：
> - 報告的資料夾不存在時**不再替你建**，是 exit 2（0.7.0）；
> - 型別寫錯的設定檔與 baseline 不再崩潰，是 exit 2（0.7.0）；
> - `--rules` 只收 `--config` 與 `--lang`，其他稽核旗標都是 exit 2（0.7.0）；
> - `configOverrides`（`Config.HasOverrides`）也算 `dialect`、`failOn`、`themeFiles`（0.7.0）；
> - Action 沒寫 `version` 時裝的是跟它一起發的那一版工具，不是 NuGet 上最新的（0.7.0）；
> - 自動撿到設定檔時 stderr 那句 note 的措辭、函式庫專案裡懸空引用的等級（固定 warn／info，不看 `severities`）
>   以 `docs/config-schema.md` 為準（Unreleased）；
> - 掃描根、`--baseline`、`--screen`、`--expect-fingerprint`、`--expectations` 經過掃描根、目前目錄或 checkout 裡的連結時是 exit 2（Unreleased，見 SECURITY.md）。

這份清冊是**照程式碼**列的，不是照文件抄的：每一格都對得回 `src/`、`action.yml` 的某一行。
對照的版本是 `main`（`47e746a`）與最新的發行 tag `v0.6.0`。

> 這份檔只列「有什麼」。文件與程式對不上的地方、沒有測試守的地方，另外交給稽核的下一階段，
> 刻意不寫進這裡 —— 清冊要能被當成事實讀。

## 0. 跟 v0.6.0 比，還沒發行的東西

`git diff v0.6.0..main` 只動了三個檔，**沒有任何產品程式碼**：

| 檔 | 改了什麼 | 會不會進套件 |
|---|---|---|
| `README.md` | 「Which frameworks it reads」那段：從「唯一讀超過 WPF 的一支」改成「讀五種方言（加上 .NET MAUI）、唯一讀 Xamarin.Forms 的一支」 | 會（`PackageReadmeFile` 是 `README.md`），**下一版才會出現在 nuget.org 的頁面上** |
| `README.zh-Hant.md` | 同一段的中文 | 不會 |
| `tests/XamlKeys.Tests/RulesTests.cs` | 一行註解 | 不會 |

所以底下每一格的行為，**v0.6.0 與 `main` 相同**。

---

## 1. 指令列

進入點是 `src/XamlKeys.Cli/Program.cs`（頂層敘述式），套件 `Cornhsu.XamlKeys`，指令名 `xamlkeys`，
`net10.0`。**沒有子指令**：只有一個位置參數（掃描根）加旗標。`--rules` 刻意做成旗標而不是子指令
（裸的 `rules` 會跟同名資料夾撞）。

### 1.1 位置參數

| 參數 | 規則 |
|---|---|
| `<path>` | 掃描根，**必須是已存在的目錄**（否則 `not a directory: …`，exit 2）。只收一個，第二個是 `unknown argument: … (only one root path is accepted)`，exit 2。`--rules`、`--help`、`--version` 之外都必填（`a path to scan is required`，exit 2） |
| `--` | 之後的字一律是位置參數（`--` 之後再多一個也是 exit 2） |

### 1.2 旗標（`FrozenContractTests.Flags` 是窮舉清單，共 23 個含 `--help`）

「取值」欄：`path` 表示走 `Value()` —— 值必填、**不得以 `-` 開頭**，否則 `<flag> takes a path`，exit 2。

| 旗標 | 取值 | 預設 | 程式碼裡的行為 |
|---|---|---|---|
| `--json` | path | 不寫 | 寫 JSON 報告（§2.2）。寫檔前 `Directory.CreateDirectory` 上層；寫不了是 `cannot write '…'`，exit 2 |
| `--sarif` | path | 不寫 | 寫 SARIF 2.1.0（§2.3），只含 fail／warn |
| `--html` | path | 不寫 | 寫單檔 HTML（§2.5），隨 `--lang` |
| `--md` | path | 不寫 | 寫 Markdown 摘要（§2.4），隨 `--lang` |
| `--lang` | `en`\|`zh-Hant` | `en` | 只影響主控台、Markdown、HTML 與 `--rules`。認不得是 `--lang must be one of: en, zh-Hant`，exit 2。非英文時把 `Console.OutputEncoding` 設成無 BOM 的 UTF-8（失敗就吞掉） |
| `--msbuild` | 開關 | 關 | 在主控台報告之後再印 MSBuild 診斷（§2.6） |
| `--config` | path | `<path>/xamlkeys.config.json`（存在才用） | 設定檔（§3）。檔案不存在、不是 JSON、欄位錯是 exit 2（訊息見 §3）；**有幾種形狀會崩潰**而不是 exit 2，列在 §3 |
| `--baseline` | path | 無 | 套用 baseline（§4），檔案不存在是 `baseline not found: …`，exit 2 |
| `--write-baseline` | path | 無 | 把**全部** finding（套 baseline 之前的）寫成 baseline；這一次**一律 exit 0**（不可信的 exit 3 除外，見 §1.4） |
| `--stale` | 開關 | 關 | 列出 baseline 裡不再出現的項目。沒有 `--baseline` 是 exit 2 |
| `--fail-on` | `warn`\|`fail` | 設定檔的 `failOn`，否則 `fail` | gate 門檻。其他值是 exit 2 |
| `--dialect` | `wpf`\|`winui` | 由專案檔逐專案偵測 | 強制整棵樹的合併順序，並把 `dialectAutoDetected` 設成 false。其他值（含 `avalonia`）是 exit 2 |
| `--min-coverage` | 0–100 的數 | 設定檔的 `minCoverage`，否則 80 | 用不變文化剖析；NaN、Infinity、範圍外是 exit 2。**同一個門檻也套在「XAML 檔剖析成功率」上**（§1.4） |
| `--exclude` | path（片段） | 無 | 可重複。加進 `config.Exclude`：根相對路徑**不分大小寫的子字串**比對 |
| `--only` | path（檔或資料夾） | 無 | 可重複。全部分析完才篩（§1.5）。對不到任何檔是 exit 2 |
| `--include-tests` | 開關 | 關 | 等於設定檔的 `includeTests: true` |
| `--show-info` | 開關 | 關 | 主控台也印 info 級的 finding（`--screen` 下改成逐筆印 gap） |
| `--screen` | path | 無 | 可重複。改走畫面查找紀錄入口（§5） |
| `--expect-fingerprint` | path | 無 | `--screen` 必填 |
| `--expectations` | path | 無 | `--screen` 必填 |
| `--rules` | 開關 | — | 印規則目錄就結束（§1.6），不需要掃描根 |
| `--version` | 開關 | — | 印 `AssemblyInformationalVersion` 去掉 `+` 之後的部分，exit 0 |
| `-h`、`--help` | 開關 | — | 印用法到 stdout，exit 0 |

其他以 `-` 開頭的字：`unknown option: …` 加用法（stderr），exit 2。

旗標覆寫設定檔的順序（`Program.cs` 258–267 行）：`--fail-on`、`--min-coverage`、`--dialect` 蓋掉設定檔；
`--exclude` 是**附加**；`--include-tests` 只能打開。

### 1.3 旗標組合的拒收（全部 exit 2）

| 組合 | 訊息開頭 |
|---|---|
| `--rules` 配上掃描根、`--json`、`--sarif`、`--html`、`--md`、`--baseline`、`--write-baseline`、`--stale`、`--msbuild`、`--exclude`、`--only`、`--screen` 任一 | `--rules prints the rule catalogue and analyses nothing -- drop …` |
| `--stale` 沒有 `--baseline` | `--stale lists baseline entries that no longer occur, so it needs --baseline <path>` |
| `--expect-fingerprint` 或 `--expectations` 沒有 `--screen` | `--expect-fingerprint and --expectations only apply to --screen <path>` |
| `--screen` 缺 `--expect-fingerprint` | `--screen needs --expect-fingerprint <path> …` |
| `--screen` 缺 `--expectations` | `--screen needs --expectations <path> …` |
| 同一個 `--screen` 檔給兩次（`GetFullPath` 不分大小寫比） | `--screen was given the same file twice: …` |
| `--screen` 配 `--json`／`--sarif`／`--html`／`--md`／`--baseline`／`--write-baseline`／`--msbuild`／`--only` | `<flag> is not supported with --screen …`（程式的清單裡也有 `--stale`，但**到不了**：沒有 `--baseline` 時先撞上一列的 `--stale … needs --baseline`；有 `--baseline` 時清單裡 `--baseline` 排在前面，報的是 `--baseline is not supported with --screen`） |
| `--only` 配 `--write-baseline` | `--only cannot be combined with --write-baseline …` |

`--rules` **接受**而且會用到的：`--config`（印那份檔的判定與門檻）、`--lang`。
`--fail-on`、`--min-coverage`、`--dialect`、`--include-tests`、`--show-info`、`--expect-fingerprint`、`--expectations`
配 `--rules` 不拒收（後兩個連路徑存不存在都不看，exit 0），
其中 `--fail-on`／`--min-coverage` 不會反映在目錄上（目錄只讀設定檔，§1.6）。

`--screen` 下**接受**的：`--config`、`--lang`、`--show-info`、`--exclude`、`--include-tests`、`--dialect`、
`--min-coverage`（只影響剖析成功率那一道，§5.3）、`--fail-on`（刻意無效）。

### 1.4 退出碼（`DecideExit`，靜態入口）

| 碼 | 意思 | 何時 |
|---|---|---|
| 0 | 通過 | 沒有達到 gate 的 finding；或這一次寫了 baseline |
| 1 | 有違規 | `severity >= failOn` 而且不是 info 的 finding 至少一筆（套 baseline、`--only` 之後算） |
| 2 | 用法、設定或輸入錯誤 | §1.2、§1.3 的所有拒收；設定檔／baseline 讀不到或格式錯（§3、§4 列的崩潰形狀除外）；報告寫不出去 |
| 3 | 結果不可信 | `AnalysisResult.Untrustworthy`，**排在 1 前面、也排在「寫 baseline 就 exit 0」前面** |

`Untrustworthy` 的判定順序（凍結面，`FrozenContractTests` 守）：

1. `XamlFiles == 0` → `no XAML files were found under the scan root`（有測試路徑被略過時多一句）
2. `KeysDefined == 0` → `no resource keys were defined in the N XAML file(s) that were scanned -- either …`
3. 合併邊解析率 `MergeEdgesResolved / MergeEdges < MinCoverage`（沒有合併邊時算 100%）
   → `only X% of merged dictionaries could be resolved (minimum Y%) -- 'unused' cannot be trusted`
4. XAML 檔剖析成功率 `< MinCoverage` → `N of M XAML file(s) could not be parsed (minimum Y% must parse) -- …`

exit 3 時，最後一行在 stderr 印 `result is not trustworthy: <理由>`（`--lang zh-Hant` 是 `結果不能信：…`）。
`(minimum Y%)` 用 `F0` 格式（四捨五入到整數）。

### 1.5 `--only`（`AnalysisResult.KeepOnly`）

- 值可以是根相對路徑（正斜線或反斜線）或根底下的絕對路徑；比對整段、不分大小寫：檔案本身，或該資料夾底下。
- 縮的只有：findings、`parseErrorDetails`、`unresolvedSites`、`invalidIgnoreDetails`、`dynamicKeySiteDetails`。
  **計數器與解析率不縮**，所以 exit 3 那道門照舊看全專案。
- 每次都在 stderr 印 `only: … (the whole project is still analysed; …)`。
- 配 `--baseline`：不算 stale，改在 stdout 印 `baseline entries outside --only are not checked for staleness this run …`。

### 1.6 `--rules`（`Rules.Print`）

印到 stdout，exit 0；之前把 `Console.OutputEncoding` 無條件設成 UTF-8（失敗就吞掉）。內容依序：

1. 一段介紹（含 repo 網址）
2. `── what it reports ──`：每個 `FindingKind` 一列 `  XKnnnn  <slug>  <severity>[ (default <預設>)][  (?)]`，下一行是後果。
   `(?)` 標在 `out-of-scope`、`external`、`unused`。
3. `── the trust gate ──`：門檻（`{MinCoverage:0.#}%`）與三條放寬的路
4. `── frameworks ──`：WPF、WinUI/UWP、Avalonia、Xamarin.Forms、.NET MAUI 與各自的合併順序
5. `── exit codes ──`：0／1／2／3 的一行說明
6. ignore 註解的示範與 `--msbuild` 的一句話

`--config` 讀不到：exit 2，訊息是 `Config.Load` 包好的 `cannot read config '<路徑>': Could not find file …`，
或 §3 的設定檔錯誤訊息。`Program.cs` 205–206 行（`--rules`）與 246–250 行（靜態入口）的 `config not found: …`
是**死碼**：`Config.Load` 已經把 `IOException`（含 `FileNotFoundException`／`DirectoryNotFoundException`）
包成 `ConfigException`，那兩個 catch 與 `!File.Exists` 的檢查永遠走不到。

### 1.7 主控台輸出（stdout，`Report.WriteConsole`）

- 依檔名（序數排序）分組：檔名一行，底下每筆 `  <行號,5>  <severity,-4> <kind,-18> <訊息>[ [side]]`，組間空行。
  預設不印 info 級（`--show-info` 才印）。
- 摘要：`N XAML file(s), N dictionar(ies), N key(s), N reference(s)`、
  `merged dictionaries resolved: a/b (x.x%)`、各 kind 的計數一行（全 0 時是 `no findings`）。
- 35 條左右的 `note:`／`warning:`／`tip:`，**只在對應計數器非零時才印**（`Report.cs` 241–347 行）。
  `tip:` 在 finding ≥ 50 時建議 baseline。
- baseline 相關的 stdout：`wrote baseline with N entr(ies) to …`、`N baseline entr(ies) no longer occur -- …`
  （`--stale`）、`every baseline entry still occurs; nothing to tighten`、`tip: N baseline entr(ies) no longer occur. …`
  （沒有 `--stale`、也沒在寫 baseline 時）。
- stderr：自動撿到的設定檔**放寬了結果**時（`Config.HasOverrides`）印
  `note: using '…' found in the scanned tree; it changes severities, suppressions or thresholds. …`。
- 掃描來的字串一律過 `Report.OneLine`（控制字元、U+2028／U+2029 轉義，`##vso[`、`##[` 拆開）；
  行首的檔名過 `Report.LineStart`（`::` 開頭補 `./`）。

---

## 2. 輸出格式

### 2.1 共通

- finding 的 `file` 一律是**根相對、正斜線**路徑；排序是 severity（fail 先）→ kind → file → line → key。
- `kind`（slug）與 SARIF／MSBuild 規則 ID：

| enum | slug | 規則 ID | 預設 severity |
|---|---|---|---|
| `DanglingStatic` | `dangling-static` | `XK0001` | fail |
| `DuplicateKey` | `duplicate-key` | `XK0002` | fail |
| `DanglingDynamic` | `dangling-dynamic` | `XK0003` | warn |
| `OutOfScope` | `out-of-scope` | `XK0004` | warn |
| `Shadowed` | `shadowed` | `XK0005` | warn |
| `Unused` | `unused` | `XK0006` | warn |
| `OrphanDictionary` | `orphan-dictionary` | `XK0007` | warn |
| `External` | `external` | `XK0008` | info |
| `ShadowedIdentical` | `shadowed-identical` | `XK0009` | info |

- severity：`info`、`warn`、`fail`。side：`neutral`、`dark`、`light`、`high-contrast`。
- 函式庫專案裡解析不到的引用會再降一級（`dangling-static` → warn、`dangling-dynamic` → info）。
- JSON、SARIF、MSBuild **不隨 `--lang` 變**。

### 2.2 JSON（`--json`，`Report.ToJson`，說明檔 `docs/report.schema.json`）

UTF-8、縮排、無 BOM。最上層依序：

| 欄位 | 型別 | 內容 |
|---|---|---|
| `schemaVersion` | int | `1`（只在 major 遞增） |
| `toolVersion` | string | 同 `--version` |
| `exitCode` | int | `DecideExit` 算出的退出碼（0.6.0 起；值只會是 0、1、3）。JSON 是四種報告裡第一個寫的 —— 之後的 `--sarif`／`--html`／`--md` 寫不出去時行程改 exit 2，JSON 裡留的仍是先前算好的那個碼 |
| `summary` | object | 見下 |
| `findings` | array | 每筆 `kind`、`severity`、`key`、`file`、`line`、`side`、`message`；選填 `related{file,line}`、`externalSource` |
| `parseErrorDetails` | array | `{file, message}` |
| `invalidIgnoreDetails` | array | `{file, line}` |
| `dynamicKeySiteDetails` | array | `{file, line, expression}` |

`summary` 的欄位（照寫出的順序）：
`dialect`（`wpf`／`winui`）、`dialectAutoDetected`、`dialectMixed`、`xamlFiles`、`csharpFiles`、`dictionaries`、
`mergeEdges`、`mergeEdgesResolved`、`coverage`（四捨五入到一位小數）、`keysDefined`、`references`、`suppressed`、
`baselineSuppressed`、`parseErrors`、`unresolvedSites`、`invalidIgnores`、`dynamicKeySites`、
`keysNamedNearDynamicLookups`、`keysMatchingComposedLookups`、`keysNamedInCode`、`dynamicKeysNamedInCode`、
`keysAddedInCode`、`keysMatchingComposedWrites`、`keysResolvedThroughHosts`、`keysFromControlResources`、
`startupResources`、`layeredOverrides`、`keysNoCodeBuiltDictionaryNames`、`shadowedButResolvedByStatic`、
`keysUsedAsFields`、`dictionariesCreatedInCode`、`placedTeachingTips`、`inlineDictionaryKeys`、
`conditionalAlternatives`、`keyedDictionaries`、`classBackedDictionaries`、`libraryKeyOverrides`、
`frameworkKeyOverrides`、`unusedOnlyViaUnused`、`configOverrides`（= `Config.HasOverrides`）、`hasApplication`、
`projects`、`applicationProjects`、`libraryKeysNotChecked`、`variantDictionaryGroups`、`frameworkProvided`、
`winUiKeySource`、`winUiKeyCount`、`wpfFluentThemeInUse`、`wpfFluentKeySource`、`wpfFluentKeyCount`、
`runtimeLoadedDictionaries`、`implicitThemeDictionaries`、`runtimeSelectedFamilyFiles`、
`libraryUnresolvedReferences`、`unusedDefinitions`、`crossProjectReferences`、`testFilesExcluded`、
`sides`（array）、`externalSources`（array）、`knownThemeSources`（array）、`themePacksInUse`（array，排序）、
`counts`（每個 kind 一格，camelCase：`danglingStatic` …）、`severities`（`fail`、`warn`、`info`）。

`Config.HasOverrides` 看的是：`severities` 有覆寫、`usedAtRuntime` 非空、`externalDictionaries` 非空、
`exclude` 非空（含 `--exclude`）、`includeTests`（含 `--include-tests`）、`minCoverage ≠ 80`（含 `--min-coverage`）。

### 2.3 SARIF（`--sarif`，`ReportSarif.ToSarif`）

- `version` `2.1.0`，一個 run；`tool.driver` 的 `name` `XamlKeys`、`version`、`informationUri`
  （`https://github.com/HSU-YU-MING/cornhsu-xamlkeys`），`rules` 列出全部九個 kind（`id`、`name` = slug、`shortDescription.text`）。
- `results` **只有 fail／warn**：`ruleId`、`level`（fail → `error`、warn → `warning`）、`message.text`、
  一個 `physicalLocation`（`artifactLocation.uri` = 根相對路徑，**不做 URI 編碼**；`region.startLine` 至少 1）。

### 2.4 Markdown（`--md`，`ReportMarkdown.ToMarkdown`）

給 PR 留言用，全 ASCII（英文時），沒有時間戳。

1. `## XamlKeys - resource key audit`
2. 結論一行：exit 0 → `:white_check_mark: **PASS**`、exit 3 → `:warning: **NOT TRUSTWORTHY**`、其他 → `:x: **FAIL**`，
   接 fail／warn／info 計數與檔數、字典數、鍵數、引用數、合併解析率
3. `### What this run could not see`（有東西才出現）：不可信的理由、讀不到的字典、剖析失敗的檔、動態查找、
   無效的 ignore（每類最多列 `MaxDetailsPerKind` = 10 筆），再一個 `<details>` 收「被算成有人用／不擋／被壓掉」的計數
4. 依等級分組的表 `| Location | Kind | Key | Message |`：fail、warn 用 `### fail (N)`；info 收進 `<details>`。
   每級最多 `MaxRowsPerSeverity` = 50 列，超過的寫一行「還有幾筆，完整的在 JSON」
5. `<sub>Generated by XamlKeys `版本` - …</sub>`

掃描來的字串一律走 `ReportMarkdown.Code()`（code span、`|` 轉義、換行收成空白、超過 `MaxCellLength` = 200 字截斷）。

### 2.5 HTML（`--html`，`ReportHtml.ToHtml`）

單一檔、內嵌 CSS、**沒有 script、沒有外部資源**；fail／warn／info 的篩選是純 CSS 的 checkbox。
標題區含**掃描根的絕對路徑**與工具版本、四個計數與合併解析率；`What this run could not see`；不可信時一段
`Result is not trustworthy`；依檔分組的表（line、severity、kind、key、what）。HTML 不帶退出碼。

### 2.6 MSBuild（`--msbuild`，`Report.WriteMsBuild`，印在 stdout 主控台報告之後）

每筆非 info 的 finding 一行：`<file>(<line>): error|warning XKnnnn: <message>`。

---

## 3. 設定檔 `xamlkeys.config.json`（`Config.Load`，說明檔 `docs/config-schema.md`）

自動撿：**`<掃描根>/xamlkeys.config.json`**（`Program.DefaultConfigIn`，只看根目錄本身）。
JSON 允許註解與結尾逗號；根必須是物件；**不認得的屬性是錯誤**（exit 2）。

訊息：檔案不存在或讀不了是 `cannot read config '<路徑>': <例外訊息>`，不是 JSON 是 `config is not valid JSON: …`，
其餘是下表各欄的訊息。

⚠ 底下這幾種形狀**不是 exit 2，是未處理例外崩潰**（2026-12-24 用 `--config` 實測；`Config.Load` 只把
`IOException`、`JsonException` 轉成 `ConfigException`）：

- `--config` 指著一個資料夾：`UnauthorizedAccessException`（Windows）
- `severities` 的值不是字串（例如 `{"unused": 1}`）：`s.Value.GetString()` 丟 `InvalidOperationException`
- `externalDictionaries` 的元素不是物件（例如 `[1]`），或 `assembly`／`path` 不是字串：同上

| 欄位 | 型別 | 預設 | 驗證 |
|---|---|---|---|
| `dialect` | `"wpf"`\|`"winui"` | 偵測 | 其他字串是錯誤；明寫會設 `DialectAutoDetected = false` |
| `exclude` | string[] | `[]` | 非字串元素是錯誤；空字串略過 |
| `includeTests` | bool | `false` | 非布林是錯誤 |
| `usedAtRuntime` | string[] | `[]` | 結尾 `*` 是前綴比對，否則完全相等（大小寫有別） |
| `externalDictionaries` | `{assembly, path}[]` | `[]` | 兩個都要非空字串；組件名不分大小寫。範圍外的路徑由 `SourceResolver` 忽略 |
| `themeFiles` | `{dark?: string[], light?: string[]}` | 空 | 根相對路徑**不分大小寫的子字串**比對，命中的字典標成 dark／light |
| `failOn` | `"fail"`\|`"warn"` | `"fail"` | 其他字串是錯誤 |
| `minCoverage` | 0–100 的數 | `80` | 非數字、NaN／Infinity、範圍外是錯誤 |
| `severities` | `{<slug>: "fail"\|"warn"\|"info"}` | 空 | 不認得的 slug 是錯誤 |

內建的排除（`Analyzer.Classify`，不分大小寫的整段比對）：`bin`、`obj`、`node_modules`、`packages`、`artifacts`、
`TestResults`、點開頭的目錄。測試路徑（`includeTests` 關著時略過並計入 `testFilesExcluded`）：
`TestData`、`Fixtures`、`TestCases`，以及以 `.` 切開後任一段是 `Test`／`Tests`、以大寫 `Tests` 結尾而且長度 > 5、
或以 `TestHarness` 開頭。列舉時跳過 Hidden、System 與重解析點（符號連結、接合點）。

---

## 4. Baseline 檔（`Baseline`）

```json
{ "keyVersion": 1, "toolVersion": "…", "entries": ["<kind>|<file>|<key>|<side>", …] }
```

- 比對鍵是 `kind|file|key|side`，**不含行號**；`entries` 寫出時序數排序。
- 讀：`keyVersion` 不是 1（含缺欄位 → 當成 0）是錯誤，exit 2；`entries` 缺或不是陣列時**默默**當成空（不報錯，
  結果是一條都不壓 —— fail closed，但跟設定檔「型別錯就 exit 2」不一致）；空字串與 `null` 略過。
- 檔案不存在（或是個資料夾）：`File.Exists` 先擋，`baseline not found: … (create it with --write-baseline)`，exit 2。
- ⚠ 會**崩潰**而不是 exit 2 的形狀（2026-12-24 實測）：根不是物件（例如 `[]`，`TryGetProperty` 丟
  `InvalidOperationException`）；`entries` 裡有非字串、非 `null` 的元素（例如 `[1]`，`GetString()` 丟同一個例外）。
- 套用時把命中的 finding 移除，計入 `suppressed` 與 `baselineSuppressed`，並把 unused 的定義數一起扣掉。

---

## 5. 畫面查找紀錄入口（`--screen`，`Recorded.cs` 與 `Measured/`）

### 5.1 讀的檔

| 檔 | 驗證 |
|---|---|
| `--screen`（可多個） | 共用畫面格式。綱要是 `schemas/screen.schema.json` 的副本（嵌入成資源 `XamlKeys.Core.screen.schema.json`），由手寫驗證器檢查；不允許重複屬性；`controls[].id` 不得重複；讀的是 `controls[].resourceLookups[].key` 與 `.result.state`（`Found`／`NotFound`／`Unknown`） |
| `--expect-fingerprint` | 必須符合綱要裡 `fingerprint` 那一段；比對是**整份正規化後的 JSON 字串相等**（鍵排序、去空白） |
| `--expectations` | 手驗（**沒有**拿 `schemas/scenario.schema.json` 驗）：根是物件、`scenario` 非空字串、`requiredControls` 選填（字串陣列、不得有空字串）、`requiredRules` 選填（物件，只讀 `XamlKeys` 那一欄）。不允許註解與結尾逗號；`controls` 那一段刻意不讀 |

### 5.2 判定順序與退出碼（`Recorded.Run` → `Decide`）

| 順序 | 條件 | 碼 |
|---|---|---|
| 1 | 任一檔讀不到、不是 JSON、不合綱要 | 2（`cannot read screen data: …`） |
| 2 | `requiredRules.XamlKeys` 點名 `resource-key-resolves` 以外的規則 | 2 |
| 3 | 任一畫面的 `combination.scenario` ≠ 清單的 `scenario` | 2 |
| 4 | 任一畫面的指紋對不上 | 3（stderr 一行理由） |
| 5 | 任一畫面少了 `requiredControls` 裡的控制項 | 3（stderr 逐一點名） |
| 6 | 靜態掃描 `ReferencesIncomplete`（0 個 XAML、0 個鍵、剖析成功率 < `MinCoverage`） | 3（stderr 一行理由）。**不看合併解析率** |
| 7 | 一次都沒判定到（`Decided == 0`） | 3 |
| 8 | 有 `lookup-disagrees`（紀錄說 Found、靜態說 dangling-static／dangling-dynamic） | 3（stderr 一行理由） |
| 9 | 有紀錄明寫 `NotFound` 的查找 | 1 |
| 10 | 其他 | 0 |

`--fail-on` 在這個入口沒有作用。四種 gap（`reported-unknown`、`key-never-observed`、`no-lookup-section`、
`no-lookup-reached`）只計數，永遠不擋。

### 5.3 輸出（只有主控台）

`scenario: … (N required control(s) present in every recording)`（清單沒有必要控制項時改說「沒有東西在擋短紀錄」）、
`screens: N theme(s) recorded (…)`、`recorded lookups: N decided, N reported unknown`、每筆違規
`  !! FAIL <key>  not found at runtime  [<theme>]  <control>` 加候選位置、每筆對不上
`  ?? lookup-disagrees …`、`  not decided:` 與各 gap 的計數、`--show-info` 時逐筆 `    info …`、
`decided: x% …`、`cross-checked: x% …`。報告本體隨 `--lang`；exit 2 的訊息刻意只有英文。

---

## 6. GitHub Action（`action.yml`，composite）

### 6.1 inputs（`FrozenContractTests.ActionInputs` 是窮舉清單）

| input | 預設 | 驗證（Validate inputs 那一步，壞值 exit 2、在安裝任何東西之前） |
|---|---|---|
| `root` | `.` | 不得含換行、不得以 `-` 開頭 |
| `working-directory` | `.` | 不得含換行 |
| `version` | `''`（最新版） | 不得含換行 |
| `config` | `''` | 不得含換行、不得以 `-` 開頭 |
| `baseline` | `''` | 不得含換行、不得以 `-` 開頭 |
| `fail-on` | `''` | `''`、`warn`、`fail` |
| `min-coverage` | `''` | `^([0-9]+(\.[0-9]+)?)?$`、不得含換行（範圍交給 CLI） |
| `comment` | `'true'` | `true`／`false` |
| `upload-report` | `'true'` | `true`／`false` |
| `sarif` | `'false'` | `true`／`false` |
| `artifact-name` | `xamlkeys-report` | `^[A-Za-z0-9._-]{1,100}$`、不以 `-` 開頭、不能全是點 |

**沒有 outputs**（`FrozenContractTests` 斷言沒有 `outputs:`）。

### 6.2 steps

| # | 名稱 | 做什麼 |
|---|---|---|
| 1 | Validate inputs | 先刪掉 `$RUNNER_TEMP` 裡上一次呼叫的三個報告檔，再驗 §6.1 |
| 2 | Setup .NET | `actions/setup-dotnet@0f4a354…`（v6.1.0），`10.0.x` |
| 3 | Install XamlKeys | `dotnet tool install --tool-path "$RUNNER_TEMP/xamlkeys-tool" Cornhsu.XamlKeys [--version …]`，路徑寫進 `GITHUB_PATH` |
| 4 | Run audit | 在 `working-directory` 跑 `xamlkeys --json $RUNNER_TEMP/xamlkeys-report.json --md $RUNNER_TEMP/xamlkeys-report.md [--sarif $RUNNER_TEMP/xamlkeys.sarif] [--config] [--baseline] [--fail-on] [--min-coverage] -- <root>`；輸出包在隨機 token 的 `::stop-commands::` 裡；退出碼寫進 step output `exit` |
| 5 | Comment report on PR | 只在 `pull_request` 且 `comment == 'true'`；`continue-on-error`；以 `<!-- artifact-name -->` 當標記、只改 `github-actions[bot]` 的留言、`--paginate`；超過 60,000 位元組時整行截斷 |
| 6 | Annotate findings | `always()`；jq 把每筆 finding 轉成 `::error`／`::warning`／`::notice`（info 也標），路徑補上 workspace 相對前綴、依規格跳脫 |
| 7 | Make SARIF paths repo-relative | `sarif == 'true'`；把 uri 補前綴並逐段 `@uri` 編碼 |
| 8 | Upload SARIF | `github/codeql-action/upload-sarif@915412f…`（v4.39.5），`continue-on-error`；category 只在非預設 artifact-name 時給 |
| 9 | Upload report | `upload-report == 'true'`；`actions/upload-artifact@cf430e0…`（v7.0.2），上傳 JSON 與 Markdown，`if-no-files-found: ignore` |
| 10 | Enforce gate | `exit "$XK_EXIT"` |

Action 讀的環境變數：`RUNNER_TEMP`、`GITHUB_PATH`、`GITHUB_OUTPUT`、`GITHUB_REPOSITORY`、`GITHUB_WORKSPACE`，
以及它自己用 `env:` 帶進去的 `XK_*`、`GH_TOKEN`。

---

## 7. 環境變數與檔案系統

- **CLI 不讀任何環境變數**（`src/` 裡沒有 `Environment.GetEnvironmentVariable`）。
- 讀（都在掃描根底下，經 `SourceResolver` 的範圍檢查）：`*.xaml`、`*.axaml`、`*.cs`、`*.csproj`、`*.vcxproj`、
  `*.vbproj`；有 XAML 的 `.vcxproj` 專案底下的 `*.cpp`／`*.h`；code-behind 候選（`X.xaml.cs`、`X.cs`、`.cpp`、`.h`、`.vb`）；
  從專案目錄往上到根為止最近的 `Directory.Build.props`；`externalDictionaries` 指到的目錄（只收根底下）。
- 另外讀：設定檔、baseline、`--screen`／`--expect-fingerprint`／`--expectations` 指定的檔。
- 寫：`--json`、`--sarif`、`--html`、`--md`（會建立上層目錄）、`--write-baseline`（**不**建立上層目錄）。
- XAML 剖析：`XmlReader` 先串流探深度，超過 `MaxElementDepth` = 512 層的檔跳過並記成剖析失敗。
- 套件內嵌資源：`WinUiFrameworkKeys.json`、`FrameworkKeys.Packs` 的 18 份主題鍵名清單（第一份是 `wpf-fluent`
  的 `WpfFluentKeys.json`，其餘 17 份是 Avalonia、Uno、WPF 函式庫與 Community Toolkit 的主題），以及 `screen.schema.json`。

---

## 8. 維護用腳本（不進套件）

| 腳本 | 用途 | CI 有沒有跑 |
|---|---|---|
| `scripts/verify-readme-sample.ps1` | README 的示範輸出與實跑一致（`-Update` 重貼） | 有 |
| `scripts/verify-screen-sample.ps1` | 兩份 README 的 `--screen` 示範輸出 | 有 |
| `scripts/verify-readme-facts.sh` | README 的 Action 範例釘的版本 = CHANGELOG 最新版（`--update`） | 有 |
| `scripts/verify-shared-format.sh` | 共用格式副本與上游逐位元組相同（**要連網**） | 有 |
| `scripts/verify-baselines.ps1` | 自家三個專案的結果（`baselines/*.json`） | 沒有（本機） |
| `scripts/corpus-run.sh`、`scripts/corpus-compare.mjs` | 外部語料（`docs/corpus.tsv`）比對（**要連網**） | 沒有 |
| `scripts/regenerate-framework-keys.mjs` | 重產框架鍵清單 | 沒有 |
| `scripts/make-icon.py` | 產 `icon.png` | 沒有 |
