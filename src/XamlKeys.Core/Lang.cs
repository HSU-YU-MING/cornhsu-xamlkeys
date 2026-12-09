namespace XamlKeys.Core;

/// <summary>
/// 報告的語言（主控台、Markdown、HTML）。**JSON、SARIF、MSBuild 與用法錯誤訊息一律英文**：
/// 給程式讀的輸出不隨設定變，而且 `OutputContractTests` 把那四種釘在 ASCII
/// （Windows 主控台在 cp437 之類的碼頁上會把中文印成問號；重導向到檔案時 .NET 寫的是 UTF-8，
/// 2026-12-10 在 chcp 950／437／65001 三種下實測過）。
///
/// 形狀與 XamlA11y 的 `Lang` 一致（同樣的 id、同樣只翻三種輸出）—— 四支工具的旗標要站在同一個位子。
/// </summary>
public sealed record Lang(string Id)
{
    public static readonly Lang En = new("en");
    public static readonly Lang ZhHant = new("zh-Hant");

    /// <summary>認不得的 id 回 null，呼叫端轉成 exit 2 —— 不要默默退回英文，那會讓使用者以為翻譯沒做。</summary>
    public static Lang? ById(string id) => id switch { "en" => En, "zh-Hant" => ZhHant, _ => null };
    public static string Ids => "en, zh-Hant";

    public bool IsZh => Id == "zh-Hant";

    public string T(string en, string zh) => IsZh ? zh : en;

    /// <summary>一筆 finding 的訊息（由 `Analyzer` 組一次，翻譯不進規則）。</summary>
    public string Message(string m) => IsZh ? Zh.Message(m) : m;

    /// <summary>摘要底下的 `note:` 那幾行。</summary>
    public string Note(string n) => IsZh ? Zh.Note(n) : n;
}
