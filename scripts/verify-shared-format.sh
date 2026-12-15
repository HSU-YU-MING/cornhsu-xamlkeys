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
shared=samples/shared-screens

fetch() {                       # fetch <上游路徑> <存到哪>
  curl -fsSL --retry 3 --retry-delay 2 "$upstream/$1" -o "$2"
}

check() {
  local mine=$1 theirs=$2
  if ! fetch "$theirs" "$temp/upstream"; then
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
check schemas/scenario.schema.json schemas/scenario.schema.json
check "$shared/expectations.json" samples/screens/expectations.json

# 要比哪幾份樣本**不寫死在這裡**，從上游的 expectations.json 自己的鍵讀出來。
#
# ⚠ 為什麼不手寫清單（也不掃自己的資料夾）：上游哪天多一份樣本，手寫清單的下場是
#   expectations.json 紅一次 → 有人把它重抄一遍 → 綠了 → 那份新樣本靜靜地不在這裡，
#   四支工具都沒考過它，而且不會再有任何東西紅。紅燈被一個複製動作消掉，而真正該做的事
#   （決定這支工具看到它要判什麼）沒人提醒。從上游的鍵讀，新樣本第一次跑就被點名，
#   而且是在重抄 expectations.json 之前就點名。
if ! fetch samples/screens/expectations.json "$temp/expectations.json"; then
  echo "抓不到上游的 expectations.json，所以列不出要比哪幾份樣本"
  status=1
  samples=
elif ! samples=$(node -e '
  const table = JSON.parse(require("fs").readFileSync(process.argv[1], "utf8"));
  const names = Object.keys(table.samples ?? {});
  if (names.length === 0) throw new Error("上游的 expectations.json 沒有 samples");
  process.stdout.write(names.join(" "));
' "$temp/expectations.json"); then
  echo "讀不出上游的樣本清單"
  status=1
  samples=
fi

for sample in $samples; do
  if [ ! -f "$shared/$sample" ]; then
    echo "MISSING $shared/$sample"
    echo "        上游的 expectations.json 列了這份樣本，這裡沒有。抄進來，"
    echo "        然後決定這支工具看到它該判什麼（測試讀的是表裡那一欄）。"
    status=1
    continue
  fi
  check "$shared/$sample" "samples/screens/$sample"
done

if [ "$status" -ne 0 ]; then
  echo
  echo "改格式要把 XamlAudit 的原檔整份複製過來，四個消費者一起換。"
  exit 1
fi
echo ok
