# <img src="https://raw.githubusercontent.com/HSU-YU-MING/cornhsu-xamlkeys/main/icon.png" width="28" alt=""/> XamlKeys

**Static scope audit for XAML resource keys. WPF, WinUI, Avalonia and .NET MAUI. No app launch, whole project, CI exit codes.**

[![NuGet](https://img.shields.io/nuget/v/Cornhsu.XamlKeys)](https://www.nuget.org/packages/Cornhsu.XamlKeys)
[![CI](https://github.com/HSU-YU-MING/cornhsu-xamlkeys/actions/workflows/ci.yml/badge.svg)](https://github.com/HSU-YU-MING/cornhsu-xamlkeys/actions)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

[繁體中文](README.zh-Hant.md)

A `{StaticResource}` whose key does not exist throws at runtime, and **the XAML compiler does not check
it**. The same `x:Key` twice in a dictionary that has its own file throws at load time too — the compiler
only stops the duplicate when it is written inline in the same compiled file (`MC3020`). A key that merge
order quietly shadows renders the wrong colour forever. A key nobody uses sits there until someone
deletes the wrong one.

XamlKeys parses your XAML, works out **which definition each reference actually resolves to**, and
fails CI when something is broken.

```bash
dotnet tool install -g Cornhsu.XamlKeys
xamlkeys path/to/your/wpf/project
```

> Requires the **.NET 10 runtime**. The analysis is pure XML with no WPF dependency, so it runs on
> Linux CI too — this repository's own CI builds, tests and gates on `ubuntu-24.04`.

## What it finds

| Kind | Severity | What it means |
|---|---|---|
| `dangling-static` | **fail** | `{StaticResource K}` — or WinUI/UWP `{ThemeResource K}` — and nothing defines `K`. Throws at runtime — on load, or, inside a Style setter, the first time that property is used (a `FocusVisualStyle` setter waits for keyboard focus, so the window opens fine and crashes later). An unresolvable ThemeResource is a XAML parse exception just like StaticResource. |
| `duplicate-key` | **fail** | The same `x:Key` twice in one dictionary. A dictionary **in its own file** compiles without an error and throws when it loads; written **inline** in a compiled XAML file, the markup compiler stops it with `MC3020`. Both shapes were measured against a real compiled WPF app on 2026-12-15. |
| `dangling-dynamic` | warn | `{DynamicResource K}` (or a lookup from code) and nothing defines `K`. Falls back silently. |
| `out-of-scope` | warn | `K` exists in this project but not where this reference can see it. |
| `shadowed` | warn | Merge order makes this definition unreachable, and the winner has **different** content. |
| `shadowed-identical` | info | Same, but every copy is identical — redundant, not wrong. |
| `unused` | warn | Nothing in XAML or C# references this key — or a window's own copy of a key that nothing in that window can reach (the copy-pasted style nobody wired up). |
| `orphan-dictionary` | warn | A ResourceDictionary nothing merges and no code loads. |
| `external` | info | The key may come from a merged dictionary that could not be read. |

Only `fail` stops the build by default. `--fail-on warn` tightens the gate.

## Example

The repository ships a deliberately broken sample at `samples/demo`:

```
Themes/Base.xaml
      5  warn shadowed           'SharedBrush' is shadowed by a different definition at Themes/Override.xaml:5 (WPF resolves to the last merged dictionary); this definition never wins
      8  warn shadowed           'AppWins' is shadowed by a different definition at App.xaml:13 (WPF resolves to the last merged dictionary); this definition never wins
     11  warn unused             'DupKey' is defined but never referenced in XAML or code (2 definitions, e.g. also Themes/Base.xaml:12)
     12  fail duplicate-key      key 'DupKey' is defined more than once in the same dictionary; XAML requires keys to be unique within one dictionary and the parser throws at load time (first defined at Themes/Base.xaml:11)
     23  warn unused             'NobodyUsesThis' is defined but never referenced in XAML or code

Themes/Orphan.xaml
      3  warn orphan-dictionary  this ResourceDictionary (2 key(s)) is never merged by another dictionary and is not loaded from code -- nothing in it can be resolved
      6  warn unused             'StrandedBrush' is defined but never referenced in XAML or code
      7  warn unused             'StrandedBrush2' is defined but never referenced in XAML or code

Themes/Override.xaml
      8  warn shadowed           'AppWins' is shadowed by a different definition at App.xaml:13 (WPF resolves to the last merged dictionary); this definition never wins

Views/MainWindow.xaml
     27  fail dangling-static    'MissingBrush' is not defined anywhere in this tree; StaticResource throws at runtime -- on load, or for a Style setter the first time the property is used
     30  warn dangling-dynamic   'MissingDynamicBrush' is not defined anywhere in this tree; DynamicResource silently falls back to the default value
     42  warn out-of-scope       'OtherWindowLocal' is defined at Views/OtherWindow.xaml:6 but that is not in the scope of this reference

7 XAML file(s), 7 dictionar(ies), 19 key(s), 14 reference(s)
merged dictionaries resolved: 2/3 (66.7%)
dangling-static 1, dangling-dynamic 1, duplicate-key 1, out-of-scope 1, shadowed 3, shadowed-identical 1, unused 4, orphan-dictionary 1, external 1
note: the 4 unused finding(s) cover 5 definition(s) -- a key name defined in several dictionaries is reported once
note: 1 merged dictionar(ies) could not be read -- 'unused' results are incomplete for keys they may define
note: 1 runtime-composed resource lookup(s) in C# -- keys they reach cannot be seen statically (see 'usedAtRuntime' in the config)
note: 1 key(s) were counted as used because they match a key that C# composes at runtime (for example $"Icon{name}")
note: 1 finding(s) suppressed by ignore comments or config
```

## It tells you what the name was probably meant to be

Most dangling and unused keys are a typo or the leftover half of a rename, so the finding names the
closest key it can see:

```
'InverseBoolToVis' is defined but never referenced in XAML or code.
A similarly named key 'InverseBoolToVisibilityConverter' is referenced -- was this renamed?
```

The suggestion is deliberately quiet: it compares the parts of the two names that actually differ,
after stripping the common prefix and suffix. Without that, every key in a `Vector.*` namespace
looks like every other one, and a wrong suggestion is worse than none because it reads like an
answer.

## Why merge order is the whole problem

Finding every `x:Key` takes half an hour. The value is in the next step: **which definition wins.**

WPF resolves a resource through the element's own `Resources`, then every ancestor's, then
`Application.Resources`. Inside one dictionary, its **own** entries beat anything it merges, and
among merged dictionaries the **last one declared wins** — duplicate keys across merged
dictionaries are legal and never throw. WinUI reverses that order.

So none of the three questions can be answered by searching text:

- "defined twice" is only a problem if both definitions are in one lookup scope
- "nobody uses it" depends on who can see it
- "doesn't exist" depends on where you are standing

XamlKeys builds the scope graph and answers all three from it.

## It will not tell you to delete something it cannot see

The worst thing a tool like this can do is report "48 keys are unused", have you delete them, and
break the app. Every blind spot is therefore **counted and printed**, never swallowed:

- a merged dictionary it could not read → `external`, and the **unused** result is declared incomplete
- a key composed at runtime in C# (`FindResource($"Icon{name}")`) → counted as a dynamic site
- a key handed to such a lookup through a variable (`var k = ok ? "Green" : "Red"; ...SetResourceReference(p, k)`)
  → any string in that file that matches a key name counts as a use, and the number is printed
- keys in a **library** project → not checked at all (they are that library's public API)
- too many unreadable dictionaries, or too many XAML files that fail to parse → **exit 3**, "result is not trustworthy"

`exit 3` is deliberate. "I could not see your dictionaries" and "I looked and found nothing wrong"
must not produce the same green tick.

## HTML report

On an older project the console is a wall (ScreenToGif alone is 672 findings in the corpus). `--html` writes a
**single-file** report: inline CSS, **no scripts** (the filters are pure CSS), no external resources and no
timestamp, so a CI artifact opens with a click and two runs diff cleanly.

```bash
xamlkeys src --html xamlkeys-report.html
```

The top of the page is what this run could not see, because that decides whether `unused` can be trusted.

## Auditing what the running app actually looked up

Static scope analysis cannot answer one question: in the real theme and the real scope, what did a
particular lookup actually get? A reference that resolves in the light theme can come up empty in the
dark one, and the app will quietly use a fallback value — the screen looks fine.

Given a recording of the app's resource lookups in the [shared screen
format](schemas/screen.schema.json), `--screen` audits that:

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

Three results, kept apart on purpose:

| Result | What it means | Does it gate? |
|---|---|---|
| resolved | the lookup found the key | not reported |
| **not found** | the app reported `NotFound` — a reproducible fact | **yes** |
| not decided | the exporter could not tell, or this run never reached the lookup | **never**, but always counted |

The report points at **the lookup**, not at the key: the line above says the dark theme, because the
same definition is perfectly fine in light, and pointing at `SharedBrush` would send you to edit it.
A key referenced from several places lists every candidate rather than picking one, and a key whose
name is built at runtime still reports the failure — just without a source location.

Both extra files are required, and neither is a formality. The **fingerprint** is what makes the
numbers comparable: without it, a change in the output cannot be attributed to the tool or to the app.
The **scenario list** is what makes a green result mean anything: the recording comes from the
exporter, and the exporter also decides how many controls to put in it. Leave one out and this tool
simply sees nothing for that control -- no violations, exit 0. So the controls that must be there are
named in a version-controlled list, not by the data under audit; a recording that is missing one is
exit 3. The fingerprint does not cover this: it records the commit, the exporter and the hashes of the
input files, so a short recording can carry a perfectly matching fingerprint.

The list must carry `scenarioFormatVersion` (1), `scenario` and `requiredControls`, as the shared
`schemas/scenario.schema.json` says; a list without one of them, or with another version, is exit 2.
To require nothing on purpose, write `"requiredControls": []` -- the first line of the report then says
so: nothing is checking for a short recording, and you should be able to see that rather than assume
otherwise.

The scan root is still required: the static references are what link a recorded lookup back to source.
`--fail-on` has no effect here (a recorded failure has one level — using a fallback value is not a
reason to downgrade it), and the report flags (`--json`, `--sarif`, `--html`, `--md`, `--msbuild` and
the baseline flags) are a usage error rather than being silently ignored, because a lookup does not
always have one source location to put in them. A fingerprint that does not match, or a run that
decided nothing at all, is exit 3 — not exit 0 — and the reason is printed on stderr.

`key-never-observed` above is the number that matters most: nine keys are referenced in the project
but this run never reached them, most of them in windows nobody opened. They are **not** missing keys.
This tool's worst failure is telling you to delete something that is in use.

## CI

### GitHub Action

```yaml
permissions:
  contents: read
  pull-requests: write            # for the PR comment (comment: true, the default)
  security-events: write          # only with sarif: true
steps:
  - uses: actions/checkout@v7
  - uses: HSU-YU-MING/cornhsu-xamlkeys@v0.8.0
    with:
      root: src/MyApp
      version: 0.8.0              # pin the tool too: it is 0.x, so pin an exact version
      sarif: true                 # upload to code scanning
```

The action installs .NET and the tool, runs `xamlkeys`, annotates every finding on its line in
the PR, posts the Markdown report as a PR comment (one comment, updated on every push), uploads
the JSON and Markdown reports as a workflow artifact, uploads SARIF to code scanning when asked,
and only then fails the job on the audit's exit code, so a red PR still shows the whole report.
The comment opens with what the run could not see (unreadable dictionaries, files that failed to
parse, keys composed at runtime), then the findings by severity. Pin `version` to the same release
as the action: the action passes `--md`, which tools before 0.3.0 reject. It
has the same shape as the XamlContrast and XamlFit actions (inputs are validated before anything
is installed; the tool's output is wrapped in `::stop-commands::`, because the key names it prints
come from the scanned repository).

| Input | Default | What it does |
|---|---|---|
| `root` | `.` | folder to scan; one that is, or sits under, a symbolic link or junction inside the checkout is refused (exit 2) |
| `working-directory` | `.` | folder to run in; the paths below are relative to it. A symbolic link or junction inside the checkout is refused (exit 2), checked before the audit step enters the folder; a folder that does not exist is also exit 2 |
| `version` | the tool released with this action version | tool version to install; a newer tool can change the verdict, so the default does not follow NuGet |
| `config` | `xamlkeys.config.json` in `root` | config file |
| `baseline` | none | ratchet file: only findings outside it are reported. A path through a symbolic link or junction inside the checkout is refused (exit 2) |
| `fail-on` | config, else `fail` | `fail` or `warn` |
| `min-coverage` | config, else 80 | share of merged dictionaries that must resolve (and of XAML files that must parse); below it the job exits 3 |
| `comment` | `true` | post or update the report as a PR comment (needs `pull-requests: write`; without it that step gets a 403 and is skipped over, the gate still applies) |
| `sarif` | `false` | upload SARIF to code scanning (needs `security-events: write`) |
| `upload-report` | `true` | upload the JSON and Markdown reports as an artifact |
| `artifact-name` | `xamlkeys-report` | artifact name, and the key of the PR comment and the code-scanning category when the action runs twice in one run |

The path is passed after `--`, so a folder named like a flag is still scanned as a folder.
The tool is installed from an empty folder outside the checkout, so a `nuget.config` in the repository (which a pull
request can change) is not used; a private feed goes in the runner's user-level NuGet config instead.

### Plain CLI

```yaml
- run: dotnet tool install -g Cornhsu.XamlKeys
- run: xamlkeys . --sarif xamlkeys.sarif
- uses: github/codeql-action/upload-sarif@v4
  if: ${{ !cancelled() && hashFiles('xamlkeys.sarif') != '' }}
  with:
    sarif_file: xamlkeys.sarif
```

The upload step needs that `if:`: when the tool finds something it exits 1, the job is failing, and a step without
`if:` is skipped -- so without it the findings never reach code scanning. The paths in the SARIF are relative to the
folder you scan, and code scanning reads them as relative to the repository root, so scan from the root (`.`), as
here; the Action does that rewriting for you when you scan a subfolder.

Exit codes:

| Code | Meaning |
|---|---|
| 0 | clean |
| 1 | findings at or above the gate |
| 2 | usage, config or input error |
| 3 | result is not trustworthy (nothing found, too many dictionaries unreadable, or too many XAML files that fail to parse). With `--msbuild` it adds `error XK0100` |

## Adopting it on an existing project

Real projects start with debt. Record it once, then only new findings fail:

```bash
xamlkeys src --write-baseline xamlkeys-baseline.json   # once, commit the file
xamlkeys src --baseline xamlkeys-baseline.json         # from then on
```

When you pay some of it down, the run says so (`tip: 3 baseline entr(ies) no longer occur`).
Tighten the ratchet, so the entries you fixed cannot quietly come back:

```bash
xamlkeys src --baseline xamlkeys-baseline.json --stale                                       # what went away
xamlkeys src --baseline xamlkeys-baseline.json --write-baseline xamlkeys-baseline.json       # tighten
```

Baseline entries deliberately **do not contain line numbers** — one reformat would otherwise
invalidate the whole file.

A run whose result is not trustworthy (exit 3) **does not write the baseline**: it says
`baseline not written` and leaves the file as it was. Freezing "the tool could not see" as "there is no debt"
would make every finding look new the next time. The report files (`--json`, `--sarif`, `--html`, `--md`,
`--write-baseline`) are written all together or not at all, and a folder that does not exist is exit 2 —
it is not created for you.

To exempt a single key, with a reason (the reason is required, and suppressed items are counted). Other comments
may sit between the marker and its element; another element or text may not. A marker without a reason, or in front of
text or a commented-out element, does nothing and is reported:

```xml
<!-- xamlkeys-ignore: looked up by a plugin at runtime -->
<SolidColorBrush x:Key="PluginAccent" Color="#FF4081" />
```

## Configuration

`xamlkeys.config.json` inside the scanned folder (picked up automatically), or `--config <path>`:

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

An unknown property is an **error**, not a shrug: a misspelled setting that silently does nothing
is worse than no setting at all.

`externalDictionaries` maps an assembly name to a directory **inside the scanned tree** — typically a
vendored copy of a library's themes. Directories outside it are ignored: the tool only reads XAML under the
root it scans, and the config file is picked up from the repository being scanned, so a path there must not
be able to reach `\\host\share` or the rest of the machine. A network or device path (`\\host\share`, `//host/share`,
`\\?\UNC\…`, `\\.\…`, `\??\…`) is refused outright with exit 2. So is a directory the scan skips -- one that
`exclude` (or `--exclude`) matches, a built-in skipped folder such as `bin`, a dot folder, or a test folder without
`includeTests`: its dictionaries would never be read, and the setting would silently do nothing.
An `exclude` entry that is empty or only whitespace is exit 2, as with `--exclude`: it would match every path, or every
path with a space in it.
Every setting is described in [docs/config-schema.md](docs/config-schema.md) (Traditional Chinese).

## Options

```
--json <path>            write the JSON report
--sarif <path>           write a SARIF 2.1.0 report (fail/warn only)
--html <path>            write a self-contained HTML report (no scripts, no external files)
--md <path>              write a Markdown summary (for a pull request comment)
--lang en|zh-Hant        language of the console, Markdown and HTML (default: en).
                         JSON, SARIF and MSBuild output stay English: they are read by programs
--msbuild                also print MSBuild diagnostics for the VS error list
                         (error = gated, warning = not gated, XK0100 = not trustworthy)
--config <path>          config file (default: xamlkeys.config.json in <path>)
--baseline <path>        only report findings that are not in this baseline
--write-baseline <path>  write the current findings as a baseline
--stale                  with --baseline, list entries that no longer occur
--fail-on warn|fail      gate level (default: fail)
--dialect wpf|winui      merge-order dialect (default: detected from the project files)
--min-coverage <0-100>   minimum share of merged dictionaries that must resolve, and of
                         XAML files that must parse (default 80)
--screen <path>          audit the resource lookups recorded in this screen file
                         (repeatable: one file per theme; needs --expect-fingerprint
                         and --expectations)
--expect-fingerprint <path>
                         the independently supplied fingerprint the screen files must match
--expectations <path>    the version-controlled scenario list: which scenario this is and
                         which controls every recording must contain
--rules                  print every finding kind with its id, severity and consequence
                         (takes only --config and --lang; any other option is exit 2)
--exclude <fragment>     skip paths containing this fragment (repeatable)
--only <file|folder>     report only these (repeatable); cannot be combined with --write-baseline
--include-tests          also scan test projects and fixture folders
--show-info              also print info-level findings
```

### Traditional Chinese output

`--lang zh-Hant` writes the console report, the Markdown summary (`--md`) and the HTML report
(`--html`) in Traditional Chinese. **JSON, SARIF and MSBuild output do not change** -- those are
read by programs, and a consumer should not have to know which language you picked. A language id
this version does not have is a usage error (exit 2), not a silent fall back to English.

### Asking what it reports

```bash
xamlkeys --rules
```

No path, nothing analysed. Every finding kind with its MSBuild id, its JSON slug, its default
severity and — the part a catalogue usually leaves out — **what happens if you ignore it**:

```
  XK0001  dangling-static     fail
        the app throws XamlParseException at load; the compiler does not catch it
  XK0003  dangling-dynamic    warn
        no throw: the property falls back to its default, so the screen is wrong but running
  XK0008  external            info  (?)
        NOT a problem: the key may come from a dictionary this tool could not read
```

The consequence is there because the decision you are actually making is "should this stop CI",
and that depends on the consequence, not on the definition.

`(?)` marks the kinds where **the tool itself may be the one not seeing enough** — `out-of-scope`
(the scope here is a static approximation), `unused` and `external`. It does not mean "ignorable";
it means check this tool's field of view before blaming the code.

The catalogue then prints the **trust gate**: the share of merged dictionary edges that must resolve
(and of XAML files that must parse) or the run exits 3, and the three loosening paths that are always counted in the summary — each one
a reason a key counts as used without this tool having seen a real lookup.

With `--config <path>` it prints that file's values. An overridden severity shows **both**:

```
  XK0006  unused              fail (default warn)  (?)
```

Printing only the effective one would suggest `unused` always gates; printing only the default would
make the catalogue disagree with the gate this run actually applies.

Every analysis input is rejected rather than ignored: `xamlkeys --rules --json r.json` is exit 2, and so is
`--rules --min-coverage 50` — use `--config` to see another floor. Only `--config` and `--lang` are accepted.
`--rules --lang zh-Hant` prints the catalogue in Traditional Chinese. The ids, slugs, severities and
framework names stay English: they are identifiers, and the columns are aligned around them.

### Narrowing the report

`--only <file|folder>` (repeatable) reports only what you name. Unlike `--exclude`, which keeps those
paths out of the scan entirely, `--only` still analyses the whole project — dictionaries, the places
keys are defined and the places they are referenced are spread across it, and analysing one file alone
would report every key in it as dangling.

So the two kinds of number mean different things in an `--only` run, and the tool says so on stderr:

- **findings** come only from what you named (and so does `unusedDefinitions`, the number of definitions those
  unused findings cover);
- **the counts and the coverage stay project-wide**, because the merged-dictionary coverage is the
  exit-3 gate. Narrowing its denominator to one folder would leave that gate guarding nothing — and
  what it guards is "the tool did not actually understand this project".

Two interactions are deliberately blocked or suppressed:

- `--only` with `--write-baseline` is **rejected**. The baseline is a version-controlled file; one
  written from a partial run forgets the debt everywhere else, and the next full run reports all of it
  as new.
- `--only` with `--baseline --stale` does **not** list stale entries. With findings narrowed to one
  folder, every baseline entry elsewhere looks like it no longer occurs, and the message would tell you
  to tighten the ratchet — which would delete real debt. It prints why it is staying quiet instead.

An `--only` value that names no scanned file or folder is **exit 2**: a typo must not turn into a run with no
findings and a green exit. A scanned file (or a folder holding one) with nothing reported in it is fine: the run reports
nothing for it and exits 0.

## Which frameworks it reads

```bash
xamlkeys --rules      # the frameworks section is in here, next to what it looks for
```

**It reads five dialects**: `WPF`, `WinUI/UWP`, `Avalonia`, `.NET MAUI` and `Xamarin.Forms` — the only tool
in the set that reads Xamarin.Forms (the other three now read more than WPF too, each with its own gaps). Both `.xaml` and `.axaml` are scanned. It can read them because a resource key is
resolved by rules that are readable in the XAML itself — no rendering, no platform, no device.

Where those rules differ it follows **the dialect of the dictionary it is looking at**, not of the run,
because one tree can mix them:

| | |
|---|---|
| WPF, Avalonia | a merged key resolves to the **last** dictionary merged |
| .NET MAUI | the **last** one too — checked against the framework's own source, not assumed |
| WinUI/UWP | resolves in the **inverse** of declaration order |
| Xamarin.Forms | its device styles are keys the framework defines, so a reference to one is not dangling |

**.NET MAUI's merged order was checked against the framework's own source on 2026-12-15** — `dotnet/maui`
at the commit [`docs/corpus.tsv`](docs/corpus.tsv) pins, `src/Controls/src/Core/ResourceDictionary.cs`:
`TryGetMergedDictionaryValue` walks the collection backwards, so the last dictionary merged wins, exactly
as in WPF, and `_innerDictionary` is checked before anything merged. The order is pinned by
[`MauiResolutionOrderTests`](tests/XamlKeys.Tests/MauiResolutionOrderTests.cs), which goes red if MAUI is
ever mapped to WinUI's inverse order.

One layer is still not modelled, and it is **not MAUI-specific**: a `ResourceDictionary` that carries both
a `Source` and its own `MergedDictionaries`. MAUI ranks that `Source` above every merged dictionary; this
tool ranks it below them. No project in the corpus writes that shape — 0 of 3,666 XAML files across the
seven MAUI-family projects — so no rule claims it either way. Settling it would mean knowing what WPF does
with the same shape, which is runtime semantics this tool has no way to observe.

## Known limitations

Every one of these was found by running the tool over public projects — 110 of them by now (WPF, WinUI,
UWP, Uno, Avalonia, .NET MAUI and Xamarin.Forms, about 19,700 XAML files; the list with pinned commits is
[docs/corpus.tsv](docs/corpus.tsv)) — see [docs/實查歸因-2026-11-14.md](docs/實查歸因-2026-11-14.md).

| Limitation | Effect | What the tool does about it |
|---|---|---|
| UWP's own platform resources (the system `generic.xaml` in the Windows SDK) | Keys of inbox-only controls look undefined | Not bundled (license) and not read from the machine (results would depend on it). In UWP projects, undefined keys of the inbox-only controls (`InkToolbar…`, `Handwriting…`, `ContentLink…`) are `external`; any other undefined key is still dangling |
| A library's own key convention (CarinaStudio.AppSuite's `{asXaml:StringResource Name}` and `GetString("Name")` both reach the key `String/Name`) | Could look unused | Not guessed: the mapping lives in the library. Add a `usedAtRuntime` pattern (`"String/*"`). An application class that derives from a base class outside the tree is treated as an unseen source, so keys the library supplies are `external`, not dangling |
| Keys composed at runtime (`$"Icon{n}"`) | Could look unused | With a fixed part of three characters or more (`$"Icon{n}"`, `"Icon" + n`, `n + "Brush"`), keys in the same project that match count as used, and the summary says how many. Fully variable lookups are counted as dynamic sites; `usedAtRuntime` patterns suppress the keys they reach |
| Dictionaries inside third-party assemblies | Their contents are invisible | Marked `external`, counted, and they lower the coverage figure. Exception: themes whose key names ship with the tool — WinUI's `XamlControlsResources`, .NET's WPF Fluent theme, Avalonia's Fluent/Fluent2/Simple/ColorPicker/DataGrid/TreeDataGrid themes the Windows Community Toolkit, Semi.Avalonia, Uno Material/Cupertino/Toolkit, ModernWpf, MahApps.Metro, MaterialDesignThemes, WPF-UI, FluentAvalonia and AvaloniaEdit — count as resolved, and only when the tree merges them |
| Dictionaries merged by composed URIs in code | May look orphaned | Literal `.xaml` paths in C# are detected, and so are composed ones with a fixed part (`$"Themes/{name}.xaml"` loads every `Themes/*.xaml` in that project). `$"{name}.xaml"` and paths built with `+` are not |
| Scope is a static approximation | A `UserControl`'s real parent is not in its own file | A `DynamicResource` is resolved through the places the control is put in XAML when every one of them has the key (and C# does not also create the control). Otherwise a key that exists elsewhere is `out-of-scope` (warn), never `dangling` (fail). A `StaticResource` is never resolved through the host: it is looked up before the control is placed |
| `ComponentResourceKey`, `{x:Static …Key}` | Not string keys | Framework keys (`SystemColors.…Key`, `MenuItem.SeparatorStyleKey`) are recognised: never dangling, and redefining one is not unused. A project's own keys are matched by type and member (or type and `ResourceId`): duplicates, shadowing, out-of-scope use and unused definitions are graded. One that cannot be found stays an unresolved site, never dangling — it may be defined in C# or in another assembly |
| Dictionaries linked into a project from elsewhere (`<Page Include="..\x.xaml" Link="…">`) | Their merge path does not exist on disk | Resolved through the csproj `Link`, including the `Include="..\X\**\*.axaml"` + `Link="X\%(RecursiveDir)%(Filename)%(Extension)"` shape and properties set in the project file to a literal path, `$(MSBuildThisFileDirectory)` or `GetDirectoryNameOfFileAbove`. A linked file belongs to the projects that link it. Other wildcards and properties cannot be expanded statically and stay external. A file linked into several projects resolves its root-relative merges once |
| Library projects | Their keys are public API | `unused` and `orphan-dictionary` are not evaluated there |
| Symlinks and directory junctions | Their contents are skipped | Following them can loop forever when one points at an ancestor. A scan root, `--baseline`, `--screen`, `--expect-fingerprint` or `--expectations` path that is, or goes through, a link inside the scan root, the working directory or the git checkout is refused (exit 2); links outside those are followed as before. See [SECURITY.md](SECURITY.md) |
| Avalonia custom theme variants (`x:Key="{x:Static …}"`) | Treated as a neutral side | Mutual exclusion still applies, so they never shadow each other |

## Related tools

[XamlContrast](https://github.com/HSU-YU-MING/cornhsu-xamlcontrast) (WCAG contrast),
[XamlFit](https://github.com/HSU-YU-MING/cornhsu-xamlfit) (translated text that does not fit) and
[XamlA11y](https://github.com/HSU-YU-MING/cornhsu-xamla11y) (controls a screen reader cannot name or a keyboard cannot
reach) read the same XAML, with the same exit codes and the same core action inputs (`root`, `version`,
`baseline`, `fail-on`, `min-coverage`, `comment`, `sarif`, `artifact-name` …; each tool adds a few of its own).
[All four in one job](https://github.com/HSU-YU-MING/cornhsu-xamla11y/blob/main/docs/four-tools.md).

## License

MIT. The embedded list of WinUI framework resource keys is generated from
[microsoft/microsoft-ui-xaml](https://github.com/microsoft/microsoft-ui-xaml) (MIT) — see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
