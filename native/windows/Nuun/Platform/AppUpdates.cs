using Nu9ve.Updates;
using Nu9ve.WinUI;
using Nuun.Core.Localization;
using Windows.ApplicationModel;

namespace Nuun.Platform;

/// <summary>
/// Finding out there is a newer nüün (nu9ve-updates-v1 §1.1), as `AppUpdates.swift`: once a day it reads the public
/// releases on GitHub, which is the same request for everyone, and says so in the window. It downloads nothing:
/// «Descargar…» opens the releases page, and the new setup installs over this copy. In the interface's thread.
/// </summary>
static class AppUpdates
{
    static readonly Uri Downloads = new("https://github.com/nu9ve/nuun/releases");

    /// <summary>With the four figures of the package, as the release is named; the project's without one.</summary>
    public static string Version { get; } = Packaged() ?? MainWindow.Version.Split('+')[0];

    /// <summary>Only the installed app asks alone: not a build of the project nor a QA root.</summary>
    public static UpdateChecker Checker { get; } = new(Version, Path.Combine(Storage.Root, "updates.json"),
        new GitHubFeed("nu9ve", "nuun", "nuun", UpdateMachine.Current).FetchAsync, automatic: Packaged() is not null && !Storage.IsQa);

    public static string Title(AvailableRelease release) => Loc.F("nüün {0} está lista.", release.Version);

    /// <summary>What a check the person asked for said; null before one.</summary>
    public static string? Said => Checker.Phase switch
    {
        UpdatePhase.UpToDate => Loc.F("Tienes la última versión, la {0}.", Version),
        UpdatePhase.Failed => Loc.T("No se pudo buscar una versión nueva. Revisa tu conexión e inténtalo otra vez."),
        _ => null,
    };

    /// <summary>At launch and on coming back to the window.</summary>
    public static void Look() => _ = Checker.CheckIfDueAsync();

    public static void OpenDownloads() => _ = Windows.System.Launcher.LaunchUriAsync(Downloads);

    static string? Packaged()
    {
        try
        {
            var version = Package.Current.Id.Version;
            return $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}";
        }
        catch (InvalidOperationException) { return null; }
    }
}
