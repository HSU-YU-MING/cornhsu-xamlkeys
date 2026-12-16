using XamlKeys.Core;

namespace XamlKeys.Tests;

/// <summary>
/// 根元素帶前綴時，判「這個檔屬於哪個框架」要看**宣告的預設命名空間**（2026-12-16）。
///
/// <code>&lt;local:MyTabbedPage xmlns="http://xamarin.com/schemas/2014/forms"
///                    xmlns:local="clr-namespace:Demo"&gt;</code>
/// 的根元素住在 <c>clr-namespace:</c> 那個命名空間裡。只比 <c>root.Name.NamespaceName</c>
/// 的話這個檔不會被收進 <c>XamarinFormsFiles</c>／<c>AvaloniaFiles</c>，於是：
/// <list type="bullet">
///   <item>Xamarin：<c>IsXamarinFormsDeviceStyle</c> 認不出框架自備的六個裝置樣式 → **假紅燈**</item>
///   <item>Avalonia：Shadowed 的說明把 Avalonia 的解析順序寫成 WPF 的（判定不變，只有措辭）</item>
/// </list>
///
/// 語料實數（109 個專案、21,506 個檔，2026-12-16）：**337 個檔**是這個形狀
/// （Avalonia 318、Xamarin.Forms 19）。⚠ 當時量到的真災情是 **0** ——
/// 19 個 Xamarin 檔沒有一個引用那六個鍵，而專案層級的退路（同專案有別的檔判對就跟著算）
/// 到處都救得到；修正前後 109 份報告逐位元組相同。
/// ⚠ **後來補了語料樣本**（同一天）：`secondopinion`（felipetozato/SecondOpinion），
/// 它的 `SecondOpinion/` 那層沒有任何 .csproj，所以退路救不到 —— 修正前報 2 筆假的
/// dangling-dynamic，修正後 0 筆。所以這幾條測試現在**不是唯一**守 Xamarin 那一半的東西。
/// **Avalonia 那一半仍然只有這裡守著**（措辭差異要「根元素帶前綴的 Avalonia 檔又正好是
/// 被蓋掉的那一邊」才看得到，撈過 300 個 .axaml 沒有符合的）。
///
/// 同一個形狀 XamlContrast #91、XamlFit #57、XamlA11y 793ccc4 都修過，
/// 但那三支是改方言判定（它們有 ForeignDialects 那張表），這裡是兩個檔案集合，不是同一份 diff。
/// </summary>
public class DeclaredDefaultNamespaceTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("xamlkeys-declared-ns");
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

    /// <summary>單掃一個檔，直接看它有沒有被收進那兩個集合（不跑整個分析）。</summary>
    private XamlScanner ScanOne(string name, string content)
    {
        var path = Path.Combine(_dir.FullName, name);
        File.WriteAllText(path, content);
        var scanner = new XamlScanner(_dir.FullName, new SourceResolver(_dir.FullName, []));
        scanner.ScanFile(path);
        return scanner;
    }

    private const string AppProj = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup></Project>";
    private const string XfNs = "http://xamarin.com/schemas/2014/forms";
    private const string AvNs = "https://github.com/avaloniaui";
    private const string X9 = "xmlns:x=\"http://schemas.microsoft.com/winfx/2009/xaml\"";

    // ── Xamarin：這條是唯一會變成假紅燈的 ──────────────────────────────

    [Fact]
    public void A_project_whose_every_root_is_prefixed_still_gets_the_device_styles()
    {
        // ⚠ 這一條**整個專案的根元素都帶前綴**是刻意的，不是為了寫得花俏。
        //   只讓 Page.xaml 帶前綴的話這條測試是**假綠燈**：App.xaml 的根元素沒前綴 → 它進得了
        //   XamarinFormsFiles → IsXamarinFormsDeviceStyle 的專案層級退路（同專案有一個判對就跟著算）
        //   會把 Page.xaml 一起救回來，所以退回舊寫法它照樣綠。2026-12-16 第一版就是這樣寫的，
        //   打壞修改之後 7 條裡只紅 2 條才發現。
        //   語料上這種「一個沒前綴的都沒有」的專案有 **0 個** —— 所以這條守的是形狀，不是現況。
        // ⚠ 根元素的 LocalName 要 EndsWith("Application") 才算最外層作用域（IsApplicationElement）。
        var r = Analyze(new()
        {
            ["App/App.csproj"] = AppProj,
            ["App/App.xaml"] =
                $"<local:MyApplication xmlns=\"{XfNs}\" {X9} xmlns:local=\"clr-namespace:Demo\">"
                + "<local:MyApplication.Resources><Color x:Key=\"Own\">Red</Color></local:MyApplication.Resources>"
                + "</local:MyApplication>",
            ["App/Page.xaml"] =
                $"<local:HomeBasePage xmlns=\"{XfNs}\" {X9} xmlns:local=\"clr-namespace:Demo\">"
                + "<Label Style=\"{DynamicResource TitleStyle}\" TextColor=\"{StaticResource Own}\"/>"
                + "</local:HomeBasePage>",
        });

        // TitleStyle 是框架自備的；報成懸空就是假紅燈
        Assert.DoesNotContain(r.Findings, f => f.Kind == FindingKind.DanglingDynamic && f.Key == "TitleStyle");
    }

    [Fact]
    public void One_plain_root_in_the_project_rescues_the_prefixed_ones()
    {
        // 這一條凍的是上面那條依賴的退路本身：xamarin-forms-samples 的 HomeBasePage 之所以
        // 在舊寫法下也沒出事，就是因為同專案的 App.xaml 判對了。退路壞掉要有人喊。
        var r = Analyze(new()
        {
            ["App/App.csproj"] = AppProj,
            ["App/App.xaml"] = $"<Application xmlns=\"{XfNs}\" {X9}><Application.Resources><Color x:Key=\"Own\">Red</Color></Application.Resources></Application>",
            ["App/Page.xaml"] =
                $"<local:HomeBasePage xmlns=\"{XfNs}\" {X9} xmlns:local=\"clr-namespace:Demo\">"
                + "<Label Style=\"{DynamicResource TitleStyle}\" TextColor=\"{StaticResource Own}\"/>"
                + "</local:HomeBasePage>",
        });

        Assert.DoesNotContain(r.Findings, f => f.Kind == FindingKind.DanglingDynamic && f.Key == "TitleStyle");
    }

    [Fact]
    public void A_prefixed_root_that_declares_no_framework_namespace_is_not_Xamarin()
    {
        // ⚠ 反面：WPF 的檔不能因為根元素帶前綴就被當成 Xamarin，不然 TitleStyle 的懸空會被吃掉。
        var r = Analyze(new()
        {
            ["App/App.csproj"] = AppProj,
            ["App/App.xaml"] = "<Application xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"><Application.Resources><Color x:Key=\"Own\">Red</Color></Application.Resources></Application>",
            ["App/Page.xaml"] =
                "<local:MyWindow xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" xmlns:local=\"clr-namespace:Demo\">"
                + "<TextBlock Style=\"{DynamicResource TitleStyle}\"/>"
                + "</local:MyWindow>",
        });

        Assert.Contains(r.Findings, f => f.Kind == FindingKind.DanglingDynamic && f.Key == "TitleStyle");
    }

    // ── 兩個集合本身 ────────────────────────────────────────────────────

    [Theory]
    [InlineData(AvNs, "Avalonia")]
    [InlineData(XfNs, "Xamarin")]
    public void A_file_whose_prefixed_root_declares_the_framework_as_default_counts_as_that_framework(string ns, string which)
    {
        var s = ScanOne("Prefixed.xaml",
            $"<cont:BaseWindow xmlns=\"{ns}\" {X9} xmlns:cont=\"clr-namespace:Demo\"><TextBlock/></cont:BaseWindow>");

        var set = which == "Avalonia" ? s.AvaloniaFiles : s.XamarinFormsFiles;
        Assert.Contains(Path.Combine(_dir.FullName, "Prefixed.xaml"), set);
    }

    [Theory]
    [InlineData(AvNs, "Avalonia")]
    [InlineData(XfNs, "Xamarin")]
    public void A_root_written_in_the_framework_namespace_through_a_prefix_still_counts(string ns, string which)
    {
        // ⚠ 這兩條守的是「不要把修法簡化成只讀預設命名空間」：這裡沒有預設命名空間，
        //   框架是靠前綴綁上去的，根元素自己就住在框架的命名空間裡。
        var s = ScanOne("ByPrefix.xaml",
            $"<fw:Window xmlns:fw=\"{ns}\" {X9}><TextBlock/></fw:Window>");

        var set = which == "Avalonia" ? s.AvaloniaFiles : s.XamarinFormsFiles;
        Assert.Contains(Path.Combine(_dir.FullName, "ByPrefix.xaml"), set);
    }

    [Fact]
    public void A_plain_WPF_file_is_in_neither_set()
    {
        var s = ScanOne("Wpf.xaml",
            "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"><TextBlock/></Window>");

        Assert.Empty(s.AvaloniaFiles);
        Assert.Empty(s.XamarinFormsFiles);
    }
}
