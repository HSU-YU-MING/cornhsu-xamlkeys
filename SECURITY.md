# Security

## What this tool does, and what that means

XamlKeys **reads** `.xaml`, `.axaml`, `.cs` and project files (`.csproj`, `.vbproj`, `.projitems`,
`Directory.Build.props`) and writes a report. It does
not load assemblies, instantiate XAML, execute anything from the project it scans, or read
credentials. There is no server and no daemon.

**It makes no network requests at all** — not for statistics, not for updates, not for anything. The
only files it writes are the ones you name with `--json`, `--sarif`, `--html`, `--md` and `--write-baseline`,
and it does not create folders for them (a folder that does not exist is exit 2).

That narrows the realistic threat surface to one thing: **it parses input it does not trust.**
People run it in CI, on pull requests, on branches pushed by strangers. A crafted `.xaml` file is
attacker-controlled input reaching an XML parser that runs with the permissions of your CI job.

### XML external entities and entity expansion

**Blocked.** XAML is parsed through `XmlReader.Create` with `DtdProcessing = Prohibit` and
`XmlResolver = null`. A file that declares a DTD is refused outright and counted as a parse error:

```xml
<!DOCTYPE foo [ <!ENTITY xxe SYSTEM "file:///etc/passwd"> ]>
```

This is set explicitly rather than relied upon. An earlier build used `XDocument.Load(path)`, whose
defaults **did** expand internal entities — a probe confirmed that a key declared through
`<!ENTITY>` was resolved. Nothing leaked, because resource *values* are never printed, but that is
a property of today's report format, not a security boundary. The parser is now locked down so the
boundary does not depend on it.

Because DTDs are refused, entity-expansion attacks ("billion laughs") cannot start.
`CorpusLessonTests.A_DTD_is_refused_rather_than_expanded` covers this.

**Project files get the same treatment** (`.csproj`, `.vbproj`, `.projitems`, read for `<Link>` items and shared
projects): `DtdProcessing = Prohibit`, `XmlResolver = null`, and the same nesting limit as XAML. In 0.6.0 and earlier
they were read with `XDocument.Load(path)` and its defaults, so an internal entity in a project file **was** expanded
(a `Link="&lnk;"` resolved to the entity's text), and nesting depth was unlimited. External entities were not
fetched (the 2026-12-24 audit tested against a local listener), so this was entity expansion, not XXE. A project file that is refused is skipped: its links are
not used, so the dictionaries it would have linked show up as unresolved merges (the exit-3 coverage gate sees them).
`ThemePackAndLinkTests.A_project_file_with_a_DTD_is_not_read_and_its_entities_are_not_expanded` covers this.
Everywhere else (the dialect, `OutputType`, `Directory.Build.props`), project files are read as plain text and
searched; no XML parser sees them.

### Symlinks and directory junctions

**Skipped below the scan root.** Recursive enumeration does not follow reparse points. A junction that points at one of
its own ancestors would otherwise make a scan run forever. The cost — source reached only through a
link is not scanned — is listed in the README's limitations. Paths the scanned repository writes (merge sources,
project `Include`/`Link` items, code-behind, `Directory.Build.props`, the auto-discovered `xamlkeys.config.json`) are
not followed through a link anywhere under the scan root either: the config file is exit 2, the rest are ignored
(a merge through a link stays unresolved, and the coverage gate sees it).

**Refused (exit 2) when the link is inside the scan root, the working directory or the git checkout.** On CI these
folders are the pull request's content, so the branch under review decides what sits at a path in them. A path you
name is checked segment by segment from the outermost of those three folders that contains it, and refused if any
segment is a symbolic link or junction (or cannot be inspected):

- the report outputs: `--json`, `--sarif`, `--html`, `--md`, `--write-baseline`;
- the inputs you name: `--baseline` (the Action's `baseline:`, which must be committed), `--screen`,
  `--expect-fingerprint` and `--expectations` — otherwise a branch could replace a committed baseline or scenario list
  with a link and make the tool open another file on the runner (whether it exists, and the first bytes a JSON parser
  chokes on, would reach the log; a link to an endless device would crash the run);
- the scan root itself — checked from the working directory or the checkout that contains it, so `root: src/MyApp`
  replaced by a link to another folder on the runner is refused rather than scanned (its key names, paths and parser
  messages would otherwise reach the annotations, the report artifact and the PR comment). The Action also refuses a
  `working-directory` that is, or goes through, a link inside the checkout: once the shell has changed into it, the
  tool only sees where the link points. The audit step checks it before it changes into the folder (it does not use
  the step's `working-directory:`, which would make the runner follow the link first).

**Still followed:** a link outside those three folders — a baseline or recordings kept elsewhere on the machine and
reached through a link, a report written to `/tmp` on macOS (itself a link), a scan root you point at from outside
any checkout (scanning a linked folder locally is ordinary). For outputs outside them only the last segment is
checked, so a report is never written through a link that is the file itself. `--config` is followed as given: it is
your explicit choice, and naming a file outside the pull request's reach is the recommended way to keep the gate in
your hands (see below).

### A config file inside the scanned tree

`xamlkeys.config.json` is picked up automatically from the folder being scanned. **On CI, that file
is part of the pull request.** It can lower every severity to `info`, add `usedAtRuntime` patterns
that suppress whole families of keys, or drop `minCoverage` — in other words, it can turn the gate
off from inside the change being reviewed.

This is not forbidden, because it is also how people configure the tool locally. Instead:

- the run **prints a note on stderr** whenever an auto-discovered config sets any field at all
  (an empty `{}` is not announced, and your own command-line flags are not blamed on the file).
  That includes `dialect`, which reverses merge priority and can turn a fail-level `dangling-static`
  into a framework-provided key (in 0.6.0 and earlier, `dialect`, `failOn` and `themeFiles` were not announced);
- `summary.configOverrides` is `true` in the JSON report whenever any non-default setting is in play.

**In CI, pass `--config <path>` explicitly** — pointing at a file outside the pull request's reach —
if you want the gate to be beyond the author's control.

### Network paths: what is refused and what is not

**Refused (exit 2):** a network or device path in `externalDictionaries[].path` of `xamlkeys.config.json`; the joined path is checked again and must stay under the scanned root. Such a value is refused if it starts with a slash or backslash
followed by another slash, backslash or `?` (`\\server\share`, `//server/share`, `\\?\…`, `\\.\…`,
`\??\…`), on every OS, before anything touches the file system. On CI that file is part of the pull
request, and merely opening such a path makes a Windows runner connect to that host and offer its
credentials.

**Not refused:** a path you give on the command line or as an Action input — the folder to scan,
`--config`, `--baseline`, `--screen`, `--expect-fingerprint`, `--expectations`, and the report outputs
(`--json`, `--sarif`, `--md`, `--html`, `--write-baseline`). Those come from whoever runs the tool, not from the branch being scanned: a pull request that
can change them can already change the workflow itself. Scanning a project on a network share is a
normal thing to do, so refusing them would only get in the way. (Links are a different matter: the *path* comes from
you, but what sits at it inside the checkout comes from the branch — see "Symlinks and directory junctions" above.)
If your workflow builds one of these
paths from something an outside contributor controls (a branch name, a pull request title), check it
there.

### Text a scanned file could inject into a CI log

**Escaped.** An attribute value can contain a real line break (`x:Key="A&#10;::error::..."` is valid
XAML), so a key name could otherwise start its own line in the console or `--msbuild` output — a
forged diagnostic, a GitHub Actions workflow command, or an Azure Pipelines `##vso[...]` command.
Everything scanned that reaches plain-text output (keys, file names, `--stale` entries, config and
baseline error messages) is printed on one line with control characters escaped, `##vso[` and `##[`
defused, and no line allowed to start with `::`. JSON, SARIF and baseline files keep the original
value; their serialisers escape it. `HostileInputTests` covers this.

### Pathologically nested files

**Skipped, not followed.** Nesting is measured while streaming, before the file is loaded. A file
nested more than 512 elements deep is counted as a parse error (so it still feeds the "is this
result trustworthy" decision). Without the limit, about 8,000 levels — a 100 KB file — overflowed
the stack and took the whole run down with an exit code outside the documented 0-3.

### The GitHub Action

`action.yml` passes every input to the shell through `env`, never as `${{ inputs.x }}` inside a
script, so an input wired to something a pull request author controls stays a string.
`HostileInputTests.The_action_never_interpolates_an_input_into_a_shell_script` keeps it that way.

It installs the tool from an empty folder under `$RUNNER_TEMP`, not from the checkout. NuGet looks for
`nuget.config` in the current folder and every folder above it, and the checkout is the pull request's content:
in 0.6.0 and earlier a pull request could add a `nuget.config` that points at its own feed and replace
`Cornhsu.XamlKeys` -- pinning `version` did not help -- with a tool that audits nothing and exits 0, running the
pull request's code in your job. Your user-level NuGet config (`~/.nuget/NuGet/NuGet.Config`,
`%APPDATA%\NuGet\NuGet.Config`) is still read, so a private feed set up there keeps working.
`ActionPathTests.The_install_step_runs_dotnet_in_an_empty_folder_outside_the_workspace` keeps it that way, and CI runs
the Action with a broken `nuget.config` in the workspace.

### Paths in the output

The HTML report embeds the absolute path of the folder that was scanned, so that a reader knows what
the report covers. The JSON and SARIF reports contain only paths relative to the scan root. Resource
*key names* appear in all of them; resource *values* appear in none.

## Reporting a vulnerability

Open a [security advisory](https://github.com/HSU-YU-MING/cornhsu-xamlkeys/security/advisories/new)
rather than a public issue. A crafted input that makes the tool hang, crash, read a file outside the
scan root, or write outside the paths given on the command line is in scope.

Findings that amount to "the tool reported something inaccurate" are bugs, not vulnerabilities —
please open a normal issue, and see `CONTRIBUTING.md`, which explains why a false positive is taken
more seriously here than a missed finding.
