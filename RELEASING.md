# Releasing

**推 tag 就是發版動作。** 其餘全部由 `.github/workflows/release.yml` 完成：
從 tag 導出版本 → build → test → `dotnet pack` → NuGet Trusted Publishing（OIDC 換臨時金鑰，
沒有長效 API key、沒有 repo secret）。

**三個 job，權限各自最小**（2026-12-25 拆）：`build`（只讀 repo：核對 CHANGELOG、建置、測試、守門、打包，把套件與 Release 內容上傳成 artifact）→ `publish`（只有它拿得到 OIDC；不 checkout、不建置，只下載那一包推上 nuget.org）→ `github-release`（只有它能寫 repo；一樣只下載那一包）。跑 repo 程式碼與測試的那一段拿不到任何發版憑證。

**乾跑**：Actions → release → Run workflow（`workflow_dispatch`）。只跑 `build`，版號用 CHANGELOG 最新的已發佈版本，產物在那次 run 的 artifact 裡，**什麼都不會發佈**。改了 `release.yml` 之後先乾跑一次再推 tag。

## 版本號的唯一真相源是 tag

`Directory.Build.props` / csproj 裡那格固定寫 **`0.0.0-dev`**。

- **寫死一個真版本號** → 一定會跟 tag 漂開。發到 NuGet 的沒事（CI 會覆寫），但
  **從原始碼 build 出來的執行檔會自稱舊版**，連它蓋在 JSON 報告上的 `toolVersion` 都是錯的。
  這個 bug 在 XamlContrast 真的發生過。
- **整格留空** → 退回 MSBuild 預設的 `1.0.0`，更糟。本專案刻意留在 0.x 直到介面凍結，
  自稱 1.0.0 等於宣告介面已經凍結了。

## 每次發布

1. `CHANGELOG.md` 的版本段落寫完整，標題的日期改成發版當天（**tag 推出去就發佈了，沒有反悔的機會**）
2. `dotnet test XamlKeys.slnx` 全綠
3. `scripts/verify-readme-sample.ps1` 綠 —— 動過 console 輸出就會紅，確認新輸出正確後跑 `-Update`；
   `scripts/verify-screen-sample.ps1` 綠 —— 兩份 README 的畫面查找示範輸出（`--screen` 那個入口）
4. `scripts/verify-baselines.ps1` 綠 —— 自家三個專案的結果沒有無聲變動（CI 不跑這一支）
5. `bash scripts/verify-readme-facts.sh` 綠 —— 兩份 README 的 Action 範例釘的版本（`@vX.Y.Z` 與 `version: X.Y.Z`）
   要等於 CHANGELOG 最新的版本段落。CHANGELOG 加了新版本段落之後跑 `--update` 重貼（CI 也會擋；
   0.x 沒有移動 tag，使用者釘的就是這個版本，忘了改等於使用者永遠拿不到新版）；
   `bash scripts/verify-shared-format.sh` 綠 —— 共用畫面格式跟上游逐位元組相同；
   `dotnet format XamlKeys.slnx --verify-no-changes` 綠（CI 的 format job）
6. **動到解析或判定規則時，外部專案比對要再跑一次**（下一節），`corpus-compare.mjs` 要綠
7. 相依升版或增減時，`THIRD-PARTY-NOTICES.md` 要跟著改
8. 推 tag：

```bash
git tag v0.1.0
git push origin v0.1.0
```

## 外部專案比對（規則變動時）

自家三個專案**全部是 WPF 應用程式**，測不到函式庫、pack URI、ThemeDictionaries、WinUI
那幾類缺陷。`verify-baselines.ps1` 守不到它們。

語料清單在 `docs/corpus.tsv`：每個公開專案一列，**釘死 commit**，並記著上一次的 XAML 檔數、finding 總數、
gate（fail 級）筆數、合併邊的總數與解析得到的數，以及 CLI 的退出碼。兩支腳本照它跑：

```bash
dotnet build -c Release
# sparse clone（只抓 XamlKeys 會讀的檔）到釘死的 commit，逐一跑 --json；已經 clone 過的不重抓
scripts/corpus-run.sh src/XamlKeys.Cli/bin/Release/net10.0/xamlkeys "$WORK/clones" "$WORK/new"
# 跟 corpus.tsv 的計數比；再給一個舊輸出目錄會逐筆列出增減。有差異就 exit 1
node scripts/corpus-compare.mjs "$WORK/new" "$WORK/old"
```

**每一筆差異都要能解釋**：規則改了該消失的消失、該出現的出現，其他專案一筆都不該動。
確認之後把 `corpus.tsv` 的計數更新成新值，跟改規則的 commit 放在一起。
gate 的筆數尤其要盯：每一筆都人工驗證過是真的，**新出現的 gate 一定要逐筆查證**才能進 tsv。

⚠ **後面那三欄（`mergeEdges`、`mergeEdgesResolved`、`exit`）是 2026-12-16 補的，補的是一個真的洞。**
只凍前面三個數字的時候，有一整類改動完全量不出來：一條規則讓工具多看懂一種 `Source=` 的寫法時，
邊與解析得到的數會一起變多，而「解析不到的」那個差沒動 —— 所以 finding 的筆數、種類與 gate 數
可以**一筆都不變**，覆蓋率卻從 0 跳到 50。2026-12-16 拿同一棵樹實際量過（差別只是多一本解析得到的
字典）：findings 兩邊都是 1 筆 `external`、gated 都是 0、coverage 0 → 50，舊的三個數字一模一樣。
而 coverage 是 exit 3 那道門的輸入，所以那是「門動了、語料表說沒事」。

凍的是那兩個整數而不是 `summary.coverage`：JSON 裡那個值已經捨入到小數一位，同向的移動會湊出
同一個數字（435/441 與 436/442 都印 98.6）。兩個整數凍住，coverage 自己就跟著凍住，而且看得出來
是哪一邊動的。`corpus-compare.mjs` 另外拿這兩個整數重算一次 coverage 跟工具自己報的對 ——
算法變了不會動到任何一欄。

退出碼也要凍：`--min-coverage` 的預設門檻（80）或判定的嚴重度分級改了的時候，上面那些數字
一個都不會動，而那道門才是使用者真正會踩到的東西。退出碼**在報告裡**（`exitCode`），
**欄位不在就當成缺漏**（`missing`），不是「沒有差異」—— 那代表報告是舊版產的，要重跑。
⚠ 以前它是 `corpus-run.sh` 另外寫的一個 `.exit` 檔，那樣有個假綠燈的洞：這一輪跑掛掉時
舊的 `.exit` 會留在原地，比對照樣拿它來比。現在跑掛了就沒有報告，比對會說 `no output`。

有三筆已知的真 finding 要盯住有沒有消失：wpfui 的 `TreeViewItemFocusVisual`、WPF-Samples 的
`CustomNavWindowStyle` 與 `NavButtonFocusVisualStyle`。它們不見了，多半不是對方修好了
（commit 是釘死的），是我們把檢查弄丟了（這種「假的進步」在開發期間發生過三次）。

加新專案：在 `corpus.tsv` 加一列（commit 用完整 40 碼），跑一次，每一筆 finding 都在
`docs/實查歸因-2026-11-14.md` 寫明真的假的，再把計數填進去。逐輪的歸因也在那份文件。

## 框架鍵清單（WinUI 與 WPF Fluent）

`WinUiFrameworkKeys.json`（3,586 個鍵；JSON 報告的 `summary.winUiKeyCount`）與 `WpfFluentKeys.json`（955 個鍵）都不是手抄的：

```bash
# WinUI（microsoft/microsoft-ui-xaml）
git clone --filter=blob:none --no-checkout --depth 1 \
  https://github.com/microsoft/microsoft-ui-xaml.git muxc
(cd muxc && git sparse-checkout init --cone \
   && git sparse-checkout set --no-cone '/**/*.xaml' && git checkout)
node scripts/regenerate-framework-keys.mjs winui muxc "$(cd muxc && git rev-parse HEAD)"

# WPF 內建的 Fluent 主題（dotnet/wpf，.NET 9 起）
git clone --filter=blob:none --no-checkout --depth 1 https://github.com/dotnet/wpf.git dotnet-wpf
(cd dotnet-wpf && git sparse-checkout init --cone \
   && git sparse-checkout set --no-cone '/**/*.xaml' && git checkout)
node scripts/regenerate-framework-keys.mjs fluent dotnet-wpf "$(cd dotnet-wpf && git rev-parse HEAD)"
```

看 `git diff` 再 commit，**並且把 `THIRD-PARTY-NOTICES.md` 裡對應的 commit 一起更新**。

⚠ 兩份清單的適用條件不同：WinUI 的框架資源**一定在**，所以 WinUI 方言一律查；
WPF 的 Fluent 主題是**選用**的，所以只有在真的有合併 `PresentationFramework.Fluent` 時才查
（`FrameworkKeys.IsWpfFluentSource`）。不分條件地豁免，會把沒用 Fluent 的 WPF 專案裡的
真懸空一起遮掉。

## 首次發佈（一次性設定，做過就不用再做）

1. repo 推上 GitHub（`Directory.Build.props` 的 `RepositoryUrl` 與 `release.yml` 指到同一個路徑）
2. nuget.org → 帳號 → Trusted Publishing 建一條政策。政策綁的是 **repo + workflow**：
   - Package Owner：`Cornhsu`
   - Repository Owner：`HSU-YU-MING`
   - Repository：`cornhsu-xamlkeys`
   - Workflow File：`release.yml`
   - Environment：留空
   - Scope 要涵蓋得到 `Cornhsu.XamlKeys`
3. 確認 `release.yml` 裡 `NuGet/login` 的 `user:` 是 nuget.org 使用者名稱（`Cornhsu`）
4. GitHub repo 的 Actions 需要 `id-token: write`（workflow 已宣告）

## 常見的漏

- 發版前去手動改 csproj 的版本 —— **不用改，改了反而製造漂移**
- 改了 console 輸出但沒更新 README 的示範段落（`verify-readme-sample.ps1` 會擋）
- `CHANGELOG.md` 沒寫就推 tag
- 改了判定規則但沒跑外部專案比對
- 重產 WinUI 鍵清單卻忘了更新 `THIRD-PARTY-NOTICES.md` 的 commit
- 把 Actions 改回移動 tag（`@v7`）
- 還沒凍結介面就跳 1.0.0
