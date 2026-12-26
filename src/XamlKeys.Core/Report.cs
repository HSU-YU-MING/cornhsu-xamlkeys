using System.Text;
using System.Text.Json;

namespace XamlKeys.Core;

/// <summary>
/// 報告輸出。
///
/// **summary 與 findings 分兩層**：CI 只消費 findings 的話，「有兩本字典沒讀到」
/// 這件事等於不存在 —— 而那正是「unused 可不可信」的前提。
/// </summary>
public static class Report
{
    /// <summary>JSON 報告的 schema 版本。⚠ 只在 major 遞增；新增欄位不遞增，
    /// 消費端要忽略不認得的欄位。</summary>
    public const int SchemaVersion = 1;

    /// <param name="exitCode">
    /// 這一次執行的退出碼。
    ///
    /// ⚠ **必填，不給預設值。** 退出碼也在凍結範圍內（RELEASING.md「外部專案比對」），
    /// 而它以前只存在於行程的回傳值裡 —— 語料腳本只好另外寫一個 <c>.exit</c> 檔，
    /// 於是多出一個假綠燈的洞：那一輪跑掛掉的時候舊的 <c>.exit</c> 會留著，
    /// 比對照樣說「沒有差異」。報告自己帶著它就沒有那個洞 ——
    /// 跑掛了就沒有報告，比對會說「沒有輸出」，那才是實話。
    /// 預設值會讓呼叫端安靜地把這個洞補回來，所以不給。
    /// （XamlFit 的 budget 報告早就是這樣，兩支現在一致。）
    /// </param>
    public static string ToJson(AnalysisResult r, string toolVersion, int exitCode)
    {
        var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteNumber("schemaVersion", SchemaVersion);
            w.WriteString("toolVersion", toolVersion);
            w.WriteNumber("exitCode", exitCode);

            w.WriteStartObject("summary");
            w.WriteString("dialect", r.Config.Dialect == XamlDialect.Wpf ? "wpf" : "winui");
            w.WriteBoolean("dialectAutoDetected", r.Config.DialectAutoDetected);
            // ⚠ 一棵樹裡可以同時有 WPF 與 WinUI 專案,兩者的合併優先序相反。
            //    每本字典用自己專案的方言,但這件事要看得見。
            w.WriteBoolean("dialectMixed", r.Config.DialectMixed);
            w.WriteNumber("xamlFiles", r.XamlFiles);
            w.WriteNumber("csharpFiles", r.CSharpFiles);
            w.WriteNumber("dictionaries", r.Dictionaries);
            w.WriteNumber("mergeEdges", r.MergeEdges);
            w.WriteNumber("mergeEdgesResolved", r.MergeEdgesResolved);
            w.WriteNumber("coverage", Math.Round(r.Coverage, 1));
            w.WriteNumber("keysDefined", r.KeysDefined);
            w.WriteNumber("references", r.References);
            w.WriteNumber("suppressed", r.Suppressed);
            w.WriteNumber("baselineSuppressed", r.BaselineSuppressed);
            w.WriteNumber("parseErrors", r.ParseErrors.Count);
            w.WriteNumber("unresolvedSites", r.UnresolvedSites.Count);
            w.WriteNumber("invalidIgnores", r.InvalidIgnores.Count);
            w.WriteNumber("dynamicKeySites", r.DynamicKeySites.Count);
            w.WriteNumber("keysNamedNearDynamicLookups", r.KeysNamedNearDynamicLookups);
            w.WriteNumber("keysMatchingComposedLookups", r.KeysMatchingComposedLookups);
            w.WriteNumber("keysNamedInCode", r.KeysNamedInCode);
            w.WriteNumber("dynamicKeysNamedInCode", r.DynamicKeysNamedInCode);
            w.WriteNumber("keysAddedInCode", r.KeysAddedInCode);
            w.WriteNumber("keysMatchingComposedWrites", r.KeysMatchingComposedWrites);
            w.WriteNumber("keysResolvedThroughHosts", r.KeysResolvedThroughHosts);
            w.WriteNumber("keysFromControlResources", r.KeysFromControlResources);
            w.WriteNumber("startupResources", r.StartupResources);
            w.WriteNumber("layeredOverrides", r.LayeredOverrides);
            w.WriteNumber("keysNoCodeBuiltDictionaryNames", r.KeysNoCodeBuiltDictionaryNames);
            w.WriteNumber("shadowedButResolvedByStatic", r.ShadowedButResolvedByStatic);
            w.WriteNumber("keysUsedAsFields", r.KeysUsedAsFields);
            w.WriteNumber("dictionariesCreatedInCode", r.DictionariesCreatedInCode);
            w.WriteNumber("placedTeachingTips", r.PlacedTeachingTips);
            w.WriteNumber("inlineDictionaryKeys", r.InlineDictionaryKeys);
            w.WriteNumber("conditionalAlternatives", r.ConditionalAlternatives);
            w.WriteNumber("keyedDictionaries", r.KeyedDictionaries);
            w.WriteNumber("classBackedDictionaries", r.ClassBackedDictionaries);
            w.WriteNumber("libraryKeyOverrides", r.LibraryKeyOverrides);
            w.WriteNumber("frameworkKeyOverrides", r.FrameworkKeyOverrides);
            w.WriteNumber("unusedOnlyViaUnused", r.UnusedOnlyViaUnused);
            w.WriteBoolean("configOverrides", r.Config.HasOverrides);
            w.WriteBoolean("hasApplication", r.HasApplication);
            w.WriteNumber("projects", r.Projects);
            w.WriteNumber("applicationProjects", r.ApplicationProjects);
            // 「工具沒看到」的四個通路。⚠ 拿掉任何一個，對應的退化就變成靜默的。
            w.WriteNumber("libraryKeysNotChecked", r.LibraryKeysNotChecked);
            w.WriteNumber("variantDictionaryGroups", r.VariantDictionaryGroups);
            w.WriteNumber("frameworkProvided", r.FrameworkProvided);
            // 框架鍵清單的來源版本。⚠ 它會過期而且不會有任何東西變紅 ——
            //    放進報告讓使用者看得到它多舊（重產方式見 RELEASING.md）。
            w.WriteString("winUiKeySource", FrameworkKeys.WinUiKeySource);
            w.WriteNumber("winUiKeyCount", FrameworkKeys.Count);
            w.WriteBoolean("wpfFluentThemeInUse", r.WpfFluentThemeInUse);
            w.WriteString("wpfFluentKeySource", FrameworkKeys.WpfFluentKeySource);
            w.WriteNumber("wpfFluentKeyCount", FrameworkKeys.WpfFluentCount);
            w.WriteNumber("runtimeLoadedDictionaries", r.RuntimeLoadedDictionaries);
            w.WriteNumber("implicitThemeDictionaries", r.ImplicitThemeDictionaries);
            w.WriteNumber("runtimeSelectedFamilyFiles", r.RuntimeSelectedFamilyFiles);
            w.WriteNumber("libraryUnresolvedReferences", r.LibraryUnresolvedReferences);
            w.WriteNumber("unusedDefinitions", r.UnusedDefinitions);
            w.WriteNumber("crossProjectReferences", r.CrossProjectReferences);
            w.WriteNumber("testFilesExcluded", r.TestFilesExcluded);

            w.WriteStartArray("sides");
            foreach (var s in r.Sides) w.WriteStringValue(Finding.SideSlug(s));
            w.WriteEndArray();

            w.WriteStartArray("externalSources");
            foreach (var s in r.ExternalSources) w.WriteStringValue(s);
            w.WriteEndArray();
            w.WriteStartArray("knownThemeSources");
            foreach (var s in r.KnownThemeSources) w.WriteStringValue(s);
            w.WriteEndArray();
            w.WriteStartArray("themePacksInUse");
            foreach (var s in r.ThemePacksInUse.Order(StringComparer.Ordinal)) w.WriteStringValue(s);
            w.WriteEndArray();

            w.WriteStartObject("counts");
            foreach (FindingKind k in Enum.GetValues<FindingKind>())
                w.WriteNumber(JsonName(k), r.Count(k));
            w.WriteEndObject();

            w.WriteStartObject("severities");
            w.WriteNumber("fail", r.CountSeverity(Severity.Fail));
            w.WriteNumber("warn", r.CountSeverity(Severity.Warn));
            w.WriteNumber("info", r.CountSeverity(Severity.Info));
            w.WriteEndObject();

            w.WriteEndObject();   // summary

            w.WriteStartArray("findings");
            foreach (var f in r.Findings)
            {
                w.WriteStartObject();
                w.WriteString("kind", Finding.KindSlug(f.Kind));
                w.WriteString("severity", Finding.SeveritySlug(f.Severity));
                w.WriteString("key", f.Key);
                w.WriteString("file", f.Location.File);
                w.WriteNumber("line", f.Location.Line);
                w.WriteString("side", Finding.SideSlug(f.Side));
                w.WriteString("message", f.Message);
                if (f.Related is { } rel)
                {
                    w.WriteStartObject("related");
                    w.WriteString("file", rel.File);
                    w.WriteNumber("line", rel.Line);
                    w.WriteEndObject();
                }
                if (f.ExternalSource is { } ext) w.WriteString("externalSource", ext);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            // 診斷區：工具沒看到的東西。⚠ 不要拿掉 —— 它是「unused 可不可信」的證據。
            w.WriteStartArray("parseErrorDetails");
            foreach (var e in r.ParseErrors)
            {
                w.WriteStartObject();
                w.WriteString("file", e.File);
                w.WriteString("message", e.Message);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteStartArray("invalidIgnoreDetails");
            foreach (var l in r.InvalidIgnores)
            {
                w.WriteStartObject();
                w.WriteString("file", l.File);
                w.WriteNumber("line", l.Line);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteStartArray("dynamicKeySiteDetails");
            foreach (var d in r.DynamicKeySites)
            {
                w.WriteStartObject();
                w.WriteString("file", d.Location.File);
                w.WriteNumber("line", d.Location.Line);
                w.WriteString("expression", d.Expression);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>counts 區塊的欄位名（camelCase，對應 kind 的 slug）。</summary>
    private static string JsonName(FindingKind k) => k switch
    {
        FindingKind.DanglingStatic => "danglingStatic",
        FindingKind.DanglingDynamic => "danglingDynamic",
        FindingKind.DuplicateKey => "duplicateKey",
        FindingKind.OutOfScope => "outOfScope",
        FindingKind.Shadowed => "shadowed",
        FindingKind.ShadowedIdentical => "shadowedIdentical",
        FindingKind.Unused => "unused",
        FindingKind.OrphanDictionary => "orphanDictionary",
        FindingKind.External => "external",
        _ => k.ToString(),
    };

    // ── console ────────────────────────────────────────────────────────────

    public static void WriteConsole(TextWriter o, AnalysisResult r, bool showInfo, Lang? lang = null)
    {
        // 預設英文：既有的呼叫端（含把輸出釘在 ASCII 的那條契約測試）一個字都不必改。
        var L = lang ?? Lang.En;
        // note／warning／tip 一律經過它 —— 翻不到就照英文印，而漏翻由 ChineseTests 擋。
        void Say(string line) => o.WriteLine(L.Note(line));
        var shown = r.Findings.Where(f => showInfo || f.Severity != Severity.Info).ToList();

        foreach (var group in shown.GroupBy(f => f.Location.File).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            o.WriteLine(LineStart(group.Key));
            foreach (var f in group.OrderBy(f => f.Location.Line))
            {
                var side = f.Side == ThemeSide.Neutral ? "" : $" [{Finding.SideSlug(f.Side)}]";
                o.WriteLine($"  {f.Location.Line,5}  {Finding.SeveritySlug(f.Severity),-4} {Finding.KindSlug(f.Kind),-18} {OneLine(L.Message(f.Message))}{side}");
            }
            o.WriteLine();
        }

        Say($"{r.XamlFiles} XAML file(s), {r.Dictionaries} dictionar(ies), " +
            $"{r.KeysDefined} key(s), {r.References} reference(s)");
        Say($"merged dictionaries resolved: {r.MergeEdgesResolved}/{r.MergeEdges} ({r.Coverage:F1}%)");

        var parts = new List<string>();
        foreach (FindingKind k in Enum.GetValues<FindingKind>())
        {
            var n = r.Count(k);
            if (n > 0) parts.Add($"{Finding.KindSlug(k)} {n}");
        }
        o.WriteLine(parts.Count > 0 ? string.Join(", ", parts) : L.Note("no findings"));

        // 退化要用喊的
        if (r.LibraryKeysNotChecked > 0)
            Say($"note: {r.LibraryKeysNotChecked} key(s) in library projects were not checked for usage -- " +
                        $"a library's keys are its public API and are referenced by its consumers");
        if (r.UnusedDefinitions > r.Count(FindingKind.Unused))
            Say($"note: the {r.Count(FindingKind.Unused)} unused finding(s) cover {r.UnusedDefinitions} " +
                        $"definition(s) -- a key name defined in several dictionaries is reported once");
        if (r.LibraryUnresolvedReferences > 0)
            Say($"note: {r.LibraryUnresolvedReferences} reference(s) in library projects resolve to nothing " +
                        $"in their own project; a consumer may supply them, so they are not gated");
        if (r.RuntimeSelectedFamilyFiles > 0)
            Say($"note: {r.RuntimeSelectedFamilyFiles} unmerged dictionar(ies) look like a runtime-selected " +
                        $"family (same directory, near-identical key sets) and were not reported as orphans");
        if (r.VariantDictionaryGroups > 0)
            Say($"note: {r.VariantDictionaryGroups} dictionary pair(s) look like locale/theme variants " +
                        $"(near-identical key sets) and were not reported as shadowing");
        if (r.FrameworkProvided > 0)
            Say($"note: {r.FrameworkProvided} reference(s) resolve to keys the UI framework or a bundled theme list provides");
        if (r.Config.DialectMixed)
            Say("note: this tree contains both WPF and WinUI projects, whose merge order is opposite; " +
                        "each dictionary was resolved with its own project's rules");
        if (r.CrossProjectReferences > 0)
            Say($"note: {r.CrossProjectReferences} reference(s) point at keys defined in another project " +
                        $"in this tree -- their scope was not checked");
        if (r.TestFilesExcluded > 0)
            Say($"note: {r.TestFilesExcluded} XAML file(s) under test paths were skipped " +
                        $"(set includeTests in the config to scan them)");
        if (r.KnownThemeSources.Count > 0)
            Say($"note: {r.KnownThemeSources.Count} merged theme(s) are read from bundled key lists ({string.Join(", ", r.ThemePacksInUse.Order(StringComparer.Ordinal).DefaultIfEmpty("winui"))}) " +
                        $"-- counted as resolved; keys not on a list are still external");
        if (r.ExternalSources.Count > 0)
            Say($"note: {r.ExternalSources.Count} merged dictionar(ies) could not be read -- " +
                        $"'unused' results are incomplete for keys they may define");
        if (r.DynamicKeySites.Count > 0)
            Say($"note: {r.DynamicKeySites.Count} runtime-composed resource lookup(s) in C# -- " +
                        $"keys they reach cannot be seen statically (see 'usedAtRuntime' in the config)");
        if (r.FrameworkKeyOverrides > 0)
            Say($"note: {r.FrameworkKeyOverrides} key(s) redefine a key the framework itself reads (lightweight styling) " +
                        $"-- not reported as unused");
        if (r.UnusedOnlyViaUnused > 0)
            Say($"note: {r.UnusedOnlyViaUnused} of the unused key(s) are referenced only from inside other unused resources");
        if (r.NearMissHintsSkipped > 0)
            Say($"note: {r.NearMissHintsSkipped} dangling or unused key(s) got no 'did you mean' suggestion -- " +
                        $"this tree has too many of them to compare every name (the findings themselves are complete)");
        if (r.KeysMatchingComposedLookups > 0)
            Say($"note: {r.KeysMatchingComposedLookups} key(s) were counted as used because they match a key " +
                        $"that C# composes at runtime (for example $\"Icon{{name}}\")");
        if (r.KeysNamedNearDynamicLookups > 0)
            Say($"note: {r.KeysNamedNearDynamicLookups} key(s) were counted as used because their name appears " +
                        $"as a string in a C# file that looks resources up by variable");
        if (r.KeysNamedInCode > 0)
            Say($"note: {r.KeysNamedInCode} more key(s) were counted as used because their name appears as a string " +
                        $"elsewhere in the same project's C# (for example passed to a helper method)");
        if (r.DynamicKeysNamedInCode > 0)
            Say($"note: {r.DynamicKeysNamedInCode} DynamicResource reference(s) name a key no XAML defines but C# names " +
                        $"as a string (a key added to resources at runtime) -- not reported as dangling");
        if (r.LibraryKeyOverrides > 0)
            Say($"note: {r.LibraryKeyOverrides} key(s) belong to a library and are redefined to restyle it " +
                        $"-- not reported as shadowed or unused");
        if (r.KeysMatchingComposedWrites > 0)
            Say($"note: {r.KeysMatchingComposedWrites} reference(s) start with a prefix that C# composes keys from when it writes " +
                        $"resources (Resources[\"Language_\" + key] = ...) -- not reported as dangling");
        if (r.KeysAddedInCode > 0)
            Say($"note: {r.KeysAddedInCode} reference(s) name a key that C# adds to resources (Resources.Add) -- not reported as dangling");
        if (r.KeysResolvedThroughHosts > 0)
            Say($"note: {r.KeysResolvedThroughHosts} DynamicResource reference(s) in a UserControl resolve in every place " +
                        $"the control is put in XAML -- not reported as out-of-scope");
        if (r.ConditionalAlternatives > 0)
            Say($"note: {r.ConditionalAlternatives} key(s) are defined twice under complementary conditional-XAML namespaces " +
                        $"(IsApiContractPresent / NotPresent) -- only one exists at runtime, not reported as duplicates");
        if (r.InlineDictionaryKeys > 0)
            Say($"note: {r.InlineDictionaryKeys} key(s) sit in a ResourceDictionary outside any Resources (a chart palette) -- read by that control, not reported as unused");
        if (r.PlacedTeachingTips > 0)
            Say($"note: {r.PlacedTeachingTips} TeachingTip(s) placed in Resources open through their own IsOpen -- not reported as unused");
        if (r.DictionariesCreatedInCode > 0)
            Say($"note: {r.DictionariesCreatedInCode} x:Class dictionar(ies) are created in C# (new X()) -- not reported as orphans; " +
                        $"where they are merged is not known, so their keys are not added to any scope");
        if (r.KeysUsedAsFields > 0)
            Say($"note: {r.KeysUsedAsFields} x:Name'd resource(s) are used as fields in their code-behind -- not reported as unused");
        if (r.LayeredOverrides > 0)
            Say($"note: {r.LayeredOverrides} definition(s) are overridden only by a layered theme or an optional keyed " +
                        $"dictionary and win where that is not applied -- not reported as shadowed");
        if (r.ShadowedButResolvedByStatic > 0)
            Say($"note: {r.ShadowedButResolvedByStatic} definition(s) are overridden by merge order but a StaticResource in their own " +
                        $"dictionary resolves to them at load time -- not reported as shadowed");
        if (r.StartupResources > 0)
            Say($"note: {r.StartupResources} App.xaml resource(s) exist to be created at startup (a Caliburn.Micro " +
                        $"bootstrapper) -- not reported as unused");
        if (r.KeysFromControlResources > 0)
            Say($"note: {r.KeysFromControlResources} reference(s) on a custom control resolve in that control's own " +
                        $"resources -- not reported as out-of-scope");
        if (r.KeyedDictionaries > 0)
            Say($"note: {r.KeyedDictionaries} keyed ResourceDictionar(ies) inside a dictionary were treated as " +
                        $"alternatives the app picks at runtime -- their keys count as defined");
        if (r.ParseErrors.Count > 0)
            Say($"note: {r.ParseErrors.Count} file(s) failed to parse and were skipped");
        if (r.InvalidIgnores.Count > 0)
            Say($"warning: {r.InvalidIgnores.Count} ignore comment(s) have no reason, or a commented-out element " +
                        $"or text after them, and were ignored themselves -- write '<!-- xamlkeys-ignore: why -->' right before " +
                        $"the element (see summary.invalidIgnoreDetails)");
        if (r.Suppressed - r.BaselineSuppressed > 0)
            Say($"note: {r.Suppressed - r.BaselineSuppressed} finding(s) suppressed by ignore comments or config");
        if (r.BaselineSuppressed > 0)
            Say($"note: {r.BaselineSuppressed} known finding(s) hidden by the baseline");

        // 第一次在舊專案上跑一定是一片紅。不講這句的話,使用者看到的是一面牆,
        // 而解法（baseline）寫在 README 裡 —— 他還沒讀到那裡就已經把工具關掉了。
        if (r.Findings.Count >= 50)
            Say($"tip: {r.Findings.Count} findings is a lot for a first run. " +
                        $"Record them once with --write-baseline <path>, then use --baseline <path> " +
                        $"so that only new findings fail.");
    }

    // ── MSBuild 診斷格式（給 Visual Studio 的錯誤清單） ─────────────────────

    /// <summary>MSBuild 診斷：結果不可信（exit 3）時加在最後的那一行。不是 finding 的種類，
    /// 所以刻意不在 <c>XK00xx</c>（SARIF 規則 ID 的凍結範圍）裡，以後加新種類也撞不到。
    /// 另外三支是 XC0003／XF0003／XA0003，這支的 XK0003 早就是 dangling-dynamic。</summary>
    public const string UntrustworthyDiagnosticId = "XK0100";

    /// <summary>
    /// MSBuild 診斷（<c>--msbuild</c>）。四件套同一個形狀（2026-12-24 稽核之後）：
    /// <list type="bullet">
    /// <item>每一筆是 error 還是 warning <b>跟著 gate 走</b>（<c>--fail-on</c>），不是跟著嚴重度 ——
    ///   以前 warn 級的永遠是 warning，<c>--fail-on warn</c> 擋下的那幾筆在 VS 的錯誤清單裡卻是黃的。</item>
    /// <item>寫 baseline 的那一次不擋（exit 0），所以沒有 error。</item>
    /// <item>exit 3 時最後多一行 <see cref="UntrustworthyDiagnosticId"/>：不然建置在「工具其實沒看到」時，
    ///   錯誤清單是乾淨的。所以這要在判定之後才印。</item>
    /// </list>
    /// </summary>
    public static void WriteMsBuild(TextWriter o, AnalysisResult r, int exitCode, bool writingBaseline = false)
    {
        var gate = r.Config.FailOn;
        foreach (var f in r.Findings)
        {
            if (f.Severity == Severity.Info) continue;
            var level = !writingBaseline && f.Severity >= gate ? "error" : "warning";
            o.WriteLine($"{LineStart(f.Location.File)}({f.Location.Line}): {level} {RuleId(f.Kind)}: {OneLine(f.Message)}");
        }

        if (exitCode == 3)
            o.WriteLine($"XamlKeys : error {UntrustworthyDiagnosticId}: the result is not trustworthy (exit 3) -- see the reason on stderr");
    }

    // ── 文字輸出的消毒 ─────────────────────────────────────────────────────

    /// <summary>
    /// 把掃描到的文字（鍵名、檔名、訊息）壓成「一定只佔一行、而且不是 CI 指令」的樣子。
    ///
    /// ⚠ 這個工具會在 CI 上掃**別人送來的 PR**。XAML 的屬性值可以用 `&amp;#10;` 塞進真的換行，
    ///   於是一個鍵名就能在 log 裡自己開一行 —— 實測可以偽造 MSBuild 診斷、
    ///   可以讓 GitHub Actions 執行 `::error::`／`::add-mask::`，
    ///   在 Azure Pipelines 上 `##vso[task.setvariable ...]` 甚至能改後續步驟的變數。
    ///   JSON 與 SARIF 由序列化器轉義、HTML 由 HtmlEncode 處理；只有純文字輸出要自己來。
    /// </summary>
    public static string OneLine(string s)
    {
        var clean = true;
        foreach (var c in s)
            if (char.IsControl(c) || c is '\u2028' or '\u2029') { clean = false; break; }

        if (clean && !s.Contains("##", StringComparison.Ordinal)) return s;

        var sb = new StringBuilder(s.Length + 8);
        foreach (var c in s)
        {
            switch (c)
            {
                case '\n': sb.Append(@"\n"); break;
                case '\r': sb.Append(@"\r"); break;
                case '\t': sb.Append(@"\t"); break;
                default:
                    if (char.IsControl(c) || c is '\u2028' or '\u2029')
                        sb.Append(@"\u").Append(((int)c).ToString("X4"));
                    else
                        sb.Append(c);
                    break;
            }
        }

        // Azure Pipelines（`##vso[`）與 GitHub Actions 舊格式（`##[`）在一行的**任何位置**都會被當成指令
        return sb.Replace("##vso[", @"#\u0023vso[").Replace("##[", @"#\u0023[").ToString();
    }

    /// <summary>
    /// 放在一行開頭的檔名。GitHub Actions 把以 `::` 開頭的行當成指令，
    /// 而 Linux 上的資料夾可以就叫 `::error::...` —— 補一個 `./` 就不再是行首。
    /// </summary>
    public static string LineStart(string path)
    {
        var p = OneLine(path);
        return p.TrimStart().StartsWith("::", StringComparison.Ordinal) ? "./" + p : p;
    }

    /// <summary>⚠ 規則 ID 是凍結面：發出去之後不能改號，使用者會用它做抑制。</summary>
    public static string RuleId(FindingKind k) => k switch
    {
        FindingKind.DanglingStatic => "XK0001",
        FindingKind.DuplicateKey => "XK0002",
        FindingKind.DanglingDynamic => "XK0003",
        FindingKind.OutOfScope => "XK0004",
        FindingKind.Shadowed => "XK0005",
        FindingKind.ShadowedIdentical => "XK0009",
        FindingKind.Unused => "XK0006",
        FindingKind.OrphanDictionary => "XK0007",
        FindingKind.External => "XK0008",
        _ => "XK0000",
    };
}
