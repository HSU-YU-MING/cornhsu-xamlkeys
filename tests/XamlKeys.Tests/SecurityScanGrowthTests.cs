using System.Text;
using XamlKeys.Core;

namespace XamlKeys.Tests;

/// <summary>
/// 2026-12-25 資安掃描（CLAUDE-SECURITY-20261224-075550）抓到的平方／指數成長：被掃的 PR 只要寫得夠大，
/// CI 那一關就卡到逾時。每一條都量「輸入大 4 倍，工作大幾次方」，門檻擺在量到的值與 2 之間。
/// </summary>
/// <remarks>
/// 量到的值（本機 Windows、Release 以外的 Debug 測試組建、GROWTH_LOG）寫在每一條旁邊。
/// 修正前的版本在同樣的輸入上是 2 次方（或更糟）—— 那幾條在報告裡有寫怎麼量的。
/// </remarks>
public class SecurityScanGrowthTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("xamlkeys-growth");
    public void Dispose() => _dir.Delete(true);

    private const string Ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                              "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";

    private const string WinExe = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup></Project>";

    /// <summary>每個大小一個乾淨的資料夾（同一條測試裡小的、大的輪流跑）。</summary>
    private string Fresh(int n)
    {
        var d = Path.Combine(_dir.FullName, $"n{n}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(d);
        return d;
    }

    private static void Put(string dir, string rel, string content)
    {
        var path = Path.Combine(dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string Repeat(int n, Func<int, string> line)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < n; i++) sb.Append(line(i)).Append('\n');
        return sb.ToString();
    }

    /// <summary>一個 .cs 檔交給 CSharpScanner；回「要被計時的那一下」。</summary>
    private Action ScanCs(int n, string code, Action<CSharpScanner>? setup = null)
    {
        var d = Fresh(n);
        var file = Path.Combine(d, "T.cs");
        File.WriteAllText(file, code);
        return () =>
        {
            var s = new CSharpScanner(d);
            setup?.Invoke(s);
            s.ScanFile(file);
        };
    }

    /// <summary>一棵樹交給 Analyzer.Run；回「要被計時的那一下」。</summary>
    private Action AnalyzeTree(int n, Action<string> write)
    {
        var d = Fresh(n);
        Put(d, "App.csproj", WinExe);
        write(d);
        return () => Analyzer.Run(d, new Config());
    }

    // ── CSharpScanner ───────────────────────────────────────────────────────

    [Fact]
    public void F1_line_numbers_are_not_rescanned_from_the_top_for_every_match()
    {
        // 一個用變數查找（每個像鍵名的字串都要記行號）＋ n 個字串字面。修正前每一筆都從檔頭重數換行。
        var g = Growth.Of(n => ScanCs(n,
            "class C { void M(object x) { el.FindResource(x); } string[] a = {\n" +
            Repeat(n, i => "\"abcd\",") + "}; }"), small: 20_000);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    [Fact]
    public void F3_created_classes_are_found_in_one_pass_not_one_regex_per_class()
    {
        var g = Growth.Of(n => ScanCs(n, Repeat(n, i => $"var v{i} = new C{i}();"),
            s => { for (var i = 0; i < n; i++) s.ClassesToFind.Add($"C{i}"); }), small: 1_000);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    [Fact]
    public void F3_the_one_pass_still_finds_every_form()
    {
        var d = Fresh(0);
        var file = Path.Combine(d, "T.cs");
        File.WriteAllText(file, "var a = new My.Ns.Alpha(); var t = typeof(Beta); var l = new List<Gamma>(); var x = new Delta { };");
        var s = new CSharpScanner(d);
        foreach (var c in new[] { "Alpha", "Beta", "Gamma", "Delta", "Epsilon" }) s.ClassesToFind.Add(c);
        s.ScanFile(file);
        Assert.Equal(["Alpha", "Beta", "Delta", "Gamma"], s.ClassesCreatedInCode.Order());
    }

    [Fact]
    public void F12_words_are_found_in_one_pass_not_one_regex_per_word()
    {
        var g = Growth.Of(n => ScanCs(n, Repeat(n, i => $"int W{i};"),
            s => { for (var i = 0; i < n; i++) s.WordsToFind.Add($"W{i}"); }), small: 3_000);
        // 這一條修正前只量得到 1.52（每個字一支樣式，但樣式是向量化的字面搜尋，常數很小），修正後 0.93——門檻放在中間
        Assert.True(g < Growth.Quadratic - 0.7, $"growth {g:0.00}");
    }

    [Fact]
    public void F12_a_word_is_still_matched_whole_and_a_non_identifier_word_still_works()
    {
        var d = Fresh(0);
        var file = Path.Combine(d, "T.cs");
        File.WriteAllText(file, "int Alpha; int BetaGamma; var s = \"a-b\";");
        var s = new CSharpScanner(d);
        foreach (var w in new[] { "Alpha", "Beta", "a-b" }) s.WordsToFind.Add(w);
        s.ScanFile(file);
        Assert.Equal(["Alpha", "a-b"], s.WordsFound.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void F19_key_like_literals_are_not_checked_against_every_lookup_span()
    {
        var g = Growth.Of(n => ScanCs(n,
            Repeat(n, i => "el.FindResource(\"aaaa\");") + Repeat(n, i => "var s = \"bbbb\";")), small: 5_000);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    [Fact]
    public void F20_resource_dictionary_classes_do_not_reunion_the_assembly_set()
    {
        var g = Growth.Of(n => ScanCs(n,
            Repeat(n, i => $"class R{i} : ResourceDictionary {{ }}") +
            Repeat(n, i => $"var u{i} = \"/Asm{i};component/X.xaml\";")), small: 1_000);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    [Fact]
    public void F21_an_unclosed_generic_does_not_scan_to_the_end_of_the_file()
    {
        var g = Growth.Of(n => ScanCs(n, Repeat(n, i => "class X< a")), small: 20_000);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    [Fact]
    public void F23_declared_types_are_found_in_one_pass_not_one_regex_per_type()
    {
        var g = Growth.Of(n => ScanCs(n, Repeat(n, i => $"class T{i} {{ }}"),
            s => { for (var i = 0; i < n; i++) s.TypesToFind.Add($"T{i}"); }), small: 1_000);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    [Fact]
    public void F23_record_struct_and_the_other_declaration_forms_still_count()
    {
        var d = Fresh(0);
        var file = Path.Combine(d, "T.cs");
        File.WriteAllText(file, "record struct Alpha; interface IBeta {} enum Gamma {} struct Delta {} class Epsilon {} var x = Zeta;");
        var s = new CSharpScanner(d);
        foreach (var t in new[] { "Alpha", "IBeta", "Gamma", "Delta", "Epsilon", "Zeta" }) s.TypesToFind.Add(t);
        s.ScanFile(file);
        Assert.Equal(["Alpha", "Delta", "Epsilon", "Gamma", "IBeta"], s.TypesDeclared.Order(StringComparer.Ordinal));
    }

    // ── XAML 掃描 ───────────────────────────────────────────────────────────

    [Fact]
    public void F16_a_flat_element_with_many_children_is_not_quadratic()
    {
        var g = Growth.Of(n => AnalyzeTree(n, d => Put(d, "Main.xaml",
            $"<Window {Ns}><StackPanel>{Repeat(n, i => "<Border />")}</StackPanel></Window>")), small: 5_000);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    [Fact]
    public void F10_ignore_comments_in_a_flat_dictionary_are_not_quadratic()
    {
        var g = Growth.Of(n => AnalyzeTree(n, d => Put(d, "Main.xaml",
            $"<Window {Ns}><Window.Resources>" +
            Repeat(n, i => $"<!-- xamlkeys-ignore: kept --><SolidColorBrush x:Key=\"K{i}\" Color=\"Red\" />") +
            "</Window.Resources></Window>")), small: 2_000);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    [Fact]
    public void F7_nested_keyed_resources_do_not_copy_their_subtree_at_every_level()
    {
        // 每一層都是一個有鍵的 Style，裡面的 Style.Resources 放下一層。修正前每一層都把整棵子樹拷一份、序列化、留著。
        var payload = new string('x', 2_000);
        var g = Growth.Allocations(n => AnalyzeTree(n, d =>
        {
            var sb = new StringBuilder($"<Window {Ns}><Window.Resources>");
            for (var i = 0; i < n; i++) sb.Append($"<Style x:Key=\"S{i}\" TargetType=\"Button\"><Setter Property=\"Tag\" Value=\"{payload}\" /><Style.Resources>");
            for (var i = 0; i < n; i++) sb.Append("</Style.Resources></Style>");
            sb.Append("</Window.Resources></Window>");
            Put(d, "Main.xaml", sb.ToString());
        }), small: 50);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    [Fact]
    public void F14_F5_a_reference_does_not_copy_the_custom_element_stack()
    {
        // 深 n 層的自訂元素，最裡面 n 個引用。修正前每個引用拷一份 n 長的堆疊（再各自解析一次）：n × n。
        var g = Growth.Allocations(n => AnalyzeTree(n, d =>
        {
            var sb = new StringBuilder($"<Window {Ns} xmlns:local=\"clr-namespace:App\" x:Class=\"App.Main\">");
            for (var i = 0; i < n; i++) sb.Append("<local:Box>");
            sb.Append(Repeat(n, i => "<Border Background=\"{DynamicResource Missing}\" />"));
            for (var i = 0; i < n; i++) sb.Append("</local:Box>");
            sb.Append("</Window>");
            Put(d, "Main.xaml", sb.ToString());
            Put(d, "Box.xaml", $"<UserControl {Ns} x:Class=\"App.Box\"><UserControl.Resources><SolidColorBrush x:Key=\"B\" Color=\"Red\" /></UserControl.Resources></UserControl>");
        }), small: 100);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    [Fact]
    public void F6_F26_a_long_XmlnsDefinition_list_does_not_multiply_every_custom_element()
    {
        // 同一個網址對到 n 個命名空間、n 個自訂元素用那個網址。修正前每個元素都把清單走一遍（F6），
        // 讀清單時每加一個都 Contains 一次（F26）。
        var g = Growth.Of(n => AnalyzeTree(n, d =>
        {
            Put(d, "AssemblyInfo.cs", Repeat(n, i => $"[assembly: XmlnsDefinition(\"http://example.com/ui\", \"Ns{i}\")]"));
            Put(d, "Main.xaml", $"<Window {Ns} xmlns:u=\"http://example.com/ui\"><StackPanel>{Repeat(n, i => $"<u:Thing{i} />")}</StackPanel></Window>");
        }), small: 1_000);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    // ── 分析 ────────────────────────────────────────────────────────────────

    [Fact]
    public void F22_the_edit_distance_only_fills_the_band_it_can_use()
    {
        // 共同的中段很長、頭尾各差一個字：扣掉共同前後綴之後兩邊還是一樣長，修正前整張表都要算（長 × 長）。
        var g = Growth.Of(n =>
        {
            var mid = new string('m', n);
            var (a, b) = ("a" + mid + "b", "c" + mid + "d");
            return () => NearMiss.Distance(a, b, 2);
        }, small: 20_000);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    [Theory]
    [InlineData("kitten", "sitten", 2, 1)]
    [InlineData("kitten", "sittin", 2, 2)]
    [InlineData("kitten", "sitting", 2, -1)]
    [InlineData("abcd", "abdc", 2, 1)]       // 轉置
    [InlineData("abcdef", "badcfe", 2, -1)]   // 三次轉置
    [InlineData("abc", "abc", 2, 0)]
    [InlineData("abc", "", 2, -1)]
    [InlineData("ab", "", 2, 2)]
    [InlineData("abcXdef", "abcdef", 1, 1)]
    [InlineData("aXbYc", "abc", 1, -1)]
    public void F22_the_banded_distance_gives_the_same_answers(string a, string b, int budget, int expected)
    {
        Assert.Equal(expected, NearMiss.Distance(a, b, budget));
        Assert.Equal(expected, NearMiss.Distance(b, a, budget));
    }

    [Fact]
    public void F22_the_banded_distance_matches_the_full_table_on_random_pairs()
    {
        var rng = new Random(20261225);
        for (var t = 0; t < 3_000; t++)
        {
            var a = Word();
            var b = rng.Next(3) == 0 ? Word() : Mutate(a);
            for (var budget = 1; budget <= 2; budget++)
                Assert.Equal(FullTable(a, b, budget), NearMiss.Distance(a, b, budget));
        }

        string Word() => new([.. Enumerable.Range(0, rng.Next(0, 9)).Select(_ => "abc"[rng.Next(3)])]);
        string Mutate(string s)
        {
            var c = s.ToList();
            for (var k = rng.Next(1, 4); k > 0; k--)
                switch (rng.Next(4))
                {
                    case 0 when c.Count > 0: c.RemoveAt(rng.Next(c.Count)); break;
                    case 1: c.Insert(rng.Next(c.Count + 1), "abc"[rng.Next(3)]); break;
                    case 2 when c.Count > 0: c[rng.Next(c.Count)] = "abc"[rng.Next(3)]; break;
                    case 3 when c.Count > 1:
                        var i = rng.Next(c.Count - 1);
                        (c[i], c[i + 1]) = (c[i + 1], c[i]);
                        break;
                }
            return new string([.. c]);
        }

        // 修正前的寫法（整張表、同一個轉置規則），當成對照組
        static int FullTable(string a, string b, int budget)
        {
            if (Math.Abs(a.Length - b.Length) > budget) return -1;
            var d = new int[a.Length + 1, b.Length + 1];
            for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
            for (var j = 0; j <= b.Length; j++) d[0, j] = j;
            for (var i = 1; i <= a.Length; i++)
            {
                var rowMin = d[i, 0];
                for (var j = 1; j <= b.Length; j++)
                {
                    var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    var v = Math.Min(Math.Min(d[i, j - 1] + 1, d[i - 1, j] + 1), d[i - 1, j - 1] + cost);
                    if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) v = Math.Min(v, d[i - 2, j - 2] + 1);
                    d[i, j] = v;
                    rowMin = Math.Min(rowMin, v);
                }
                if (rowMin > budget) return -1;
            }
            return d[a.Length, b.Length] <= budget ? d[a.Length, b.Length] : -1;
        }
    }

    [Fact]
    public void F27_review_long_affixes_do_not_cost_a_node_per_character()
    {
        // PR #44 的自動安全審查：組字的開頭／結尾長度沒有上限，一個字一個節點的話，n 條長 n 的開頭就是 n² 個節點。
        // 量的是「建索引」這一段在這條執行緒上配置的位元組（字串事先建好，不算在裡面）：n² 對 n。
        var g = Growth.Allocations(n =>
        {
            var affixes = Enumerable.Range(0, n).Select(i => $"P{i:D6}" + new string('x', n)).ToArray();
            return () =>
            {
                var forward = new AffixTrie<string>();
                var backward = new AffixTrie<string>(fromEnd: true);
                foreach (var a in affixes) { forward.GetOrAdd(a, () => a); backward.GetOrAdd(a, () => a); }
            };
        }, small: 200);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    [Fact]
    public void F27_review_the_compressed_trie_matches_plain_StartsWith_and_EndsWith()
    {
        // 壓縮過的樹（邊在中間切開、同一個開頭加兩次、空字串、彼此是對方開頭的）跟逐條 StartsWith／EndsWith 的答案要一樣，順序也一樣（由短到長）。
        var rng = new Random(20261225);
        string Word(int max) => new(Enumerable.Range(0, rng.Next(max + 1)).Select(_ => "abc"[rng.Next(3)]).ToArray());
        for (var round = 0; round < 300; round++)
        {
            var fromEnd = rng.Next(2) == 0;
            var trie = new AffixTrie<string>(fromEnd);
            var affixes = new HashSet<string>();
            for (var k = rng.Next(12); k > 0; k--)
            {
                var a = Word(7);
                affixes.Add(a);
                Assert.Equal(a, trie.GetOrAdd(a, () => a));
                Assert.Equal(a, trie.GetOrAdd(a, () => "second"));   // 再加一次拿到同一個值
            }
            Assert.Equal(affixes.Count == 0, trie.IsEmpty);
            for (var q = 0; q < 40; q++)
            {
                var key = Word(9);
                var max = rng.Next(3) == 0 ? rng.Next(10) : int.MaxValue;
                var expected = affixes
                    .Where(a => a.Length <= Math.Min(key.Length, max) && (fromEnd ? key.EndsWith(a, StringComparison.Ordinal) : key.StartsWith(a, StringComparison.Ordinal)))
                    .OrderBy(a => a.Length).Select(a => (a.Length, a)).ToList();
                Assert.Equal(expected, trie.Matches(key, max).ToList());
            }
        }
    }

    [Fact]
    public void F27_definitions_are_not_checked_against_every_composed_pattern()
    {
        // n 個鍵、n 條組字樣式（開頭都對不上）。修正前每個鍵把全部樣式掃一遍。
        var g = Growth.Of(n => AnalyzeTree(n, d =>
        {
            Put(d, "Main.xaml", $"<Window {Ns}><Window.Resources>{Repeat(n, i => $"<SolidColorBrush x:Key=\"Key{i}\" Color=\"Red\" />")}</Window.Resources></Window>");
            Put(d, "Code.cs", Repeat(n, i => $"var r{i} = el.FindResource(\"Pattern{i}_\" + x);") + Repeat(n, i => $"var s{i} = $\"Literal{i}_{{x}}_Tail\";"));
        }), small: 1_000);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    [Fact]
    public void F28_unresolved_references_are_not_checked_against_every_composed_suffix()
    {
        // n 個找不到的 DynamicResource、n 個組字結尾與 n 個組字開頭。修正前每個引用把兩份清單整份掃一遍、不記答案。
        var g = Growth.Of(n => AnalyzeTree(n, d =>
        {
            Put(d, "Main.xaml", $"<Window {Ns}><StackPanel>{Repeat(n, i => $"<Border Background=\"{{DynamicResource Missing{i}}}\" />")}</StackPanel></Window>");
            Put(d, "Code.cs", Repeat(n, i => $"var a{i} = $\"{{x}}Suffix{i}\"; var b{i} = $\"Prefix{i}{{x}}\"; Resources.Add($\"Added{i}{{x}}\", v);"));
        }), small: 1_000);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    [Fact]
    public void F30_nested_user_control_placements_are_not_walked_again_for_every_placement()
    {
        // 五層 UserControl，每一層在下一層被放 n 次，最裡面用的 DynamicResource 只有最外層的視窗有。
        // 每一處放置都要往上問到視窗才找得到——修正前每一處都把上一層整個重走一次：n⁴ 次。
        var g = Growth.Of(n => AnalyzeTree(n, d =>
        {
            Put(d, "U0.xaml", $"<UserControl {Ns} x:Class=\"App.U0\"><Border Background=\"{{DynamicResource Elsewhere}}\" /></UserControl>");
            for (var level = 1; level <= 4; level++)
                Put(d, $"U{level}.xaml",
                    $"<UserControl {Ns} xmlns:local=\"clr-namespace:App\" x:Class=\"App.U{level}\"><StackPanel>" +
                    Repeat(n, _ => $"<local:U{level - 1} />") + "</StackPanel></UserControl>");
            Put(d, "Main.xaml", $"<Window {Ns} xmlns:local=\"clr-namespace:App\" x:Class=\"App.Main\"><Window.Resources><SolidColorBrush x:Key=\"Elsewhere\" Color=\"Red\" /></Window.Resources>" +
                                $"<StackPanel>{Repeat(n, _ => "<local:U4 />")}</StackPanel></Window>");
        }), small: 5, factor: 3);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    [Theory]
    [InlineData("missing")]      // 整棵樹都沒有
    [InlineData("elsewhere")]    // 定義在一本沒有人合併的字典（out-of-scope）
    [InlineData("found")]        // 在合併進來的某一本裡，每個引用問的鍵都不一樣
    public void F34_review_misses_do_not_walk_every_merged_dictionary_again(string kind)
    {
        // PR #44 的自動安全審查：拿掉攤平的快取之後，每一次查找都沿合併圖走。App 合併 n 本字典（每本 20 個鍵）、
        // 外加一本讀不到的，n 個引用 —— 引用數跟字典數一起放大。每個引用都走過 n 本就是 n²。
        var g = Growth.Of(n =>
        {
            var dicts = MergedIntoApp(n);
            return () =>
            {
                var engine = new ScopeEngine(dicts);
                for (var i = 0; i < n; i++)
                {
                    var key = kind switch { "missing" => $"Missing{i}", "elsewhere" => $"Elsewhere{i}", _ => $"K{i + 1}_0" };
                    var r = engine.Lookup(key, [], ThemeSide.Neutral);
                    if ((r.Status == LookupStatus.Found) != (kind == "found")) throw new InvalidOperationException($"{key}: {r.Status}");
                }
            };
        }, small: 400);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    [Theory]
    [InlineData("own")]         // 每個畫面自己的 <Window.Resources> 定義 Accent（第二輪的審查）
    [InlineData("merged")]      // 每個畫面合併自己的一本、那本定義 Accent（第三輪的審查）
    [InlineData("unrelated")]   // Accent 只定義在 n 個畫面裡，從另外 n 個沒有它的畫面查（第三輪的審查）
    public void F34_review_the_same_key_in_every_page_does_not_make_each_lookup_visit_every_page(string kind)
    {
        // 同一個鍵定義在 n 本字典、從 n 條不同的鏈查。第一版每次查找都把那 n 本逐本往上找 —— n²，而走圖兩步內就有答案。
        var g = Growth.Of(n =>
        {
            static SourceLocation At(string f, int line) => new(f, line);
            var app = new ResourceDictionaryNode { Id = 0, File = "App.xaml", Location = At("App.xaml", 1), IsApplicationScope = true };
            var dicts = new List<ResourceDictionaryNode> { app };
            for (var i = 1; i <= n; i++)
            {
                var page = new ResourceDictionaryNode { Id = i, File = $"P{i}.xaml", Location = At($"P{i}.xaml", 1) };
                var holder = page;
                if (kind == "merged")
                {
                    holder = new ResourceDictionaryNode { Id = n + i, File = $"C{i}.xaml", Location = At($"C{i}.xaml", 1), IsStandaloneFile = true };
                    page.Merged.Add(new MergedReference { RawSource = holder.File, Location = At(page.File, 2), ResolvedDictionaryId = holder.Id });
                    dicts.Add(holder);
                }
                holder.OwnKeys.Add(new KeyDefinition { Key = "Accent", Location = At(holder.File, 3), DictionaryId = holder.Id });
                dicts.Add(page);
                if (kind == "unrelated")
                    dicts.Add(new ResourceDictionaryNode { Id = n + i, File = $"Q{i}.xaml", Location = At($"Q{i}.xaml", 1) });
            }
            return () =>
            {
                var engine = new ScopeEngine(dicts);
                for (var i = 1; i <= n; i++)
                {
                    var from = kind == "own" ? i : n + i;
                    var r = engine.Lookup("Accent", [kind == "merged" ? i : from], ThemeSide.Neutral);
                    var ok = kind switch
                    {
                        "own" => r.Status == LookupStatus.Found && r.Definition!.DictionaryId == i,
                        "merged" => r.Status == LookupStatus.Found && r.Definition!.DictionaryId == n + i,
                        _ => r.Status == LookupStatus.NotFound,
                    };
                    if (!ok) throw new InvalidOperationException($"{kind} {i}: {r.Status}");
                }
            };
        }, small: 400);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    [Fact]
    public void F34_review_one_dictionary_merged_over_and_over_does_not_slip_past_the_step_budget()
    {
        // 第四輪的審查：走圖的步數上限只在「走進一本新的字典」時才扣。App 把同一本字典合併 n 次，
        // 第二次以後那 n−1 條邊都是走過的、一步都不扣，於是走圖永遠走得完、每次查找都把 n 條邊看一遍。
        // 鍵只定義在一本沒人合併的字典（out-of-scope），n 個不同的鍵各問一次 —— 那就是 n²。
        var g = Growth.Of(n =>
        {
            static SourceLocation At(string f, int line) => new(f, line);
            var app = new ResourceDictionaryNode { Id = 0, File = "App.xaml", Location = At("App.xaml", 1), IsApplicationScope = true };
            var shared = new ResourceDictionaryNode { Id = 1, File = "Shared.xaml", Location = At("Shared.xaml", 1), IsStandaloneFile = true };
            shared.OwnKeys.Add(new KeyDefinition { Key = "Other", Location = At("Shared.xaml", 2), DictionaryId = 1 });
            for (var i = 0; i < n; i++)
                app.Merged.Add(new MergedReference { RawSource = shared.File, Location = At("App.xaml", i + 2), ResolvedDictionaryId = 1 });
            var lone = new ResourceDictionaryNode { Id = 2, File = "Lone.xaml", Location = At("Lone.xaml", 1), IsStandaloneFile = true };
            for (var i = 0; i < n; i++)
                lone.OwnKeys.Add(new KeyDefinition { Key = $"Elsewhere{i}", Location = At("Lone.xaml", i + 1), DictionaryId = 2 });
            var dicts = new List<ResourceDictionaryNode> { app, shared, lone };
            return () =>
            {
                var engine = new ScopeEngine(dicts);
                for (var i = 0; i < n; i++)
                {
                    var r = engine.Lookup($"Elsewhere{i}", [], ThemeSide.Neutral);
                    if (r.Status != LookupStatus.NotFound) throw new InvalidOperationException($"Elsewhere{i}: {r.Status}");
                }
            };
        }, small: 400);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    /// <summary>Application 作用域（Id 0）合併 n 本字典（Id 1..n，各 20 個鍵）＋ 一本讀不到的；另有一本沒人合併的（Id n+1）。</summary>
    private static List<ResourceDictionaryNode> MergedIntoApp(int n)
    {
        static SourceLocation At(string f, int line) => new(f, line);
        var app = new ResourceDictionaryNode { Id = 0, File = "App.xaml", Location = At("App.xaml", 1), IsApplicationScope = true };
        var dicts = new List<ResourceDictionaryNode> { app };
        app.Merged.Add(new MergedReference { RawSource = "Unreadable.xaml", Location = At("App.xaml", 1) });
        for (var i = 1; i <= n; i++)
        {
            var d = new ResourceDictionaryNode { Id = i, File = $"d{i}.xaml", Location = At($"d{i}.xaml", 1), IsStandaloneFile = true };
            for (var k = 0; k < 20; k++)
                d.OwnKeys.Add(new KeyDefinition { Key = $"K{i}_{k}", Location = At(d.File, k + 1), DictionaryId = i });
            app.Merged.Add(new MergedReference { RawSource = d.File, Location = At("App.xaml", i + 1), ResolvedDictionaryId = i });
            dicts.Add(d);
        }
        var lone = new ResourceDictionaryNode { Id = n + 1, File = "Lone.xaml", Location = At("Lone.xaml", 1), IsStandaloneFile = true };
        for (var i = 0; i < n; i++)
            lone.OwnKeys.Add(new KeyDefinition { Key = $"Elsewhere{i}", Location = At("Lone.xaml", i + 1), DictionaryId = n + 1 });
        dicts.Add(lone);
        return dicts;
    }

    [Fact]
    public void F34_review_the_whole_audit_stays_linear_when_references_and_merged_dictionaries_grow_together()
    {
        // 同一件事走整條流程：App.xaml 合併 n 個字典檔＋一本讀不到的，畫面上 n 個找得到、40n 個找不到的 StaticResource。
        // 找不到又有讀不到的合併 → Unknown → 規則 108 還要問「作用域裡每一個讀不到的合併」，那一題以前也是每個引用走一次。
        var g = Growth.Of(n => AnalyzeTree(n, d =>
        {
            Put(d, "App.xaml", $"<Application {Ns}><Application.Resources><ResourceDictionary><ResourceDictionary.MergedDictionaries>" +
                               "<ResourceDictionary Source=\"Unreadable/Missing.xaml\" />" +
                               Repeat(n, i => $"<ResourceDictionary Source=\"Themes/D{i}.xaml\" />") +
                               "</ResourceDictionary.MergedDictionaries></ResourceDictionary></Application.Resources></Application>");
            for (var i = 0; i < n; i++)
                Put(d, $"Themes/D{i}.xaml", $"<ResourceDictionary {Ns}><SolidColorBrush x:Key=\"Brush{i}\" Color=\"Red\" /></ResourceDictionary>");
            Put(d, "Main.xaml", $"<Window {Ns}><StackPanel>{Repeat(n, i => $"<Border Tag=\"{{StaticResource Brush{i}}}\" />")}" +
                                $"{Repeat(40 * n, i => $"<Border Background=\"{{StaticResource Missing{i}}}\" />")}</StackPanel></Window>");
        }), small: 200);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    [Fact]
    public void F34_review_the_shortcuts_give_the_same_answer_as_walking_the_merge_graph()
    {
        // 捷徑（整棵樹沒有、往上找誰合併它、記住答案）跟沿合併圖走的答案要一模一樣。
        // 隨機的圖：有環、有同一本被合併兩次、有讀不到的合併、同一個鍵定義在好幾本、兩個主題側、兩種方言。
        // 對照組是同一組字典的 ExternalsIn ＋ 沒有任何捷徑的走圖（下面的 Reference），逐一比對。
        var rng = new Random(20261225);
        for (var round = 0; round < 200; round++)
        {
            var n = rng.Next(2, 14);
            var dicts = new List<ResourceDictionaryNode>();
            for (var i = 0; i < n; i++)
            {
                var d = new ResourceDictionaryNode
                {
                    Id = i,
                    File = $"d{i}.xaml",
                    Location = new SourceLocation($"d{i}.xaml", 1),
                    IsApplicationScope = rng.Next(5) == 0,
                    Dialect = rng.Next(2) == 0 ? XamlDialect.Wpf : XamlDialect.WinUi,
                    Side = (ThemeSide)rng.Next(3),
                };
                for (var k = rng.Next(4); k > 0; k--)
                    d.OwnKeys.Add(new KeyDefinition { Key = $"K{rng.Next(6)}", Location = new SourceLocation(d.File, k), DictionaryId = i });
                dicts.Add(d);
            }
            foreach (var d in dicts)
                for (var m = rng.Next(4); m > 0; m--)
                    d.Merged.Add(rng.Next(6) == 0
                        ? new MergedReference { RawSource = $"x{rng.Next(3)}.xaml", Location = d.Location }
                        : new MergedReference { RawSource = "y.xaml", Location = d.Location, ResolvedDictionaryId = rng.Next(n + 1) });   // n：不在這組裡

            var engine = new ScopeEngine(dicts, sides: [ThemeSide.Neutral, ThemeSide.Light, ThemeSide.Dark]);
            for (var q = 0; q < 30; q++)
            {
                var chain = Enumerable.Range(0, rng.Next(4)).Select(_ => rng.Next(n + 1)).ToArray();
                var key = $"K{rng.Next(7)}";
                var side = (ThemeSide)rng.Next(3);
                var expected = Reference(dicts, key, chain, side);
                Assert.Equal(expected, engine.Lookup(key, chain, side));
                Assert.Equal(expected, engine.Lookup(key, chain, side));   // 第二次走記住的答案
            }
        }

        // 走圖的定義本身（跟修正前一樣：鏈 → App 作用域，每個作用域先序走，走過的不再走，第一個看得到的定義贏）
        static LookupResult Reference(List<ResourceDictionaryNode> dicts, string key, int[] chain, ThemeSide side)
        {
            var byId = dicts.ToDictionary(d => d.Id);
            var scopes = chain.Concat(dicts.Where(d => d.IsApplicationScope && !chain.Contains(d.Id)).Select(d => d.Id));
            var visited = new HashSet<int>();
            string? firstExternal = null;
            foreach (var s in scopes)
            {
                string? scopeExternal = null;
                var found = Visit(s);
                if (found is not null) return new LookupResult(LookupStatus.Found, found);
                firstExternal ??= scopeExternal;

                KeyDefinition? Visit(int id)
                {
                    if (!visited.Add(id) || !byId.TryGetValue(id, out var d)) return null;
                    foreach (var def in d.OwnKeys)
                        if (def.Key == key && (side == ThemeSide.Neutral || byId[def.DictionaryId].Side is ThemeSide.Neutral || byId[def.DictionaryId].Side == side))
                            return def;
                    foreach (var m in d.Dialect == XamlDialect.Wpf ? Enumerable.Reverse(d.Merged) : d.Merged)
                    {
                        if (m.ResolvedDictionaryId is not { } child) { scopeExternal ??= m.RawSource; continue; }
                        if (Visit(child) is { } hit) return hit;
                    }
                    return null;
                }
            }
            return firstExternal is not null
                ? new LookupResult(LookupStatus.Unknown, ExternalSource: firstExternal)
                : new LookupResult(LookupStatus.NotFound);
        }
    }

    [Fact]
    public void F25_project_lookups_do_not_scan_every_project()
    {
        // n 個專案、其中一個專案裡 20n 個找不到的引用。修正前「這個檔屬於哪個專案」每問一次就走過全部專案。
        var g = Growth.Of(n =>
        {
            var d = Fresh(n);
            for (var i = 0; i < n; i++) Put(d, $"P{i}/P{i}.csproj", WinExe);
            Put(d, "P0/Main.xaml", $"<Window {Ns}><StackPanel>{Repeat(20 * n, i => $"<Border Background=\"{{DynamicResource Missing{i}}}\" />")}</StackPanel></Window>");
            return () => Analyzer.Run(d, new Config());
        }, small: 150);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }

    [Fact]
    public void F18_the_same_projitems_imported_many_times_is_read_once()
    {
        // 同一個 .projitems 匯入 n 次，它自己有 n 個項目：修正前是 n × n。
        var g = Growth.Of(n => AnalyzeTree(n, d =>
        {
            Put(d, "Shared/Shared.projitems",
                $"<Project><ItemGroup>{Repeat(n, i => $"<Page Include=\"$(MSBuildThisFileDirectory)V{i}.xaml\" />")}</ItemGroup></Project>");
            Put(d, "App/App.csproj",
                $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup>{Repeat(n, _ => "<Import Project=\"..\\Shared\\Shared.projitems\" />")}</Project>");
            Put(d, "App/Main.xaml", $"<Window {Ns} />");
        }), small: 300);
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00}");
    }
}
