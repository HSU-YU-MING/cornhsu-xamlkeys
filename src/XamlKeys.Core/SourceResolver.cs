using System.Text.RegularExpressions;

namespace XamlKeys.Core;

/// <summary>Source 字串解析的結果。</summary>
public readonly record struct SourceResolution(string? Path, string? ExternalReason, string? Assembly)
{
    public bool IsExternal => Path is null;
}

/// <summary>
/// 把 <c>&lt;ResourceDictionary Source="…"/&gt;</c> 的字串解析成磁碟上的檔案。
///
/// ⚠ 這是本工具最大的假警報來源。解析不到的時候**一定要回 external**，
/// 不能當成「這本字典是空的」—— 把 HandyControl 的字典當空的，專案裡每一個
/// 引用它的鍵的地方都會變成懸空，工具第一天就被關掉。
/// </summary>
public sealed partial class SourceResolver
{
    private readonly string _root;
    /// <summary>組件名（不分大小寫） → 用這個組件名的專案目錄（可能不只一個）。由掃描範圍內的 *.csproj 推出來。</summary>
    /// <remarks>⚠ 2026-11-15 第七輪：WPF-Samples 有兩個專案都叫 ExpenseIt9（入門教學與完整範例）。
    ///   舊版一個名字只記一個目錄（後讀到的蓋掉先讀到的），入門教學的 App.xaml 合併
    ///   /ExpenseIt9;component/Styles.xaml 時接到了另一個專案的 Styles.xaml —— 報出 10 筆假 out-of-scope。
    ///   同名時先用**引用所在的那個專案**。</remarks>
    private readonly Dictionary<string, List<string>> _assemblies;

    public SourceResolver(string root, IEnumerable<string> projectFiles,
                          IReadOnlyDictionary<string, string>? externalDictionaries = null)
        : this(root, projectFiles, externalDictionaries, Directory.Exists) { }

    /// <param name="directoryProbe">externalDictionaries 的目錄檢查。測試換成記錄器，確認範圍外的目錄從來沒被查過。</param>
    internal SourceResolver(string root, IEnumerable<string> projectFiles,
                            IReadOnlyDictionary<string, string>? externalDictionaries,
                            Func<string, bool> directoryProbe)
    {
        _root = Path.GetFullPath(root);
        _assemblies = new(StringComparer.OrdinalIgnoreCase);

        foreach (var proj in projectFiles)
        {
            // 預設組件名＝csproj 檔名。AssemblyName 被覆寫的情形在這裡讀一次，
            // 讀不到就退回檔名（退回只會讓解析失敗 → external，不會誤判成找到）。
            var dir = Path.GetDirectoryName(Path.GetFullPath(proj));
            if (dir is null) continue;

            var name = Path.GetFileNameWithoutExtension(proj);
            try
            {
                var text = File.ReadAllText(proj);
                var m = AssemblyNameRegex().Match(text);
                // ⚠ 2026-11-15 第十二輪 DevWinUI：<AssemblyName>$(BaseNamespace)</AssemblyName> —— 屬性在別的檔裡、展不開。
                //   照字面記成「$(BaseNamespace)」的話，ms-appx:///DevWinUI/… 永遠對不上；退回檔名（DevWinUI.csproj → DevWinUI）。
                if (m.Success && m.Groups["n"].Value.Trim() is { Length: > 0 } overridden && !overridden.Contains("$("))
                    name = overridden;
            }
            catch (IOException) { /* 讀不到就用檔名 */ }

            if (!_assemblies.TryGetValue(name, out var dirs)) _assemblies[name] = dirs = [];
            if (!dirs.Contains(dir, StringComparer.OrdinalIgnoreCase)) dirs.Add(dir);
            ReadLinks(proj, dir);
        }

        // config 的 externalDictionaries：把第三方組件的字典指到磁碟上的目錄。
        // ⚠ 這會讓原本 external 的合併邊變成可解析的，覆蓋率與 unused 的可信度都跟著升級，
        //   所以它算「非預設設定」，要出現在 summary.configOverrides。
        //   相對路徑以掃描根為基準；指不到的目錄**不是**錯誤（維持 external），
        //   但也不會悄悄成功 —— 解析失敗照舊會記成 external 並拉低覆蓋率。
        if (externalDictionaries is null) return;

        // ⚠ 只收**掃描根底下**的目錄（例如 vendored 的函式庫副本）。
        //   config 是從被掃的 repo 自動撿的 —— 對方可以寫 "path": "\\attacker\share"，
        //   光是 Directory.Exists 就會發出 SMB 連線。範圍外的目錄本來也沒有作用：
        //   這支工具只解析掃描根底下的 XAML，指過去的檔讀不到，照舊是 external。
        //   （2026-11-15 由自動安全審查指出；舊文件的範例 "../packages/…" 從來沒有生效過。）
        foreach (var (assembly, path) in externalDictionaries)
        {
            var dir = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(_root, path));
            if (!IsAllowed(dir + Path.DirectorySeparatorChar + "_")) continue;
            if (directoryProbe(dir)) _assemblies[assembly] = [dir];
        }
    }

    /// <summary>用這個組件名的專案目錄（沒有就是空的）。</summary>
    public IReadOnlyList<string> ProjectDirsOfAssembly(string assembly) =>
        _assemblies.TryGetValue(assembly, out var dirs) ? dirs : [];

    /// <summary>用這個組件名的專案目錄：引用所在的那個專案排第一（最深的優先），其餘照讀到的順序。</summary>
    private IEnumerable<string> AssemblyDirs(string assembly, string containingFile)
    {
        if (!_assemblies.TryGetValue(assembly, out var dirs)) return [];
        if (dirs.Count == 1) return dirs;
        var full = Path.GetFullPath(containingFile);
        return dirs.OrderByDescending(d => full.StartsWith(d + Path.DirectorySeparatorChar, PathComparison) ? d.Length : -1);
    }

    /// <summary>
    /// 只認**掃描根底下**的路徑，而且從掃描根到它的每一段都不是符號連結或目錄接合點。
    /// </summary>
    /// <remarks>
    /// ⚠ 這支工具會在 CI 上掃別人的 repo。合併路徑與 csproj 的 Include 都是對方寫的：
    ///   <c>Source="\\attacker\share\x.xaml"</c> 或 <c>&lt;Page Include="\\attacker\share\x.xaml" Link="…"&gt;</c>
    ///   一旦拿去查檔案存不存在，Windows runner 會向那台主機發 SMB 連線、送出 NTLM 認證；
    ///   絕對路徑則會讀到掃描範圍外的檔（內容的鍵名可能出現在報告裡）。
    ///   Path.GetFullPath 只是字串運算、不碰網路 —— 存在與否的檢查一定要先過這一關。
    ///   2026-11-15 加 csproj Link 時由自動安全審查指出；XAML 的 Source 從第一版就有同樣的洞，一起補。
    /// </remarks>
    private bool Exists(string full) => IsAllowed(full) && Probe(full);

    /// <summary>真正去查檔案系統的那一步。測試換成記錄器，確認範圍外的路徑**從來沒被查過**。</summary>
    internal Func<string, bool> Probe { get; set; } = File.Exists;

    /// <summary>讀一段路徑自己的屬性（不跟著連結走）。測試換掉它來模擬「讀不到」。</summary>
    internal Func<string, FileAttributes> Attributes { get; set; } = File.GetAttributes;

    private bool IsAllowed(string full) => IsPlainPathUnder(_root, full, IsLink, _notALink);

    /// <summary>
    /// 被掃的 repo 寫的路徑，碰檔案系統之前的那道檢查：只認 <paramref name="root"/> 底下、根之後沒有冒號、
    /// 從根到它的每一段都不是符號連結或目錄接合點（讀不到屬性就當成是）。
    /// </summary>
    /// <remarks>
    /// 2026-12-25 資安掃描（F2、F13、F31）抓到三個地方沒有走這道檢查：code-behind 的候選、
    /// <c>Directory.Build.props</c>、被掃的樹裡自動撿到的 <c>xamlkeys.config.json</c>。三個都是被掃的 repo
    /// 放得進連結的位置，連過去就讀到根外面（Windows 上指到 \\主機\分享 還會送出 NTLM 認證）。
    /// 它們現在都呼叫這一支，規則只有一份。
    /// </remarks>
    internal static bool IsPlainPathUnder(string root, string full, Func<string, bool>? isLink = null,
                                          Dictionary<string, bool>? notALinkCache = null)
    {
        isLink ??= DefaultIsLink;
        root = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);   // 呼叫端給的是完整路徑
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, PathComparison)) return false;

        // 根之後不能有冒號：Windows 的替代資料流（x.xaml:s）與 Themes::$INDEX_ALLOCATION 會繞過逐段檢查
        if (full.IndexOf(':', root.Length + 1) >= 0) return false;

        // ⚠ 字串在範圍內，不代表檔案在範圍內：中間任何一段是符號連結或目錄接合點，就可能指到範圍外
        //   （包括 \\主機\分享）。只讀那一段**自己**的屬性 —— 不跟著連結走 —— 是連結就整條不碰。
        //   README 本來就寫「連結裡的內容會被跳過」，這裡讓存在檢查也守同一條。
        var cur = root;
        foreach (var part in full[(root.Length + 1)..].Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            cur = cur + Path.DirectorySeparatorChar + part;
            bool ok;
            if (notALinkCache is null) ok = !isLink(cur);
            else if (!notALinkCache.TryGetValue(cur, out ok)) notALinkCache[cur] = ok = !isLink(cur);
            if (!ok) return false;
        }
        return true;
    }

    /// <summary>字串上 <paramref name="full"/> 在 <paramref name="root"/> 底下嗎（比較方式跟著檔案系統）。不碰磁碟。</summary>
    internal static bool IsUnder(string root, string full)
    {
        root = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full.StartsWith(root + Path.DirectorySeparatorChar, PathComparison);
    }

    /// <remarks>
    /// ⚠ 呼叫端（<see cref="IsPlainPathUnder"/>）是**由外往內**一段一段問的：先問上層、最後才問檔案本身。
    ///   反過來先問最深那一段的話，作業系統解析那條路徑時已經穿過上面那個（可能指到 \\主機\分享 的）連結了。
    ///   不存在算「不是連結」（後面每一段也都不存在）；存在但讀不出屬性的，當成是連結（拒絕）。
    /// </remarks>
    internal static bool DefaultIsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return true; }
    }

    /// <summary>路徑比較跟著檔案系統走：Windows／macOS 不分大小寫，其他分。
    /// ⚠ 在 Linux 上一律不分大小寫的話，/repo 與 /REPO 是兩個目錄卻會被當成同一個，
    ///   快取裡 themes（真目錄）的結果也會被拿去當 Themes（連結）的答案。</summary>
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly Dictionary<string, bool> _notALink = NewLinkCache();

    /// <summary>「這一段不是連結」的快取。比較方式跟著檔案系統（見 <see cref="PathComparison"/>）。</summary>
    internal static Dictionary<string, bool> NewLinkCache() =>
        new(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    /// <summary>這一段是不是連結。**判不出來就當成是**（fail closed）：只有「不存在」才算不是。</summary>
    private bool IsLink(string path)
    {
        try { return (Attributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return true; }
    }

    /// <summary>
    /// csproj 裡從別處連結進來的 XAML：(專案目錄, 連結後的相對路徑) → 實際的檔。
    /// </summary>
    /// <remarks>
    /// ⚠ 2026-11-15 實測 PowerToys：QuickAccess 用
    ///   <c>&lt;Page Include="..\Settings.UI\SettingsXAML\Styles\Button.xaml"&gt;&lt;Link&gt;Resources\Styles\Button.xaml&lt;/Link&gt;&lt;/Page&gt;</c>
    ///   借用設定頁的樣式，App.xaml 寫 <c>Source="/Resources/Styles/Button.xaml"</c> —— 那個路徑在磁碟上不存在，
    ///   只存在於建置後的套件裡。Link 可以是屬性也可以是子元素。
    ///   Include 有萬用字元或 $(屬性) 的靜態算不出來 —— 那種路徑在磁碟上不存在，Linked() 的 File.Exists 會擋掉，不猜。
    /// </remarks>
    private readonly Dictionary<(string Project, string Link), string> _links = [];

    private void ReadLinks(string proj, string dir)
    {
        if (LoadProjectXml(proj) is not { } doc) return;

        var props = ReadProperties(doc, dir);
        foreach (var item in doc.Descendants())
        {
            var include = item.Attribute("Include")?.Value;
            if (include is null) continue;
            if (include.Contains("$(")) include = ExpandProperties(include, props);
            if (!include.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)
                && !include.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase)) continue;

            var link = item.Attribute("Link")?.Value
                    ?? item.Elements().FirstOrDefault(e => e.Name.LocalName == "Link")?.Value;
            if (string.IsNullOrWhiteSpace(link))
            {
                // 規則 101：沒寫 Link、但檔在專案資料夾外（C++ 專案常這樣：<Page Include="..\shared\Scenario7.xaml" />）——
                // 它還是這個專案編譯的檔：只記「屬於誰」，不替它編一個解析得到的路徑（那個路徑我們不知道）。
                // ⚠ 2026-11-16 第十六輪 Windows-universal-samples 的 SimpleInk：shared 頁面只由 cpp 專案這樣收，認不出是 UWP 頁面。
                var member = Path.GetFullPath(Path.Combine(dir, include.Replace('\\', Path.DirectorySeparatorChar)));
                if (!_linkedInto.TryGetValue(member, out var owners)) _linkedInto[member] = owners = [];
                if (!owners.Contains(dir, StringComparer.OrdinalIgnoreCase)) owners.Add(dir);
                continue;
            }

            // <AvaloniaResource Include="..\Other\Controls\**\*.axaml"><Link>Controls\%(RecursiveDir)%(Filename)%(Extension)</Link>
            // ⚠ 2026-11-15 第八輪 Dock：Simple 主題的 /Controls/ControlStrings.axaml 是從 Fluent 主題這樣連過來的。
            //   只認這一種形狀：萬用字元只在 Include 的最後兩段（**\*.ext 或 *.ext），Link 是「固定前綴＋%(RecursiveDir)%(Filename)%(Extension)」。
            if (link.Contains("%("))
            {
                if (WildcardLink(include, link) is { } w)
                {
                    // 依專案目錄分組、同一條只記一次（2026-12-25 資安掃描 F11：以前每一個解析不到的合併都把整棵樹的萬用字元連結走一遍）
                    if (!_wildcardLinks.TryGetValue(dir, out var forProject))
                        _wildcardLinks[dir] = forProject = [];
                    var entry = (w.LinkPrefix,
                        Path.GetFullPath(Path.Combine(dir, w.IncludeBase.Replace('\\', Path.DirectorySeparatorChar))),
                        w.Extension, w.Recursive);
                    if (_wildcardSeen.Add((dir, entry.LinkPrefix, entry.Item2, entry.Extension, entry.Recursive)))
                        forProject.Add(entry);
                }
                continue;
            }

            var target = Path.GetFullPath(Path.Combine(dir, include.Replace('\\', Path.DirectorySeparatorChar)));
            AddLink(dir, link, target);
        }

        // 規則 95：共用專案 <Import Project="…\X.projitems" Label="Shared"/> —— 裡面的 XAML 編進匯入它的專案，
        // 路徑是相對於 .projitems 所在的資料夾（App.xaml 寫 Source="Views/Styles/…" 就是那個路徑）。
        // ⚠ 2026-11-15 第十五輪 NuGetPackageExplorer：WinUI 頭專案匯入 NugetPackageExplorer.Shared.Legacy.projitems，
        //   13 本樣式字典全在共用專案裡 —— 舊版一本都解析不到，覆蓋率 50%，213 筆 external。
        // ⚠ 同一個 .projitems 只讀一次（2026-12-25 資安掃描 F18）：以前每個 <Import> 都重讀、重剖析一次，
        //   一個專案檔寫 N 次同一個 Import、那個檔有 M 大，就是 N × M。讀出來的 (Link, 檔) 留著，換專案只重新登記。
        var imported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var import in doc.Descendants().Where(e => e.Name.LocalName == "Import"))
        {
            var project = import.Attribute("Project")?.Value;
            if (project is null || !project.EndsWith(".projitems", StringComparison.OrdinalIgnoreCase)) continue;
            if (project.Contains("$(")) project = ExpandProperties(project, props);
            if (project.Contains("$(")) continue;
            string itemsFile;
            try { itemsFile = Path.GetFullPath(Path.Combine(dir, project.Replace('\\', Path.DirectorySeparatorChar))); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            if (!imported.Add(itemsFile) || !Exists(itemsFile)) continue;
            ReadSharedItems(itemsFile, dir);
        }
    }

    /// <summary>讀過的 .projitems → 它裡面的 (Link, 實際的檔)。</summary>
    private readonly Dictionary<string, List<(string Link, string Target)>> _sharedItems = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 讀專案檔（.csproj／.vbproj／.projitems）成 XML。讀不了、有 DTD、巢狀太深都回 null（呼叫端當成沒有連結）。
    /// </summary>
    /// <remarks>
    /// ⚠ 專案檔跟 XAML 一樣是**別人的 repo** 裡的檔（CI 上掃 PR）。0.6.0 以前這裡用 <c>XDocument.Load(path)</c>，
    ///   預設設定會展開內部 DTD 實體 —— 2026-12-24 稽核實測：<c>Link="&amp;lnk;"</c> 真的被解成實體的值。
    ///   跟 XamlScanner 同一套鎖法：DtdProcessing.Prohibit、XmlResolver = null、先量深度再載入。
    ///   MSBuild 自己也不收 DTD，所以合法的專案檔不會因此讀不進來。
    /// ⚠ 被拒的專案檔不算進 parseErrors：它不是被稽核的 XAML。後果是它的 Link／共用專案沒被認出來，
    ///   那些合併會變成解析不到 —— 在合併解析率（exit 3 那道門）上看得到，不是安靜的。
    /// </remarks>
    internal static System.Xml.Linq.XDocument? LoadProjectXml(string path)
    {
        var settings = new System.Xml.XmlReaderSettings
        {
            DtdProcessing = System.Xml.DtdProcessing.Prohibit,
            XmlResolver = null,
            CloseInput = true,
        };
        try
        {
            // ⚠ 自己開檔再交串流，不要交路徑字串（2026-12-25 資安掃描 F32）：XmlReader.Create(string) 把路徑當 URI 解，
            //   檔名裡的 %2F／%5C 會被解碼成分隔符 —— 開到的是另一個檔，而 Exists 那道檢查查的是字面上的這一個。
            using (var probe = System.Xml.XmlReader.Create(File.OpenRead(path), settings))
                while (probe.Read())
                    if (probe.NodeType == System.Xml.XmlNodeType.Element && probe.Depth >= XamlScanner.MaxElementDepth)
                        return null;

            using var reader = System.Xml.XmlReader.Create(File.OpenRead(path), settings);
            return System.Xml.Linq.XDocument.Load(reader);
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void ReadSharedItems(string itemsFile, string importingDir)
    {
        if (!_sharedItems.TryGetValue(itemsFile, out var items))
        {
            _sharedItems[itemsFile] = items = [];
            if (LoadProjectXml(itemsFile) is not { } doc) return;

            var itemsDir = Path.GetDirectoryName(itemsFile)!;
            var props = ReadProperties(doc, itemsDir);
            foreach (var item in doc.Descendants())
            {
                var include = item.Attribute("Include")?.Value;
                if (include is null) continue;
                if (include.Contains("$(")) include = ExpandProperties(include, props);
                if (include.Contains("$(") || include.Contains('*')) continue;
                if (!include.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)
                    && !include.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase)) continue;

                string target;
                try { target = Path.GetFullPath(Path.Combine(itemsDir, include.Replace('\\', Path.DirectorySeparatorChar))); }
                catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
                var link = item.Attribute("Link")?.Value
                        ?? item.Elements().FirstOrDefault(e => e.Name.LocalName == "Link")?.Value
                        ?? Path.GetRelativePath(itemsDir, target);
                items.Add((link, target));
            }
        }

        foreach (var (link, target) in items) AddLink(importingDir, link, target);
    }

    private void AddLink(string dir, string link, string target)
    {
        _links[(dir, NormalizeLink(link))] = target;
        if (!_linkedInto.TryGetValue(target, out var projects)) _linkedInto[target] = projects = [];
        if (!projects.Contains(dir, StringComparer.OrdinalIgnoreCase)) projects.Add(dir);
    }

    /// <summary>用 Link 把這個檔（絕對路徑）連進去的專案目錄。</summary>
    public IReadOnlyList<string> LinkedInto(string file) =>
        _linkedInto.TryGetValue(Path.GetFullPath(file), out var p) ? p : [];

    /// <summary>檔案（絕對路徑） → 用 Link 把它連進去的專案目錄。連結進來的檔，根目錄形式的 Source 要從那些專案解析。</summary>
    private readonly Dictionary<string, List<string>> _linkedInto = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 同一個專案檔裡宣告的屬性，只認三種值：字面路徑、<c>$(MSBuildThisFileDirectory)</c>／<c>$(MSBuildProjectDirectory)</c>、
    /// 以及 <c>$([MSBuild]::GetDirectoryNameOfFileAbove($(MSBuildThisFileDirectory), 檔名))</c>（往上找到那個檔所在的目錄）。
    /// </summary>
    /// <remarks>
    /// ⚠ 2026-11-15 第十輪 Windows-universal-samples：每個範例專案都寫
    ///   <c>&lt;SharedContentDir&gt;$([MSBuild]::GetDirectoryNameOfFileAbove($(MSBuildThisFileDirectory), LICENSE))\SharedContent&lt;/SharedContentDir&gt;</c>，
    ///   App.xaml、Styles.xaml 都從那裡連結進來 —— 不展開的話 391 筆 external、覆蓋率 61%、exit 3。
    /// ⚠ 往上找只在**掃描根底下**，存在檢查一律走 <see cref="Exists"/>（安全閘門）。算不出來的屬性就不展開（維持 external）。
    /// </remarks>
    private Props ReadProperties(System.Xml.Linq.XDocument doc, string projectDir)
    {
        var props = new Props
        {
            ["MSBuildThisFileDirectory"] = projectDir + Path.DirectorySeparatorChar,
            ["MSBuildProjectDirectory"] = projectDir,
        };
        foreach (var group in doc.Descendants().Where(e => e.Name.LocalName == "PropertyGroup"))
            foreach (var p in group.Elements())
            {
                if (p.HasElements || p.Attribute("Condition") is not null) continue;
                var raw = p.Value.Trim();
                if (raw.Length == 0) continue;
                if (EvaluateProperty(raw, props, projectDir) is { } value) props[p.Name.LocalName] = value;
            }
        return props;
    }

    private string? EvaluateProperty(string raw, Props props, string projectDir)
    {
        var m = FileAboveRegex().Match(raw);
        if (m.Success)
        {
            var file = m.Groups["f"].Value.Trim();
            if (file.Length == 0 || file.IndexOfAny(['/', '\\', '$', '*', ':']) >= 0) return null;
            string? found = null;
            // 往上找：掃描根以外的路徑由 Exists 的安全閘門擋掉（不會真的去碰磁碟）
            for (var d = projectDir; d is not null; d = Path.GetDirectoryName(d))
                if (Exists(Path.Combine(d, file))) { found = d; break; }
            if (found is null) return null;
            raw = found + raw[(m.Index + m.Length)..];
        }
        return raw.Contains("$(") ? ExpandProperties(raw, props) : raw;
    }

    /// <summary>把 $(Name) 換成已知的屬性；不認得的照原樣留著（含「$(」的路徑在磁碟上不存在，解析自然失敗 —— 不猜）。</summary>
    /// <remarks>
    /// ⚠ 展開有上限（2026-12-25 資安掃描 F17）：<c>&lt;B&gt;$(A)$(A)…&lt;/B&gt;&lt;C&gt;$(B)$(B)…&lt;/C&gt;</c> 每一行長度乘十，
    ///   十行就是十億個字 —— 沒有 DTD 的 billion laughs，行程記憶體不足直接死掉。
    ///   一次展開的結果超過 <see cref="MaxExpandedLength"/>，或這個檔累計展開超過 <see cref="MaxExpandedPerFile"/>，
    ///   就**不展開**、照原樣留著 <c>$(…)</c>：呼叫端本來就把含 <c>$(</c> 的路徑當成算不出來（維持 external，覆蓋率看得到）。
    ///   真的路徑屬性遠小於這兩個數字。
    /// </remarks>
    private static string ExpandProperties(string text, Props props)
    {
        var length = text.Length;
        foreach (Match m in PropertyRefRegex().Matches(text))
            if (props.TryGetValue(m.Groups["n"].Value, out var v))
            {
                length += v.Length - m.Length;
                if (length > MaxExpandedLength) return text;
            }
        if (length > props.Budget) return text;
        props.Budget -= length;
        return PropertyRefRegex().Replace(text, m => props.TryGetValue(m.Groups["n"].Value, out var v) ? v : m.Value);
    }

    /// <summary>一次展開的結果最多幾個字。Windows 的長路徑上限是 32,767。</summary>
    internal const int MaxExpandedLength = 32_767;

    /// <summary>一個專案檔累計最多展開出幾個字。</summary>
    internal const int MaxExpandedPerFile = 4_000_000;

    /// <summary>一個專案檔的屬性，連同它還剩多少展開的額度。</summary>
    private sealed class Props() : Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        public int Budget = MaxExpandedPerFile;
    }

    [GeneratedRegex(@"^\$\(\[MSBuild\]::GetDirectoryNameOfFileAbove\(\s*\$\(MSBuildThisFileDirectory\)\s*,\s*(?<f>[^)]+)\)\)")]
    private static partial Regex FileAboveRegex();

    [GeneratedRegex(@"\$\((?<n>[A-Za-z_][A-Za-z0-9_.\-]*)\)")]
    private static partial Regex PropertyRefRegex();

    private static string NormalizeLink(string p) => p.Replace('\\', '/').TrimStart('/').ToLowerInvariant();

    /// <summary>專案目錄 → 它的萬用字元連結。</summary>
    private readonly Dictionary<string, List<(string LinkPrefix, string IncludeBase, string Extension, bool Recursive)>> _wildcardLinks =
        new(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly HashSet<(string, string, string, string, bool)> _wildcardSeen = [];

    /// <summary>(專案目錄, 相對路徑) → <see cref="Linked"/> 的答案。同一個 Source 在很多檔裡出現時只查一次檔案系統。</summary>
    private readonly Dictionary<(string Project, string Relative), string?> _linkedCache = [];

    /// <summary>Include「base\**\*.ext」或「base\*.ext」＋ Link「prefix\%(RecursiveDir)%(Filename)%(Extension)」→ 各部分；其餘形狀 null。</summary>
    internal static (string IncludeBase, string Extension, bool Recursive, string LinkPrefix)? WildcardLink(string include, string link)
    {
        const string tail = "%(RecursiveDir)%(Filename)%(Extension)";
        var l = link.Replace('\\', '/');
        if (!l.EndsWith(tail, StringComparison.Ordinal)) return null;
        var prefix = l[..^tail.Length];
        if (prefix.Contains('%') || prefix.Contains('*') || prefix.Contains("$(")) return null;

        var inc = include.Replace('\\', '/');
        var star = inc.LastIndexOf("/*.", StringComparison.Ordinal);
        if (star < 0) return null;
        var ext = inc[(star + 2)..];                           // ".axaml"
        if (ext.Contains('*') || ext.Contains('/')) return null;
        var head = inc[..star];
        var recursive = head.EndsWith("/**", StringComparison.Ordinal);
        if (recursive) head = head[..^3];
        if (head.Contains('*') || head.Contains("$(") || head.Contains('%')) return null;
        return (head + "/", ext, recursive, prefix);
    }

    /// <summary>這個專案目錄底下的相對路徑，是不是連結進來的檔？</summary>
    private string? Linked(string projectDir, string relative)
    {
        if (_linkedCache.TryGetValue((projectDir, relative), out var cached)) return cached;
        return _linkedCache[(projectDir, relative)] = LinkedUncached(projectDir, relative);
    }

    private string? LinkedUncached(string projectDir, string relative)
    {
        if (_links.TryGetValue((projectDir, NormalizeLink(relative)), out var target) && Exists(target)) return target;
        if (!_wildcardLinks.TryGetValue(projectDir, out var forProject)) return null;

        var rel = relative.Replace('\\', '/').TrimStart('/');
        foreach (var (prefix, includeBase, ext, recursive) in forProject)
        {
            if (!rel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var rest = rel[prefix.Length..];
            if (rest.Length == 0 || !rest.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) continue;
            if (!recursive && rest.Contains('/')) continue;
            var candidate = Path.GetFullPath(Path.Combine(includeBase, rest.Replace('/', Path.DirectorySeparatorChar)));
            // 「..」逃出 Include 的目錄：正規化之後一定不在 includeBase 底下（也擋掉 Controls/../b.axaml）
            if (!candidate.StartsWith(includeBase, PathComparison)) continue;
            if (Exists(candidate)) return candidate;
        }
        return null;
    }

    public SourceResolution Resolve(string rawSource, string containingFile)
    {
        var src = rawSource.Trim();
        if (src.Length == 0)
            return new(null, "empty Source", null);

        // 動態組出來的 Source（{Binding}、{x:Static}）—— 靜態不可知
        if (src.StartsWith('{'))
            return new(null, "Source is a markup extension", null);

        var (path, assembly) = Normalize(src);
        if (path is null)
            return new(null, $"unrecognised Source form: {src}", assembly);

        // 跨組件
        if (assembly is not null)
        {
            if (!_assemblies.ContainsKey(assembly))
                return new(null, $"assembly '{assembly}' is not in the scanned tree", assembly);

            foreach (var projDir in AssemblyDirs(assembly, containingFile))
            {
                var crossed = Path.GetFullPath(Path.Combine(projDir, path));
                if (Exists(crossed)) return new(crossed, null, assembly);
                // 規則 106：那個組件的檔是共用專案（.projitems）連結進去的 —— 同組件那條路早就會查連結，跨組件這條漏了
                // ⚠ 2026-11-16 第十七輪 Panuon.WPF.UI：九個目標框架的專案都匯入 SharedResources 的 projitems，
                //   Control.xaml 用 pack://application:,,,/Panuon.WPF.UI;component/Styles/Button.xaml 合併 —— 舊版 268 本全算看不到
                if (Linked(projDir, path) is { } linkedInAsm) return new(linkedInAsm, null, assembly);
            }
            return new(null, $"'{path}' not found in assembly '{assembly}'", assembly);
        }

        // 同組件：絕對路徑形式（/Themes/Dark.xaml）相對於「專案根」，
        // ⚠ 不是掃描根 —— 一個方案底下有多個專案時兩者不同。找不到才退回掃描根。
        if (src.StartsWith('/') || src.StartsWith("pack:", StringComparison.OrdinalIgnoreCase)
                                || src.StartsWith("ms-appx:", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var baseDir in ProjectRootsFor(containingFile))
            {
                var abs = Path.GetFullPath(Path.Combine(baseDir, path));
                if (Exists(abs)) return new(abs, null, null);
                if (Linked(baseDir, path) is { } linked) return new(linked, null, null);
            }

            // ms-appx:///組件名/路徑 —— WinUI 取用函式庫裡的資源就是這樣寫（第一段是組件名）。
            // ⚠ 2026-11-15 實測 Dev Home（ms-appx:///DevHome.Dashboard/Styles/…）、
            //   PowerToys（ms-appx:///PowerToys.Common.UI.Controls/Controls/…，組件名由 <AssemblyName> 覆寫）：
            //   舊版當成同專案路徑，找不到就算 external，覆蓋率掉到 60%，觸發 exit 3。
            // 不寫 ms-appx: 的 /組件名/路徑 也一樣（PowerToys 的 RegistryPreviewUILib/Themes/Generic.xaml）
            if (src.StartsWith("ms-appx:", StringComparison.OrdinalIgnoreCase) || src.StartsWith('/'))
            {
                var slash = path.IndexOf('/');
                if (slash > 0)
                    foreach (var asmDir in AssemblyDirs(path[..slash], containingFile))
                    {
                        var inAsm = Path.GetFullPath(Path.Combine(asmDir, path[(slash + 1)..]));
                        if (Exists(inAsm)) return new(inAsm, null, path[..slash]);
                    }
            }

            return new(null, $"'{path}' not found from any project root", null);
        }

        // 相對路徑：相對於引用它的那個檔
        var dir = Path.GetDirectoryName(Path.GetFullPath(containingFile)) ?? _root;
        var rel = Path.GetFullPath(Path.Combine(dir, path));
        if (Exists(rel)) return new(rel, null, null);

        // 退路：有些專案把相對路徑寫成相對於專案根
        foreach (var baseDir in ProjectRootsFor(containingFile))
        {
            var abs = Path.GetFullPath(Path.Combine(baseDir, path));
            if (Exists(abs)) return new(abs, null, null);
            // 連結進來的檔：相對於引用它的檔、換算成專案內的路徑再查
            if (Linked(baseDir, Path.GetRelativePath(baseDir, rel)) is { } linked) return new(linked, null, null);
        }

        return new(null, $"'{path}' not found", null);
    }

    /// <summary>把各種寫法正規化成「組件名（可為 null）＋組件內相對路徑」。</summary>
    private static (string? Path, string? Assembly) Normalize(string src)
    {
        var s = src;

        // pack://application:,,,/…  與 pack://siteoforigin:,,,/…
        if (s.StartsWith("pack://", StringComparison.OrdinalIgnoreCase))
        {
            var slash = s.IndexOf('/', "pack://".Length);
            if (slash < 0) return (null, null);
            s = s[slash..];                       // 留下 /… 的部分
        }
        else if (s.StartsWith("ms-appx:", StringComparison.OrdinalIgnoreCase))
        {
            // ms-appx:///Themes/Dark.xaml（WinUI）
            var idx = s.IndexOf("://", StringComparison.Ordinal);
            s = idx >= 0 ? s[(idx + 3)..] : s["ms-appx:".Length..];
            if (!s.StartsWith('/')) s = "/" + s;
        }
        else if (s.StartsWith("avares://", StringComparison.OrdinalIgnoreCase))
        {
            // Avalonia：avares://組件名/路徑/檔案.axaml
            // 組件名是第一段,不像 pack:// 那樣有 ;component 標記。
            var rest = s["avares://".Length..].Replace('\\', '/');
            var slash = rest.IndexOf('/');
            if (slash <= 0) return (null, null);
            return (rest[(slash + 1)..], rest[..slash]);
        }

        s = s.Replace('\\', '/');

        // /MyLib;component/Themes/Generic.xaml
        var m = ComponentRegex().Match(s);
        if (m.Success)
            return (m.Groups["p"].Value.TrimStart('/'), m.Groups["a"].Value);

        // ;component 寫法之外，還有 v1.0.0.0;… 的版本／金鑰形式，一律當跨組件
        if (s.Contains(";component", StringComparison.OrdinalIgnoreCase))
            return (null, null);

        return (s.TrimStart('/'), null);
    }

    /// <summary>從檔案往上找最近的 *.csproj／*.vcxproj 目錄；一路找不到就用掃描根。</summary>
    private IEnumerable<string> ProjectRootsFor(string file)
    {
        // 規則 77：用 Link 連進某些專案的檔（Windows-universal-samples 的 shared/、SharedContent/），根目錄形式的路徑相對於**那些專案**
        if (_linkedInto.TryGetValue(Path.GetFullPath(file), out var linkers))
            foreach (var p in linkers) yield return p;

        var dir = Path.GetDirectoryName(Path.GetFullPath(file));
        var rootYielded = false;
        while (dir is not null && dir.StartsWith(_root, StringComparison.OrdinalIgnoreCase))
        {
            if (HasProjectFile(dir))
            {
                rootYielded |= string.Equals(dir, _root, StringComparison.OrdinalIgnoreCase);
                yield return dir;
            }
            var parent = Path.GetDirectoryName(dir);
            if (parent == dir) break;
            dir = parent;
        }

        // 根已經以「有專案檔的目錄」給過了，不要再給一次（同一個目錄再查一輪，F11）
        if (!rootYielded) yield return _root;
    }

    /// <summary>
    /// 這個目錄底下直接有專案檔嗎。每個目錄只列一次（2026-12-25 資安掃描 F24：以前每一個解析不到的合併
    /// 都把往上每一層目錄重列三次）。
    /// </summary>
    private bool HasProjectFile(string dir)
    {
        if (_hasProjectFile.TryGetValue(dir, out var has)) return has;
        try
        {
            has = Directory.EnumerateFiles(dir, "*.csproj").Any()
                  || Directory.EnumerateFiles(dir, "*.vcxproj").Any()
                  || Directory.EnumerateFiles(dir, "*.vbproj").Any();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { has = false; }
        return _hasProjectFile[dir] = has;
    }

    private readonly Dictionary<string, bool> _hasProjectFile = new(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"^/?(?<a>[^/;]+);component(?<p>/.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex ComponentRegex();

    [GeneratedRegex(@"<AssemblyName>(?<n>[^<]*)</AssemblyName>", RegexOptions.IgnoreCase)]
    private static partial Regex AssemblyNameRegex();
}
