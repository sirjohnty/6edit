using System.Text.Json;

namespace SixEdit.Infrastructure;

public sealed record ModRemoval(string Name, string ExpectedHash, byte[]? Restore);
public sealed record ModUninstallPlan(string Folder, string Framework, IReadOnlyList<ModRemoval> Files, IReadOnlyList<string> Kept);

public sealed partial class ModManager
{
    private sealed record ModInstallReceipt(int Schema, string Folder, string Description, DateTimeOffset CompletedAt,
        IReadOnlyDictionary<string, string> Installed, IReadOnlyDictionary<string, string?> Previous);
    private sealed record Receipt(string Directory, ModInstallReceipt Data, bool Legacy = false);
    internal static string CanonicalEntry(string name)
    {
        if (name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)) name = name[..^9];
        if (name.EndsWith(".off", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return name.Replace("plugins/.disabled/", "plugins/", StringComparison.OrdinalIgnoreCase).Replace("scripts/.disabled/", "scripts/", StringComparison.OrdinalIgnoreCase);
    }
    internal static IEnumerable<string> Aliases(string name)
    {
        yield return name;
        string active = CanonicalEntry(name);
        yield return active; yield return active + ".off"; yield return active + ".disabled";
        if (active.StartsWith("plugins/", StringComparison.OrdinalIgnoreCase)) yield return "plugins/.disabled/" + active[8..];
        if (active.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase)) yield return "scripts/.disabled/" + active[8..];
    }

    private IReadOnlyList<Receipt> InstallReceipts(string folder)
    {
        string history = Path.Combine(dataFolder, "mod-history"); CheckPath(history);
        if (!Directory.Exists(history)) return [];
        var result = new List<Receipt>();
        int visited = 0;
        foreach (string operation in Directory.EnumerateDirectories(history).Take(10001))
        {
            if (++visited > 10000) throw new IOException("Too many install records. The framework files have been retained.");
            if (!Guid.TryParseExact(Path.GetFileName(operation), "N", out _)) continue;
            CheckPath(operation);
            string receipt = At(operation, "installed.json");
            if (!File.Exists(At(operation, "complete.txt"))) continue;
            if (!File.Exists(receipt))
            {
                string legacy = At(operation, "operation.json");
                if (!File.Exists(legacy)) continue;
                if (new FileInfo(legacy).Length > 8 * 1024 * 1024) throw new InvalidDataException("An install record is too large.");
                using var old = JsonDocument.Parse(File.ReadAllBytes(legacy));
                if (!old.RootElement.TryGetProperty("Folder", out var oldFolder) || !old.RootElement.TryGetProperty("Description", out var description) ||
                    !old.RootElement.TryGetProperty("Expected", out var expected)) continue;
                if (!Path.GetFullPath(oldFolder.GetString()!).Equals(Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase) ||
                    !ViseManager.IsInstall(description.GetString()!)) continue;
                var previous = JsonSerializer.Deserialize<Dictionary<string, string?>>(expected.GetRawText())!;
                var current = new Dictionary<string, string>();
                foreach (string name in previous.Keys.Where(n => RemovableName(n)))
                {
                    string? target = Aliases(name).Where(n => RemovableName(n)).Select(n => At(folder, n)).FirstOrDefault(File.Exists);
                    if (target is null || new FileInfo(target).Length > 128 * 1024 * 1024) continue;
                    byte[] bytes = File.ReadAllBytes(target);
                    if (FrameworkBinary(name, bytes)) current.Add(name, Hash(bytes));
                }
                result.Add(new(operation, new(1, folder, description.GetString()!, new DateTimeOffset(File.GetLastWriteTimeUtc(At(operation, "complete.txt"))), current, previous), true));
                continue;
            }
            if (new FileInfo(receipt).Length > 8 * 1024 * 1024) throw new InvalidDataException("An install receipt is too large.");
            var data = JsonSerializer.Deserialize<ModInstallReceipt>(File.ReadAllBytes(receipt));
            if (data is null || data.Schema != 1 || data.Installed is null || data.Previous is null) throw new InvalidDataException("An install receipt is invalid.");
            if (Path.GetFullPath(data.Folder).Equals(Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase) &&
                ViseManager.IsInstall(data.Description)) result.Add(new(operation, data));
        }
        return result.OrderByDescending(r => r.Data.CompletedAt).ToArray();
    }
    // Hashes of files a VISE installer wrote here, so an update can tell shipped
    // libraries from files the user edited. Unreadable records only mean "unknown".
    public ISet<string> ShippedViseFiles(string folder)
    {
        var shipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? name, string? hash) { if (name is not null && hash is not null) shipped.Add(ShippedKey(name.Replace('\\', '/'), hash)); }
        foreach (var receipt in InstallReceipts(folder))
            if (!receipt.Legacy) foreach (var file in receipt.Data.Installed) Add(file.Key, file.Value);
        foreach (var file in ViseRecords.Hashes(folder)) Add(file.Key, file.Value);
        return shipped;
    }
    internal static string ShippedKey(string name, string hash) => CanonicalEntry(name) + "|" + hash;
    private static bool Export(byte[] bytes, string name)
    {
        try { return ModCompatibility.HasExport(bytes, name); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or BadImageFormatException or ArgumentException or OverflowException) { return false; }
    }
    private static bool FrameworkBinary(string path, byte[] bytes)
    {
        string name = Path.GetFileName(path).Replace(".disabled", "", StringComparison.OrdinalIgnoreCase).Replace(".off", "", StringComparison.OrdinalIgnoreCase);
        if (name.Equals("ViceHook.dll", StringComparison.OrdinalIgnoreCase)) return Export(bytes, "vise_compat_vicehook_init");
        if (name.Equals("vise_core.dll", StringComparison.OrdinalIgnoreCase)) return Export(bytes, "vise_core_bootstrap") || Export(bytes, "vise_core_bootstrap_utf8");
        if (name.Equals("xinput1_4.dll", StringComparison.OrdinalIgnoreCase)) return ViseManager.IsViseProxy(bytes);
        if (name.Equals("vise-bundle.json", StringComparison.OrdinalIgnoreCase))
        {
            try { using var json = JsonDocument.Parse(bytes); return json.RootElement.GetProperty("schema").GetString() == "vise.bundle_manifest.v1"; }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return false; }
        }
        return name.StartsWith("vise-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".asi", StringComparison.OrdinalIgnoreCase) && Export(bytes, "vise_plugin_init");
    }
    private static bool RemovableName(string name)
    {
        string canonical = CanonicalEntry(name);
        if (ViseKerosene.IsTranslation(canonical) || ViseRecords.Names.Contains(name, StringComparer.OrdinalIgnoreCase)) return true;
        if (canonical.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) || canonical.Equals("plugins/vise-menu-settings.json", StringComparison.OrdinalIgnoreCase) ||
            canonical.StartsWith("plugins/locales/", StringComparison.OrdinalIgnoreCase) || canonical.StartsWith("mods/", StringComparison.OrdinalIgnoreCase) || canonical.StartsWith("packages/", StringComparison.OrdinalIgnoreCase) ||
            canonical.Contains(".data/", StringComparison.OrdinalIgnoreCase)) return false;
        canonical = System.Text.RegularExpressions.Regex.Replace(canonical, @"\.pre-vise\.bak(?:-\d+)?$", "");
        return new[] { "vise_core.dll", "xinput1_4.dll", "xinput1_4_orig.dll", "ViceHook.dll", "vise-bundle.json" }.Contains(canonical, StringComparer.OrdinalIgnoreCase) ||
            name.StartsWith("profiles/", StringComparison.OrdinalIgnoreCase) || name.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("plugins/", StringComparison.OrdinalIgnoreCase) || name.StartsWith("licenses/", StringComparison.OrdinalIgnoreCase) || name.StartsWith("tools/", StringComparison.OrdinalIgnoreCase);
    }
    public ModUninstallPlan PrepareUninstall(string folder)
    {
        CheckPath(folder);
        var receipts = InstallReceipts(folder);
        var preserved = new List<string>();
        string manifestPath = At(folder, "vise-bundle.json");
        if (File.Exists(manifestPath))
        {
            if (new FileInfo(manifestPath).Length > 1024 * 1024) throw new InvalidDataException("The VISE manifest is too large.");
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
            if (manifest.RootElement.GetProperty("schema").GetString() != "vise.bundle_manifest.v1") throw new InvalidDataException("The VISE manifest is unsupported.");
            if (manifest.RootElement.TryGetProperty("preserved_user_files", out var userFiles))
                foreach (var item in userFiles.EnumerateArray())
                {
                    string value = item.GetString()!; _ = At(folder, value.TrimEnd('/')); preserved.Add(value);
                }
        }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var receipt in receipts)
            foreach (string name in receipt.Data.Installed.Keys)
                foreach (string alias in Aliases(name)) if (RemovableName(alias)) names.Add(alias);
        string[] legacy = ["vise_core.dll", "xinput1_4.dll", "xinput1_4.dll.off", "xinput1_4.dll.disabled", "ViceHook.dll", "vise-bundle.json", "plugins/vise-menu.asi", "plugins/vise-luau.asi", "plugins/vise-vfs.asi", "plugins/vise-mnk.asi", "plugins/vise-textures.asi", "plugins/vise-console.asi",
                "plugins/.disabled/vise-menu.asi", "plugins/.disabled/vise-luau.asi", "plugins/.disabled/vise-vfs.asi", "plugins/.disabled/vise-mnk.asi", "plugins/.disabled/vise-textures.asi", "plugins/.disabled/vise-console.asi"];
        names.UnionWith(legacy.SelectMany(Aliases).Where(n => RemovableName(n)));
        // VISE's own installers record what they wrote and keep replaced files as .pre-vise.bak.
        var recorded = ViseRecords.Hashes(folder);
        foreach (string name in recorded.Keys)
            foreach (string alias in Aliases(name)) if (RemovableName(alias)) names.Add(alias);
        var removals = new List<ModRemoval>(); var kept = new List<string>();
        foreach (string name in names.OrderBy(n => n.Equals("xinput1_4.dll", StringComparison.OrdinalIgnoreCase) || n.Equals("ViceHook.dll", StringComparison.OrdinalIgnoreCase) ? 0 : 1))
        {
            if (preserved.Any(p => p.EndsWith('/') ? name.StartsWith(p, StringComparison.OrdinalIgnoreCase) : name.Equals(p, StringComparison.OrdinalIgnoreCase))) continue;
            if (ViseRecords.Names.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            string path = At(folder, name);
            if (!File.Exists(path)) continue;
            if (new FileInfo(path).Length > 128 * 1024 * 1024) { kept.Add(name + " (too large to verify)"); continue; }
            byte[] current = File.ReadAllBytes(path); string hash = Hash(current);
            var owners = receipts.SelectMany(r => r.Data.Installed.Keys.Where(k => CanonicalEntry(k).Equals(CanonicalEntry(name), StringComparison.OrdinalIgnoreCase))
                .Select(k => (Receipt: r, Name: k))).ToArray();
            var match = owners.FirstOrDefault(r => r.Receipt.Data.Installed[r.Name].Equals(hash, StringComparison.OrdinalIgnoreCase));
            Receipt? owner = match.Receipt;
            string recordedName = match.Name ?? name;
            if (recorded.TryGetValue(CanonicalEntry(name), out string? recordedHash) && (owner is not null || recordedHash.Equals(hash, StringComparison.OrdinalIgnoreCase)))
            {
                byte[]? earlierFile = null;
                if (ViseRecords.Backup(folder, CanonicalEntry(name)) is { } bak && !removals.Any(r => r.Name.Equals(bak, StringComparison.OrdinalIgnoreCase)) && new FileInfo(At(folder, bak)).Length <= 128 * 1024 * 1024)
                {
                    byte[] saved = File.ReadAllBytes(At(folder, bak));
                    if (!FrameworkBinary(name, saved)) { earlierFile = saved; removals.Add(new(bak, Hash(saved), null)); }
                }
                string chained = At(folder, "xinput1_4_orig.dll");
                if (CanonicalEntry(name).Equals("xinput1_4.dll", StringComparison.OrdinalIgnoreCase) && File.Exists(chained) && (FileHash(chained) == ViseRecords.PreservedProxy(folder) || receipts.Any(r => r.Data.Installed.TryGetValue("xinput1_4_orig.dll", out string? h) && h == FileHash(chained))) &&
                    !removals.Any(r => r.Name.Equals("xinput1_4_orig.dll", StringComparison.OrdinalIgnoreCase)))
                {
                    earlierFile ??= File.ReadAllBytes(chained);
                    removals.Add(new("xinput1_4_orig.dll", FileHash(chained), null));
                }
                removals.Add(new(name, hash, earlierFile)); continue;
            }
            if (owner is null && owners.Length > 0) { kept.Add(name + " (changed since installation)"); continue; }
            if (owner is null && !FrameworkBinary(name, current)) { kept.Add(name + " (ownership could not be verified)"); continue; }
            byte[]? restore = null;
            var visited = new HashSet<string>();
            while (owner is not null)
            {
                if (!visited.Add(owner.Directory)) throw new InvalidDataException("An install history contains a cycle.");
                if (!owner.Data.Previous.TryGetValue(recordedName, out string? previous)) throw new InvalidDataException("An install receipt is missing the original file identity.");
                if (previous is null) break;
                string backup = At(owner.Directory, recordedName);
                if (!File.Exists(backup) || FileHash(backup) != previous) throw new IOException("The previous " + name + " could not be verified. Nothing was removed.");
                byte[] original = File.ReadAllBytes(backup);
                var earlier = receipts.Where(r => r.Data.CompletedAt < owner.Data.CompletedAt && !r.Legacy)
                    .SelectMany(r => r.Data.Installed.Keys.Where(k => CanonicalEntry(k).Equals(CanonicalEntry(name), StringComparison.OrdinalIgnoreCase) && r.Data.Installed[k] == previous)
                        .Select(k => (Receipt: r, Name: k))).FirstOrDefault();
                if (earlier.Receipt is null && FrameworkBinary(name, original))
                    earlier = receipts.Where(r => r.Legacy && r.Data.CompletedAt < owner.Data.CompletedAt)
                        .SelectMany(r => r.Data.Previous.Keys.Where(k => CanonicalEntry(k).Equals(CanonicalEntry(name), StringComparison.OrdinalIgnoreCase)).Select(k => (Receipt: r, Name: k))).FirstOrDefault();
                if (earlier.Receipt is not null) { owner = earlier.Receipt; recordedName = earlier.Name; continue; }
                if (!FrameworkBinary(name, original)) restore = original;
                break;
            }
            if (!removals.Any(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) removals.Add(new(name, hash, restore));
        }
        foreach (string name in ViseRecords.Names.Where(n => File.Exists(At(folder, n))))
            if (!removals.Any(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) removals.Add(new(name, FileHash(At(folder, name)), null));
        return new(Path.GetFullPath(folder), "VISE", removals, kept);
    }

    // Only folders this removal emptied, never the launcher's own folder.
    private static void RemoveEmptyFolders(ModUninstallPlan plan)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(plan.Folder));
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in plan.Files.Where(f => f.Restore is null))
            for (string? parent = Path.GetDirectoryName(At(plan.Folder, file.Name)); parent is not null && parent.Length > root.Length; parent = Path.GetDirectoryName(parent)) folders.Add(parent);
        foreach (string folder in folders.OrderByDescending(f => f.Length))
            try { if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Uninstall(ModUninstallPlan plan, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); CheckPath(plan.Folder);
        if (plan.Files.Count == 0) return;
        if (plan.Files.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != plan.Files.Count || plan.Framework == "VISE" && plan.Files.Any(f => !RemovableName(f.Name)))
            throw new InvalidDataException("The uninstall contains an unsupported path.");
        using var ownership = new FileStream(At(plan.Folder, ".6edit-mods.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        void Verify(ModRemoval file)
        {
            string path = At(plan.Folder, file.Name);
            if (!File.Exists(path) || FileHash(path) != file.ExpectedHash) throw new IOException("A file changed after review. Refresh and try again.");
        }
        var originals = new Dictionary<string, byte[]>();
        foreach (var file in plan.Files)
        {
            token.ThrowIfCancellationRequested(); Verify(file);
            using var input = new FileStream(At(plan.Folder, file.Name), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            using var copy = new MemoryStream(); input.CopyTo(copy); originals.Add(file.Name, copy.ToArray());
        }
        string operation = Path.Combine(dataFolder, "mod-history", Guid.NewGuid().ToString("N")); CheckPath(operation); Directory.CreateDirectory(operation);
        foreach (var file in plan.Files)
        {
            string backup = At(operation, file.Name); Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            using (var output = new FileStream(backup, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { output.Write(originals[file.Name]); output.Flush(true); }
            if (FileHash(backup) != file.ExpectedHash) throw new IOException("The uninstall archive failed verification. No files were removed.");
        }
        File.WriteAllText(Path.Combine(operation, "uninstall.json"), JsonSerializer.Serialize(new { Schema = 1, plan.Folder, plan.Framework, Files = plan.Files.Select(f => new { f.Name, f.ExpectedHash, RestoreHash = f.Restore is null ? null : Hash(f.Restore) }) }));
        var applied = new List<ModRemoval>();
        void Publish(string path, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string stage = Path.Combine(Path.GetDirectoryName(path)!, ".6edit-uninstall-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var file = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { file.Write(bytes); file.Flush(true); }
                if (FileHash(stage) != Hash(bytes)) throw new IOException("A restored framework file failed verification.");
                if (File.Exists(path)) File.Replace(stage, path, null); else File.Move(stage, path, overwrite: false);
            }
            finally { if (File.Exists(stage)) File.Delete(stage); }
        }
        try
        {
            foreach (var file in plan.Files)
            {
                token.ThrowIfCancellationRequested(); Verify(file);
                string path = At(plan.Folder, file.Name);
                if (file.Restore is null) File.Delete(path); else Publish(path, file.Restore);
                applied.Add(file);
            }
            File.WriteAllText(Path.Combine(operation, "complete.txt"), DateTimeOffset.UtcNow.ToString("O"));
            RemoveEmptyFolders(plan);
        }
        catch
        {
            foreach (var file in applied.AsEnumerable().Reverse())
            {
                string path = At(plan.Folder, file.Name);
                if (file.Restore is null ? File.Exists(path) : !File.Exists(path) || FileHash(path) != Hash(file.Restore))
                    throw new IOException("Another program changed a file during uninstall. The original files are retained in mod history for recovery.");
                Publish(path, originals[file.Name]);
            }
            throw;
        }
    }
}
