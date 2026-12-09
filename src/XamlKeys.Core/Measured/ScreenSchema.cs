using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XamlKeys.Core.Measured;

/// <summary>
/// 共用畫面格式的驗證器。格式的真相源在 XamlAudit（<c>schemas/screen.schema.json</c>，四個消費者各放一份
/// 逐位元組相同的副本，<c>scripts/verify-shared-format.sh</c> 守著）。
///
/// ⚠ 這支驗證器是手寫的，只實作下面這些關鍵字：<c>$ref</c>、<c>const</c>、<c>enum</c>、<c>oneOf</c>、
/// <c>anyOf</c>、<c>required</c>、<c>properties</c>、<c>type</c>（object／array／string／integer／number／boolean）、
/// <c>minItems</c>、<c>minLength</c>、<c>pattern</c>、<c>minimum</c>、<c>exclusiveMinimum</c>、<c>maximum</c>，
/// 以及布林綱要 <c>false</c>。**沒有實作的關鍵字會被安靜跳過** —— 格式裡用 <c>allOf</c>、<c>if</c>／<c>then</c>、
/// <c>not</c> 寫的規則在這裡等於沒有。改格式的人要知道這件事（XamlAudit 的 CLAUDE.md 記了同一條）。
///
/// 它與 XamlA11y 的 <c>Recording/ScreenSchema.cs</c>、XamlContrast 的 <c>Measured/ScreenSchema.cs</c> 是同一份
/// 東西的三份副本 —— 同一個綱要、同一組關鍵字。
/// 沒有把它抽成共用套件，因為那會讓四支工具互相依賴（現在只依賴一份 JSON）。三份會不會分叉由**共用樣本**
/// 擋著：XamlAudit 的 <c>samples/screens</c> 是格式自己的回歸資料（第 1.7 條），兩支工具都把它們抄過來
/// 真的跑判定，分叉就會變成某一支對同一個樣本給出不同答案。
/// </summary>
internal static class ScreenSchema
{
    private static readonly JsonElement Schema = Load();
    private static readonly JsonElement Definitions = Schema.GetProperty("$defs");
    private static readonly JsonElement Fingerprint = Schema.GetProperty("properties").GetProperty("fingerprint");
    private static readonly ConcurrentDictionary<string, Regex> Patterns = new(StringComparer.Ordinal);

    internal static JsonDocument Parse(Stream input) => JsonDocument.Parse(input, new() { AllowDuplicateProperties = false });

    internal static bool MatchesDefinition(string definition, JsonElement value) => Matches(Definitions.GetProperty(definition), value);

    internal static void CheckScreen(JsonElement screen)
    {
        if (screen.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("expected a screen object");
        foreach (var required in Schema.GetProperty("required").EnumerateArray())
            if (!screen.TryGetProperty(required.GetString()!, out _))
                throw new InvalidDataException($"missing {required.GetString()}");
        foreach (var property in Schema.GetProperty("properties").EnumerateObject())
            if (screen.TryGetProperty(property.Name, out var value) && !Matches(property.Value, value))
                throw new InvalidDataException($"invalid {property.Name}");
    }

    internal static void CheckFingerprint(JsonElement value)
    {
        if (!Matches(Fingerprint, value)) throw new InvalidDataException("invalid expected fingerprint");
    }

    internal static void CheckUnique(IEnumerable<string> values, string field)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (values.Any(value => !seen.Add(value))) throw new InvalidDataException($"duplicate {field}");
    }

    private static JsonElement Load()
    {
        using var resource = typeof(ScreenSchema).Assembly.GetManifestResourceStream("XamlKeys.Core.screen.schema.json")!;
        using var document = JsonDocument.Parse(resource);
        return document.RootElement.Clone();
    }

    private static bool Matches(JsonElement rule, JsonElement value)
    {
        if (rule.ValueKind == JsonValueKind.False) return false;
        if (rule.TryGetProperty("$ref", out var reference)
            && !MatchesDefinition(reference.GetString()!["#/$defs/".Length..], value)) return false;
        if (rule.TryGetProperty("const", out var constant) && !JsonElement.DeepEquals(constant, value)) return false;
        if (rule.TryGetProperty("enum", out var choices) && !choices.EnumerateArray().Any(choice => JsonElement.DeepEquals(choice, value)))
            return false;
        if (rule.TryGetProperty("oneOf", out var variants) && variants.EnumerateArray().Count(variant => Matches(variant, value)) != 1)
            return false;
        if (rule.TryGetProperty("anyOf", out var branches) && !branches.EnumerateArray().Any(branch => Matches(branch, value)))
            return false;
        if (rule.TryGetProperty("required", out var required) && (value.ValueKind != JsonValueKind.Object
            || !required.EnumerateArray().All(name => value.TryGetProperty(name.GetString()!, out _)))) return false;
        if (rule.TryGetProperty("properties", out var properties) && (value.ValueKind != JsonValueKind.Object
            || !properties.EnumerateObject().All(property => !value.TryGetProperty(property.Name, out var field)
                || Matches(property.Value, field)))) return false;
        if (!rule.TryGetProperty("type", out var type)) return true;
        return type.GetString() switch
        {
            "object" => value.ValueKind == JsonValueKind.Object,
            "array" => value.ValueKind == JsonValueKind.Array && value.GetArrayLength() >= Limit(rule, "minItems", 0)
                && value.EnumerateArray().All(item => Matches(rule.GetProperty("items"), item)),
            "string" => value.ValueKind == JsonValueKind.String && MatchesString(rule, value.GetString()!),
            "integer" or "number" => value.ValueKind == JsonValueKind.Number
                && MatchesNumber(rule, value.GetDouble(), type.GetString() == "integer"),
            "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            _ => throw new InvalidOperationException("unsupported type in shared screen schema")
        };
    }

    // ⚠ .NET 的 $ 也配對字串結尾的換行，JSON Schema 的不會。格式用 pattern 擋的是「這個欄位只能長這樣」，
    //   漏掉這一步的話 "#202020\n" 會通過，然後 Convert.ToInt32 才炸在別的地方。
    private static bool MatchesString(JsonElement rule, string text) =>
        text.Length >= Limit(rule, "minLength", 0)
        && (!rule.TryGetProperty("pattern", out var pattern) || Patterns.GetOrAdd(pattern.GetString()!, p =>
            new Regex(p.Replace("$", @"\z", StringComparison.Ordinal), RegexOptions.CultureInvariant)).IsMatch(text));

    private static bool MatchesNumber(JsonElement rule, double value, bool integer) =>
        double.IsFinite(value) && (!integer || value == Math.Truncate(value))
        && value >= Limit(rule, "minimum", double.NegativeInfinity)
        && value > Limit(rule, "exclusiveMinimum", double.NegativeInfinity)
        && value <= Limit(rule, "maximum", double.PositiveInfinity);

    private static double Limit(JsonElement rule, string name, double fallback) =>
        rule.TryGetProperty(name, out var value) ? value.GetDouble() : fallback;
}
