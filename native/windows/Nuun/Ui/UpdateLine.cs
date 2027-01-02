using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Nu9ve.Updates;
using Nu9ve.WinUI;
using Nu9ve.WinUI.Controls;
using Nuun.Core.Localization;
using Nuun.Platform;

namespace Nuun.Ui;

/// <summary>
/// Acerca de and Ajustes › Versiones: the newer version known, also when its notice was put off, or what the last check
/// said (`UpdateLine` on Mac). It follows the checker only while it is in view.
/// </summary>
static class UpdateLine
{
    public static StackPanel Build()
    {
        var words = UI.Text("", TextRole.Muted);
        words.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(words, AutomationLiveSetting.Polite);
        var act = UI.Button(Loc.T("Buscar actualizaciones"), () =>
        {
            if (AppUpdates.Checker.Available is not null) AppUpdates.OpenDownloads();
            else _ = AppUpdates.Checker.CheckAsync();
        });
        act.HorizontalAlignment = HorizontalAlignment.Left;
        var line = UI.Column(Space.S8, words, act);
        void Refresh()
        {
            var release = AppUpdates.Checker.Available;
            var asking = AppUpdates.Checker.Phase == UpdatePhase.Checking;
            var text = release is null ? AppUpdates.Said ?? "" : AppUpdates.Title(release);
            words.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (words.Text != text)
            {
                words.Text = text;
                if (text.Length > 0)
                    (FrameworkElementAutomationPeer.FromElement(words) ?? FrameworkElementAutomationPeer.CreatePeerForElement(words))?
                        .RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
            var title = Loc.T(release is not null ? "Descargar…" : asking ? "Buscando…" : "Buscar actualizaciones");
            act.Content = new TextBlock { Text = title };
            act.IsEnabled = !asking;
            AutomationProperties.SetName(act, title);
            ToolTipService.SetToolTip(act, release is not null
                ? Loc.T("Abre la página de descargas. El instalador nuevo se pone sobre esta copia.")
                : Loc.T("Lee la lista pública de versiones en GitHub. No se manda nada tuyo."));
        }
        line.Loaded += (_, _) => { AppUpdates.Checker.Changed += Refresh; Refresh(); };
        line.Unloaded += (_, _) => AppUpdates.Checker.Changed -= Refresh;
        Refresh();
        return line;
    }
}
