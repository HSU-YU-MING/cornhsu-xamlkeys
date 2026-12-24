#!/usr/bin/env bash
# 外部專案比對：把 docs/corpus.tsv 列的公開專案，照釘死的 commit 做 sparse clone，逐一跑 xamlkeys --json。
#
#   scripts/corpus-run.sh <xamlkeys 執行檔> <clone 目錄> <輸出目錄> [名稱…]
#
# 已經 clone 過的不會重抓（同一個 commit 就直接跑）。只給名稱時只跑那幾個。
# 跑完用 scripts/corpus-compare.mjs 跟 docs/corpus.tsv 的計數比。
#
# ⚠ 只抓 XamlKeys 會讀的檔（下面的 PATTERNS）。改了要讀的副檔名，這裡要跟著加，
#   而且 docs/corpus.tsv 的計數要整批重算 —— 少抓一種檔，計數就不是同一回事
#   （2026-11-15 實際發生過：早期幾輪沒抓 .props／.vb／.cpp）。
set -euo pipefail

if [ $# -lt 3 ]; then
  echo "usage: $0 <xamlkeys> <clone-dir> <out-dir> [name...]" >&2
  exit 2
fi
XK=$1; CLONES=$2; OUT=$3; shift 3
HERE=$(cd "$(dirname "$0")" && pwd)
TSV="$HERE/../docs/corpus.tsv"
PATTERNS=('/**/*.xaml' '/**/*.axaml' '/**/*.cs' '/**/*.vb' '/**/*.cpp' '/**/*.h'
          '/**/*.csproj' '/**/*.vbproj' '/**/*.vcxproj' '/**/*.props' '/**/*.projitems'
          # GetDirectoryNameOfFileAbove 的錨點檔（Windows-universal-samples 找 LICENSE、WoWDatabaseEditor 找 .sln）
          '/**/LICENSE' '/**/*.sln')
mkdir -p "$CLONES" "$OUT"

# ⚠ 只給名稱時，**沒跑的那些**上一輪的報告也要清掉（2026-12-24 稽核）：corpus-compare 會逐列讀 docs/corpus.tsv，
#   留著的舊報告會被當成這一輪量到的，然後印「沒有差異」—— 那些專案這一輪根本沒跑。
#   清掉之後它們在比對裡是「no output」，算進缺漏，是實話。
tail -n +2 "$TSV" | tr -d '\r' | cut -f1 | while IFS= read -r name; do
  if [ -n "$name" ]; then rm -f "$OUT/$name.json" "$OUT/$name.txt" "$OUT/$name.exit"; fi
done

tail -n +2 "$TSV" | tr -d '\r' | while IFS=$'\t' read -r name repo commit _; do
  if [ $# -gt 0 ] && ! printf '%s\n' "$@" | grep -qx "$name"; then continue; fi
  dir="$CLONES/$name"
  # 先清掉上一輪的產出。clone 失敗時下面會 continue，舊的報告留著的話
  # corpus-compare 會把上一輪的值當成這一輪量到的，然後印「沒有差異」—— 假綠燈。
  # ⚠ .exit 也一起刪：舊版的腳本寫過那個檔，留著會讓人以為退出碼還是從那裡來的。
  rm -f "$OUT/$name.json" "$OUT/$name.txt" "$OUT/$name.exit"
  if [ "$(git -C "$dir" rev-parse HEAD 2>/dev/null || true)" != "$commit" ]; then
    rm -rf "$dir"
    git init -q "$dir"
    git -C "$dir" config core.longpaths true   # Windows：有些 repo 的路徑超過 260 字元（Uno.Samples、SteamTools、maui-samples）
    git -C "$dir" remote add origin "https://github.com/$repo.git"
    git -C "$dir" sparse-checkout set --no-cone "${PATTERNS[@]}"
    # ⚠ 抓失敗**不等於** repo 不見了。這台機器的網路會斷（DNS 解析不到 github.com），
    #   而舊版這裡一律印「repository gone or commit unreachable」—— 2026-12-16 有一次
    #   15 個專案同時這樣報，重試兩輪之後 109 個全部抓回來，一個都沒真的消失。
    #   那句話會讓人去改語料表（把「不見的」專案刪掉），而那是把實話刪掉。
    #   所以：先重試（斷線是暫時的），真的還是失敗就去問遠端 —— 遠端答得出來就是
    #   commit 的問題，整個答不出來就是網路，兩者的下一步完全不同。
    fetched=0
    for attempt in 1 2 3; do
      if git -C "$dir" fetch -q --depth 1 --filter=blob:none origin "$commit" 2>/dev/null; then fetched=1; break; fi
      [ "$attempt" -lt 3 ] && sleep $((attempt * 8))
    done
    if [ "$fetched" -eq 0 ]; then
      if git ls-remote --exit-code "https://github.com/$repo.git" >/dev/null 2>&1; then
        echo "$name: fetch failed but $repo answers — the pinned commit $commit is unreachable (force-push or deleted branch?)" >&2
      else
        echo "$name: fetch failed and $repo did not answer at all — network, or the repository is gone. Re-run before touching docs/corpus.tsv" >&2
      fi
      continue
    fi
    if ! git -C "$dir" -c advice.detachedHead=false checkout -q FETCH_HEAD; then
      echo "$name: checkout failed" >&2
      continue
    fi
  fi
  # 退出碼 1／2／3 是判定結果，不是腳本失敗 —— 照跑，比對交給 corpus-compare。
  # ⚠ 退出碼本身也在凍結範圍內（RELEASING.md「外部專案比對」），而它現在**在報告裡**
  #   （`exitCode`，0.5 之後）。以前這裡另外寫一個 .exit 檔，那樣有個假綠燈的洞：
  #   這一輪跑掛掉時舊的 .exit 會留在原地，比對照樣拿它來比然後說「沒有差異」。
  if "$XK" "$dir" --json "$OUT/$name.json" > "$OUT/$name.txt" 2>&1; then rc=0; else rc=$?; fi
  echo "$name done (exit $rc)"
done
