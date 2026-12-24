<#
.SYNOPSIS
  確認兩個 README 裡貼的「畫面查找紀錄」示範輸出，跟 --screen 現在真的跑出來的一樣。

.DESCRIPTION
  跟 verify-readme-sample.ps1 同一個形狀，只是驗的是另一個入口，而且**兩個 README 都要驗** ——
  中文版那一段貼的是同一塊英文輸出（工具的輸出一律 ASCII），漏驗一邊就會只有一邊過期。

  不一致時列出差異並 exit 1。確認新輸出才是對的，就用 -Update 一鍵重貼。

.PARAMETER Update
  用實際輸出覆蓋兩個 README 裡的那一段。
#>
param([switch]$Update)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

$cli = Join-Path $repo 'src/XamlKeys.Cli/XamlKeys.Cli.csproj'

Write-Host 'building the CLI...'
dotnet build $cli -c Release -v q --nologo | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

$dll = Get-ChildItem -Path (Join-Path $repo 'src/XamlKeys.Cli/bin/Release') -Recurse -Filter 'xamlkeys.dll' |
       Select-Object -First 1
if (-not $dll) { throw 'cannot find the built xamlkeys.dll' }

$screens = Join-Path $repo 'samples/demo-screens'
$actual = (& dotnet $dll.FullName (Join-Path $repo 'samples/demo') `
    --screen (Join-Path $screens 'main-window-light.json') `
    --screen (Join-Path $screens 'main-window-dark.json') `
    --expect-fingerprint (Join-Path $screens 'expected-fingerprint.json') `
    --expectations (Join-Path $screens 'expectations.json') 2>&1 | Out-String
).Replace("`r`n", "`n").TrimEnd()

# 示範資料刻意含一筆真的查找失敗，所以預期 exit 1 —— 那正是守門員該有的行為。
if ($LASTEXITCODE -ne 1) {
    throw "the demo screen audit should exit 1 (a recorded lookup really failed), got $LASTEXITCODE"
}

# 兩個 README 各自的標題 + 之後第一個 ```text 區塊
$targets = @(
    @{ Path = Join-Path $repo 'README.md'
       Pattern = '(?s)(## Auditing what the running app actually looked up.*?\r?\n```text\r?\n)(.*?)(\r?\n```)' }
    @{ Path = Join-Path $repo 'README.zh-Hant.md'
       Pattern = '(?s)(## 稽核 App 真的查到了什麼.*?\r?\n```text\r?\n)(.*?)(\r?\n```)' }
)

$stale = @()
foreach ($t in $targets) {
    $text = Get-Content $t.Path -Raw -Encoding UTF8
    $m = [regex]::Match($text, $t.Pattern)
    if (-not $m.Success) { throw "cannot locate the screen sample block in $($t.Path)" }

    $expected = $m.Groups[2].Value.Replace("`r`n", "`n").TrimEnd()
    if ($expected -ceq $actual) { continue }   # -ceq: -eq ignores case

    if ($Update) {
        $updated = $text.Remove($m.Groups[2].Index, $m.Groups[2].Length).Insert($m.Groups[2].Index, $actual)
        [System.IO.File]::WriteAllText($t.Path, $updated, [System.Text.UTF8Encoding]::new($false))
        Write-Host "$(Split-Path -Leaf $t.Path) screen sample updated." -ForegroundColor Yellow
        continue
    }

    $stale += $t.Path
    Write-Host "$(Split-Path -Leaf $t.Path) screen sample is out of date." -ForegroundColor Red
    Write-Host '--- expected (README) ---'
    Write-Host $expected
}

if ($Update) { exit 0 }

if ($stale.Count -gt 0) {
    Write-Host '--- actual (tool) ---'
    Write-Host $actual
    Write-Host ''
    Write-Host 'If the new output is correct, run: scripts/verify-screen-sample.ps1 -Update'
    exit 1
}

Write-Host 'Both READMEs match the screen audit output.' -ForegroundColor Green
exit 0
