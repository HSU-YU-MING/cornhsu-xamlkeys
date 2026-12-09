#!/usr/bin/env bash
# XamlAudit 才是共用畫面格式的真相源。這裡的副本必須跟它逐位元組相同，否則四支工具
# 讀的是四種格式，而「共用」就只剩名字。JSON 沒有註解，副本上放不了說明，所以這條
# 紀律只能由這個腳本守：上游改了格式、這裡沒跟著換，CI 就會紅。
#
# 上游故意釘在 main 而不是某個 commit：釘住就永遠不會漂，也就永遠抓不到漂移。
#
# 樣本也要比。--screen 入口真的拿它們跑判定，而且 RecordedLookupTests 會把判定結果
# 跟 expectations.json 的 XamlKeys 那一欄對起來——上游改了那張表、這裡沒跟著換，
# 測試就會紅在「我的答案跟格式說的不一樣」，而不是等到有人發現兩邊早就各說各話。
set -euo pipefail

upstream=https://raw.githubusercontent.com/HSU-YU-MING/cornhsu-xaml-audit/main
temp=$(mktemp -d)
trap 'rm -rf "$temp"' EXIT
status=0

check() {
  local mine=$1 theirs=$2
  if ! curl -fsSL --retry 3 --retry-delay 2 "$upstream/$theirs" -o "$temp/upstream"; then
    echo "抓不到上游的 $theirs"
    status=1
    return
  fi
  if cmp -s "$mine" "$temp/upstream"; then
    echo "same $mine"
  else
    echo "DRIFT $mine 跟上游的 $theirs 不一樣"
    diff <(cat "$mine") <(cat "$temp/upstream") | head -20 || true
    status=1
  fi
}

check schemas/screen.schema.json schemas/screen.schema.json

for sample in expectations colours-measured colours-only missing operation-complete operation-interrupted pass violation; do
  check "samples/shared-screens/$sample.json" "samples/screens/$sample.json"
done

if [ "$status" -ne 0 ]; then
  echo
  echo "改格式要把 XamlAudit 的原檔整份複製過來，四個消費者一起換。"
  exit 1
fi
echo ok
