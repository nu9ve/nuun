namespace Nuun.Core.Shell;

/// <summary>
/// The licenses of the third-party code nüün carries: <c>ThirdParty.txt</c> beside the app, written by the core's
/// <c>nu9ve_notices.py</c> when it is packaged (scripts/windows/package-msix.ps1). A development build may not have it.
/// </summary>
public static class ThirdPartyNotices
{
    public const string FileName = "ThirdParty.txt";

    /// <summary>The notices beside the app, or null when this build carries none.</summary>
    public static string? Find(string appFolder)
    {
        var path = Path.Combine(appFolder, FileName);
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// A copy to open, in <paramref name="folder"/>: Windows does not let another program read inside an installed
    /// package. A copy that a program holds open is opened again as it is.
    /// </summary>
    public static string CopyTo(string folder, string notices)
    {
        var copy = Path.Combine(folder, "nuun-third-party-licenses.txt");
        try { File.Copy(notices, copy, overwrite: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException && File.Exists(copy)) { }
        return copy;
    }
}
