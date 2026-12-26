using System.Text.Json;
using System.Text.RegularExpressions;

namespace Mimuk.Web.Modules.Identity;

public sealed record UiPreferences(string Preset, string Accent)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };
    private static readonly Regex AccentPattern = new("^#[0-9a-f]{6}$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly HashSet<string> Presets = ["classic", "calm", "compact"];

    public static bool TryCreate(string? preset, string? accent, out UiPreferences? preferences)
    {
        if (preset is null || accent is null || !Presets.Contains(preset) || !AccentPattern.IsMatch(accent))
        {
            preferences = null;
            return false;
        }

        preferences = new UiPreferences(preset, accent.ToLowerInvariant());
        return true;
    }

    public static bool TryParse(string? json, out UiPreferences? preferences)
    {
        preferences = null;
        try
        {
            var value = JsonSerializer.Deserialize<UiPreferences>(json ?? "", JsonOptions);
            return value is not null && TryCreate(value.Preset, value.Accent, out preferences);
        }
        catch (JsonException)
        {
            preferences = null;
            return false;
        }
    }

    public string Serialize() => JsonSerializer.Serialize(this, JsonOptions);
}
