namespace GabesWallpaper.Core;

public sealed class SettingsService(AppPaths paths)
{
    private readonly JsonStore<AppSettings> _store = new(paths.SettingsFile, StorageJson.Default.AppSettings, static () => new AppSettings());

    public AppSettings Load() => _store.Load().Normalized();

    public AppSettings Update(Func<AppSettings, AppSettings> change) => _store.Update(s => change(s.Normalized()).Normalized());
}

public sealed class LinksService(AppPaths paths)
{
    // licence pages last checked 27 Dec 2026
    private static readonly WallpaperLink[] Defaults =
    [
        new()
        {
            Name = "Pexels",
            Url = "https://www.pexels.com/videos/",
            Note = "Free to use under the Pexels License, which is Pexels' own licence and not public domain. Credit is optional. "
                + "Don't sell or share unaltered copies, including as wallpapers.",
        },
        new()
        {
            Name = "Pixabay",
            Url = "https://pixabay.com/videos/",
            Note = "Free to use under the Pixabay Content License, which is Pixabay's own licence and not public domain. Credit is optional. "
                + "Don't sell or share unaltered copies, including as wallpapers.",
        },
        new()
        {
            Name = "Wikimedia Commons",
            Url = "https://commons.wikimedia.org/wiki/Commons:Featured_pictures",
            Note = "The licence is different for every file. Check the file's own page: many ask for credit, and some have other conditions.",
        },
    ];

    private readonly JsonStore<LinksData> _store = new(paths.LinksFile, StorageJson.Default.LinksData, CreateDefault);

    public string FilePath => _store.FilePath;

    public IReadOnlyList<WallpaperLink> Load() => Clean(_store.Load());

    public void EnsureFile()
    {
        if (!File.Exists(FilePath))
        {
            _store.Update(static data => data);
        }
    }

    public void Add(string name, string url, string note)
    {
        var link = new WallpaperLink { Name = NameRules.Clean(name), Url = NormalizeUrl(url), Note = note.Trim() };
        if (link.Name.Length == 0)
        {
            link = link with { Name = new Uri(link.Url).Host };
        }

        _store.Update(data =>
        {
            var links = Clean(data);
            if (links.Any(l => string.Equals(l.Url, link.Url, StringComparison.OrdinalIgnoreCase)))
            {
                throw new UserFacingException("That link is already in the list.");
            }

            return data with { Links = [.. links, link] };
        });
    }

    public void Remove(WallpaperLink link) =>
        _store.Update(data => data with { Links = [.. Clean(data).Where(l => l != link)] });

    public static string NormalizeUrl(string url)
    {
        var text = url.Trim();
        if (text.Length > 0 && !text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !uri.Host.Contains('.') || uri.UserInfo.Length > 0)
        {
            throw new UserFacingException("That isn't a web address. It should look like https://example.com.");
        }

        return uri.AbsoluteUri;
    }

    private static LinksData CreateDefault() => new() { Links = [.. Defaults] };

    private static List<WallpaperLink> Clean(LinksData data)
    {
        var links = new List<WallpaperLink>();
        foreach (var link in data.Links ?? [])
        {
            if (link is null || string.IsNullOrWhiteSpace(link.Url))
            {
                continue;
            }

            try
            {
                var url = NormalizeUrl(link.Url);
                links.Add(link with { Url = url, Name = NameRules.Clean(link.Name) is { Length: > 0 } name ? name : new Uri(url).Host, Note = link.Note ?? "" });
            }
            catch (UserFacingException)
            {
                // bad hand edit, just skip that one
            }
        }

        return links;
    }
}
