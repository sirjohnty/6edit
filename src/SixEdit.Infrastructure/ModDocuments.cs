using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace SixEdit.Infrastructure;

// Text is null for formats 6edit cannot show, such as PDF.
public sealed record ModDocument(string Name, string? Text);

// Finds readmes and install notes in a mod file so they can be read before anything
// is installed. The text is only displayed, never interpreted.
public static class ModDocuments
{
    private const int MaxText = 128 * 1024, MaxDocuments = 10;
    private static readonly string[] TextTypes = [".txt", ".md", ".markdown", ".nfo", ".diz", ""], OtherTypes = [".pdf", ".rtf", ".doc", ".docx", ".odt", ".htm", ".html"];
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Install = new("install|instruction|how.?to|setup|getting.?started", Options);
    private static readonly Regex Readme = new("read.?me|leia.?me|lee.?me|lisez.?moi|lies.?mich|прочти|important|manual|guide|usage|require", Options);
    private static readonly Regex Legal = new("^(?:licen[cs]e|copying|notice|credits|third.?party|change.?log|changes|sha256sums|checksums)", Options);

    private static int Rank(string name)
    {
        string leaf = Path.GetFileName(name), extension = Path.GetExtension(leaf).ToLowerInvariant(), stem = Path.GetFileNameWithoutExtension(leaf);
        bool text = TextTypes.Contains(extension);
        if (!text && !OtherTypes.Contains(extension) || Legal.IsMatch(stem)) return -1;
        if (Install.IsMatch(stem)) return 0;
        if (Readme.IsMatch(stem)) return 1;
        // Any other note beside the mod, or one wrapper folder down, may still matter.
        return extension.Length > 0 && name.Count(c => c is '/' or '\\') <= 1 ? 2 : -1;
    }

    private static string Read(ZipArchiveEntry entry)
    {
        using var input = entry.Open();
        var buffer = new byte[MaxText + 1];
        int length = input.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        bool cut = length > MaxText;
        var bytes = buffer.AsSpan(0, Math.Min(length, MaxText)).ToArray();
        string text;
        if (bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble)) text = Encoding.Unicode.GetString(bytes);
        else if (bytes.AsSpan().StartsWith(Encoding.BigEndianUnicode.Preamble)) text = Encoding.BigEndianUnicode.GetString(bytes);
        else
        {
            // Older notes are often not UTF-8. A cut file may end inside a character.
            try { text = new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException) { text = cut ? Encoding.UTF8.GetString(bytes) : Encoding.Latin1.GetString(bytes); }
        }
        text = Regex.Replace(text.Replace("\r\n", "\n").Replace('\r', '\n'), @"[\p{Cc}\p{Cf}-[\n\t]]", "").Trim();
        return cut ? text + "\n\n… The rest is in the archive." : text;
    }

    public static IReadOnlyList<ModDocument> Find(string file)
    {
        ModManager.CheckPath(file);
        if (Path.GetExtension(file).ToLowerInvariant() is not (".zip" or ViseMods.Extension)) return [];
        using var archive = ZipFile.OpenRead(file);
        return archive.Entries.Take(4096).Where(e => !e.FullName.EndsWith('/') && e.Length > 0).Select(e => (Entry: e, Rank: Rank(e.FullName))).Where(e => e.Rank >= 0)
            .OrderBy(e => e.Rank).ThenBy(e => e.Entry.FullName.Count(c => c == '/')).ThenBy(e => e.Entry.FullName, StringComparer.OrdinalIgnoreCase).Take(MaxDocuments)
            .Select(e => new ModDocument(e.Entry.FullName, TextTypes.Contains(Path.GetExtension(e.Entry.FullName).ToLowerInvariant()) ? Read(e.Entry) : null))
            .Where(d => d.Text is null || d.Text.Length > 0).ToArray();
    }
}
