# `xamlkeys.config.json`

放在被掃描的資料夾裡會被自動撿到，或用 `--config <path>` 指定。

**不認得的屬性是錯誤，不是忽略。** 打錯字的設定靜默失效，使用者會以為自己設了、
實際上沒有 —— 那比沒有這個設定更糟。

**自動撿到的設定檔會被印出來**（只在它真的改了某一個欄位時；空的 `{}` 不印）。理由：在 CI 上掃一個 PR 的時候，
那個檔案就是 PR 的內容，它可以把 `severities` 全部降成 `info`、或寫 `dialect` 把合併優先序倒過來，
把守門員靜靜關掉。不禁止，但一定要留下痕跡。用 `--config` 明確指定可以避免這件事。
判斷的是**設定檔本身**：你自己下的 `--exclude`、`--min-coverage` 那些旗標不會被算到設定檔頭上。

---

## 完整範例

```json
{
  "dialect": "wpf",
  "failOn": "fail",
  "minCoverage": 80,
  "includeTests": false,
  "usedAtRuntime": ["Icon*", "Status.*"],
  "exclude": ["Generated", "ThirdParty"],
  "externalDictionaries": [
    { "assembly": "HandyControl", "path": "vendor/HandyControl/Themes" }
  ],
  "themeFiles": {
    "dark": ["Themes/Dark"],
    "light": ["Themes/Light"]
  },
  "severities": {
    "unused": "info",
    "out-of-scope": "fail"
  }
}
```

## 欄位

| 欄位 | 型別 | 預設 | 說明 |
|---|---|---|---|
| `dialect` | `"wpf"` \| `"winui"` | 偵測 | 合併字典的優先序。**兩者相反**：WPF 與 Avalonia 是「後宣告的贏」，WinUI 是「先宣告的贏」。不寫的話逐專案由 csproj 判定（`UseWinUI`／`WindowsAppSDK`／`UAP`）。明寫會套用到整棵樹 |
| `failOn` | `"fail"` \| `"warn"` | `"fail"` | gate 的門檻。`warn` 會把 warn 級也算成失敗 |
| `minCoverage` | 0–100 | `80` | 合併字典的解析成功率下限，以及 XAML 檔的解析成功率下限。低於它 → **exit 3**，因為 `unused` 的結論不可信 |
| `includeTests` | bool | `false` | 連測試專案與 fixture 資料夾一起掃。預設關：測試素材常常是**刻意寫壞的** XAML |
| `usedAtRuntime` | string[] | `[]` | 視為「執行期會用到」的鍵樣式（結尾 `*` 萬用）。用來處理 `FindResource($"Icon{n}")` 這種組出來的鍵名。被蓋到的計入 `summary.suppressed` |
| `exclude` | string[] | `[]` | 路徑**片段**比對（不是 glob）。內建的排除（`bin`、`obj`、`node_modules`、`packages`、`artifacts`、`TestResults`、點開頭的目錄）不需要寫。空字串或只有空白的項目是 exit 2（跟 `--exclude` 同一條：它會比對到每一個路徑、或每一個帶空格的路徑） |
| `externalDictionaries` | `{assembly, path}[]` | `[]` | 把第三方組件的字典指到**掃描範圍內**的目錄（vendored 的副本）；範圍外的路徑（絕對路徑、`../`）一律忽略；網路或裝置路徑（開頭是分隔符、第二個字是分隔符或 `?`：`\\主機\分享`、`//主機/分享`、`\\?\UNC\…`、`\\.\…`、`\??\…`）是 exit 2 —— 設定檔是從被掃的 repo 撿的，不能讓它碰到範圍外。指得到就解析進來，覆蓋率與 `unused` 的可信度跟著升級；指不到維持 external（不是錯誤）。指到**掃描會略過的目錄**是 exit 2：`exclude`（或 `--exclude`）比對得到的、內建排除的、點開頭的、沒開 `includeTests` 時的測試資料夾 —— 那裡的字典一本都不會被讀，這一格會靜靜地沒有作用 |
| `themeFiles.dark` / `.light` | string[] | `[]` | 把符合這些路徑片段的字典標成深／淺側。沒有 `ThemeDictionaries` 但用檔案分主題時用得上 |
| `severities` | `{kind: level}` | 見下 | 逐類覆寫分級。kind 用 kebab-case，level 是 `fail`／`warn`／`info` |

## 預設分級

| kind | 預設 | 為什麼 |
|---|---|---|
| `dangling-static` | **fail** | 執行期丟例外，App 直接掛 |
| `duplicate-key` | **fail** | 非法 XAML：獨立的字典檔編得過、載入時丟錯；寫在同一個編譯的 XAML 檔裡則由編譯器擋（MC3020）|
| `dangling-dynamic` | warn | 退回預設值，不爆但畫面會怪 |
| `out-of-scope` | warn | 作用域是靜態近似，可能是工具看漏 |
| `shadowed` | warn | 合併順序讓這份定義輪不到，而且贏家內容不同 |
| `shadowed-identical` | info | 每一份一模一樣：結果正確，只是多餘 |
| `unused` | warn | **不在預設 gate 內** —— 不可知區域正好落在這裡 |
| `orphan-dictionary` | warn | 整本進不了作用域 |
| `external` | info | 不是錯，是看不到 |

在**函式庫專案**裡，整棵樹都找不到定義的引用改用**固定的**等級：`dangling-static` 是 warn、`dangling-dynamic` 是 info，
**不看 `severities`**（寫了 `"dangling-dynamic": "fail"` 在函式庫裡照樣是 info，寫了 `"dangling-static": "info"` 在函式庫裡照樣是 warn）。
函式庫的字典是給別人合併的，而那個「別人」會先合併什麼無從得知 —— 這件事在函式庫裡證不出來，所以不進 gate、也不讓設定把它拉回 gate；
但 StaticResource 載入期會丟例外，風險不同，所以不降到 info。計數在 `summary.libraryUnresolvedReferences`。

## 會讓結果變寬鬆的設定，都會留下痕跡

| 設定 | 痕跡 |
|---|---|
| 任何非預設值（上表**每一個**欄位，含 `dialect`、`failOn`、`themeFiles`；`dialect` 寫得跟偵測結果一樣也算，因為它把偵測關掉了）。命令列旗標的覆寫也算 | `summary.configOverrides: true` |
| `usedAtRuntime` 蓋到的鍵 | `summary.suppressed` |
| `externalDictionaries` 解析成功 | `summary.coverage` 上升、`summary.externalSources` 變短 |
| `includeTests` | `summary.testFilesExcluded` 變 0 |
| 自動撿到的設定檔（改了任何一個欄位） | stderr 的一行 note（點名嚴重度、壓制、門檻、掃哪些檔（`exclude`、`includeTests`）、`externalDictionaries`、方言與主題檔） |

這不是為了防誰，是因為這個工具的 finding 會讓人去刪檔案 ——
**「工具沒看到」與「看到了沒問題」必須分得開。**
