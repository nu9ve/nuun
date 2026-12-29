using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Nu9ve.Agent;
using Nu9ve.WinUI;
using Nu9ve.WinUI.Account;
using Nu9ve.WinUI.Agent;
using Nu9ve.WinUI.Controls;
using Nuun.Core.Localization;
using Nuun.Suite;
using Nuun.Ui;
using static Nuun.Settings.SettingsKit;

namespace Nuun.Settings;

/// <summary>
/// Ajustes → Suite and Ajustes → Cuenta (nu9ve-agent-v1 §3.2 and §7): how the agent of this machine is, and the suite's
/// own «Activar», «Actualizar» and «Arrancar». Nothing here happens unless the person presses it.
/// </summary>
static class SuiteSettings
{
    public static UIElement Suite(SettingsContext context)
    {
        var column = UI.Column(Space.S12,
            Heading(Glyphs.Suite, Loc.T("Agente de la suite")),
            Body(Loc.T("Un solo agente por máquina guarda la identidad de este dispositivo y la comparte con tus otras máquinas. nüün funciona igual sin él.")));
        if (SuiteServices.Offer is not { } offer)
        {
            column.Children.Add(Line(SuiteServices.Link?.Record() is { } alone ? Loc.F("El agente corre · {0}", alone.AppVersion) : null, SuiteServices.Link?.Record() is not null));
            column.Children.Add(Banner.Build(BannerTone.Info, Storage.IsQa
                ? Loc.T("Una prueba nunca habla con el agente de la persona. Para usar uno de prueba, define NU9VE_AGENT_DIR y NU9VE_ENGINES_DIR.")
                : Loc.T("Esta copia de nüün no trae el agente (nu9ve.exe junto a la app), así que no puede instalarlo ni actualizarlo.")));
            return column;
        }

        var status = new Border();
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        AgentVersions? versions = null;
        var known = offer.Presence;
        void Draw() => status.Child = Line(Describe(offer, versions), offer.Presence == AgentPresence.Running);
        async Task ReadAsync()
        {
            versions = await SuiteServices.VersionsAsync() ?? versions;
            Draw();
        }
        void OnChanged()
        {
            Draw();
            if (known == offer.Presence) return;
            // Installed, updated or started: its version may be another.
            known = offer.Presence;
            _ = ReadAsync();
        }
        status.Loaded += (_, _) =>
        {
            offer.Changed -= OnChanged;
            offer.Changed += OnChanged;
            _ = ReadAsync();
        };
        status.Unloaded += (_, _) => { if (!status.IsLoaded) offer.Changed -= OnChanged; };
        Draw();

        column.Children.Add(status);
        column.Children.Add(new AgentOfferInline(offer));
        var again = UI.Button(Loc.T("Volver a consultar"), glyph: Glyphs.Refresh);
        again.HorizontalAlignment = HorizontalAlignment.Left;
        again.Click += async (_, _) =>
        {
            again.IsEnabled = false;
            await offer.LookAsync();
            await ReadAsync();
            again.IsEnabled = true;
        };
        column.Children.Add(again);
        if (Storage.IsQa) column.Children.Add(Caption(Loc.T("Agente de prueba: se arranca a mano con nu9ve agent serve.")));
        column.Children.Add(Caption(Loc.T("Se instala sólo cuando lo pides. Después se pone al día solo, cuando una app de la suite trae uno más nuevo. nüün nunca arranca su propia copia del agente.")));
        return column;
    }

    static string? Describe(AgentOffer offer, AgentVersions? versions)
    {
        var installed = versions?.Installed ?? SuiteServices.Link?.Record()?.AppVersion ?? "";
        return offer.Presence switch
        {
            AgentPresence.Running => Loc.F("El agente corre · {0}", installed),
            AgentPresence.Installed => Loc.F("El agente está instalado pero no corre · {0}", installed),
            AgentPresence.Outdated => Loc.F("Hay una versión nueva del agente: {0} (instalada: {1})", versions?.Bundled ?? "", installed),
            _ when offer.Phase is AgentOfferPhase.Offered or AgentOfferPhase.Unavailable => versions?.Bundled is { } bundled
                ? Loc.F("El agente no está instalado en esta máquina. nüün trae la versión {0}.", bundled) : Loc.T("El agente no está instalado en esta máquina"),
            _ when offer.Phase is AgentOfferPhase.Unknown => Loc.T("Consultando el agente…"),
            _ when offer.Phase is AgentOfferPhase.Failed => Loc.T("No se pudo consultar el agente"),
            _ => Loc.T("El agente no está instalado en esta máquina"),
        };
    }

    static UIElement Line(string? text, bool running)
    {
        var words = UI.Text(text ?? Loc.T("No hay un agente que contestar en esta sesión."));
        var row = UI.Columns((UI.Icon(running ? Glyphs.Check : Glyphs.Suite, 16, running ? "success" : "muted"), GridLength.Auto),
            (words, new GridLength(1, GridUnitType.Star)));
        row.ColumnSpacing = Space.S8;
        return row;
    }

    /// <summary>
    /// The suite's own account view when somebody can serve it. The agent nüün carries has no account module
    /// (`nu9ve-cloud.exe` is a program apart), so without one that has it the page says what is missing.
    /// </summary>
    public static UIElement Account(SettingsContext context)
    {
        var host = new Border();
        void Draw() => host.Child = SuiteServices.AccountPossible ? new AccountView(SuiteServices.Account, SuiteServices.Offer) : Missing(context);
        var possible = SuiteServices.AccountPossible;
        void OnChanged()
        {
            // The view keeps what the person was typing: it is built again only when it appears or goes away.
            if (possible == SuiteServices.AccountPossible) return;
            possible = !possible;
            Draw();
        }
        host.Loaded += (_, _) =>
        {
            if (SuiteServices.Offer is not { } offer) return;
            offer.Changed -= OnChanged;
            offer.Changed += OnChanged;
        };
        host.Unloaded += (_, _) => { if (!host.IsLoaded && SuiteServices.Offer is { } offer) offer.Changed -= OnChanged; };
        Draw();
        return UI.Column(Space.S12, Heading(Glyphs.Account, Loc.T("Cuenta de la suite")), host);
    }

    static UIElement Missing(SettingsContext context)
    {
        var running = SuiteServices.Link?.Record() is not null;
        var open = UI.Button(Loc.T("Ver el agente de la suite"), () => context.Window.Show("suite"), glyph: Glyphs.Suite);
        open.HorizontalAlignment = HorizontalAlignment.Left;
        return UI.Column(Space.S12,
            Body(Loc.T("La cuenta de la suite (espacio en la nube y dispositivos vinculados) la maneja el agente de la suite.")),
            Banner.Build(BannerTone.Info, running
                ? Loc.T("El agente de esta máquina corre sin el módulo de cuenta (nu9ve-cloud.exe), así que todavía no hay cuenta que mostrar.")
                : Loc.T("Hace falta un agente con el módulo de cuenta (nu9ve-cloud.exe). El que trae nüün no lo incluye: instalarlo desde aquí no abre la cuenta.")),
            Caption(Loc.T("Cuando otra app de la suite instale un agente con ese módulo, la cuenta aparece aquí. nüün funciona completa sin ella.")),
            open);
    }
}
