# <img src="https://raw.githubusercontent.com/HSU-YU-MING/cornhsu-xamlkeys/main/icon.png" width="28" alt=""/> XamlKeys

**XAML 資源鍵的靜態作用域稽核。支援 WPF、WinUI、Avalonia 與 .NET MAUI。不開 App、全專案掃、CI 退出碼。**

[![NuGet](https://img.shields.io/nuget/v/Cornhsu.XamlKeys)](https://www.nuget.org/packages/Cornhsu.XamlKeys)
[![CI](https://github.com/HSU-YU-MING/cornhsu-xamlkeys/actions/workflows/ci.yml/badge.svg)](https://github.com/HSU-YU-MING/cornhsu-xamlkeys/actions)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

[English](README.md)

`{StaticResource}` 指向一個不存在的鍵，執行期會丟例外，而**編譯器不檢查這件事**。
獨立字典檔裡放兩個一樣的 `x:Key`，載入時 parser 一樣會丟錯 —— 編譯器只在重複的鍵寫在
同一個編譯的檔裡時擋下來（`MC3020`）。
被合併順序默默蓋掉的鍵會一直畫錯顏色。沒人用的鍵會一直躺在那裡，直到有人刪錯那一個。

XamlKeys 解析你的 XAML，算出**每一個引用實際上會解析到哪一份定義**，有問題就讓 CI 紅燈。

```bash
dotnet tool install -g Cornhsu.XamlKeys
xamlkeys path/to/your/wpf/project
```

> 需要 **.NET 10 runtime**。解析本身是純 XML、不依賴 WPF，Linux CI 一樣跑得動 ——
> 這個 repo 自己的 CI 就是在 `ubuntu-24.04` 上建置、測試與守門的。

## 它會找出什麼

| 種類 | 分級 | 意思 |
|---|---|---|
| `dangling-static` | **fail** | `{StaticResource K}`（或 WinUI／UWP 的 `{ThemeResource K}`）但沒有人定義 `K`。ThemeResource 找不到跟 StaticResource 一樣是 XAML 剖析例外。執行期丟例外——載入時，或寫在 Style 的 Setter 裡時要等那個屬性第一次被用到（`FocusVisualStyle` 的 Setter 要等鍵盤焦點，所以視窗能正常開、之後才當掉）。 |
| `duplicate-key` | **fail** | 同一本字典裡同一個 `x:Key` 兩次。**獨立的字典檔**編得過、載入時才丟錯；寫在**同一個**編譯的 XAML 檔裡則由標記編譯器擋下（`MC3020`）。兩種形狀 2026-12-15 拿真的編譯過的 WPF App 量過。 |
| `dangling-dynamic` | warn | `{DynamicResource K}`（或程式碼裡的查找）找不到。默默退回預設值。 |
| `out-of-scope` | warn | `K` 在專案裡存在，但不在這個引用看得到的地方。 |
| `shadowed` | warn | 合併順序讓這份定義永遠輪不到，而且贏家的內容**不一樣**。 |
| `shadowed-identical` | info | 同上，但每一份都一模一樣 —— 多餘，不是錯。 |
| `unused` | warn | XAML 與 C# 都沒有引用這個鍵；或某個視窗自己的那一份，視窗裡沒有任何東西碰得到（複製貼上之後忘了接的樣式）。 |
| `orphan-dictionary` | warn | 沒有人合併、程式也沒有載入的資源字典。 |
| `external` | info | 這個鍵可能來自一本讀不到的合併字典。 |

預設只有 `fail` 會擋建置。`--fail-on warn` 可以把門關緊。

## 它會告訴你那個名字原本大概是什麼

多數懸空與沒人用的鍵是打錯字、或改名改到一半留下的另一半，所以 finding 會點名它看得到的最接近的那個鍵
（`--lang zh-Hant` 的輸出）：

```
'InverseBoolToVis' 有定義，但 XAML 與程式碼裡都沒有人引用。有一個名字很像的鍵 'InverseBoolToVisibilityConverter' 被引用 —— 這個是不是改名了？
```

這個建議刻意很安靜：它只比兩個名字**真正不一樣**的那一段（先拿掉共同的開頭與結尾）。不這樣做的話，
`Vector.*` 底下的每個鍵看起來都像彼此，而一個錯的建議比沒有建議更糟 —— 它讀起來像答案。

## 為什麼「合併順序」就是這題的全部

把所有 `x:Key` 找出來是半小時的事。價值在下一步：**哪一份定義會贏。**

WPF 查找資源的順序是：元素自己的 `Resources` → 沿樹往上每一層 → `Application.Resources`。
單一字典內部的規則更刁：字典**自己的**項目優先於合併進來的，而合併進來的字典之間
**最後宣告的贏** —— 跨合併字典的重複鍵是合法的，不會丟錯。**WinUI 的順序相反。**

所以這三個問題都不是搜文字能回答的：

- 「定義了兩次」只有在兩份都在同一個查找作用域裡才是問題
- 「沒人用」取決於誰看得到它
- 「不存在」取決於你站在哪裡

XamlKeys 把作用域圖建出來，三個問題都從那張圖回答。

## 它不會叫你刪掉它看不見的東西

這類工具最糟的失敗，是報出「48 個鍵沒人用」，使用者照著刪，然後 App 壞掉。
所以每一塊盲區都**計數並印出來**，絕不吞掉：

- 讀不到的合併字典 → `external`，而且 **unused 的結論被宣告為不完整**
- C# 裡組出來的鍵名（`FindResource($"Icon{name}")`）→ 計入動態查找點
- 先放進變數再交給查找的鍵名（`var k = ok ? "Green" : "Red"; ...SetResourceReference(p, k)`）
  → 那個檔裡跟鍵同名的字串都算有人用，而且數量會印出來
- **函式庫**專案的鍵 → 完全不判（那是它的公開 API）
- 讀不到的字典太多、或解析失敗的 XAML 檔太多 → **exit 3**，「結果不可信」

`exit 3` 是刻意的。「我看不到你的字典」跟「我看過了沒問題」不可以長成同一個綠勾。

## HTML 報告

主控台在舊專案上就是一面牆（語料裡光 ScreenToGif 一個專案就是 672 筆）。`--html` 產生一份**單一檔案**的報告：
內嵌 CSS、**沒有 script**（篩選是純 CSS）、沒有外部資源、沒有時間戳，
CI 的 artifact 直接點開就能看，也 diff 得動。

```bash
xamlkeys src --html xamlkeys-report.html
```

頁面最上面是「這次執行看不到什麼」，因為那是「unused 可不可信」的前提。

## 退出碼

| 碼 | 意思 |
|---|---|
| 0 | 通過 |
| 1 | 有達到 gate 的 finding |
| 2 | 用法、設定或輸入檔錯誤 |
| 3 | 結果不可信（什麼都沒掃到、太多字典讀不到，或太多 XAML 檔解析失敗）。加 `--msbuild` 時多一行 `error XK0100` |

## 導入既有專案

真實專案一開始一定有債。記錄一次，之後只擋新增的：

```bash
xamlkeys src --write-baseline xamlkeys-baseline.json   # 一次，檔案進版控
xamlkeys src --baseline xamlkeys-baseline.json         # 之後都這樣跑
```

還掉一些債之後，執行結果會提醒你（`tip: 3 baseline entr(ies) no longer occur`）。
這時把棘輪收緊，修好的項目才不會悄悄回來：

```bash
xamlkeys src --baseline xamlkeys-baseline.json --stale                                       # 看哪些不見了
xamlkeys src --baseline xamlkeys-baseline.json --write-baseline xamlkeys-baseline.json       # 收緊
```

baseline 的比對鍵**刻意不含行號** —— 否則一次格式化就讓整份失效。

結果不可信（exit 3）的那一跑**不寫 baseline**：會印 `baseline not written`，檔案維持原樣。
把「工具沒看到」凍成「沒有債」的話，下一次每一筆都會被當成新的。報告檔（`--json`、`--sarif`、`--html`、`--md`、
`--write-baseline`）是全部一起寫、或一份都不寫；資料夾不存在是 exit 2，不會替你建。

要豁免單一個鍵（理由必填，而且被壓掉的項目會計入 summary）。標記與元素之間可以隔別的註解，
不能隔別的元素或文字。沒寫理由、或停在文字、被註解掉的元素前面的標記沒有作用，而且會列出來：

```xml
<!-- xamlkeys-ignore: 這個鍵由外掛在執行期取用 -->
<SolidColorBrush x:Key="PluginAccent" Color="#FF4081" />
```

## 稽核 App 真的查到了什麼

靜態作用域分析答不出一個問題：在實際的主題與實際的作用域裡，某一次查找到底拿到了什麼。
淺色主題下解析得到的引用，深色下可能是空的，而 App 會默默用備援值 —— 畫面看起來正常。

把 App 的資源查找紀錄（[共用畫面格式](schemas/screen.schema.json)）餵給 `--screen`：

```powershell
xamlkeys ./src --screen light.json --screen dark.json \
  --expect-fingerprint fingerprint.json --expectations expectations.json
```

```text
scenario: main-window  (2 required control(s) present in every recording)
screens: 2 theme(s) recorded (dark, light)
recorded lookups: 2 decided, 2 reported unknown
  !! FAIL SharedBrush  not found at runtime  [dark]  page-background
      Views/MainWindow.xaml:9 (Static)
  not decided:
    reported-unknown          2
    key-never-observed        9
decided: 50.0% of the recorded lookups (2 of 4)
cross-checked: 100.0% of the decided lookups (2 of 2) had a static reference to compare against
```

三種結果刻意分開：

| 結果 | 什麼情況 | 擋不擋版 |
|---|---|---|
| 已解析 | 查到了 | 不報 |
| **查找失敗** | App 回報 `NotFound` —— 這是可重現的事實 | **擋** |
| 未判定 | 匯出端說不知道，或這次執行沒走到那個查找 | **不擋**，但一定計數 |

報告指的是**那一次查找**，不是那個鍵：上面那行寫著深色主題，因為同一份定義在淺色下完全正常，
指著 `SharedBrush` 只會讓你去改一個沒問題的東西。同名鍵有多個引用位置就列候選、不挑一個；
鍵名是執行期組出來的時候照樣報那次失敗，只是沒有原始碼位置可以指。

多出來的那兩個檔都是必填的，而且都不是形式。**指紋**讓數字可以比較：沒有它，輸出變了
說不出是工具改了還是 App 改了。**情境清單**讓綠燈有意義：畫面資料是匯出端交的，而
交幾個控制項也是匯出端決定的。少交一個，這支工具就只是看不到那個控制項的任何東西 ——
0 筆違規、exit 0。所以「哪些控制項一定要在」由版本控制裡的清單指名，不是由被稽核的資料
自己指名；紀錄少一個就是 exit 3。指紋擋不到這件事：它記的是 commit、匯出器與輸入檔的
雜湊，所以一份短紀錄的指紋可以完全對得上。

清單一定要有 `scenarioFormatVersion`（1）、`scenario` 與 `requiredControls`，照共用的
`schemas/scenario.schema.json`；少任何一個、或版本不是 1，都是 exit 2。真的什麼都不要求的話，明寫
`"requiredControls": []` —— 報告第一行會說出來：那表示沒有東西在擋短紀錄，這件事應該看得到，而不是靠你假設。

掃描根目錄照樣必填：靜態引用就是把紀錄接回原始碼位置的那條線。`--fail-on` 在這個入口沒有作用
（量到的查找失敗只有一級 —— 用了備援值不是減輕的理由）；報告旗標（`--json`、`--sarif`、`--html`、
`--md`、`--msbuild` 與 baseline 那三個）配 `--screen` 是用法錯誤，不是悄悄忽略 ——
因為一次查找不一定有唯一的原始碼位置可以填進去。指紋對不上、或一次都沒判定到，都是 exit 3，不是 exit 0，理由印在 stderr。

上面最值得看的數字是 `key-never-observed`：專案裡有九個鍵有人引用，但這次執行一次都沒走到，
多數在沒人打開的視窗裡。**它們不是找不到的鍵。** 這支工具最嚴重的失敗，是叫你刪掉其實有用的東西。

## 放進 CI

### GitHub Action

```yaml
permissions:
  contents: read
  pull-requests: write            # PR 留言用（comment: true，預設）
  security-events: write          # 只有 sarif: true 才需要
steps:
  - uses: actions/checkout@v7
  - uses: HSU-YU-MING/cornhsu-xamlkeys@v0.8.0
    with:
      root: src/MyApp
      version: 0.8.0              # 工具的版本也要釘：還在 0.x，請釘確切版本
      sarif: true                 # 上傳到 code scanning
```

Action 會自己裝 .NET 與工具、跑 `xamlkeys`、把每一筆 finding 標在 PR 的那一行上、把 Markdown 報告貼成 PR 留言
（同一則留言，每次 push 更新）、把 JSON 與 Markdown 報告上傳成 workflow artifact、要的話把 SARIF 上傳到 code scanning，
最後才依稽核的退出碼讓 job 紅燈 —— 紅掉的 PR 也看得到完整報告。
留言開頭先講這次**看不到的東西**（讀不到的字典、解析失敗的檔、執行期組出來的鍵），再依等級列 finding。
`version` 要跟 Action 釘同一個版本：Action 會傳 `--md`，0.3.0 之前的工具不認得這個旗標。
形狀跟 XamlContrast、XamlFit 的 Action 一樣：裝任何東西之前先驗輸入；工具的輸出包在 `::stop-commands::` 裡，因為它印出來的鍵名是被掃的 repo 寫的。

| 輸入 | 預設 | 作用 |
|---|---|---|
| `root` | `.` | 要掃的資料夾；它本身是、或它上面有一段是 checkout 裡的符號連結或目錄接合點時拒收（exit 2） |
| `working-directory` | `.` | 執行的資料夾；下面的路徑都相對於它。是（或穿過）checkout 裡的符號連結或目錄接合點時拒收（exit 2），在稽核那一步進去之前就查；資料夾不存在也是 exit 2 |
| `version` | 跟這一版 Action 一起發的那一版 | 要裝的工具版本；新版工具可能改變判定，所以預設不跟著 NuGet 走 |
| `config` | `root` 裡的 `xamlkeys.config.json` | 設定檔 |
| `baseline` | 無 | 棘輪檔：只報基準線外的 finding。路徑穿過 checkout 裡的符號連結或目錄接合點時拒收（exit 2） |
| `fail-on` | 設定檔，否則 `fail` | `fail` 或 `warn` |
| `min-coverage` | 設定檔，否則 80 | 合併字典要解析得到的比例下限（XAML 檔讀得進來的比例也是），低於它 job exit 3 |
| `comment` | `true` | 把報告貼成（或更新）PR 留言（要 `pull-requests: write`；沒有的話那一步 403、略過，gate 照擋） |
| `sarif` | `false` | 把 SARIF 上傳到 code scanning（要 `security-events: write`） |
| `upload-report` | `true` | 把 JSON 與 Markdown 報告上傳成 artifact |
| `artifact-name` | `xamlkeys-report` | artifact 名稱；同一個 run 跑兩次時也是 PR 留言的標記與 code scanning 的 category |

路徑放在 `--` 後面傳，資料夾名字長得像旗標也照樣當資料夾掃。
工具在 checkout 外面的一個空資料夾裡安裝，所以 repo 裡的 `nuget.config`（PR 改得到）不會被讀；
私有來源要放在 runner 的使用者層級 NuGet 設定裡。

### 直接用 CLI

```yaml
- run: dotnet tool install -g Cornhsu.XamlKeys
- run: xamlkeys . --sarif xamlkeys.sarif
- uses: github/codeql-action/upload-sarif@v4
  if: ${{ !cancelled() && hashFiles('xamlkeys.sarif') != '' }}
  with:
    sarif_file: xamlkeys.sarif
```

上傳那一步一定要有那個 `if:`：工具找到東西時是 exit 1，job 已經在失敗，沒有 `if:` 的步驟會被略過 ——
少了它，finding 永遠到不了 code scanning。SARIF 裡的路徑相對於你掃的資料夾，而 code scanning 把它們當成相對於
repo 根目錄，所以像這裡一樣從根目錄（`.`）掃；掃子資料夾的話，Action 會替你改寫路徑。

## 設定檔

放在被掃描的資料夾**裡面**、檔名 `xamlkeys.config.json`（自動撿），或用 `--config <path>` 指定：

```json
{
  "dialect": "wpf",
  "failOn": "fail",
  "minCoverage": 80,
  "usedAtRuntime": ["Icon*", "Status.*"],
  "exclude": ["Generated"],
  "includeTests": false,
  "externalDictionaries": [
    { "assembly": "HandyControl", "path": "vendor/HandyControl/Themes" }
  ],
  "themeFiles": { "dark": ["Themes/Dark"], "light": ["Themes/Light"] },
  "severities": { "unused": "info", "out-of-scope": "fail" }
}
```

寫錯的屬性名會直接**報錯**，不會被默默略過 —— 一個拼錯而沒有作用的設定，比沒有設定更糟。

`externalDictionaries` 把組件名對到**掃描範圍內**的目錄（通常是 vendored 的函式庫主題副本）。範圍外的目錄一律忽略：
這個工具只讀掃描根底下的 XAML；而且設定檔是從被掃的 repo 撿的，裡面的路徑不能讓它碰到 `\\主機\分享` 或機器上其他地方。
網路或裝置路徑（`\\主機\分享`、`//主機/分享`、`\\?\UNC\…`、`\\.\…`、`\??\…`）直接拒收，exit 2。
掃描會略過的目錄也一樣 —— `exclude`（或 `--exclude`）比對得到的、`bin` 這類一律略過的、點開頭的、沒開 `includeTests` 時的測試資料夾：
那裡的字典一本都不會被讀，這一格會靜靜地沒有作用。
`exclude` 裡空字串或只有空白的項目是 exit 2，跟 `--exclude` 同一條：它會比對到每一個路徑（或每一個帶空格的路徑）。
每一格的說明在 [docs/config-schema.md](docs/config-schema.md)。

## 選項

```
--json <path>            寫出 JSON 報告
--sarif <path>           寫出 SARIF 2.1.0 報告（只含 fail／warn）
--html <path>            寫出單檔 HTML 報告（沒有 script、沒有外部檔案）
--md <path>              寫出 Markdown 摘要（給 PR 留言用）
--lang en|zh-Hant        主控台、Markdown 與 HTML 的語言（預設 en）。
                         JSON、SARIF 與 MSBuild 的輸出一律英文：那是給程式讀的
--msbuild                另外印出 MSBuild 診斷，給 VS 的錯誤清單用
                         （error = gate 擋的、warning = 不擋的、XK0100 = 結果不能信）
--config <path>          設定檔（預設：<path> 裡的 xamlkeys.config.json）
--baseline <path>        只回報不在這份 baseline 裡的 finding
--write-baseline <path>  把目前的 finding 寫成 baseline
--stale                  搭配 --baseline，列出已經不再出現的項目
--fail-on warn|fail      守門等級（預設：fail）
--dialect wpf|winui      合併順序的方言（預設：由專案檔判定）
--min-coverage <0-100>   合併字典至少要有多少比例解析得到、XAML 檔至少要有多少比例
                         讀得進來（預設 80）
--screen <path>          稽核這份畫面檔裡記錄的資源查找
                         （可重複：一個主題一份；要搭配 --expect-fingerprint
                         與 --expectations）
--expect-fingerprint <path>
                         另外提供的指紋，畫面檔必須跟它對得上
--expectations <path>    進版控的情境清單：這是哪個情境、每份紀錄一定要有哪些控制項
--rules                  印出每一種 finding 的代號、判定與後果
                         （只收 --config 與 --lang；給別的選項是 exit 2）
--exclude <fragment>     略過路徑中含有這段文字的檔案（可重複）
--only <file|folder>     只報這些（可重複）；不能跟 --write-baseline 併用
--include-tests          連測試專案與 fixture 資料夾一起掃
--show-info              info 等級的 finding 也印出來
```

### 中文輸出

`--lang zh-Hant` 會讓主控台的報告、Markdown 摘要（`--md`）、HTML 報告（`--html`）與規則目錄
（`--rules`）講繁體中文。
**JSON、SARIF 與 MSBuild 的輸出不會變** —— 那是給程式讀的，而消費端不該需要先知道你挑了哪個語言。
給一個這個版本沒有的語言代號是用法錯誤（exit 2），不是默默退回英文。

規則目錄裡的代號、slug、判定與框架名**刻意留英文**：那些是識別字（JSON、SARIF、baseline 的鍵與
CI 腳本比對的就是它們），而且那幾欄是對齊的，中文是雙寬字、翻了欄就歪了。

### 問它會報什麼

```bash
xamlkeys --rules --lang zh-Hant
```

不用給路徑，什麼都不分析。列出每一種 finding 的 MSBuild 代號、JSON slug、預設分級，以及目錄通常會漏掉的那一欄
—— **不理它會怎樣**：

```
  XK0001  dangling-static     fail
        App 一載入就丟 XamlParseException；編譯器不會擋
  XK0003  dangling-dynamic    warn
        不丟例外：那個屬性退回自己的預設值，所以畫面是錯的、但 App 跑得起來
```

後果寫在那裡，是因為你真正在做的決定是「這該不該擋 CI」，而那取決於後果，不是定義。

`(?)` 標的是**可能是這支工具自己看得不夠**的那幾種 —— `out-of-scope`（這裡的作用域是靜態近似）、
`unused` 與 `external`。它的意思不是「可以忽略」，是「怪程式碼之前先確認這支工具的視野」。

目錄接著印出**信任門檻**：合併字典的邊至少要有多少比例解析得到（XAML 檔也要有同樣比例讀得進來），否則這一跑 exit 3；以及摘要裡一律會計數的
三條放寬的路 —— 每一條都是「這個鍵算有人用，而這支工具沒看到真的查找」。

加 `--config <path>` 時印的是那個檔的值。被覆寫的分級**兩個都印**：

```
  XK0006  unused              fail (default warn)  (?)
```

只印生效的那個，會讓人以為 `unused` 一向會擋；只印預設的，目錄就跟這一跑實際套用的門對不上。

任何分析用的輸入都是拒收、不是忽略：`xamlkeys --rules --json r.json` 是 exit 2，`--rules --min-coverage 50` 也是
—— 想看別的門檻請用 `--config`。只收 `--config` 與 `--lang`。

### 縮小報告範圍

`--only <file|folder>`（可重複）只報你點名的那些。它跟 `--exclude` 不同：`--exclude` 讓那些路徑整個不進掃描；
`--only` 照樣分析**整個專案** —— 字典、鍵的定義處與引用處散在整個專案裡，只分析一個檔會把它裡面每個鍵都報成懸空。

所以在 `--only` 的一跑裡，兩種數字的意思不一樣，工具會在 stderr 講出來：

- **finding** 只來自你點名的那些（`unusedDefinitions`，也就是那些 unused finding 涵蓋幾個定義，也跟著縮）；
- **計數與覆蓋率維持整個專案**，因為合併字典的覆蓋率是 exit 3 那道門。把分母縮到一個資料夾，那道門就什麼都沒守
  —— 而它守的是「工具其實沒看懂這個專案」。

有兩種組合刻意擋掉或不算：

- `--only` 搭 `--write-baseline` **直接拒收**。baseline 是進版控的檔；從一次部分執行寫出來的 baseline
  會忘掉其他地方的債，下一次完整執行就把那些全部當成新的報出來。
- `--only` 搭 `--baseline --stale` **不列**已經不再出現的項目。finding 縮到一個資料夾之後，baseline 裡其他地方的
  每一條看起來都像不再出現，而那段訊息會叫你收緊棘輪 —— 照做就把真實的債刪掉了。它會改印一句為什麼不列。

對不到任何**有掃到的**檔案或資料夾的 `--only` 值是 **exit 2**：打錯字不能變成一次沒有 finding 的綠燈。有掃到、只是裡面沒有東西可報的檔（或裝著這種檔的資料夾）沒問題：那一跑對它什麼都不報，exit 0。

## 它讀哪些框架

```bash
xamlkeys --rules      # 框架那一節就在裡面，跟「它找什麼」放在一起
```

**它讀五種方言**：`WPF`、`WinUI／UWP`、`Avalonia`、`.NET MAUI`、`Xamarin.Forms` —— 四件套裡唯一連 Xamarin.Forms 都讀的一支
（另外三支現在也讀 WPF 以外的框架，但各有讀不到的格子）。
`.xaml` 與 `.axaml` 都會掃。它讀得到的原因是：一個資源鍵怎麼解析，規則就寫在 XAML 裡面 ——
不用算版面、不用開視窗、不分平台也不分裝置。

規則不一樣的地方，它跟的是**它正在看的那本字典**的方言，不是整次執行的方言 ——
因為一棵樹裡可以混著好幾種：

| | |
|---|---|
| WPF、Avalonia | 合併進來的鍵解析到**最後**合併的那一本 |
| .NET MAUI | 也是**最後**那一本 —— 對著框架自己的原始碼查過，不是看它像 WPF 就當成一樣 |
| WinUI／UWP | 依宣告順序的**反向**解析 |
| Xamarin.Forms | 它的 device styles 是框架自己定義的鍵，所以引用到它不算懸空 |

**.NET MAUI 的合併順序 2026-12-15 對著框架自己的原始碼查過了** —— `dotnet/maui`
在 [`docs/corpus.tsv`](docs/corpus.tsv) 釘的那個 commit，`src/Controls/src/Core/ResourceDictionary.cs`：
`TryGetMergedDictionaryValue` 是**反向**走整個集合的，所以最後合併的那一本贏，跟 WPF 完全一樣；
而且 `_innerDictionary`（字典自己的鍵）排在所有合併進來的前面。這個順序由
[`MauiResolutionOrderTests`](tests/XamlKeys.Tests/MauiResolutionOrderTests.cs) 釘住 ——
有人把 MAUI 改對到 WinUI 的反序去，那組測試就會紅。

還有一層沒有模型化，而且它**不是 MAUI 專屬的**：同一個 `ResourceDictionary` 既寫了 `Source`、
又有自己的 `MergedDictionaries`。MAUI 把那個 `Source` 排在**所有**合併字典之上，這支工具把它排在
之下。語料裡沒有任何專案這樣寫 —— MAUI 家族七個專案、3,666 個 XAML 檔裡 0 個 —— 所以兩邊都不下
判斷。要判誰對，得先知道 WPF 對同一種寫法做什麼，而那是執行期語意，這支工具沒有辦法觀察。

## 已知盲區

每一條都是拿公開專案實跑找出來的 —— 目前 110 個（WPF、WinUI、UWP、Uno、Avalonia、.NET MAUI、Xamarin.Forms，約 19,700 個 XAML 檔；
釘死 commit 的清單在 [docs/corpus.tsv](docs/corpus.tsv)），完整歸因見 [docs/實查歸因-2026-11-14.md](docs/實查歸因-2026-11-14.md)。

| 盲區 | 後果 | 工具怎麼處理 |
|---|---|---|
| UWP 平台自己的資源（Windows SDK 裡系統的 `generic.xaml`） | 系統內建控制項的鍵看起來沒定義 | 不打包（授權），也不讀本機的檔（結果會因機器而異）。UWP 專案裡，只有 UWP 才有的內建控制項（`InkToolbar…`、`Handwriting…`、`ContentLink…`）的鍵報 `external`；其他找不到的鍵照樣是懸空 |
| 函式庫自己的鍵名慣例（CarinaStudio.AppSuite 的 `{asXaml:StringResource 名稱}` 與 `GetString("名稱")` 都對到 `String/名稱` 這個鍵） | 可能看起來沒人用 | 不猜：對應關係寫在函式庫裡。用 `usedAtRuntime` 加一條（`"String/*"`）。App 類別繼承樹外的基底時，那個基底當成看不到的來源 —— 函式庫提供的鍵是 `external`，不是懸空 |
| 執行期組出來的鍵名 | 可能看起來沒人用 | 有 3 個字以上的固定部分（`$"Icon{n}"`、`"Icon" + n`、`n + "Brush"`）時，同專案裡符合的鍵算有人用，summary 會講有幾個；完全由變數決定的計入動態查找點，`usedAtRuntime` 可壓制 |
| 第三方組件裡的字典 | 看不到內容 | 標 `external`、計數、拉低覆蓋率。例外：工具內建鍵名清單的主題 —— WinUI 的 `XamlControlsResources`、.NET 的 WPF Fluent、Avalonia 的 Fluent／Fluent2／Simple／ColorPicker／DataGrid／TreeDataGrid、Windows Community Toolkit、Semi.Avalonia、Uno Material／Cupertino／Toolkit、ModernWpf、MahApps.Metro、MaterialDesignThemes、WPF-UI、FluentAvalonia、AvaloniaEdit —— 算解析得到，而且只在這棵樹真的合併了才算 |
| 程式用組出來的 URI 載入的字典 | 可能看起來是孤兒 | 認得 C# 裡的字面 `.xaml` 路徑，也認得有固定部分的（`$"Themes/{name}.xaml"` 會載入該專案的每一本 `Themes/*.xaml`）；`$"{name}.xaml"` 與用 `+` 串的路徑認不得 |
| 作用域是靜態近似 | `UserControl` 真正的父層不在它自己的檔裡 | `DynamicResource`：控制項在 XAML 裡每一個被放置的地方都有這個鍵（而且 C# 沒有另外建立它）就算解析得到。其餘鍵在別處存在時報 `out-of-scope`（warn），不報懸空（fail）。`StaticResource` 不從宿主找：它在控制項被放進去之前就解析了 |
| `ComponentResourceKey`、`{x:Static …Key}` | 不是字串鍵 | 框架的鍵（`SystemColors.…Key`、`MenuItem.SeparatorStyleKey`）認得：引用不算懸空、重新定義不算沒人用。專案自己的鍵以型別＋成員（或型別＋`ResourceId`）比對：重複、覆蓋、不在作用域、沒人用都會判。找不到的照舊計入 unresolved、不報懸空 —— 它可能定義在 C# 或別的組件裡 |
| 從別的專案連結進來的字典（`<Page Include="..\x.xaml" Link="…">`） | 合併路徑在磁碟上不存在 | 照 csproj 的 `Link` 解析，也認 `Include="..\X\**\*.axaml"`＋`Link="X\%(RecursiveDir)%(Filename)%(Extension)"` 這種形狀，以及專案檔裡設成字面路徑、`$(MSBuildThisFileDirectory)` 或 `GetDirectoryNameOfFileAbove` 的屬性；連結進來的檔屬於連它的專案。其他萬用字元與屬性靜態算不出來，照舊 external。同一個檔連進好幾個專案時，根目錄形式的合併只解析一次 |
| 函式庫專案 | 它的鍵是公開 API | 不判 `unused` 與 `orphan-dictionary` |
| 符號連結與目錄接合點 | 裡面的內容會被跳過 | 跟著走的話，指回祖先的接合點會讓掃描永遠跑不完。掃描根、`--baseline`、`--screen`、`--expect-fingerprint`、`--expectations` 的路徑本身是、或穿過掃描根、目前目錄或 git checkout 裡的連結時拒收（exit 2）；那三者外面的連結照舊跟著走。見 [SECURITY.md](SECURITY.md) |
| Avalonia 的自訂主題變體（`x:Key="{x:Static …}"`） | 當成中性側 | 互斥規則仍然適用，所以它們之間不會互相覆蓋 |

## 相關工具

[XamlContrast](https://github.com/HSU-YU-MING/cornhsu-xamlcontrast)（WCAG 對比度）、
[XamlFit](https://github.com/HSU-YU-MING/cornhsu-xamlfit)（翻譯後放不放得下）、
[XamlA11y](https://github.com/HSU-YU-MING/cornhsu-xamla11y)（螢幕閱讀器念不念得出來、鍵盤到不到得了）
讀的是同一份 XAML，退出碼一樣，Action 的核心輸入（`root`、`version`、`baseline`、`fail-on`、`min-coverage`、
`comment`、`sarif`、`artifact-name` …）也一樣，各自再多幾個自己的。
[四支放在同一個 job](https://github.com/HSU-YU-MING/cornhsu-xamla11y/blob/main/docs/four-tools.md)（英文）。

## 授權

MIT。內嵌的 WinUI 框架資源鍵清單由
[microsoft/microsoft-ui-xaml](https://github.com/microsoft/microsoft-ui-xaml)（MIT）產生 ——
見 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
