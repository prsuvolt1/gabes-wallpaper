using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace GabesWallpaper.Core;

public static partial class NameRules
{
    public const int MaxLength = 80;

    public static string Clean(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "";
        }

        var text = new StringBuilder(name.Length);
        foreach (var rune in name.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (Rune.IsWhiteSpace(rune))
            {
                text.Append(' ');
            }
            else if (category is not (UnicodeCategory.Control or UnicodeCategory.Surrogate or UnicodeCategory.OtherNotAssigned)
                && rune.Value is not (>= 0x202A and <= 0x202E) and not (>= 0x2066 and <= 0x2069))
            {
                text.Append(rune.ToString());
            }
        }

        var cleaned = Spaces().Replace(text.ToString(), " ").Trim();
        return Truncate(cleaned, MaxLength);
    }

    // "Name (2)", "Name (3)"...
    public static string MakeUnique(string name, IEnumerable<string> existing)
    {
        var used = new HashSet<string>(existing, StringComparer.CurrentCultureIgnoreCase);
        if (!used.Contains(name))
        {
            return name;
        }

        for (var number = 2; ; number++)
        {
            var suffix = $" ({number})";
            var candidate = Truncate(name, MaxLength - suffix.Length) + suffix;
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    // neon_city-loop.mp4 -> neon city loop
    public static string Suggest(string path)
    {
        var name = Directory.Exists(path) ? new DirectoryInfo(path).Name : Path.GetFileNameWithoutExtension(path);
        var cleaned = Clean(name.Replace('_', ' ').Replace('-', ' ').Replace('+', ' '));
        return cleaned.Length > 0 ? cleaned : "Wallpaper";
    }

    public static string DirectorySlug(string name)
    {
        var slug = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            if (c is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                slug.Append(c);
            }
            else if (slug.Length > 0 && slug[^1] != '-' && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                slug.Append('-');
            }

            if (slug.Length >= 40)
            {
                break;
            }
        }

        var text = slug.ToString().Trim('-');
        return text.Length > 0 ? text : "wallpaper";
    }

    private static string Truncate(string text, int length)
    {
        if (text.Length <= length)
        {
            return text;
        }

        // don't split a surrogate pair
        var end = char.IsHighSurrogate(text[length - 1]) ? length - 1 : length;
        return text[..end].TrimEnd();
    }

    [GeneratedRegex(" {2,}")]
    private static partial Regex Spaces();
}
