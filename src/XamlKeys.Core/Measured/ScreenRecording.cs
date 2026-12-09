using System.Text.Json;

namespace XamlKeys.Core.Measured;

/// <summary>一份畫面資料的指紋：哪個 commit、哪個匯出器、每個輸入檔的雜湊、四支工具各是哪一版。
/// 對不上就是不可信（exit 3）—— 沒有它，說不出「這次數字變了是因為工具改了，還是因為被稽核的 App 改了」。</summary>
public sealed record ScreenFingerprint(string Raw)
{
    /// <summary>逐位元組比。指紋是「整組對得上才算對」，欄位各自比會讓某一欄悄悄漂掉。
    /// 比的是正規化之後的 JSON 文字（鍵排序、空白拿掉），所以排版不同不算不一樣。</summary>
    public bool Matches(ScreenFingerprint other) => string.Equals(Raw, other.Raw, StringComparison.Ordinal);

    internal static ScreenFingerprint From(JsonElement value) => new(Canonical(value));

    private static string Canonical(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => "{" + string.Join(",", value.EnumerateObject()
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .Select(p => JsonSerializer.Serialize(p.Name) + ":" + Canonical(p.Value))) + "}",
        JsonValueKind.Array => "[" + string.Join(",", value.EnumerateArray().Select(Canonical)) + "]",
        _ => value.GetRawText(),
    };
}

/// <summary>畫面資料裡的一個組合：平台、語言、主題、尺寸、情境、控制項狀態、縮放、翻譯模式。
/// 跨主題合併的條件就是「除了主題以外全部對得上」（<see cref="WithoutTheme"/>）。</summary>
public sealed record Combination(string Platform, string Language, string Theme, string Scenario,
    string ControlState, string TranslationMode, double Width, double Height, double Scale)
{
    /// <summary>除了主題以外的那一組。兩份畫面資料只有在這一組**完全相同**時才算同一個畫面的兩個主題 ——
    /// 條件放寬一點就會把不同情境、不同縮放的量測混成一組，然後說「這個畫面兩個主題都量過了」。</summary>
    public ScreenKey WithoutTheme =>
        new(Platform, Language, Scenario, ControlState, TranslationMode, Width, Height, Scale);

    internal static Combination From(JsonElement value) => new(
        value.GetProperty("platform").GetString()!,
        value.GetProperty("language").GetString()!,
        value.GetProperty("theme").GetString()!,
        value.GetProperty("scenario").GetString()!,
        value.GetProperty("controlState").GetString()!,
        value.GetProperty("translationMode").GetString()!,
        value.GetProperty("size").GetProperty("width").GetDouble(),
        value.GetProperty("size").GetProperty("height").GetDouble(),
        value.GetProperty("scale").GetDouble());
}

/// <summary>一個畫面的身分，主題以外的全部。跨主題合併就是拿這個當鍵（<see cref="Combination.WithoutTheme"/>）。</summary>
public sealed record ScreenKey(string Platform, string Language, string Scenario, string ControlState,
    string TranslationMode, double Width, double Height, double Scale);


/// <summary>
/// 一次資源查找在執行期的結果。三態跟這個 repo 的 <see cref="LookupStatus"/> 一字不差，
/// 而那不是巧合 —— 共用格式的 <c>resourceLookup.result.state</c> 就是照這支工具的第一不變量定的。
///
/// ⚠ <see cref="LookupStatus.NotFound"/> 與 <see cref="LookupStatus.Unknown"/> 一定要分開。
/// 這支工具最嚴重的失敗模式不是漏報，是**叫人刪掉其實有用的東西**。
/// </summary>
public sealed record RecordedLookup(string Key, LookupStatus Status);

/// <summary>一個控制項：id，以及它這一次執行留下的查找紀錄（可能整段都沒有）。</summary>
public sealed record RecordedControl(string Id, IReadOnlyList<RecordedLookup>? Lookups);

/// <summary>一份讀進來的畫面資料。</summary>
public sealed class ScreenRecording
{
    public required string Path { get; init; }
    public required string RunId { get; init; }
    public required Combination Combination { get; init; }
    public required ScreenFingerprint Fingerprint { get; init; }
    public required IReadOnlyList<RecordedControl> Controls { get; init; }

    /// <summary>讀一份畫面資料。格式、版本或已知欄位不合法一律丟 <see cref="InvalidDataException"/>
    /// （呼叫端轉成 exit 2 —— 那是「輸入檔錯誤」，不是「有違規」）。</summary>
    public static ScreenRecording Read(Stream input, string path)
    {
        using var document = ScreenSchema.Parse(input);
        var screen = document.RootElement;
        ScreenSchema.CheckScreen(screen);
        var controls = screen.GetProperty("controls").EnumerateArray().Select(ReadControl).ToList();
        ScreenSchema.CheckUnique(controls.Select(c => c.Id), "controls.id");
        return new ScreenRecording
        {
            Path = path,
            RunId = screen.GetProperty("runId").GetString()!,
            Combination = Combination.From(screen.GetProperty("combination")),
            Fingerprint = ScreenFingerprint.From(screen.GetProperty("fingerprint")),
            Controls = controls,
        };
    }

    /// <summary>讀一份獨立供應的期望指紋。<b>獨立</b>是重點：跟畫面資料同一條管線產生的指紋
    /// 對得上只證明那條管線自己一致。</summary>
    public static ScreenFingerprint ReadFingerprint(Stream input)
    {
        using var document = ScreenSchema.Parse(input);
        ScreenSchema.CheckFingerprint(document.RootElement);
        return ScreenFingerprint.From(document.RootElement);
    }

    private static RecordedControl ReadControl(JsonElement control)
    {
        // ⚠ 「沒有 resourceLookups 這一段」與「有這一段但是空陣列」是兩件不同的事，不要收斂成一樣：
        //   前者是「這個匯出端不記查找」（第 1.9 條：整段不在 ≠ 採集失敗），
        //   後者是「這次執行這個控制項一次查找都沒走到」。兩種都不能擋版，但原因要分得開。
        //   格式的 minItems 是 0，所以空陣列是合法的。
        var lookups = control.TryGetProperty("resourceLookups", out var recorded)
            ? recorded.EnumerateArray().Select(ReadLookup).ToList()
            : null;
        return new RecordedControl(control.GetProperty("id").GetString()!, lookups);
    }

    private static RecordedLookup ReadLookup(JsonElement lookup) => new(
        lookup.GetProperty("key").GetString()!,
        lookup.GetProperty("result").GetProperty("state").GetString() switch
        {
            "Found" => LookupStatus.Found,
            "NotFound" => LookupStatus.NotFound,
            "Unknown" => LookupStatus.Unknown,
            var other => throw new InvalidDataException($"unknown resourceLookups.result.state {other}"),
        });
}
