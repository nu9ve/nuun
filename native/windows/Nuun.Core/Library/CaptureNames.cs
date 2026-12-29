namespace Nuun.Core.Library;

/// <summary>
/// How a session of devyat is told apart by its folder. The app was called Stalker until 2026-12-28 and what it saved
/// keeps that name for good, so both are read (engine: `capture_names.rs`).
/// </summary>
public static class CaptureNames
{
    public static readonly IReadOnlyList<string> Suffixes = [".devyat", ".stalker"];

    public static bool IsBundle(string path) => Suffixes.Any(suffix => path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
}
