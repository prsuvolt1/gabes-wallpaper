namespace GabesWallpaper.Core;

public static class FileTypes
{
    private static readonly Dictionary<string, WallpaperKind> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = WallpaperKind.Image, [".jpeg"] = WallpaperKind.Image, [".jfif"] = WallpaperKind.Image,
        [".png"] = WallpaperKind.Image, [".webp"] = WallpaperKind.Image, [".bmp"] = WallpaperKind.Image,
        [".gif"] = WallpaperKind.Gif,
        [".mp4"] = WallpaperKind.Video, [".m4v"] = WallpaperKind.Video, [".webm"] = WallpaperKind.Video,
        [".mkv"] = WallpaperKind.Video, [".mov"] = WallpaperKind.Video, [".avi"] = WallpaperKind.Video,
        [".html"] = WallpaperKind.Html, [".htm"] = WallpaperKind.Html,
    };

    private static readonly HashSet<string> ProgramExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".scr", ".pif", ".cpl", ".dll", ".sys", ".ocx", ".drv", ".efi", ".msi", ".msp", ".mst", ".msix", ".msixbundle",
        ".appx", ".appxbundle", ".appinstaller", ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".ps1xml", ".vbs", ".vbe", ".jse", ".wsf",
        ".wsh", ".wsc", ".sct", ".hta", ".jar", ".reg", ".inf", ".lnk", ".url", ".scf", ".gadget", ".application", ".xbap", ".chm",
        ".msc", ".library-ms", ".search-ms", ".settingcontent-ms", ".diagcab", ".py", ".pyw", ".sh",
    };

    public static IReadOnlyCollection<string> Extensions => Kinds.Keys;

    public static bool TryFromExtension(string path, out WallpaperKind kind) => Kinds.TryGetValue(Path.GetExtension(path), out kind);

    public static bool HasProgramExtension(string path) => ProgramExtensions.Contains(Path.GetExtension(path.TrimEnd('.', ' ')));

    // MZ, ELF or a #! line
    public static bool LooksLikeProgram(ReadOnlySpan<byte> header) =>
        header.StartsWith("MZ"u8) || header.StartsWith("\u007fELF"u8) || header.StartsWith("#!"u8);

    public static WallpaperKind? Sniff(ReadOnlySpan<byte> header)
    {
        if (header.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])
            || header.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G'])
            || (header.StartsWith("BM"u8) && header.Length >= 14))
        {
            return WallpaperKind.Image;
        }

        if (header.StartsWith("GIF8"u8))
        {
            return WallpaperKind.Gif;
        }

        if (header.StartsWith("RIFF"u8) && header.Length >= 12)
        {
            var form = header.Slice(8, 4);
            return form.SequenceEqual("WEBP"u8) ? WallpaperKind.Image
                : form.SequenceEqual("AVI "u8) ? WallpaperKind.Video
                : null;
        }

        if (header.StartsWith((ReadOnlySpan<byte>)[0x1A, 0x45, 0xDF, 0xA3]))
        {
            return WallpaperKind.Video;
        }

        if (header.Length >= 8)
        {
            var box = header.Slice(4, 4);
            if (box.SequenceEqual("ftyp"u8) || box.SequenceEqual("moov"u8) || box.SequenceEqual("mdat"u8)
                || box.SequenceEqual("wide"u8) || box.SequenceEqual("free"u8) || box.SequenceEqual("skip"u8))
            {
                return WallpaperKind.Video;
            }
        }

        return null;
    }

    // stops a renamed binary getting in as .html
    public static bool LooksLikeText(ReadOnlySpan<byte> header)
    {
        if (header.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || header.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return true;
        }

        return !header.IsEmpty && !header.Contains((byte)0);
    }

    internal static byte[] ReadHeader(string path, int length = 4096)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[length];
        var read = stream.ReadAtLeast(buffer, length, throwOnEndOfStream: false);
        return buffer[..read];
    }
}
