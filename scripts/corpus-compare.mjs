// 把 scripts/corpus-run.sh 的輸出跟 docs/corpus.tsv 記的計數比。
//
//   node scripts/corpus-compare.mjs <輸出目錄> [舊輸出目錄]
//
// 只給一個目錄：逐專案比 XAML 檔數、finding 總數、gate（severity = fail）筆數、
// 合併邊的總數與解析得到的數，以及 CLI 的退出碼。
// 再給一個舊輸出目錄：另外逐筆列出 finding 的增減（kind、key、檔、行）。
// 有任何差異就 exit 1 —— 每一筆差異都要能解釋（RELEASING.md「外部專案比對」）。
//
// ⚠ 凍的是 mergeEdges 與 mergeEdgesResolved 這兩個整數，不是 summary.coverage。
//   coverage 在 JSON 裡已經四捨五入到小數一位，所以同向的移動會湊出同一個數字
//   （435/441 與 436/442 都印 98.6）。兩個整數凍住，coverage 就跟著凍住了，
//   而且看得出來是哪一邊動的。
//
// ⚠ 為什麼要多凍這三欄：原本的三個數字會漏掉一整類改動。一條規則讓工具多看懂一種
//   `Source=` 的寫法時，邊與解析到的數會一起變多，而「解析不到的」那個差沒變 ——
//   所以 finding 的筆數、種類、gate 數可以**一筆都不動**，覆蓋率卻從 0 變成 50。
//   2026-12-16 實際量過（同一棵樹加一本解析得到的字典）：findings 都是 1 筆 external、
//   gated 都是 0，coverage 0 → 50。這三欄沒凍之前，語料表會兩種都記成同樣的三個數字。
//
// ⚠ 退出碼自己也要凍。--min-coverage 的預設門檻（80）或判定的嚴重度分級改了的時候，
//   上面那些數字一個都不會動，而那道門正是使用者真正會踩到的東西。
import { readFileSync, existsSync } from 'node:fs';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const [outDir, oldDir] = process.argv.slice(2);
if (!outDir) {
  console.error('usage: node scripts/corpus-compare.mjs <out-dir> [old-out-dir]');
  process.exit(2);
}
const tsv = join(dirname(fileURLToPath(import.meta.url)), '..', 'docs', 'corpus.tsv');
const lines = readFileSync(tsv, 'utf8').trim().split(/\r?\n/);

// 標頭與欄數都查。少一欄的話下面的解構會拿到 undefined，`+undefined` 是 NaN，
// 而 NaN !== NaN 會讓每個專案都「有差異」—— 那種紅燈看起來像語料全變了。
const COLUMNS = ['name', 'repository', 'commit', 'xamlFiles', 'findings', 'gated',
                 'mergeEdges', 'mergeEdgesResolved', 'exit'];
const header = lines[0].split('\t');
if (header.join('\t') !== COLUMNS.join('\t')) {
  console.error(`docs/corpus.tsv 的標頭對不上\n  預期: ${COLUMNS.join('  ')}\n  拿到: ${header.join('  ')}`);
  process.exit(2);
}
const rows = lines.slice(1).map(l => l.split('\t'));
for (const r of rows) {
  if (r.length !== COLUMNS.length) {
    console.error(`docs/corpus.tsv 的「${r[0]}」有 ${r.length} 欄，預期 ${COLUMNS.length} 欄`);
    process.exit(2);
  }
}

const load = p => JSON.parse(readFileSync(p, 'utf8'));
const sig = f => `${f.kind}|${f.key}|${f.file}|${f.line}`;
let differ = 0, missing = 0;
const total = { xaml: [0, 0], findings: [0, 0], gated: [0, 0], edges: [0, 0], resolved: [0, 0] };

for (const [name, , , xaml, findings, gated, edges, resolved, exitCode] of rows) {
  const p = join(outDir, `${name}.json`);
  if (!existsSync(p)) { console.log(`${name}: no output`); missing++; continue; }
  const r = load(p);
  // 退出碼在報告裡（0.5 之後的報告才有 exitCode；XamlFit 的 budget 報告一直都是這樣）。
  // ⚠ 以前它是 corpus-run.sh 另外寫的一個 .exit 檔，那樣有一個假綠燈的洞：
  //   這一輪跑掛掉時舊的 .exit 會留在原地，比對照樣拿它來比然後說「沒有差異」。
  //   放進報告就沒有那個洞 —— 跑掛了就沒有報告，上面那一行會說「no output」。
  //   欄位不在代表報告是舊版產的：那是「沒量到」，不是「沒有差異」，一樣當缺漏。
  if (typeof r.exitCode !== 'number') {
    console.log(`${name}: no exit code (報告裡沒有 exitCode —— 用新版重跑一次)`);
    missing++; continue;
  }
  const now = { xaml: r.summary.xamlFiles, findings: r.findings.length,
                gated: r.findings.filter(f => f.severity === 'fail').length,
                edges: r.summary.mergeEdges, resolved: r.summary.mergeEdgesResolved,
                exit: r.exitCode };
  const was = { xaml: +xaml, findings: +findings, gated: +gated,
                edges: +edges, resolved: +resolved, exit: +exitCode };
  for (const k of Object.keys(total)) { total[k][0] += was[k]; total[k][1] += now[k]; }

  // summary.coverage 是這兩個整數算出來的（Analyzer：邊 0 時算 100）。工具自己報的跟這裡
  // 重算的對不上，代表算法變了，而那不會動到上面任何一欄。容差 0.0501 是因為 JSON 那個值
  // 已經捨入到小數一位，捨入方向（C# 預設 ToEven vs JS 的進位）不影響判斷。
  const exact = now.edges === 0 ? 100 : 100 * now.resolved / now.edges;
  if (Math.abs(exact - r.summary.coverage) > 0.0501) {
    console.log(`${name}: coverage ${r.summary.coverage} 跟 ${now.resolved}/${now.edges} 算出來的 ${exact.toFixed(1)} 對不上`);
    differ++;
    continue;
  }

  const changed = Object.keys(was).filter(k => was[k] !== now[k]);
  if (changed.length === 0) continue;
  differ++;
  console.log(`${name}: ` + changed.map(k => `${k} ${was[k]} -> ${now[k]}`).join(', '));
  if (oldDir && existsSync(join(oldDir, `${name}.json`))) {
    const count = list => list.reduce((m, f) => m.set(sig(f), (m.get(sig(f)) ?? 0) + 1), new Map());
    const a = count(load(join(oldDir, `${name}.json`)).findings), b = count(r.findings);
    for (const [s, n] of b) for (let i = (a.get(s) ?? 0); i < n; i++) console.log(`   + ${s}`);
    for (const [s, n] of a) for (let i = (b.get(s) ?? 0); i < n; i++) console.log(`   - ${s}`);
  }
}
const pct = (res, edg) => edg === 0 ? '100.0' : (100 * res / edg).toFixed(1);
console.log(`total: xaml ${total.xaml[0]} -> ${total.xaml[1]}, findings ${total.findings[0]} -> ${total.findings[1]}, ` +
            `gated ${total.gated[0]} -> ${total.gated[1]}, ` +
            `edges ${total.edges[0]} -> ${total.edges[1]}, resolved ${total.resolved[0]} -> ${total.resolved[1]} ` +
            `(${pct(total.resolved[0], total.edges[0])}% -> ${pct(total.resolved[1], total.edges[1])}%); ` +
            `${differ} project(s) differ, ${missing} missing`);
process.exit(differ || missing ? 1 : 0);
