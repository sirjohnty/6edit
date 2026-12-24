using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SixEdit.Infrastructure;

public sealed record CatalogueMod(string Name, string Author, Uri Page, string Summary, string Size);
public sealed record CataloguePage(IReadOnlyList<CatalogueMod> Mods, bool HasNext);
public sealed record CatalogueVariant(string Name, string FileName, Uri Download, string? Sha256, bool Flagged)
{
    public override string ToString() => string.IsNullOrWhiteSpace(Name) ? FileName : Name;
}
public sealed record CatalogueDetails(CatalogueMod Mod, string Description, IReadOnlyList<CatalogueVariant> Variants, IReadOnlyList<Uri> Repositories);
public sealed record CataloguePackage(byte[] Bytes, string FileName, string Sha256, Uri Source);

public sealed class LibertyCityCatalogue(HttpClient? client = null)
{
    private static readonly Uri Home = new("https://libertycity.net");
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(90) };
    private HttpClient Client => client ?? Http;
    private static MatchCollection Matches(string value, string pattern) => Regex.Matches(value, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(2));
    private static Match Match(string value, string pattern) => Regex.Match(value, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(2));
    private static string Attribute(string tag, string name) => WebUtility.HtmlDecode(Match(tag, @"\b" + Regex.Escape(name) + "\\s*=\\s*([\"'])(.*?)\\1").Groups[2].Value);
    public static string PlainText(string html)
    {
        string value = Regex.Replace(html, @"<(script|style)\b[^>]*>.*?</\1\s*>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));
        value = Regex.Replace(value, @"<\s*/?(p|li|div|br|h[1-6])\b[^>]*>", "\n", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));
        value = Regex.Replace(value, "<[^>]+>", "", RegexOptions.None, TimeSpan.FromSeconds(2));
        return Regex.Replace(WebUtility.HtmlDecode(value), @"[ \t\r]+", " ", RegexOptions.None, TimeSpan.FromSeconds(2)).Trim();
    }
    private static string Element(string html, string element, string attribute, string expected)
    {
        foreach (Match open in Matches(html, "<" + element + @"\b[^>]*>"))
        {
            if (!Attribute(open.Value, attribute).Split(' ').Contains(expected, StringComparer.OrdinalIgnoreCase)) continue;
            int depth = 1, start = open.Index + open.Length;
            foreach (Match tag in Matches(html[start..], "<(/?)" + element + @"\b[^>]*>"))
            {
                depth += tag.Groups[1].Value == "/" ? -1 : 1;
                if (depth == 0) return html.Substring(start, tag.Index);
            }
        }
        return "";
    }
    private static IEnumerable<JsonElement> Metadata(string html)
    {
        foreach (Match script in Matches(html, @"<script\b[^>]*>.*?</script>"))
        {
            if (!script.Value.StartsWith("<script", StringComparison.OrdinalIgnoreCase) || !Attribute(script.Value[..(script.Value.IndexOf('>') + 1)], "type").Equals("application/ld+json", StringComparison.OrdinalIgnoreCase)) continue;
            int start = script.Value.IndexOf('>') + 1;
            using var json = JsonDocument.Parse(script.Value[start..script.Value.LastIndexOf('<')]);
            if (json.RootElement.ValueKind == JsonValueKind.Object) yield return json.RootElement.Clone();
            else if (json.RootElement.ValueKind == JsonValueKind.Array)
                foreach (var row in json.RootElement.EnumerateArray()) yield return row.Clone();
        }
    }
    private static string Value(JsonElement node, string name) => node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? WebUtility.HtmlDecode(value.GetString()!) : "";
    private static CatalogueMod ReadMod(JsonElement item)
    {
        var page = new Uri(Value(item, "downloadUrl"));
        ValidatePage(page);
        string author = item.TryGetProperty("author", out var who) && who.ValueKind == JsonValueKind.Object ? Value(who, "name") : "Unknown author";
        return new(Value(item, "name"), author, page, PlainText(Value(item, "description")), Value(item, "fileSize"));
    }
    private static void ValidatePage(Uri page)
    {
        if (page.Scheme != "https" || page.Host != Home.Host || !page.IsDefaultPort || page.UserInfo.Length > 0 ||
            !Regex.IsMatch(page.AbsolutePath, @"^/files/gta-6/\d+-[^/]+\.html$", RegexOptions.IgnoreCase))
            throw new InvalidDataException("The catalogue returned an unexpected mod page address.");
    }
    public static CataloguePage ParsePage(string html, int page)
    {
        var collection = Metadata(html).FirstOrDefault(e => Value(e, "@type") == "CollectionPage");
        if (collection.ValueKind == JsonValueKind.Undefined || !collection.TryGetProperty("hasPart", out var parts) || parts.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("LibertyCity's catalogue format changed or access requires a browser. Open the source page to continue.");
        var mods = parts.EnumerateArray().Where(e => Value(e, "category").StartsWith("GTA 6 / Mods", StringComparison.OrdinalIgnoreCase))
            .Select(ReadMod).DistinctBy(m => m.Page).Take(100).ToArray();
        bool next = Matches(html, @"<a\b[^>]*>").Any(a => Attribute(a.Value, "href").StartsWith($"/files/gta-6/mods/page-{page + 1}/", StringComparison.Ordinal));
        return new(mods, next);
    }
    public async Task<CataloguePage> PageAsync(int page, CancellationToken token)
    {
        if (page is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(page));
        Uri uri = new(Home, page == 1 ? "/files/gta-6/mods/" : $"/files/gta-6/mods/page-{page}/");
        var response = await Get(uri, 4 * 1024 * 1024, false, token);
        return ParsePage(Encoding.UTF8.GetString(response.Bytes), page);
    }
    public static CatalogueDetails ParseDetails(CatalogueMod mod, string html)
    {
        ValidatePage(mod.Page);
        string description = Element(html, "div", "class", "description_text");
        if (description.Length == 0) throw new InvalidDataException("The complete mod description is unavailable. Compatibility cannot be reviewed from the summary alone.");
        var variants = new List<CatalogueVariant>();
        string downloads = Element(html, "ul", "class", "download_files_list");
        string id = Match(mod.Page.AbsolutePath, @"/([0-9]+)-").Groups[1].Value;
        foreach (Match li in Matches(downloads, @"<li\b[^>]*>.*?</li>"))
        {
            if (!Attribute(li.Value[..(li.Value.IndexOf('>') + 1)], "class").Split(' ').Contains("internal")) continue;
            string filename = PlainText(Element(li.Value, "span", "class", "filename"));
            string note = PlainText(Element(li.Value, "div", "class", "filenote"));
            var button = Matches(li.Value, @"<a\b[^>]*>").FirstOrDefault(a => Attribute(a.Value, "data-href").Contains("op=showfile", StringComparison.Ordinal));
            if (button is null || filename.Length == 0) continue;
            var uri = new Uri(Home, Attribute(button.Value, "data-href"));
            if (uri.Host != Home.Host || uri.Scheme != "https" || uri.AbsolutePath != "/index.php" ||
                !Regex.IsMatch(uri.Query, @"(?:\?|&)lid=" + id + @"(?:&|$)")) continue;
            string hash = Match(li.Value, @"virustotal\.com/gui/file/([a-f0-9]{64})").Groups[1].Value;
            bool flagged = Match(li.Value, @"class=['""][^'""]*virustotal\s+(red|danger)").Success;
            variants.Add(new(note, filename, uri, hash.Length == 64 ? hash.ToUpperInvariant() : null, flagged));
        }
        var repositories = Matches(description, @"<a\b[^>]*>").Select(a => Attribute(a.Value, "href"))
            .Select(s => Uri.TryCreate(s, UriKind.Absolute, out var uri) ? uri : null)
            .Where(u => u is { Scheme: "https", Host: "github.com", IsDefaultPort: true } && u.UserInfo.Length == 0 && Regex.IsMatch(u.AbsolutePath, @"^/[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+(?:/.*)?$"))
            .Select(u => new Uri("https://github.com/" + string.Join('/', u!.AbsolutePath.Trim('/').Split('/').Take(2))))
            .Distinct().Take(5).ToArray();
        return new(mod, PlainText(description), variants, repositories);
    }
    public async Task<CatalogueDetails> DetailsAsync(CatalogueMod mod, CancellationToken token)
    {
        ValidatePage(mod.Page);
        var response = await Get(mod.Page, 4 * 1024 * 1024, false, token);
        return ParseDetails(mod, Encoding.UTF8.GetString(response.Bytes));
    }
    private static bool Allowed(Uri uri, bool downloads) => uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        (uri.Host is "libertycity.net" or "files.libertycity.net" || downloads && uri.Host is "api.github.com" or "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com");
    private async Task<(byte[] Bytes, Uri Source)> Get(Uri uri, int limit, bool downloads, CancellationToken token)
    {
        for (int redirect = 0; redirect < 6; redirect++)
        {
            if (!Allowed(uri, downloads)) throw new InvalidDataException("The catalogue download points to an unsupported host. Open the source page for manual installation.");
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd(AppVersion.UserAgent);
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is >= 300 and <= 399 && response.Headers.Location is { } location) { uri = new Uri(uri, location); continue; }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("The catalogue response exceeds its size limit.");
            using var input = await response.Content.ReadAsStreamAsync(token);
            using var output = new MemoryStream();
            var buffer = new byte[65536]; int count;
            while ((count = await input.ReadAsync(buffer, token)) > 0)
            {
                if (output.Length + count > limit) throw new InvalidDataException("The catalogue response exceeds its size limit.");
                await output.WriteAsync(buffer.AsMemory(0, count), token);
            }
            return (output.ToArray(), uri);
        }
        throw new IOException("The download redirected too many times.");
    }
    public async Task<CataloguePackage> DownloadAsync(CatalogueDetails details, CatalogueVariant variant, CancellationToken token)
    {
        if (!details.Variants.Contains(variant) || variant.Flagged) throw new InvalidDataException("This catalogue variant cannot be downloaded.");
        if (variant.Sha256 is null) throw new InvalidDataException("No published SHA-256 is available for this archive. Download it from the source page and use Add mod for a manual review.");
        // Prefer an author's public release whose asset digest exactly matches
        // the archive on LibertyCity. Never substitute the newest, different file.
        foreach (var repository in details.Repositories)
        {
            var result = await Get(new Uri("https://api.github.com/repos" + repository.AbsolutePath + "/releases?per_page=20"), 4 * 1024 * 1024, true, token);
            using var json = JsonDocument.Parse(result.Bytes);
            if (json.RootElement.ValueKind != JsonValueKind.Array) continue;
            foreach (var release in json.RootElement.EnumerateArray())
            {
                if (!release.TryGetProperty("assets", out var assets)) continue;
                foreach (var asset in assets.EnumerateArray())
                {
                    if (!Value(asset, "digest").Equals("sha256:" + variant.Sha256, StringComparison.OrdinalIgnoreCase)) continue;
                    string url = Value(asset, "browser_download_url");
                    if (!url.StartsWith(repository.AbsoluteUri + "/releases/download/", StringComparison.Ordinal)) continue;
                    var download = await Get(new Uri(url), 128 * 1024 * 1024, true, token);
                    return VerifyPackage(download.Bytes, Value(asset, "name"), variant.Sha256, download.Source);
                }
            }
        }
        var direct = await Get(variant.Download, 128 * 1024 * 1024, true, token);
        if (direct.Bytes.Length < 4 || direct.Bytes[0] != 'P' || direct.Bytes[1] != 'K')
            throw new InvalidDataException("LibertyCity requires a browser, sign-in or verification for this download. Open the source page, download the archive, then choose Review downloaded file here. No verification page is bypassed.");
        return VerifyPackage(direct.Bytes, variant.FileName, variant.Sha256, direct.Source);
    }
    public static CataloguePackage VerifyPackage(byte[] bytes, string name, string sha256, Uri source)
    {
        if (bytes.Length > 128 * 1024 * 1024 || !ModManager.Hash(bytes).Equals(sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The downloaded archive does not match the selected catalogue file's SHA-256. Nothing was installed.");
        if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Automatic installation supports ZIP archives. Extract this archive manually using an appropriate tool.");
        return new(bytes, name, sha256, source);
    }
}
