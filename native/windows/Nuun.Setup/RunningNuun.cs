using System.ComponentModel;
using System.Diagnostics;
using Nu9ve.Stage;

namespace Nuun.Setup;

/// <summary>
/// The installed nüün that is open. Windows does not update a package in use, and this Setup never ends it: it may be in the
/// middle of a copy. It says how to close it, and waits.
/// </summary>
static class RunningNuun
{
    /// <summary>The app, its engine and the suite's tool it carries (Nuun.csproj): any of them holds the package.</summary>
    static readonly string[] names = ["Nuun", "nuun-engine", "nu9ve"];

    public static StageWait? Wait(StageLanguage language) => !names.Any(IsInstalledOne) ? null : new(
        language.Say("nüün está abierto", "nüün is open"),
        language.Say("Puede estar copiando, así que yo no lo cierro. Elige Salir en su ícono, junto al reloj, y sigo aquí mismo.",
            "It may be copying, so I won’t quit it. Choose Quit from its icon by the clock and I’ll go on from here."))
    {
        Unattended = language.Say("No lo cierro porque puede estar copiando. Elige Salir en su ícono, junto al reloj, y vuelve a intentar.",
            "It may be copying. Choose Quit from its icon by the clock and try again."),
    };

    /// <summary>One built from a checkout is not in the way.</summary>
    static bool IsInstalledOne(string name)
    {
        var found = false;
        foreach (var process in Process.GetProcessesByName(name))
            using (process)
                try { found |= process.MainModule?.FileName?.Contains($@"\WindowsApps\{NuunSetup.Identity}_", StringComparison.OrdinalIgnoreCase) == true; }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException) { } // Someone else's, or already closed.
        return found;
    }
}
