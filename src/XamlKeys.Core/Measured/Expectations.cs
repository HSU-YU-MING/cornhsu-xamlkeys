using System.Text.Json;

namespace XamlKeys.Core.Measured;

/// <summary>
/// 版本控制裡的那張情境清單（上游樣本是 <c>samples/screens/expectations.json</c>）。
///
/// 為什麼一定要有它：畫面資料是**匯出端**交出來的，而匯出端自己說「我交了幾個控制項」。
/// 少交一個，這支工具只會看到「沒有那個控制項的查找紀錄」，也就是什麼都沒看到 ——
/// 然後 0 筆違規、exit 0。<b>讓匯出端決定要稽核什麼，漏掉一個就能讓檢查通過。</b>
/// 所以必要控制項由版本控制中的清單指定（共用格式文件 §關卡 5），不是由資料自己指定。
///
/// ⚠ 上游 2026-12-15 給了這份檔一份綱要（`schemas/scenario.schema.json`，`scenarioFormatVersion` 1），
/// 而這支**還沒拿它驗**：欄位還是在這裡手驗，不走 <see cref="ScreenSchema"/>。手驗的規矩跟那支一樣：
/// 讀不懂就丟 <see cref="InvalidDataException"/>，呼叫端轉成 exit 2（輸入檔錯誤，不是「有違規」）。
/// 綱要的 <c>required</c> 是 <c>scenarioFormatVersion</c>、<c>scenario</c>、<c>requiredControls</c> 三個，
/// 這裡照收（2026-12-24 稽核之後；四件套一致）：缺任何一個、或版本不是 1，都是 exit 2。
/// <c>requiredControls</c> 可以是空陣列（綱要的 minItems 是 0），那時報告第一行會說沒有東西在擋短紀錄。
///
/// ⚠ <c>controls</c> 那一段（每個控制項的政策）這支**刻意不讀**，而 2026-12-15 查過之後這個
/// 「刻意」更硬了：上游那一版替 XamlContrast 定了 <c>textContrast</c>，卻**刻意沒替這支定
/// 「這個鍵允許查不到嗎」那一格** —— 因為這支自己的規則是「一次量到的查找失敗只有 fail 一級：
/// 畫面用了備援值、看起來正常不是減輕的理由」，從上游加一格豁免等於從別的 repo 推翻它；
/// 而且語料與自家樣本裡一個需要它的案例都沒有。**沒有實查證據就不定欄位**（憲法第 3 條）。
/// ⚠ 四件套工作清單原本把這一格跟對比那一格並列成「同一個卡點」，那是錯的，別再並列一次。
/// ⚠ 拿別人的欄位硬掰一個查找政策出來，比不讀糟 —— 這一條沒變。
/// </summary>
public sealed class Expectations
{
    /// <summary>這支工具在 <c>requiredRules</c> 裡的名字。</summary>
    public const string ToolName = "XamlKeys";

    /// <summary>這支工具唯一的量測判定規則。<c>requiredRules</c> 要別的，就是這個版本給不出來。</summary>
    public const string RuleName = "resource-key-resolves";

    /// <summary>這份清單是講哪一個情境的。要跟畫面資料的 <c>combination.scenario</c> 對得上。</summary>
    public required string Scenario { get; init; }

    /// <summary>必要控制項的 id。每一份畫面資料裡都要有，少一個就是這次採集不完整。</summary>
    public required IReadOnlyList<string> RequiredControls { get; init; }

    /// <summary>清單點名要這支工具跑的規則（<c>requiredRules.XamlKeys</c>）。沒有那一欄就是空的。</summary>
    public required IReadOnlyList<string> RequiredRules { get; init; }

    /// <summary>清單的 <c>requiredControls</c> 是空陣列 —— 等於沒有東西在擋「少交控制項」。</summary>
    public required bool NamesNoRequiredControls { get; init; }

    /// <summary>讀一份情境清單。</summary>
    public static Expectations Read(Stream input, string path)
    {
        using var document = JsonDocument.Parse(input, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false,
        });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{path}: the scenario list must be a JSON object");

        // ⚠ 版本先看：認不得的版本就不往下讀 —— 讀得懂一半的新版清單，會讓必要控制項那道門少守幾個 id。
        //   綱要說它從第一版就必填，理由是「選填的版本欄沒有消費端能靠」。0.6.0 以前這支不讀它。
        if (!root.TryGetProperty("scenarioFormatVersion", out var version))
            throw new InvalidDataException($"{path}: the scenario list needs 'scenarioFormatVersion' (this version reads 1)");
        if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var v) || v != 1)
            throw new InvalidDataException(
                $"{path}: scenarioFormatVersion {Report.OneLine(version.GetRawText())} is not one this version reads (it reads 1)");

        if (!root.TryGetProperty("scenario", out var scenario) || scenario.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"{path}: the scenario list needs a string 'scenario'");
        var name = scenario.GetString()!;
        if (name.Length == 0)
            throw new InvalidDataException($"{path}: 'scenario' is empty");

        // ⚠ 缺這一段是輸入錯誤（exit 2；2026-12-24 起，四件套一致）。0.6.0 以前收，理由是「上游沒有綱要、
        //   沒宣告它必填」—— 上游 2026-12-15 的綱要宣告了。缺著的清單沒有東西在擋「匯出端少交一個控制項」，
        //   而那是這份檔存在的唯一理由。真的不想擋就明寫空陣列：寫出來的是一個決定，漏掉的是一個疏忽。
        if (!root.TryGetProperty("requiredControls", out var required))
            throw new InvalidDataException(
                $"{path}: the scenario list needs 'requiredControls' (write [] to say on purpose that nothing is required)");
        var controls = ReadStrings(required, $"{path}: requiredControls");

        var rules = root.TryGetProperty("requiredRules", out var byTool)
            ? ReadToolRules(byTool, path)
            : [];

        return new Expectations
        {
            Scenario = name,
            RequiredControls = controls,
            RequiredRules = rules,
            NamesNoRequiredControls = controls.Count == 0,
        };
    }

    /// <summary>這份清單裡，<paramref name="recorded"/> 沒交出來的必要控制項（有序、去重）。</summary>
    public IReadOnlyList<string> MissingFrom(IEnumerable<string> recorded)
    {
        var seen = new HashSet<string>(recorded, StringComparer.Ordinal);
        return RequiredControls.Where(id => !seen.Contains(id)).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>清單點名的規則裡，這個版本給不出來的那些。</summary>
    public IReadOnlyList<string> UnsupportedRules() =>
        RequiredRules.Where(r => r != RuleName).Distinct(StringComparer.Ordinal).ToList();

    private static List<string> ReadStrings(JsonElement value, string where)
    {
        if (value.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"{where} must be an array of strings");
        var list = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
                throw new InvalidDataException($"{where} must be an array of strings");
            var id = item.GetString()!;
            if (id.Length == 0) throw new InvalidDataException($"{where} has an empty entry");
            list.Add(id);
        }
        return list;
    }

    private static List<string> ReadToolRules(JsonElement byTool, string path)
    {
        if (byTool.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{path}: requiredRules must be a JSON object");

        // ⚠ 別的工具那幾欄刻意不碰：這支讀不懂 XamlFit 的規則名，而「讀不懂就拒收」會讓
        //   四支共用一張表變成不可能 —— 一張表加一條別支的規則，這支就整個不跑了。
        return byTool.TryGetProperty(ToolName, out var mine)
            ? ReadStrings(mine, $"{path}: requiredRules.{ToolName}")
            : [];
    }
}
