using XamlKeys.Core;

namespace XamlKeys.Tests;

/// <summary>
/// .NET MAUI 的合併字典解析順序（2026-12-15 查證）。
///
/// **為什麼要有這一組測試**：MAUI 的命名空間一直是認得的，所以它的檔案會被讀進來、會被分析、
/// 會報懸空鍵 —— 但用的是 <see cref="XamlDialect.Wpf"/> 的優先序，而那個順序**從來沒有對著框架
/// 查過**。工具的 <c>--rules</c> 與 CLAUDE.md 因此明寫「宣稱一個沒查過的框架比不支援糟」，
/// 把 MAUI 排在支援表外面。這一組測試就是那句話要的查證。
///
/// **查到的結論：MAUI 的順序跟 WPF 一樣，所以原本的對應是對的。**
/// 依據是框架自己的原始碼，釘在語料表同一個 commit
/// （dotnet/maui efe63adf42dd6224d754068ae2de27154c216759，
/// <c>src/Controls/src/Core/ResourceDictionary.cs</c>）：
///
/// <code>
/// internal bool TryGetValueAndSource(string key, out object value, out ResourceDictionary source)
/// {
///     if (_innerDictionary.TryGetValue(key, out value)) { … return true; }          // ① 自己的鍵
///     if (_mergedInstance != null &amp;&amp; _mergedInstance.TryGetValueAndSource(…)) …    // ② Source= 那一本
///     if (_mergedDictionaries != null &amp;&amp; TryGetMergedDictionaryValue(…)) …        // ③ MergedDictionaries
/// }
///
/// bool TryGetMergedDictionaryValue(…)
/// {
///     for (int i = dictionaries.Count - 1; i &gt;= 0; i--)   // ← 反向：最後宣告的先查
/// }
/// </code>
///
/// ③ 的 <c>for (i = Count - 1; i &gt;= 0; i--)</c> 就是「最後合併的那本贏」，跟 WPF 同一條；
/// ① 在最前面就是「字典自己的鍵贏過它合併進來的」，也跟這支工具的模型一樣
/// （<c>ScopeEngine.Walk</c> 先 <c>AddRange(d.OwnKeys)</c> 再走 <c>Merged</c>）。
///
/// ⚠ **② 是這支工具沒有模型化的一層**，而且它**不是 MAUI 專屬的問題**：
///    這支工具把 <c>&lt;ResourceDictionary Source="A"&gt;</c> 的 Source 當成「合併 A 進來」並放在
///    <c>Merged[0]</c>，WPF 方言反轉之後它變成**最低**優先；MAUI 的 ② 卻說它比所有
///    MergedDictionaries **高**。要判誰對，得先知道 WPF 對同一種寫法做什麼 —— 而那是執行期語意，
///    這支工具沒有任何能跑真的 WPF 的東西（工作清單第 4 項）。
///    量過才決定不做：MAUI 家族七個語料專案、3,666 個 XAML 檔裡，
///    **「同一個 ResourceDictionary 既有 Source= 又有 MergedDictionaries」一筆都沒有**
///    （有 3 筆是 Source= 配自己的鍵，那一種兩邊都是 ① 贏，沒有分歧）。
///    沒有語料證據說它卡住了誰 → 不加規則（憲法第 3 條），但也不假裝查過。
///
/// ⚠ **這條順序規則在語料裡還沒有真的判過誰輸誰贏**：合併 ≥2 本的清單 169 份、字典 355 本
///    （讀得到 350 本，98.6%），沒有一份把同一個鍵定義在兩本以上。所以這一組測試守的是一個
///    **潛在**的錯答案，不是正在開火的 —— 也因此一筆 finding 都不會變。規則沒開火跟規則是錯的
///    不是同一件事，別把這個數字讀成「查了也沒用」。
/// </summary>
public class MauiResolutionOrderTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("xamlkeys-maui-order");
    public void Dispose() => _dir.Delete(true);

    private AnalysisResult Analyze(Dictionary<string, string> files)
    {
        foreach (var (rel, content) in files)
        {
            var path = Path.Combine(_dir.FullName, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }
        return Analyzer.Run(_dir.FullName, new Config());
    }

    private const string Maui = "xmlns=\"http://schemas.microsoft.com/dotnet/2021/maui\" xmlns:x=\"http://schemas.microsoft.com/winfx/2009/xaml\"";

    /// <summary>MAUI 的 App 專案。⚠ 方言要靠自動偵測認出來，所以這裡刻意不寫 Config.Dialect。</summary>
    private const string MauiProj =
        "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType>" +
        "<UseMaui>true</UseMaui><TargetFrameworks>net10.0-android;net10.0-ios</TargetFrameworks></PropertyGroup></Project>";

    private static string Dict(string body) => $"<ResourceDictionary {Maui}>{body}</ResourceDictionary>";

    private static string AppMerging(params string[] sources) =>
        $"<Application {Maui} x:Class=\"App.App\"><Application.Resources><ResourceDictionary>" +
        "<ResourceDictionary.MergedDictionaries>" +
        string.Concat(sources.Select(s => $"<ResourceDictionary Source=\"{s}\" />")) +
        "</ResourceDictionary.MergedDictionaries>" +
        "</ResourceDictionary></Application.Resources></Application>";

    private static Dictionary<string, string> TwoMergedDefinitions() => new()
    {
        ["App.csproj"] = MauiProj,
        ["App.xaml"] = AppMerging("First.xaml", "Second.xaml"),
        ["First.xaml"] = Dict("""<Color x:Key="K">#111111</Color>"""),
        ["Second.xaml"] = Dict("""<Color x:Key="K">#222222</Color>"""),
        ["Main.xaml"] = $"<ContentPage {Maui} x:Class=\"App.Main\"><Label TextColor=\"{{StaticResource K}}\" /></ContentPage>",
    };

    [Fact]
    public void A_merged_key_resolves_to_the_last_dictionary_merged()
    {
        // 框架原始碼：TryGetMergedDictionaryValue 的 for (i = Count - 1; i >= 0; i--)。
        // ⚠ 這一條守的是**對應**（MAUI → Wpf），不是引擎 —— 有人把 MAUI 改對到 WinUi 就會紅。
        var r = Analyze(TwoMergedDefinitions());

        var f = Assert.Single(r.Findings, x => x.Kind == FindingKind.Shadowed);
        Assert.Contains("First.xaml", f.Location.File);            // 輸家：先宣告的
        Assert.Contains("Second.xaml", f.Related!.Value.File);      // 贏家：後宣告的
    }

    [Fact]
    public void The_key_is_not_reported_as_dangling()
    {
        // 順序對不對是一回事，「有沒有解出來」是另一回事。兩個都定義了 K，
        // 所以不管誰贏都不該有懸空 —— 這一條在上面那條紅掉的時候幫忙分辨是哪一種錯。
        var r = Analyze(TwoMergedDefinitions());

        Assert.DoesNotContain(r.Findings, f => f.Kind is FindingKind.DanglingStatic or FindingKind.DanglingDynamic or FindingKind.OutOfScope);
    }

    [Fact]
    public void A_dictionary_own_keys_beat_what_it_merges()
    {
        // 框架原始碼：_innerDictionary 在 _mergedInstance 與 _mergedDictionaries 之前。
        var r = Analyze(new Dictionary<string, string>
        {
            ["App.csproj"] = MauiProj,
            ["App.xaml"] =
                $"<Application {Maui} x:Class=\"App.App\"><Application.Resources><ResourceDictionary>" +
                "<ResourceDictionary.MergedDictionaries><ResourceDictionary Source=\"Merged.xaml\" />" +
                "</ResourceDictionary.MergedDictionaries>" +
                """<Color x:Key="K">#333333</Color>""" +
                "</ResourceDictionary></Application.Resources></Application>",
            ["Merged.xaml"] = Dict("""<Color x:Key="K">#111111</Color>"""),
            ["Main.xaml"] = $"<ContentPage {Maui} x:Class=\"App.Main\"><Label TextColor=\"{{StaticResource K}}\" /></ContentPage>",
        });

        var f = Assert.Single(r.Findings, x => x.Kind == FindingKind.Shadowed);
        Assert.Contains("Merged.xaml", f.Location.File);            // 輸家：被合併進來的
        Assert.Contains("App.xaml", f.Related!.Value.File);         // 贏家：字典自己的
    }

    [Fact]
    public void The_report_does_not_call_a_maui_project_WinUI()
    {
        // 自動偵測要真的把 MAUI 判成 Wpf 那一側。訊息裡冒出 WinUI 就表示偵測錯了，
        // 而那會連帶把上面兩條的贏家輸家對調。
        var r = Analyze(TwoMergedDefinitions());

        var f = Assert.Single(r.Findings, x => x.Kind == FindingKind.Shadowed);
        Assert.DoesNotContain("WinUI", f.Message, StringComparison.OrdinalIgnoreCase);
    }
}
