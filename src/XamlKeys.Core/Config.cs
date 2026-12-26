using System.Text.Json;

namespace XamlKeys.Core;

/// <summary>設定檔讀取失敗。訊息要指到欄位 —— 使用者才知道改哪一行。</summary>
public sealed class ConfigException(string message) : Exception(message);

/// <summary>
/// xamlkeys.config.json。
///
/// 設計原則：**每一個會讓結果變寬鬆的設定，都要在 summary 留下痕跡。**
/// 否則 config 就是一條靜默退化通道（XamlContrast 8.1 規則 3）。
/// </summary>
public sealed class Config
{
    public const string DefaultFileName = "xamlkeys.config.json";

    public XamlDialect Dialect { get; set; } = XamlDialect.Wpf;

    /// <summary>true 表示 dialect 沒有明寫、由偵測決定。要寫進 summary。</summary>
    public bool DialectAutoDetected { get; set; } = true;

    /// <summary>這棵樹裡同時有 WPF 與 WinUI 專案（兩者的合併優先序相反）。
    /// 每本字典用自己專案的方言，但這件事要在 summary 講出來。</summary>
    public bool DialectMixed { get; set; }

    /// <summary>額外排除的路徑片段（除了內建的 bin/obj/點開頭目錄）。</summary>
    public List<string> Exclude { get; } = [];

    /// <summary>連測試專案與測試素材資料夾一起掃。預設關 ——
    /// 測試素材常常是**刻意寫壞的** XAML，報出來只是噪音。</summary>
    public bool IncludeTests { get; set; }

    /// <summary>視為「執行期會用到」的鍵樣式（支援結尾 * 萬用）。被蓋到的不報 unused，但計入 suppressed。</summary>
    public List<string> UsedAtRuntime { get; } = [];

    /// <summary>外部字典的補路徑：組件名 → 目錄。指得到就解析進來，精度升級。</summary>
    public Dictionary<string, string> ExternalDictionaries { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>開頭是分隔符、第二個字是分隔符或 <c>?</c>：UNC（<c>\\host</c>、<c>//host</c>）與裝置路徑
    /// （<c>\\?\</c>、<c>\\.\</c>、<c>\??\</c>）。兩種分隔符在每個平台都算 —— 寧可在 Linux 上多擋一個沒人會寫的值。</summary>
    internal static bool LooksLikeNetworkOrDevicePath(string path) =>
        path.Length >= 2 && (path[0] is '\\' or '/') && (path[1] is '\\' or '/' or '?');

    /// <summary>主題檔對應：把特定檔案標成深／淺側。</summary>
    public List<string> DarkFiles { get; } = [];
    public List<string> LightFiles { get; } = [];

    /// <summary>gate：fail（只擋 Fail 級）或 warn（Warn 以上都擋）。</summary>
    public Severity FailOn { get; set; } = Severity.Fail;

    /// <summary>合併字典解析成功率下限（百分比）。低於它 → exit 3「結果不可信」。</summary>
    public double MinCoverage { get; set; } = 80.0;

    /// <summary>每一類 finding 的分級覆寫。非預設值要寫進 summary。</summary>
    public Dictionary<FindingKind, Severity> SeverityOverrides { get; } = [];

    public static Severity DefaultSeverity(FindingKind kind) => kind switch
    {
        FindingKind.DanglingStatic => Severity.Fail,
        FindingKind.DuplicateKey => Severity.Fail,
        FindingKind.DanglingDynamic => Severity.Warn,
        FindingKind.OutOfScope => Severity.Warn,
        FindingKind.Shadowed => Severity.Warn,
        FindingKind.ShadowedIdentical => Severity.Info,
        FindingKind.Unused => Severity.Warn,
        FindingKind.OrphanDictionary => Severity.Warn,
        FindingKind.External => Severity.Info,
        _ => Severity.Info,
    };

    public Severity SeverityFor(FindingKind kind) =>
        SeverityOverrides.TryGetValue(kind, out var s) ? s : DefaultSeverity(kind);

    /// <summary>有任何非預設的設定嗎？summary 要據此標記。</summary>
    /// <remarks>
    /// ⚠ <b>每一個欄位都要在這裡</b>（docs/config-schema.md 寫的是「任何非預設值」）。2026-12-24 稽核前
    ///   漏了 <c>dialect</c>、<c>failOn</c>、<c>themeFiles</c>：被掃的樹裡的設定檔寫 <c>dialect: winui</c>
    ///   就能讓一個 WPF 專案的 fail 級 dangling-static 變成「框架提供」，而 stderr 一句都沒講、
    ///   <c>configOverrides</c> 還是 false。<c>dialect</c> 寫得跟偵測結果一樣也算：它把偵測關掉了。
    ///   新增設定欄位時，<c>CliExitPathTests.Every_non_default_config_value_shows_in_config_overrides</c> 要多一列。
    /// </remarks>
    public bool HasOverrides =>
        SeverityOverrides.Count > 0 || UsedAtRuntime.Count > 0 ||
        ExternalDictionaries.Count > 0 || Exclude.Count > 0 || IncludeTests ||
        Math.Abs(MinCoverage - 80.0) > double.Epsilon ||
        !DialectAutoDetected || FailOn != Severity.Fail ||
        DarkFiles.Count > 0 || LightFiles.Count > 0;

    public static Config Load(string path)
    {
        string text;
        // ⚠ 指到資料夾時丟的是 UnauthorizedAccessException，不是 IOException —— 以前沒人接，崩潰、
        //   退出碼不在 0–3 之內（2026-12-24 稽核）。
        try { text = File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new ConfigException($"cannot read config '{path}': {ex.Message}"); }

        JsonDocument doc;
        try { doc = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch (JsonException ex) { throw new ConfigException($"config is not valid JSON: {ex.Message}"); }

        using (doc)
        {
            var cfg = new Config();
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object)
                throw new ConfigException("config root must be an object");

            foreach (var prop in r.EnumerateObject())
            {
                switch (prop.Name)
                {
                    case "dialect":
                        cfg.Dialect = ReadString(prop) switch
                        {
                            "wpf" => XamlDialect.Wpf,
                            "winui" => XamlDialect.WinUi,
                            var other => throw new ConfigException($"dialect must be 'wpf' or 'winui' (got '{other}')"),
                        };
                        cfg.DialectAutoDetected = false;
                        break;

                    case "exclude":
                        // ⚠ 2026-12-26 攻擊面分析 F302：跟 --exclude 同一條規則。比對是「路徑含有這段」：
                        //   只有空白的值含在每一個帶空格的路徑裡（"Views/Main Window.xaml" 整個離開稽核），
                        //   而設定檔可以是 PR 帶來的 —— 一個在 review 裡看不見的值把稽核範圍縮掉。
                        //   空字串以前是默默丟掉（不生效），現在也是 exit 2：寫了一個什麼都不做的排除，該講出來。
                        if (prop.Value.ValueKind == JsonValueKind.Array &&
                            prop.Value.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(e.GetString())))
                            throw new ConfigException(
                                "exclude entries must be non-empty path fragments (an empty or whitespace-only one would match every path, or every path with a space)");
                        ReadStrings(prop, cfg.Exclude);
                        break;

                    case "includeTests":
                        if (prop.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                            throw new ConfigException("includeTests must be true or false");
                        cfg.IncludeTests = prop.Value.GetBoolean();
                        break;
                    case "usedAtRuntime": ReadStrings(prop, cfg.UsedAtRuntime); break;

                    case "externalDictionaries":
                        if (prop.Value.ValueKind != JsonValueKind.Array)
                            throw new ConfigException("externalDictionaries must be an array");
                        foreach (var e in prop.Value.EnumerateArray())
                        {
                            // ⚠ 每一個值都先看型別再讀：JsonElement 對型別不對的值呼叫 TryGetProperty／GetString
                            //   丟的是 InvalidOperationException，不是 ConfigException —— 以前就這樣崩潰
                            if (e.ValueKind != JsonValueKind.Object ||
                                !e.TryGetProperty("assembly", out var a) || a.ValueKind != JsonValueKind.String ||
                                !e.TryGetProperty("path", out var pp) || pp.ValueKind != JsonValueKind.String)
                                throw new ConfigException("each externalDictionaries entry needs string 'assembly' and 'path'");
                            var asm = a.GetString();
                            var p = pp.GetString();
                            if (string.IsNullOrWhiteSpace(asm) || string.IsNullOrWhiteSpace(p))
                                throw new ConfigException("each externalDictionaries entry needs 'assembly' and 'path'");
                            // ⚠ 網路或裝置路徑直接拒收（exit 2；2026-12-24，四件套同一條規則）：設定檔可以是被掃的 PR 帶來的。
                            //   開頭是分隔符、第二個字是分隔符或 ? —— \\host\share、//host/share、\\?\UNC\…、\\.\…、\??\UNC\…
                            //   只看「開頭兩個分隔符」的話後兩種會漏掉。組合後的完整路徑另外由 SourceResolver 的
                            //   「只收掃描根底下」那道白名單再擋一次（它在任何檔案系統呼叫之前）。
                            if (LooksLikeNetworkOrDevicePath(p))
                                throw new ConfigException(
                                    $"externalDictionaries path for '{asm}' is a network or device path; only folders under the scanned root are used");
                            cfg.ExternalDictionaries[asm] = p;
                        }
                        break;

                    case "themeFiles":
                        if (prop.Value.ValueKind != JsonValueKind.Object)
                            throw new ConfigException("themeFiles must be an object with 'dark' and 'light'");
                        foreach (var side in prop.Value.EnumerateObject())
                        {
                            // 不認得的鍵是錯，理由同頂層（打錯字的 "drak" 會讓那一側靜靜不生效）
                            if (side.Name == "dark") ReadStringsInto(side.Value, cfg.DarkFiles, "themeFiles.dark");
                            else if (side.Name == "light") ReadStringsInto(side.Value, cfg.LightFiles, "themeFiles.light");
                            else throw new ConfigException($"themeFiles: unknown property '{side.Name}' (expected 'dark' or 'light')");
                        }
                        break;

                    case "failOn":
                        cfg.FailOn = ReadString(prop) switch
                        {
                            "fail" => Severity.Fail,
                            "warn" => Severity.Warn,
                            var other => throw new ConfigException($"failOn must be 'fail' or 'warn' (got '{other}')"),
                        };
                        break;

                    case "minCoverage":
                        if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetDouble(out var mc)
                            || !double.IsFinite(mc) || mc is < 0 or > 100)
                            throw new ConfigException("minCoverage must be a number between 0 and 100");
                        cfg.MinCoverage = mc;
                        break;

                    case "severities":
                        if (prop.Value.ValueKind != JsonValueKind.Object)
                            throw new ConfigException("severities must be an object");
                        foreach (var s in prop.Value.EnumerateObject())
                        {
                            var kind = ParseKind(s.Name)
                                ?? throw new ConfigException($"severities: unknown finding kind '{s.Name}'");
                            if (s.Value.ValueKind != JsonValueKind.String)
                                throw new ConfigException($"severities.{s.Name} must be fail/warn/info");
                            var sev = s.Value.GetString() switch
                            {
                                "fail" => Severity.Fail,
                                "warn" => Severity.Warn,
                                "info" => Severity.Info,
                                var o => throw new ConfigException($"severities.{s.Name} must be fail/warn/info (got '{o}')"),
                            };
                            cfg.SeverityOverrides[kind] = sev;
                        }
                        break;

                    default:
                        // ⚠ 不認得的屬性是錯，不是忽略：打錯字的設定靜默失效，
                        //    使用者會以為自己設了，實際上沒有。
                        throw new ConfigException($"unknown config property '{prop.Name}'");
                }
            }

            return cfg;
        }
    }

    public static FindingKind? ParseKind(string slug) => slug switch
    {
        "dangling-static" => FindingKind.DanglingStatic,
        "dangling-dynamic" => FindingKind.DanglingDynamic,
        "duplicate-key" => FindingKind.DuplicateKey,
        "out-of-scope" => FindingKind.OutOfScope,
        "shadowed" => FindingKind.Shadowed,
        "shadowed-identical" => FindingKind.ShadowedIdentical,
        "unused" => FindingKind.Unused,
        "orphan-dictionary" => FindingKind.OrphanDictionary,
        "external" => FindingKind.External,
        _ => null,
    };

    private static string ReadString(JsonProperty p) =>
        p.Value.ValueKind == JsonValueKind.String
            ? p.Value.GetString() ?? ""
            : throw new ConfigException($"{p.Name} must be a string");

    private static void ReadStrings(JsonProperty p, List<string> into) => ReadStringsInto(p.Value, into, p.Name);

    private static void ReadStringsInto(JsonElement e, List<string> into, string name)
    {
        if (e.ValueKind != JsonValueKind.Array)
            throw new ConfigException($"{name} must be an array of strings");

        foreach (var item in e.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
                throw new ConfigException($"{name} must be an array of strings");
            if (item.GetString() is { Length: > 0 } s) into.Add(s);
        }
    }

    /// <summary>結尾萬用比對：Icon* 比對 IconSave；完全相等也算。</summary>
    public static bool MatchesGlob(string value, string pattern)
    {
        if (pattern.EndsWith('*'))
            return value.StartsWith(pattern[..^1], StringComparison.Ordinal);
        return string.Equals(value, pattern, StringComparison.Ordinal);
    }
}
