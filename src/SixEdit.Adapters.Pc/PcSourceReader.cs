using System.Text;
using System.Text.RegularExpressions;
using SixEdit.Application;
using SixEdit.Core;

namespace SixEdit.Adapters.Pc;

public sealed partial class PcSourceReader(string appData) : IPcSourceReader, IOriginalReader, IStoryDetailsReader
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "artifacts", "backups", "backup", "originals", "fixtures", "private-fixtures", "staging", "planning",
        "saves.old", "saves.bak", "saves.backup"
    };

    [GeneratedRegex(@"^(SARC[0-9]{4}|Player|SettingsProfileSettings)~([a-fA-F0-9]{16})$", RegexOptions.CultureInvariant)]
    private static partial Regex ContainerName();

    [GeneratedRegex(@"^v[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex RevisionName();

    public IReadOnlyList<SaveProfile> Discover(string selectedFolder, CancellationToken cancellation)
    {
        var root = new DirectoryInfo(Path.GetFullPath(selectedFolder));
        if (!root.Exists) throw new DirectoryNotFoundException("The selected folder is unavailable.");
        bool disposable = ReplacementWorkspace.Contains(appData, root.FullName);
        for (var parent = root; parent is not null; parent = parent.Parent)
        {
            if (parent.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                ((!disposable || ReplacementWorkspace.Contains(appData, parent.FullName)) && IsProtected(parent)))
                throw new InvalidDataException("Choose a source outside project files, backups and portable stores.");
        }

        var profiles = new Dictionary<string, List<Container>>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<(DirectoryInfo Folder, int Depth)>();
        pending.Push((root, 0));
        int visited = 0;
        void Count()
        {
            cancellation.ThrowIfCancellationRequested();
            if (++visited >= 50_000) throw new InvalidDataException("Discovery reached the 50,000-entry limit.");
        }

        while (pending.TryPop(out var item))
        {
            cancellation.ThrowIfCancellationRequested();
            // A runtime's cache can contain hundreds of thousands of generated files.
            // Its connected storage lives under data. Keep generic folder discovery for
            // user-selected saves trees and unfamiliar layouts.
            bool runtime = File.Exists(Path.Combine(item.Folder.FullName, "bin", "larp.exe"));
            if (!runtime && File.Exists(Path.Combine(item.Folder.FullName, "game_scarlett_master.exe")))
                continue;
            foreach (var entry in item.Folder.EnumerateFileSystemInfos())
            {
                Count();
                if (entry is not DirectoryInfo folder) continue;
                if (runtime && !folder.Name.Equals("data", StringComparison.OrdinalIgnoreCase)) continue;
                var match = ContainerName().Match(folder.Name);
                if (match.Success)
                {
                    if (!profiles.TryGetValue(item.Folder.FullName, out var containers))
                    {
                        if (profiles.Count >= 256) throw new InvalidDataException("Discovery exceeded 256 candidate profiles.");
                        profiles.Add(item.Folder.FullName, containers = []);
                    }
                    var label = match.Groups[1].Value;
                    var container = Inspect(folder, label, match.Groups[2].Value, Count, cancellation, disposable);
                    containers.Add(container);
                    continue;
                }
                // An unfamiliar spelling of a known container cannot establish blank slots.
                if (folder.Name.StartsWith("SARC", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("This folder includes an unsupported story container.");
                if (IsProtected(folder)) continue;
                if (item.Depth + 1 >= 24) throw new InvalidDataException("Discovery reached the folder depth limit.");
                pending.Push((folder, item.Depth + 1));
            }
        }

        var recognised = profiles.Where(p => p.Value.Any(c => c.State == SlotState.Present))
            .OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Select(p => ToProfile(p.Key, p.Value)).ToArray();
        if (profiles.Count != recognised.Length)
        {
            var uncertain = profiles.Values.Where(group => group.All(c => c.State != SlotState.Present))
                .SelectMany(group => group.Select(c => c.State)).Distinct();
            throw new InvalidDataException("A candidate profile could not be verified (" + string.Join(", ", uncertain) +
                "). Choose a more specific folder or inspect the source.");
        }
        return recognised;
    }

    private bool IsProtected(DirectoryInfo folder) =>
        folder.Attributes.HasFlag(FileAttributes.ReparsePoint) || Reserved.Contains(folder.Name) ||
        string.Equals(folder.FullName, Path.GetFullPath(appData), StringComparison.OrdinalIgnoreCase) ||
        File.Exists(Path.Combine(folder.FullName, "store.json")) ||
        File.Exists(Path.Combine(folder.FullName, "store.lock")) ||
        File.Exists(Path.Combine(folder.FullName, "catalogue.sqlite")) ||
        File.Exists(Path.Combine(folder.FullName, "SixEdit.slnx")) ||
        File.Exists(Path.Combine(folder.FullName, "6edit_Documentation.docx")) ||
        (folder.Name.Equals("Data", StringComparison.OrdinalIgnoreCase) && folder.Parent is { } parent &&
         File.Exists(Path.Combine(parent.FullName, "6edit.exe")));

    private sealed record Container(string Label, SlotState State, string[] Paths, string? Fingerprint = null,
        SaveHeaderMetadata? Metadata = null);

    private static Container Inspect(DirectoryInfo folder, string label, string suffix, Action count, CancellationToken token, bool disposable)
    {
        var paths = new List<string>();
        try
        {
            if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) return new(label, SlotState.Unsupported, []);
            bool unknown = false;
            foreach (var entry in folder.EnumerateFileSystemInfos())
            {
                count();
                if (entry is DirectoryInfo && RevisionName().IsMatch(entry.Name)) paths.Add(entry.FullName);
                else unknown = true;
            }
            if (paths.Count > 1)
            {
                if (!disposable || unknown) return new(label, SlotState.Ambiguous, paths.ToArray());
                // LarpCity 1.3.1 reads the highest complete numbered generation. Only the
                // disposable qualification profile accepts this route while game review is pending.
                var versions = new SortedDictionary<ulong, string>();
                foreach (var path in paths)
                {
                    string number = Path.GetFileName(path)[1..];
                    if (!ulong.TryParse(number, out ulong version) || version.ToString() != number ||
                        !versions.TryAdd(version, path)) return new(label, SlotState.Ambiguous, paths.ToArray());
                }
                paths = [versions.Last().Value];
            }
            ulong hash = 14695981039346656037;
            foreach (byte b in Encoding.ASCII.GetBytes(label)) hash = unchecked((hash ^ b) * 1099511628211);
            if (unknown || !hash.ToString("x16").Equals(suffix, StringComparison.OrdinalIgnoreCase))
                return new(label, SlotState.Unsupported, paths.ToArray());
            if (paths.Count == 0) return new(label, SlotState.MissingComponent, []);
            var inspection = PcRevision.Read(paths[0], label, count, token);
            return new(label, inspection.State, paths.ToArray(), inspection.Fingerprint, inspection.Metadata);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return new(label, SlotState.Unreadable, paths.ToArray());
        }
    }

    private static SaveProfile ToProfile(string path, List<Container> containers)
    {
        if (containers.Any(c => c.Label.StartsWith("SARC", StringComparison.Ordinal) && int.Parse(c.Label[4..]) > 15))
            throw new InvalidDataException("The selected source uses an unsupported slot layout.");
        var slots = new List<SaveSlot>(16);
        for (int position = 0; position < 16; position++)
        {
            string label = $"SARC{(position == 0 ? 15 : position - 1):0000}";
            var matches = containers.Where(c => c.Label == label).ToArray();
            var state = matches.Length switch { 0 => SlotState.Empty, 1 => matches[0].State, _ => SlotState.Ambiguous };
            var selected = matches.Length == 1 ? matches[0] : null;
            slots.Add(new(position, state, matches.SelectMany(c => c.Paths).ToArray(), selected?.Fingerprint, selected?.Metadata));
        }
        return new(path, slots);
    }

    public CapturedSlot Capture(SaveProfile profile, SaveSlot slot, CancellationToken cancellation)
    {
        var observed = Discover(profile.Folder, cancellation).SingleOrDefault(p => p.Folder == profile.Folder);
        var current = observed?.Slots.SingleOrDefault(s => s.Position == slot.Position);
        if (current?.State != SlotState.Present || current.Fingerprint != slot.Fingerprint ||
            !current.RevisionPaths.SequenceEqual(slot.RevisionPaths))
            throw new InvalidDataException("The source changed. Choose the slot again.");
        return CaptureRevision(current, cancellation);
    }

    public StoryDetails ReadDetails(SaveSlot slot, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (slot.State != SlotState.Present || slot.Fingerprint is null || slot.RevisionPaths.Count != 1) return new();
        var components = CaptureRevision(slot, cancellation).Components;
        return PcStoryBody.Read(components[0].Bytes, components[1].Bytes, cancellation);
    }

    public CapturedSlot CaptureCurrent(string profile, int position, CancellationToken token)
    {
        if (position is < 0 or > 15 || !ReplacementWorkspace.Contains(appData, profile))
            throw new InvalidDataException("Select a slot in the disposable test profile.");
        string label = $"SARC{(position == 0 ? 15 : position - 1):0000}";
        var matches = new DirectoryInfo(profile).EnumerateDirectories(label + "~*").Take(2).ToArray();
        if (matches.Length != 1) throw new IOException("The destination container changed.");
        var match = ContainerName().Match(matches[0].Name);
        if (!match.Success || match.Groups[1].Value != label) throw new IOException("Unrecognised destination container.");
        int entries = 0;
        void Count()
        {
            token.ThrowIfCancellationRequested();
            if (++entries >= 50_000) throw new InvalidDataException("The slot exceeded its inspection limit.");
        }
        var container = Inspect(matches[0], label, match.Groups[2].Value, Count, token, true);
        if (container.State != SlotState.Present) throw new IOException("The destination slot is no longer a complete save.");
        return CaptureRevision(new(position, container.State, container.Paths, container.Fingerprint), token);
    }

    private static CapturedSlot CaptureRevision(SaveSlot slot, CancellationToken cancellation)
    {
        var revision = new DirectoryInfo(slot.RevisionPaths.Single());
        var container = revision.Parent!.Name;
        var inspection = PcRevision.Read(revision.FullName, container.Split('~')[0],
            cancellation.ThrowIfCancellationRequested, cancellation, capture: true);
        if (inspection.Components is null || inspection.Fingerprint is null || inspection.Fingerprint != slot.Fingerprint)
            throw new InvalidDataException("The selected save changed during capture.");
        return new(container, revision.Name, slot.Position, inspection.Fingerprint, inspection.Components);
    }
}
