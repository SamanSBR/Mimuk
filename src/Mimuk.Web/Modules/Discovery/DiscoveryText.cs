using System.Text;
using System.Text.RegularExpressions;

namespace Mimuk.Web.Modules.Discovery;

public static partial class DiscoveryText
{
    // Keep in sync with mimuk_discovery_normalize in the discovery migration.
    private const string Source = "يكى۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩";
    private const string Target = "یکی01234567890123456789";

    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var normalized = new StringBuilder();
        foreach (var character in text.Normalize(NormalizationForm.FormKC).ToLowerInvariant())
        {
            if (character == 'ـ') continue;
            var index = Source.IndexOf(character);
            normalized.Append(index < 0 ? character : Target[index]);
        }
        return Separators().Replace(normalized.ToString(), " ").Trim();
    }

    public static string NormalizeIndexed(string text) => throw new NotSupportedException("SQL expression only.");

    [GeneratedRegex(@"[^\p{L}\p{Nd}]+")]
    private static partial Regex Separators();
}
