using System.Text.Json;
using System.Text.Json.Serialization;

namespace SixEdit.Application;

public sealed record WindowBounds(int X, int Y, int Width, int Height, bool Maximised);

public sealed record Preferences(int SchemaVersion, Guid StoreId, string Theme,
    string? LastPcPickerFolder = null, string? LastExportFolder = null, WindowBounds? WindowBounds = null)
{
    public GameLaunchProfile[] GameVersions { get; init; } = [];
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extensions { get; init; }
}

public interface IPreferencesStore
{
    Preferences Settings { get; }
    void Save(Preferences value);
}

public sealed record PendingOperation(Guid Id, string Target, string Summary, bool IsReplacement = false, bool IsEdit = false, bool IsXboxEdit = false, bool IsDeletion = false);
public interface IOperationReview
{
    IReadOnlyList<PendingOperation> PendingOperations();
    string CheckExport(Guid operation, string selectedSource, string selectedProfile, string explicitlySelectedFile);
}
