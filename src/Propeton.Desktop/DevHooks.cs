namespace Propeton.Desktop;

/// <summary>
/// Developer-only hooks. They exist in Debug builds only: in a Release (installed) build they return null, so no environment variable
/// can skip the sign-in or drive the window.
/// </summary>
internal static class DevHooks
{
#if DEBUG
    public static string? SnapshotPng => Environment.GetEnvironmentVariable("PROPETON_SNAPSHOT_PNG");
    public static string? SnapshotPage => Environment.GetEnvironmentVariable("PROPETON_SNAPSHOT_PAGE");
#else
    public static string? SnapshotPng => null;
    public static string? SnapshotPage => null;
#endif
}
