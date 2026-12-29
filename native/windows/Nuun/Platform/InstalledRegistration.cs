using Nu9ve.WinUI;
using Nuun.Core.Engine;
using Windows.ApplicationModel;

namespace Nuun.Platform;

/// <summary>
/// Says to the other apps of the suite that nüün is installed and where its engine is (nu9ve-registry-v1 §10): Kyū
/// asks it and devyat renames its sessions through it. Written each time nüün opens, because every update moves the
/// package's folder; the file changes only when something in it did.
/// </summary>
/// <remarks>
/// Only the installed package writes it: not a QA run (NUUN_QA_ROOT), a development build nor a copied folder, which
/// would send the others to an engine that is not the person's.
/// </remarks>
public static class InstalledRegistration
{
    /// <summary>Never throws; a failure is kept for diagnosis and nüün works the same without it.</summary>
    public static void Publish()
    {
#if !NUUN_DEVELOPMENT
        if (Storage.IsQa || !ProtocolRegistration.Packaged) return;
        try
        {
            if (InstalledRecord.DefaultFolder(Environment.GetEnvironmentVariable) is not { } folder) return;
            var package = Package.Current;
            new InstalledRecord(MainWindow.Version.Split('+')[0], package.InstalledPath, package.Id.PublisherId)
                .Publish(folder, DateTimeOffset.UtcNow);
        }
        catch (Exception error)
        {
            Storage.Write("last-installed-error.txt", $"{DateTimeOffset.UtcNow:O}\n{error}\n");
        }
#endif
    }
}
