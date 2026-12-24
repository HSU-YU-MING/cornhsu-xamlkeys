using System.Reflection;
using XamlKeys.Core;

namespace XamlKeys.Tests;

/// <summary>
/// 繁體中文輸出（`--lang zh-Hant`）。
///
/// **這裡真正要守的只有一條：漏翻不能靠人看出來。**
/// 所以不是挑幾句來比對，而是把每一個計數器都設成非零跑一次輸出 —— 那會讓
/// `Report.WriteConsole` 把它那 35 條 note 全部印出來 —— 再逐行要求翻得到。
/// 加一條新的 note 而忘了翻，這條測試就紅。
///
/// ⚠ **JSON、SARIF、MSBuild 不翻，而且要留在 ASCII**：那是給程式讀的，`--lang` 不能動它們。
/// `The_machine_readable_outputs_stay_ascii_in_chinese` 守這條（`OutputContractTests` 守的是英文那一半）。
/// </summary>
public class ChineseTests
{
    /// <summary>每一個 `int` 計數器都設成非零，而且集合類也放一筆 —— 所有「只在非零時才印」的句子都會出現。</summary>
    private static AnalysisResult Everything()
    {
        var r = Analyzer.Run(TestPaths.Demo, new Config { DialectMixed = true });

        var set = 0;
        foreach (var p in typeof(AnalysisResult).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (p.PropertyType != typeof(int) || !p.CanWrite) continue;
            p.SetValue(r, 7);
            set++;
        }
        Assert.True(set > 25, $"only {set} counters were settable -- did AnalysisResult change shape?");

        // 集合類的那幾條（條件是 .Count > 0），各放一筆
        if (r.ExternalSources.Count == 0) r.ExternalSources.Add("pack://application:,,,/X;component/T.xaml");
        if (r.KnownThemeSources.Count == 0) r.KnownThemeSources.Add("winui");
        if (r.ParseErrors.Count == 0) r.ParseErrors.Add(new ParseError("A.xaml", "unexpected end of file"));
        if (r.InvalidIgnores.Count == 0) r.InvalidIgnores.Add(new SourceLocation("A.xaml", 3));
        return r;
    }

    private static List<string> Console(Lang lang)
    {
        var o = new StringWriter();
        Report.WriteConsole(o, Everything(), showInfo: true, lang);
        return o.ToString().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
    }

    /// <summary>
    /// 規則目錄（`--rules`）逐行都要翻到。
    ///
    /// 做法是**比對兩種語言的輸出**，而不是挑幾句來看：兩邊一模一樣的那些行，
    /// 必須全部是代號那一列（`XK0001  dangling-static  fail`）—— 那一列刻意不翻，
    /// 因為代號、slug 與判定是識別字，而且中文是雙寬字、翻了欄就歪了。
    ///
    /// ⚠ 這個形狀是刻意選的：加一段英文而忘了中文，那一段在兩邊會**一模一樣**，於是這條紅。
    /// 寫成「挑幾句英文確認不見了」的話，新加的那一段永遠不在那張清單上。
    /// ⚠ 也不要改成「行數要一樣」：兩種語言各自折行，行數本來就可以不同。
    /// </summary>
    [Fact]
    public void The_rule_catalogue_is_translated_line_by_line()
    {
        var ids = Enum.GetValues<FindingKind>().Select(Report.RuleId).ToArray();

        static List<string> Catalogue(Lang lang)
        {
            var o = new StringWriter();
            Rules.Print(o, new Config(), lang);
            return o.ToString().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).ToList();
        }

        var english = Catalogue(Lang.En);
        var chinese = Catalogue(Lang.ZhHant);
        Assert.True(english.Count > 40, $"目錄只有 {english.Count} 行 -- 接線是不是變了？");

        var shared = english.Intersect(chinese, StringComparer.Ordinal).ToList();
        Assert.Equal(ids.Length, shared.Count);
        foreach (var line in shared)
            Assert.True(ids.Any(id => line.Contains(id, StringComparison.Ordinal)),
                $"這一行兩種語言一模一樣，而它不是代號那一列 —— 中文漏了：{line}");

        // 識別字在中文那一份照舊是它們本來的樣子
        foreach (var id in ids) Assert.Contains(id, string.Join("\n", chinese), StringComparison.Ordinal);
        Assert.Contains("dangling-static", string.Join("\n", chinese), StringComparison.Ordinal);
        Assert.Contains("--min-coverage", string.Join("\n", chinese), StringComparison.Ordinal);
        Assert.Contains("WinUI/UWP", string.Join("\n", chinese), StringComparison.Ordinal);
    }

    [Fact]
    public void Every_note_the_console_can_print_has_chinese()
    {
        // ⚠ 這一條是整個翻譯能不能維護的關鍵。少了它，加一條 note 而忘了翻，
        //   只有讀中文的使用者會發現，而他們不會回報 —— 他們會以為那一行本來就是英文。
        //
        // 做法：拿**英文**那一份的每一行去問翻譯表。翻完的句子看不出「它翻到了沒有」，
        // 英文原句問得出來。
        var english = Console(Lang.En);
        var notes = english.Where(l => l.StartsWith("note:", StringComparison.Ordinal)
                                    || l.StartsWith("warning:", StringComparison.Ordinal)
                                    || l.StartsWith("tip:", StringComparison.Ordinal)).ToList();
        Assert.True(notes.Count >= 30,
            $"only {notes.Count} note lines were printed -- the fixture is not exercising them any more");

        var missing = notes.Where(n => !Zh.TryNote(n, out _)).ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void Every_message_the_analyzer_writes_has_chinese()
    {
        // 訊息是 `Analyzer` 組的，所以來源是「真的跑一遍」：示範專案 + 測試用的案例目錄。
        var roots = new List<string> { TestPaths.Demo };
        var samples = Path.Combine(TestPaths.RepoRoot, "samples");
        if (Directory.Exists(samples))
            roots.AddRange(Directory.GetDirectories(samples).Where(d => !d.EndsWith("shared-screens", StringComparison.Ordinal)));

        var messages = roots.SelectMany(root => Analyzer.Run(root, new Config()).Findings)
                            .Select(f => f.Message).Distinct().ToList();
        Assert.True(messages.Count >= 8, $"only {messages.Count} distinct messages -- the fixtures are not exercising the rules");

        var missing = messages.Where(m => !Zh.TryMessage(m, out _)).ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void The_chinese_console_has_no_english_sentences_left()
    {
        // 逐行翻得到還不夠：一句翻一半（片段式比對的風險）也要抓得到。
        // 判定代號（dangling-static 那些）、路徑、鍵名刻意留著，所以查的是**英文句子的詞**。
        var text = string.Join("\n", Console(Lang.ZhHant));
        foreach (var word in (string[])["could not", "key(s)", "reference(s)", "not reported", "counted as used",
                                        "is defined", "is not defined", "finding(s)", "resolved", "cannot be trusted"])
            Assert.DoesNotContain(word, text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_chinese_markdown_and_html_have_no_english_sentences_left()
    {
        var r = Everything();
        var md = ReportMarkdown.ToMarkdown(r, "0.0.0-test", 1, Lang.ZhHant);
        var html = ReportHtml.ToHtml(r, "0.0.0-test", Lang.ZhHant);

        foreach (var text in (string[])[md, html])
            foreach (var word in (string[])["could not", "counted as used", "not reported", "Result is not",
                                            "What this run", "No findings", "treated as", "were skipped"])
                Assert.DoesNotContain(word, text, StringComparison.Ordinal);

        Assert.Contains("這一次沒看到的東西", md, StringComparison.Ordinal);
        Assert.Contains("這一次沒看到的東西", html, StringComparison.Ordinal);
    }

    [Fact]
    public void The_machine_readable_outputs_stay_ascii_in_chinese()
    {
        // ⚠ `--lang` 只動主控台、Markdown、HTML。JSON 與 SARIF 進 CI、MSBuild 進 Visual Studio 的錯誤清單 ——
        //   那些跟著設定變的話，消費端得先知道使用者挑了哪個語言才讀得懂。
        var r = Everything();
        var msbuild = new StringWriter();
        Report.WriteMsBuild(msbuild, r, exitCode: 3);   // 3：連「不可信」那一行一起過檢查

        foreach (var (what, text) in ((string, string)[])
                 [("json", Report.ToJson(r, "0.0.0-test", 0)),
                  ("sarif", ReportSarif.ToSarif(r, "0.0.0-test")),
                  ("msbuild", msbuild.ToString())])
            foreach (var c in text)
                Assert.True(c < 128, $"{what} has a non-ASCII character U+{(int)c:X4}");
    }

    [Fact]
    public void A_language_this_version_does_not_have_is_a_usage_error()
    {
        // 認不得就退回英文的話，使用者會以為翻譯沒做（而不是語言代號打錯）。
        Assert.Null(Lang.ById("de"));
        Assert.Null(Lang.ById("zh-hant"));   // 大小寫刻意嚴格：id 是介面，不是搜尋字串
        Assert.Null(Lang.ById("zh-TW"));
        Assert.Same(Lang.En, Lang.ById("en"));
        Assert.Same(Lang.ZhHant, Lang.ById("zh-Hant"));
    }

    [Fact]
    public void An_unknown_message_stays_as_it_is()
    {
        // 翻不到就照英文印，不要交出一句半中半英的話，也不要丟例外。
        const string odd = "'K' did something this version of the tool never writes";
        Assert.False(Zh.TryMessage(odd, out _));
        Assert.Equal(odd, Zh.Message(odd));
        Assert.False(Zh.TryNote("note: something new", out _));
        Assert.Equal("note: something new", Zh.Note("note: something new"));
    }

    [Fact]
    public void The_english_output_is_byte_for_byte_what_it_was()
    {
        // `--lang` 的預設值是英文，而預設路徑**一個位元都不該變** ——
        // 不然 README 的示範輸出與 baseline 會無聲走鐘。
        var r = Analyzer.Run(TestPaths.Demo, new Config());
        var withDefault = new StringWriter();
        var withEnglish = new StringWriter();
        Report.WriteConsole(withDefault, r, showInfo: true);
        Report.WriteConsole(withEnglish, r, showInfo: true, Lang.En);
        Assert.Equal(withDefault.ToString(), withEnglish.ToString());
        Assert.Equal(ReportMarkdown.ToMarkdown(r, "t", 1), ReportMarkdown.ToMarkdown(r, "t", 1, Lang.En));
        Assert.Equal(ReportHtml.ToHtml(r, "t"), ReportHtml.ToHtml(r, "t", Lang.En));
    }
    // ── 畫面查找紀錄的入口（`--screen`，`Recorded.cs`）────────────────────────

    /// <summary>
    /// 那個入口印出來的每一行散文都要翻得到。
    ///
    /// ⚠ **這一條看的是原始碼，不是跑出來的輸出，而那是必要的**：它的句子大半只在某個分支才印
    /// （同名鍵有多個候選、鍵名是執行期組出來的、兩邊打架、三種 exit 3），拿示範資料跑一次只印得出
    /// 其中九句。`CliContractTests.The_screen_entry_prints_chinese_line_by_line` 證明接線真的通了，
    /// 這一條負責「一句都不漏」。
    ///
    /// ⚠ **用法／輸入錯誤（exit 2）刻意留英文**，跟 JSON／SARIF／MSBuild 同一條規矩（見 `Lang`）。
    /// 它們本來就不走 `Say`／`lang.Note`，所以自然不在這條測試的範圍裡 —— 而 B 段會逼新增的輸出
    /// 二選一：要嘛走 `Say`（翻譯），要嘛明寫進 `IdentifiersOnly`（看得見的決定）。
    ///
    /// 抽取器是從 XamlContrast 的 `ChineseTests` 搬來的（三元運算子的兩支、`+` 串起來的多段字面值、
    /// 插值洞裡自己的引號 —— 那幾個邊界是在那邊踩出來的）。兩個 repo 之間沒有共用的測試組件，
    /// 所以是抄一份，不是漏抽。
    /// </summary>
    [Fact]
    public void Every_line_the_screen_entry_prints_has_chinese()
    {
        var source = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "src", "XamlKeys.Cli", "Recorded.cs"));
        Assert.DoesNotContain("\"\"\"", source, StringComparison.Ordinal);   // 抽取器不處理 raw string

        // A：每一句走翻譯的都要翻得到
        var missing = new List<string>();
        foreach (var call in Calls(source, "Say(").Concat(Calls(source, "lang.Note(")))
            foreach (var template in Templates(call))
                if (!Zh.TryNote(template, out _))
                    missing.Add(template);
        Assert.True(missing.Count == 0, "no Chinese for:\n  " + string.Join("\n  ", missing));
        Assert.True(missing.Count == 0 && CountTemplates(source) >= 13,
            $"only {CountTemplates(source)} translated lines were found -- did Recorded.cs stop using Say()?");

        // B：刻意不翻的就這幾行，而且整行都是識別字與位置 —— 一個字的散文都沒有。
        //    新增一行 `o.WriteLine` 這條就紅：那正是要逼出來的決定。
        // ⚠ 候選位置那一行列**兩次**：違規與打架各印一次，而且兩段刻意是同一個寫法
        //   （同一件事長得一樣）。寫成集合去重的話，其中一段被改掉這條也不會紅。
        string[] identifiersOnly =
        [
            "      - @:@ (@)",                      // 候選的引用位置（違規那一段）
            "      - @:@ (@)",                      // 候選的引用位置（打架那一段）
            "      @:@ (@)",                        // 唯一那個引用位置
            "  ?? lookup-disagrees @  [@]  @",      // 判定代號 + 主題 + 控制項 id
            "    @  @",                             // gap 的代號與計數
            "    info @  [@]",                      // 逐筆的 gap
        ];
        var printed = new List<string>();
        foreach (var call in Calls(source, "o.WriteLine("))
            if (Literals(call) is { Count: > 0 } parts) printed.Add(string.Concat(parts));
        Assert.Equal(identifiersOnly.Order(StringComparer.Ordinal).ToList(),
                     printed.Order(StringComparer.Ordinal).ToList());
    }

    private static int CountTemplates(string source) =>
        Calls(source, "Say(").Concat(Calls(source, "lang.Note(")).SelectMany(Templates).Count();

    /// <summary>原始碼裡每一次 <paramref name="name"/> 呼叫的引數原文（到配對的 `)` 為止）。</summary>
    private static IEnumerable<string> Calls(string source, string name)
    {
        for (var at = source.IndexOf(name, StringComparison.Ordinal); at >= 0;
             at = source.IndexOf(name, at + 1, StringComparison.Ordinal))
        {
            var i = at + name.Length;
            var start = i;
            var depth = 1;
            var inString = false;
            var escape = false;
            for (; i < source.Length; i++)
            {
                var c = source[i];
                if (escape) { escape = false; continue; }
                if (c == '\\' && inString) { escape = true; continue; }
                if (c == '"') { inString = !inString; continue; }
                if (inString) continue;
                if (c == '(') depth++;
                else if (c == ')' && --depth == 0) break;
            }
            if (i < source.Length) yield return source[start..i];
        }
    }

    /// <summary>
    /// 一次呼叫裡要查的英文句子。一次呼叫可能有好幾句（三元運算子的兩支），而一句也可能被 `+`
    /// 拆成好幾段字面值，所以「從頭貪婪取最長能翻的一段」把它們切開。
    /// ⚠ 不要改成「每一段各自是一句」：拆開之後每一段都短，短句很容易誤中別的條目。
    /// </summary>
    private static IEnumerable<string> Templates(string argument)
    {
        var parts = Literals(argument);
        for (var i = 0; i < parts.Count;)
        {
            var taken = 0;
            for (var n = parts.Count - i; n >= 1; n--)
            {
                var candidate = string.Concat(parts.GetRange(i, n));
                if (!Zh.TryNote(candidate, out _)) continue;
                yield return candidate;
                taken = n;
                break;
            }
            if (taken > 0) { i += taken; continue; }
            // ⚠ 不可能是句子的就跳過，不要報成漏翻：**沒有空白**的是識別字或路徑，
            //   字母少於三個的是分隔符號（`", "`）。英文句子一定有空白，所以不會放過真的漏翻。
            if (!parts[i].Contains(' ') || parts[i].Count(char.IsLetter) < 3) { i++; continue; }
            yield return string.Concat(parts.GetRange(i, parts.Count - i));
            yield break;
        }
    }

    /// <summary>
    /// 引數裡的每一段字串字面值，`{…}` 的洞換成表裡用的 `@`。
    /// 巢狀的 `{…}` 裡面可能有自己的字串字面值（`{string.Join(", ", …)}`），所以照大括號深度跳過。
    /// </summary>
    private static List<string> Literals(string argument)
    {
        var parts = new List<string>();
        var sb = new System.Text.StringBuilder();
        var inString = false;
        var braces = 0;
        for (var i = 0; i < argument.Length; i++)
        {
            var c = argument[i];
            if (!inString)
            {
                if (c == '"') { inString = true; braces = 0; }
                continue;
            }
            if (c == '\\' && i + 1 < argument.Length)
            {
                sb.Append(argument[i + 1] switch { 'n' => '\n', var other => other });
                i++;
                continue;
            }
            if (c == '"' && braces == 0)
            {
                inString = false;
                if (sb.Length > 0) { parts.Add(sb.ToString()); sb.Clear(); }
                continue;
            }
            if (c == '{')
            {
                if (i + 1 < argument.Length && argument[i + 1] == '{') { sb.Append('{'); i++; continue; }
                if (braces == 0) sb.Append('@');
                braces++;
                continue;
            }
            if (c == '}')
            {
                if (braces == 0 && i + 1 < argument.Length && argument[i + 1] == '}') { sb.Append('}'); i++; continue; }
                if (braces > 0) braces--;
                continue;
            }
            if (braces == 0) sb.Append(c);
        }
        return parts;
    }
}
