using System.Text.RegularExpressions;

namespace ToolsApi.Catalog;

/// <summary>
/// Turns the many ways a model (or a customer) can write a size, gender or search word into the catalog's form.
/// </summary>
public static partial class Normalize
{
    public static readonly string[] Genders = ["men", "women", "unisex", "kids"];

    private static readonly Dictionary<string, string> GenderAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["men"] = "men", ["man"] = "men", ["male"] = "men", ["גברים"] = "men", ["גבר"] = "men",
        ["women"] = "women", ["woman"] = "women", ["female"] = "women", ["נשים"] = "women", ["אישה"] = "women",
        ["unisex"] = "unisex", ["יוניסקס"] = "unisex",
        ["kids"] = "kids", ["kid"] = "kids", ["children"] = "kids", ["ילדים"] = "kids", ["ילד"] = "kids", ["ילדה"] = "kids",
    };

    private static readonly Dictionary<string, string> ApparelSizes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["xsmall"] = "XS", ["x-small"] = "XS", ["אקסטרה סמול"] = "XS",
        ["small"] = "S", ["סמול"] = "S",
        ["medium"] = "M", ["מדיום"] = "M",
        ["large"] = "L", ["לארג'"] = "L", ["לארג"] = "L",
        ["xlarge"] = "XL", ["x-large"] = "XL", ["אקסטרה לארג'"] = "XL",
    };

    /// <summary>Returns null for an unknown gender, so the caller can report it instead of guessing.</summary>
    public static string? Gender(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : GenderAliases.GetValueOrDefault(value.Trim());

    /// <summary>"38.0" → "38", "38,5" → "38.5", "m" → "M", "מדיום" → "M".</summary>
    public static string? Size(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var s = value.Trim();
        if (ApparelSizes.TryGetValue(s, out var apparel)) return apparel;
        s = s.Replace(',', '.');
        if (decimal.TryParse(s, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var n))
            return n.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        return s.ToUpperInvariant();
    }

    /// <summary>
    /// Colors are stored in masculine singular ("לבן"). Customers write "לבנות", "שחורה", "אדומים":
    /// drop the feminine/plural ending and restore the final letter (לבנ → לבן, אדומ → אדום).
    /// </summary>
    public static string? Color(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var s = value.Trim();
        foreach (var suffix in new[] { "ות", "ים", "ה" })
        {
            if (s.Length > suffix.Length + 2 && s.EndsWith(suffix) && !s.Contains(' '))
            {
                var stem = s[..^suffix.Length];
                return stem[..^1] + FinalForm(stem[^1]);
            }
        }
        return s;
    }

    private static char FinalForm(char c) => c switch { 'נ' => 'ן', 'מ' => 'ם', 'כ' => 'ך', 'פ' => 'ף', 'צ' => 'ץ', _ => c };

    /// <summary>A shoe size "38" also matches a socks range like "35-38".</summary>
    public static bool SizeMatches(string variantSize, string wanted)
    {
        if (variantSize.Equals(wanted, StringComparison.OrdinalIgnoreCase)) return true;
        var range = SizeRange().Match(variantSize);
        return range.Success
            && decimal.TryParse(wanted, System.Globalization.CultureInfo.InvariantCulture, out var w)
            && w >= decimal.Parse(range.Groups[1].Value) && w <= decimal.Parse(range.Groups[2].Value);
    }

    private static readonly HashSet<string> StopWords =
    [
        "של", "עם", "עד", "על", "את", "או", "גם", "לי", "אני", "מחפש", "מחפשת", "רוצה", "צריך", "צריכה",
        "מידה", "בגודל", "שח", "ש\"ח", "שקל", "שקלים", "₪", "זוג", "משהו", "בבקשה",
    ];

    /// <summary>
    /// Splits free text into search words, without stop words. Each word also yields a form without a
    /// one-letter Hebrew prefix (ה, ו, ל, ב, ש, מ, כ), so "לריצה" also matches "ריצה".
    /// </summary>
    public static List<string[]> SearchTerms(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        return Word().Matches(query)
            .Select(m => m.Value.ToLowerInvariant())
            .Where(w => w.Length > 1 && !StopWords.Contains(w) && !decimal.TryParse(w, out _))
            .Select(w => w.Length > 3 && "הולבשמכ".Contains(w[0]) ? new[] { w, w[1..] } : new[] { w })
            .ToList();
    }

    [GeneratedRegex(@"[\p{L}\p{N}'""]+")]
    private static partial Regex Word();

    [GeneratedRegex(@"^(\d+(?:\.\d+)?)-(\d+(?:\.\d+)?)$")]
    private static partial Regex SizeRange();
}
