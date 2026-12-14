namespace SixEdit.Application;

// The adapter must include shared dependencies and explicitly represent absent components.
public sealed record TargetComponent(string Key, byte[]? Bytes);
public sealed record ExpectedComponent(string Key, string? Sha256);
public interface IProtectedTarget
{
    string Identity { get; }
    IReadOnlyList<TargetComponent> ReadScope();
    void ApplyPrepared();
}
