using Nu9ve.Stage;
using Nu9ve.Theme;
using Nu9ve.WinUI;
using Nuun.Core.Theme;
using Windows.Foundation;

namespace Nuun.Setup;

/// <summary>nüün's Setup: a station's platform board. This file on one side, this PC on the other, platform 9.</summary>
static class NuunSetup
{
    public const string Identity = "app.nu9ve.media";
    const string Modern = "moderno", Poster = "cartel";

    static string Asset(string style, string name) => Path.Combine(AppContext.BaseDirectory, "Assets", style, name);

    /// <summary>The poster is nüün's original icon (nu9ve-icon-v1 §3); the steel board goes with Bender.</summary>
    static AppIconStyle Look(string style) => style == Poster ? AppIconStyle.Original : AppIconStyle.Bender;

    /// <summary>The generated icon, in every size; without it, the executable's.</summary>
    static string Icon(string style)
    {
        var made = Look(style).IcoPath(Path.Combine(AppContext.BaseDirectory, "Assets", "icons"));
        return File.Exists(made) ? made : Path.Combine(AppContext.BaseDirectory, "Assets", "nuun.ico");
    }

    /// <summary>The chosen style, in the theme nüün reads when it opens: only the icon changes.</summary>
    static void Keep(StageStyle style)
    {
        Storage.Configure("nuun", "NUUN_QA_ROOT", developmentBuild: false);
        var saved = ThemePreferences.Parse(Storage.Read("theme.json"), NuunTheme.Defaults);
        Storage.Write("theme.json", (saved with { Icon = Look(style.Id) }).ToJson());
    }

    static readonly string[] effects = ["hover0", "hover1", "hover2", "select", "shift", "start", "tick0", "tick1", "tick2", "tick3", "tick4", "tick5", "tick6", "tick7", "tick8", "tick9", "done", "back", "open"];

    /// <summary>One bar of entrance and sixteen that repeat; the tempo is the one of Arte/musica.js.</summary>
    static StageTrack Track(string style, double beat) =>
        new(Asset(style, "calma.m4a"), Asset(style, "lleno.m4a"), Asset(style, "efectos.m4a"), beat * 4, beat * 64, beat, 3.2, effects);

    const string Terms = "visualstudio.microsoft.com/license-terms/vs2022-cruntime";

    /// <param name="isDemo">Without a package: it installs nothing, and says so.</param>
    public static StageSpec Spec(bool isDemo)
    {
        // Stage keeps the original scene and callbacks, including the check for a running app.
        var language = StageLanguages.Shown;
        string Say(string es, string en) => language.Say(es, en);
        BoardScene? active = null;
        StageSpec Page(StageLanguage next)
        {
            language = next;
            var credits = (Say("Atribuciones", "Credits"),
                Say("Windows App SDK, .NET y Win2D (MIT, Microsoft) · las bibliotecas de Rust del motor, con sus licencias. Dibujos y música de nüün.",
                "Windows App SDK, .NET and Win2D (MIT, Microsoft) · the engine’s Rust libraries and their licenses. Art and music by nüün."));
            var terms = (Say("Términos", "Terms"),
                Say($"Lleva partes del runtime de Visual C++ de Microsoft. Al instalar aceptas sus términos ({Terms}). También están en Acerca de nüün, Licencias de terceros.",
                $"Includes parts of the Microsoft Visual C++ runtime. By installing you agree to its terms ({Terms}). See also About nüün, Third-party licenses."));
            return new()
            {
                Language = next,
                Departure = (session, exit) => active?.Depart(session, exit),
                Voice = new("nüün", DataFolder: "%LOCALAPPDATA%\\nuun"),
                Identity = Identity,
                Before = _ => RunningNuun.Wait(language),
                Styles =
                [
                    new()
                    {
                        Id = Modern, Label = Say("Moderno", "Modern"), AppName = "nüün", Icon = Icon(Modern), Picture = Asset(Modern, "icono.png"),
                        Scene = () => new BoardScene(Modern, false, () => language, board => active = board), Track = Track(Modern, 60 / 112.0), Open = Say("Abrir nüün", "Open nüün"),
                        Look = new()
                        {
                            Ink = 0xF3EFE6, Paper = 0x18191B, Accent = 0xFFB23E, Line = 0x6D7276, Selected = 0x3B2D14, Go = (0xFFC96B, 0xF2A42C, 0x241600), Radius = 4,
                            TitleFont = "Bahnschrift", TitleSize = 28, TitleWeight = 600, Buttons = 0xE8E4DA,
                        },
                    },
                    new()
                    {
                        Id = Poster, Label = Say("Cartel", "Poster"), AppName = "nüün", Icon = Icon(Poster), Picture = Asset(Poster, "icono.png"),
                        Scene = () => new BoardScene(Poster, true, () => language, board => active = board), Track = Track(Poster, 60 / 126.0), Open = Say("Abrir nüün", "Open nüün"),
                        Look = new()
                        {
                            Ink = 0x141414, Paper = 0xEEEAE0, Accent = 0x141414, Line = 0x8A8577, Selected = 0xF6D79C, Go = (0x141414, 0x141414, 0xF4F0E6), Radius = 0,
                            TitleFont = "Arial", TitleSize = 28, TitleWeight = 700, BodyFont = "Arial", BodySize = 14,
                        },
                    },
                ],
                Page = new Rect(106, 296, 548, 282),
                Buttons = new Point(595, 70),
                Outline = [new(106, 0), new(654, 0), new(654, 54), new(732, 54), new(732, 98), new(738, 102), new(738, 764), new(22, 764), new(22, 98), new(106, 98)],
                Drag = [new Rect(108, 0, 474, 108), new Rect(40, 108, 540, 18), new Rect(40, 126, 30, 104), new Rect(431, 126, 149, 104), new Rect(40, 230, 474, 50), new Rect(590, 108, 130, 18), new Rect(590, 126, 12, 104), new Rect(690, 126, 30, 104), new Rect(590, 230, 130, 50), new Rect(40, 596, 680, 148)],
                What = Say("Trae tus fotos y videos, los respalda y los deja listos.", "It brings in your photos and videos, backs them up and gets them ready."),
                Facts = [(Say("Dónde", "Where"), Say("Sólo para tu usuario", "Just for you")),
                         (Say("Tus datos", "Your data"), Say("Tus archivos y tu catálogo no se tocan", "Your files and catalog stay untouched"))],
                Doing = Say("Ingreso, Flujos y Biblioteca van llegando al tablero.", "Ingest, Flows and Library are arriving on the board."),
                Later = Say("Lo cambias cuando quieras en Ajustes, Apariencia.", "Change it anytime in Settings, Appearance."),
                Keep = Keep,
                Details = isDemo
                    ? [(Say("Demostración", "Demo"), Say("Esta ventana sólo enseña cómo se instala nüün. No escribe nada en tu equipo.",
                        "This window shows how to install nüün. It writes nothing to your PC.")), credits, terms]
                    :
                [
                    (Say("Qué cambia", "What changes"), Say("Se instala como paquete de Windows, sólo para tu usuario. Se quita desde Configuración, Aplicaciones. Tus archivos, tu catálogo y tus ajustes se quedan.",
                        "Windows installs the package just for you. Remove it in Settings, Apps. You keep your files, catalog and settings.")),
                    (Say("Si nüün está abierto", "If nüün is open"), Say("Espero a que lo cierres. Puede estar copiando y yo no lo corto.",
                        "It may be copying, so I’ll wait until you quit it.")),
                    ("Internet", Say("Instalar no usa internet y no se instala nada más.", "Installation is offline and installs nothing else.")),
                    credits, terms,
                ],
            };
        }
        return Page(language) with { LanguagePicker = (new Point(521, 242.5), Page) };
    }
}
