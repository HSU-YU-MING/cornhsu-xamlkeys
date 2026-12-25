using System.Text.RegularExpressions;

namespace XamlKeys.Core;

/// <summary>
/// 掃描範圍內的專案，以及每個專案是「應用程式」還是「函式庫」。
///
/// **為什麼這件事是生死攸關的**（2026-11-14 外部語料實測）：
/// 本工具原本假設掃到的是一個應用程式。函式庫（HandyControl、MahApps、wpfui、
/// MaterialDesignInXamlToolkit —— 七個外部專案裡有四個）把每一條假設都打破：
/// 它們的資源字典是**給使用者合併的**，不是自己合併的。結果是
///   - orphan-dictionary：HandyControl 140 筆、MaterialDesign 103 筆（全部假的）
///   - unused：MaterialDesign 3372 個鍵裡報了 1767 個（那些鍵是它的公開 API）
///   - out-of-scope：wpfui 1339 筆（使用者會合併哪幾本，我們不可能知道）
///
/// 所以：函式庫專案不報 unused 與 orphan，作用域也放寬成整個專案。
/// </summary>
public sealed partial class ProjectIndex
{
    private readonly List<(string Dir, bool IsApplication, bool IsWinUi)> _projects = [];

    /// <summary>.vcxproj 專案的目錄（C++/WinRT）。它們的 .cpp／.h 也要讀（見 CSharpScanner 的 C++ 前處理）。</summary>
    public HashSet<string> CppProjectDirs { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>UWP（系統內建的 Windows.UI.Xaml）專案的目錄：<c>&lt;TargetPlatformIdentifier&gt;UAP</c>，或 C++ 的 <c>&lt;ApplicationType&gt;Windows Store</c>。</summary>
    /// <remarks>規則 100：UWP 平台自己的佈景資源在 Windows SDK 的 generic.xaml 裡，不在樹裡、也不在 WinUI 的清單裡。</remarks>
    public HashSet<string> UwpProjectDirs { get; } = new(StringComparer.OrdinalIgnoreCase);

    public ProjectIndex(string root, IEnumerable<string> projectFiles, IEnumerable<string> xamlFiles)
    {
        var xamlByDir = xamlFiles.ToLookup(f => Path.GetDirectoryName(Path.GetFullPath(f)) ?? "",
                                           StringComparer.OrdinalIgnoreCase);
        var fullRoot = Path.GetFullPath(root);
        var notALink = SourceResolver.NewLinkCache();

        foreach (var proj in projectFiles)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(proj));
            if (dir is null) continue;

            _projects.Add((dir, IsApplicationProject(proj, dir, xamlByDir), IsWinUiProject(proj, fullRoot, notALink)));
            if (proj.EndsWith(".vcxproj", StringComparison.OrdinalIgnoreCase)) CppProjectDirs.Add(dir);
            try
            {
                var t = File.ReadAllText(proj);
                if (t.Contains("<TargetPlatformIdentifier>UAP", StringComparison.OrdinalIgnoreCase)
                    || t.Contains("<ApplicationType>Windows Store", StringComparison.OrdinalIgnoreCase))
                    UwpProjectDirs.Add(dir);
            }
            catch (IOException) { }
        }

        // 最深的目錄排前面：巢狀專案要先比對到自己，不是父專案
        _projects.Sort((a, b) => b.Dir.Length.CompareTo(a.Dir.Length));

        // ⚠ 依目錄建索引（2026-12-25 資安掃描 F25）：以前「這個檔屬於哪個專案」每問一次就把所有專案走一遍、
        //   每個都組一次字串，而每個引用要問好幾次 —— 引用數 × 專案數。現在從檔案往上一層一層查表，
        //   第一個查到的就是最深的那個專案目錄（跟「最深的排前面、第一個是前綴的」同一個答案）。
        //   同一個目錄有兩個專案檔時，表裡留排序後的第一個（舊的線性掃描也是拿到那一個）。
        foreach (var p in _projects)
        {
            if (p.IsApplication) _appDirs.Add(p.Dir);
            if (p.IsWinUi) _winUiDirs.Add(p.Dir);
            // 以分隔符結尾的目錄（磁碟根）在舊寫法裡從來比對不到（dir + 分隔符 會變成兩個分隔符），照舊不收
            if (!EndsWithSeparator(p.Dir)) _byDir.TryAdd(p.Dir, p);
        }

        // <ProjectReference>：哪些專案在建置上連在一起（見 Related）
        foreach (var proj in projectFiles)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(proj));
            if (dir is null) continue;
            string text;
            try { text = File.ReadAllText(proj); }
            catch (IOException) { continue; }
            foreach (System.Text.RegularExpressions.Match m in
                     System.Text.RegularExpressions.Regex.Matches(text, """<ProjectReference\s+Include\s*=\s*"([^"]+)"""))
            {
                // ⚠ 這裡讀的是專案檔的原始文字，不是剖析過的 XML：Include 裡可以有真的 NUL 字元，
                //   Path.GetFullPath 會丟 ArgumentException，整次稽核當掉（2026-12-25 資安掃描 F8）。那條邊不認，其他照常。
                string? target;
                try { target = Path.GetDirectoryName(Path.GetFullPath(Path.Combine(dir, m.Groups[1].Value.Replace('\\', Path.DirectorySeparatorChar)))); }
                catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
                if (target is null) continue;
                AddEdge(_references, dir, target);   // dir 參考 target
                AddEdge(_referencedBy, target, dir);
            }
        }

        HasAnyApplication = _projects.Any(p => p.IsApplication);
        // 連一個 csproj 都沒有時（純資源資料夾、sparse clone），無從判斷 ——
        // 退回「當成應用程式」，因為那是比較常見的掃描對象。
        if (_projects.Count == 0) HasAnyApplication = true;
    }

    public bool HasAnyApplication { get; }


    public int ProjectCount => _projects.Count;
    public int ApplicationCount => _projects.Count(p => p.IsApplication);

    /// <summary>這個檔屬於應用程式專案嗎？找不到所屬專案時當成應用程式（保守：維持完整檢查）。</summary>
    /// <summary>這個專案目錄是應用程式嗎？／是 WinUI 嗎？（給「連結進專案」的檔用，見 Analyzer.Context.ProjectOfFile）</summary>
    public bool IsApplicationDir(string dir) => _appDirs.Contains(dir);
    public bool IsWinUiDir(string dir) => _winUiDirs.Contains(dir);

    private readonly Dictionary<string, (string Dir, bool IsApplication, bool IsWinUi)> _byDir = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _appDirs = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _winUiDirs = new(StringComparer.OrdinalIgnoreCase);

    private static bool EndsWithSeparator(string dir) =>
        dir.EndsWith(Path.DirectorySeparatorChar) || dir.EndsWith(Path.AltDirectorySeparatorChar);

    /// <summary>檔案所屬的（最深的）專案；沒有就是 null。從檔案所在的目錄往上查表。</summary>
    private (string Dir, bool IsApplication, bool IsWinUi)? ProjectOf(string file)
    {
        if (_byDir.Count == 0) return null;
        for (var dir = Path.GetDirectoryName(Path.GetFullPath(file)); dir is not null; dir = Path.GetDirectoryName(dir))
            if (_byDir.TryGetValue(dir, out var p)) return p;
        return null;
    }

    public bool IsInApplication(string file) =>
        ProjectOf(file) is { } p ? p.IsApplication : _projects.Count == 0;

    /// <summary>
    /// 這個檔所在的專案是 WinUI 嗎？
    ///
    /// ⚠ 必須**逐專案**問，不能問「這棵樹裡有沒有 WinUI 專案」。
    /// 實測（ModernWpf）：那是一個 WPF 函式庫，但 repo 裡有一個
    /// `tools/theme-shadow/WinUIReferenceCapture` 輔助工具寫了 `<UseWinUI>true</UseWinUI>` ——
    /// 一個 csproj 就把整次掃描的合併優先序翻過來，shadowed 的贏家與輸家全部對調。
    /// </summary>
    public bool IsInWinUi(string file) => ProjectOf(file)?.IsWinUi ?? false;

    /// <summary>規則 91：不屬於任何專案的檔，往上找到第一個「底下有專案」的資料夾 —— 那些專案全是 WinUI 嗎？</summary>
    /// <remarks>⚠ 2026-11-15 第十四輪 Windows-universal-samples：<c>Samples/ContentIndexer/shared/xaml/</c> 裡有幾頁是沒人收的舊副本
    ///   （cs 專案用自己資料夾裡那份），同一個範例的 cs、cpp 專案都是 UWP。舊版把這種檔當 WPF，
    ///   <c>ApplicationPageBackgroundThemeBrush</c> 這種 UWP 內建的鍵就被報成懸空（11 筆）。</remarks>
    public bool NearestProjectsAreWinUi(string file)
    {
        // 每個目錄「自己或底下有沒有專案、是不是全是 WinUI」先算好一次（F25：以前每一層都把所有專案走一遍）
        if (_underDir is null)
        {
            _underDir = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in _projects)
                for (var a = p.Dir; a is not null; a = Path.GetDirectoryName(a))
                {
                    // 舊寫法對以分隔符結尾的目錄（磁碟根）只認「就是它」，不認它底下的
                    if (EndsWithSeparator(a) && !string.Equals(a, p.Dir, StringComparison.OrdinalIgnoreCase)) continue;
                    _underDir[a] = (_underDir.TryGetValue(a, out var all) ? all : true) && p.IsWinUi;
                }
        }

        for (var dir = Path.GetDirectoryName(Path.GetFullPath(file)); dir is not null; dir = Path.GetDirectoryName(dir))
            if (_underDir.TryGetValue(dir, out var allWinUi)) return allWinUi;
        return false;
    }

    private Dictionary<string, bool>? _underDir;

    /// <summary>這個檔所屬的專案目錄（找不到回 null）。</summary>
    private readonly Dictionary<string, HashSet<string>> _references = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _referencedBy = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _related = new(StringComparer.OrdinalIgnoreCase);

    private static void AddEdge(Dictionary<string, HashSet<string>> map, string a, string b)
    {
        if (!map.TryGetValue(a, out var set)) map[a] = set = new(StringComparer.OrdinalIgnoreCase);
        set.Add(b);
    }

    /// <summary>
    /// 這個專案參考的（可遞移）、參考這個專案的（可遞移），加上自己。**不含兄弟**：兩個專案只是參考同一個函式庫，不算相關。
    /// </summary>
    /// <remarks>
    /// ⚠ 「C# 讓它算有人用」的規則要限在這個範圍，不能是整棵樹、也不能只有自己：
    ///   maui-samples 的 231 個範例彼此獨立，一個範例的字串不能赦免另一個的鍵；
    ///   但 Flow Launcher 的主題檔在 App 專案、讀它們的 Theme.cs 在 Flow.Launcher.Core（App 參考它）——
    ///   只認同一個專案的話，SystemBG、WindowStyle 這些真的有人讀的鍵會被報成沒人用。
    /// ⚠ 第一版是「任一方向相連」（無向圖的連通塊）：在 monorepo 裡大家都參考同一個共用函式庫，
    ///   於是幾乎整棵樹都「相關」。實測 CommunityToolkit.Maui：範例 App 裡兩個沒人用的鍵，
    ///   被單元測試專案（跟範例只是都參考同一個函式庫）裡碰巧同名的字串救了回去。
    /// </remarks>
    public IReadOnlySet<string> Related(string? projectDir)
    {
        var key = projectDir ?? "";
        if (_related.TryGetValue(key, out var cached)) return cached;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { key };
        foreach (var map in new[] { _references, _referencedBy })
        {
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { key };
            var stack = new Stack<string>();
            stack.Push(key);
            while (stack.Count > 0)
                if (map.TryGetValue(stack.Pop(), out var next))
                    foreach (var n in next)
                        if (visited.Add(n)) { seen.Add(n); stack.Push(n); }
        }
        _related[key] = seen;
        return seen;
    }

    public string? ProjectDirOf(string file) => ProjectOf(file)?.Dir;

    private static bool IsApplicationProject(string proj, string dir, ILookup<string, string> xamlByDir)
    {
        try
        {
            var text = File.ReadAllText(proj);
            var m = OutputTypeRegex().Match(text);
            if (m.Success)
            {
                var t = m.Groups["t"].Value.Trim();
                // WinExe／Exe = 應用程式；Library（或沒寫）= 函式庫
                // ⚠ AppContainerExe 是 UWP 應用程式的寫法（2026-11-15 第十輪 Windows-universal-samples）。
                //   不認的話，每個 UWP App 都被當成函式庫：懸空降到 warn、unused 不判。
                if (t.Equals("WinExe", StringComparison.OrdinalIgnoreCase)
                    || t.Equals("Exe", StringComparison.OrdinalIgnoreCase)
                    || t.Equals("AppContainerExe", StringComparison.OrdinalIgnoreCase)) return true;
                if (t.Equals("Library", StringComparison.OrdinalIgnoreCase)) return false;
            }
            // C++：<ConfigurationType>Application</ConfigurationType>；DynamicLibrary／StaticLibrary 是函式庫
            var ct = ConfigurationTypeRegex().Match(text);
            if (ct.Success)
                return ct.Groups["t"].Value.Trim().Equals("Application", StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException) { /* 讀不到就靠 App.xaml 判斷 */ }

        // 退路：專案目錄底下有 App.xaml／Application 根元素
        foreach (var f in xamlByDir[dir])
            if (Path.GetFileName(f).Equals("App.xaml", StringComparison.OrdinalIgnoreCase)) return true;

        return false;
    }

    /// <summary>WinUI 3／UWP 專案的辨識：csproj 的宣告，不是 XAML 的寫法。</summary>
    private static bool IsWinUiProject(string proj, string fullRoot, Dictionary<string, bool> notALink)
    {
        // C++ 能寫 XAML 的只有 UWP／WinUI（WPF 沒有 C++ 的 XAML）。
        // ⚠ 2026-11-15 第八輪 Windows Terminal：舊版只讀 .csproj，C++ 專案的 XAML 被當成 WPF，
        //   WinUI 的 TextFillColorPrimaryBrush 等 78 筆變成 external。
        if (proj.EndsWith(".vcxproj", StringComparison.OrdinalIgnoreCase)) return true;
        // VB 的 UWP 專案照 csproj 的方式判（TargetPlatformIdentifier UAP），往下走
        try
        {
            var text = File.ReadAllText(proj);
            if (HasWinUiMarker(text)) return true;
            // 專案檔自己寫明 WPF 的就是 WPF，不看上層的 Directory.Build.props
            if (text.Contains("<UseWPF>true</UseWPF>", StringComparison.OrdinalIgnoreCase)) return false;

            // 規則 84：MSBuild 會自動匯入**最近的** Directory.Build.props（往上找，找到第一個就停）。
            // ⚠ 2026-11-15 第十二輪 DevWinUI：<UseWinUI> 寫在 repo 根的 Directory.Build.props，專案檔裡沒有 ——
            //   舊版把整個 WinUI 函式庫當成 WPF，991 筆假懸空（SymbolThemeFontFamily、UseSystemFocusVisuals…）。
            //   只在掃描根底下找。
            var trimmedRoot = fullRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            for (var d = Path.GetDirectoryName(Path.GetFullPath(proj)); d is not null
                 && (string.Equals(d, trimmedRoot, StringComparison.OrdinalIgnoreCase)
                     || d.StartsWith(trimmedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
                 d = Path.GetDirectoryName(d))
            {
                var props = Path.Combine(d, "Directory.Build.props");
                // ⚠ 先過跟合併路徑同一道檢查（2026-12-25 資安掃描 F13）：PR 可以把 Directory.Build.props（或中間任一層資料夾）
                //   做成連結 —— 指到 /dev/zero 讀到記憶體不足、指到管線卡到逾時、Windows 上指到 \\主機\分享 送出 NTLM。
                //   是連結就當成這一層沒有，照 MSBuild 的規矩繼續往上找（連結裡的內容一律跳過，SECURITY.md）。
                if (!SourceResolver.IsPlainPathUnder(trimmedRoot, props, notALinkCache: notALink) || !File.Exists(props)) continue;
                return HasWinUiMarker(File.ReadAllText(props));
            }
            return false;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static bool HasWinUiMarker(string text)
    {
        {
            // ⚠ 2026-11-15 第七輪 Uno Chefs：Uno 的單一專案格式只寫 <Project Sdk="Uno.Sdk">（UnoFeatures 帶進 WinUI），
            //   csproj 裡沒有 UseWinUI 也沒有 Microsoft.UI.Xaml —— 舊版判成 WPF，Uno Material 的清單沒套上，93 筆 external。
            return text.Contains("<UseWinUI>true</UseWinUI>", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Sdk=\"Uno.Sdk", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Microsoft.WindowsAppSDK", StringComparison.OrdinalIgnoreCase)
                || text.Contains("<TargetPlatformIdentifier>UAP", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Microsoft.UI.Xaml", StringComparison.OrdinalIgnoreCase)
                || text.Contains("<UseWinUI Condition=", StringComparison.OrdinalIgnoreCase) && text.Contains(">true</UseWinUI>", StringComparison.OrdinalIgnoreCase);
        }
    }

    [GeneratedRegex(@"<OutputType>(?<t>[^<]*)</OutputType>", RegexOptions.IgnoreCase)]
    private static partial Regex OutputTypeRegex();

    [GeneratedRegex(@"<ConfigurationType>(?<t>[^<]*)</ConfigurationType>", RegexOptions.IgnoreCase)]
    private static partial Regex ConfigurationTypeRegex();
}
