using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Nu9ve.Sound;
using Nu9ve.WinUI;
using Nu9ve.WinUI.Sound;
using Nuun.Core.Localization;
using Nuun.Core.Suite;
using Nuun.Settings;
using Nuun.Suite;

namespace Nuun.Platform;

/// <summary>
/// nu9ve-sound-v1 in nüün, the pair of the Mac's `AppSounds.nuun`: the views report what happened (<see cref="Play"/>),
/// the saved settings and the moment decide (the core's <see cref="InterfaceSounds"/>), and <see cref="NuSoundPlayer"/>
/// plays the file of the skin's voice.
/// </summary>
/// <remarks>
/// <para>The files are path A of §4: `Assets\sounds\&lt;voice&gt;\&lt;gesture&gt;-&lt;n&gt;.wav`, made by
/// scripts\windows\export-sounds.ps1. That script lists the voices and the gestures nüün uses: a new signal here is a new
/// gesture there. Without the files (a build that did not make them) nüün is silent.</para>
/// <para>On and off is `app.interfaceSounds` in the theme record (it survives reinstalling, §7); the volume, the mix and
/// when to be quiet are in <see cref="AppPreferences"/>. The moment (§6) is read at each sound, as on Mac. Nothing sounds
/// before <see cref="Attach"/>, which does nothing in QA, and no audio opens while the sounds are off.</para>
/// </remarks>
public static class Sounds
{
    static InterfaceSounds? sounds;
    static DispatcherQueue? thread;
    static string skin = "";
    static int playback;

    /// <summary>Raised when muting changes (the tray menu says it in its title).</summary>
    public static event Action? MutedChanged;

    /// <summary>
    /// The first sound of this installation (§7): the window shows «Los sonidos de la interfaz están encendidos ·
    /// Silenciar · Ajustes» while <see cref="ShowsNotice"/>.
    /// </summary>
    public static event Action? NoticeChanged;

    public static bool ShowsNotice { get; private set; }

    /// <summary>
    /// True when the person muted the interface sounds. The record keeps `interfaceSounds`; the suite's default is on
    /// (§7), and a record without the key reads as the app's default.
    /// </summary>
    public static bool Muted => !ThemeService.Current.Preferences.InterfaceSounds;

    /// <summary>The window's thread, after the theme. A new skin sounds `shift` in its own voice (§3).</summary>
    public static void Attach()
    {
        if (sounds is not null || Storage.IsQa) return;
        var queue = thread = DispatcherQueue.GetForCurrentThread();
        skin = ThemeService.Current.Preferences.SkinId;
        var player = new NuSoundPlayer(NuSoundPlayer.Folder(Root));
        var voice = sounds = new InterfaceSounds(player, Voice, Settings, noticeShown: AppPreferences.SoundNoticeShown);
        voice.FirstSound += (_, _) =>
        {
            AppPreferences.SoundNoticeShown = true;
            // After the gesture that sounded: it may be building the window's page.
            queue.TryEnqueue(() => Notice(true));
        };
        ThemeService.Current.Changed += _ =>
        {
            // The new voice gets ready before its first click.
            voice.Theme = Voice;
            var now = ThemeService.Current.Preferences.SkinId;
            if (now == skin) return;
            skin = now;
            Play(SoundCueKind.SpaceEntered);
        };
    }

    /// <summary>
    /// A view's signal. True when it sounds. <paramref name="direction"/> follows a move between tabs: −1 back, 1 forward.
    /// From another thread it goes to the window's, and answers false.
    /// </summary>
    public static bool Play(SoundCueKind kind, int direction = 0)
    {
        if (sounds is null || thread is null) return false;
        if (!thread.HasThreadAccess)
        {
            thread.TryEnqueue(() => Play(kind, direction));
            return false;
        }
        Refresh(sounds);
        return sounds.Play(kind, direction).Plays;
    }

    /// <summary>
    /// The end of a long action (§2), also in the background. With <paramref name="lasted"/>, only when it was long enough
    /// for the person to be looking elsewhere: saving a preference does not sound.
    /// </summary>
    public static void JobEnded(bool failed, TimeSpan? lasted = null)
    {
        if (lasted is { } time && time < LongAction) return;
        if (Play(failed ? SoundCueKind.JobFailed : SoundCueKind.JobSucceeded)) endSounded = Environment.TickCount64;
    }

    static readonly TimeSpan LongAction = TimeSpan.FromSeconds(5);
    static long? endSounded;

    /// <summary>An end sounded a moment ago: the notice of the same end does not sound over it.</summary>
    public static bool EndSounded => endSounded is { } at && Environment.TickCount64 - at < 3000;

    /// <summary>Whether a system notice may sound now: the settings, its channel's volume and who records (§6).</summary>
    public static bool NoticeAllowed
    {
        get
        {
            if (sounds is null || thread is not { HasThreadAccess: true }) return !Muted;
            Refresh(sounds);
            return sounds.NotificationSound().Plays;
        }
    }

    /// <summary>«Silenciar sonidos» of the tray, Ctrl+Alt+S and Ajustes: durable, in the theme record.</summary>
    public static void ToggleMuted()
    {
        var theme = ThemeService.Current;
        theme.Update(theme.Preferences with { InterfaceSounds = !theme.Preferences.InterfaceSounds });
        if (Muted) Notice(false);
        MutedChanged?.Invoke();
    }

    /// <summary>The first-sound line was answered or closed.</summary>
    public static void DismissNotice() => Notice(false);

    static void Notice(bool shows)
    {
        if (ShowsNotice == shows) return;
        ShowsNotice = shows;
        NoticeChanged?.Invoke();
    }

    /// <summary>
    /// nüün's own media starts or stops (the Mac's `PlaybackRegistry`): with «Al reproducir o grabar:
    /// Callar», the interface and the results are quiet meanwhile (§6). Counted, so two players overlap. UI thread.
    /// </summary>
    static void Playback(bool playing) => playback = Math.Max(0, playback + (playing ? 1 : -1));

    /// <summary>Follows a player on screen until it leaves.</summary>
    public static void Follow(MediaPlayerElement element)
    {
        var plays = false;
        var followed = false;
        void Playing(bool now)
        {
            if (plays == now) return;
            plays = now;
            Playback(now);
        }
        element.Loaded += (_, _) =>
        {
            if (followed || element.MediaPlayer is not { } media) return;
            followed = true;
            media.PlaybackSession.PlaybackStateChanged += (session, _) =>
            {
                var now = session.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing;
                element.DispatcherQueue.TryEnqueue(() => Playing(now && element.IsLoaded));
            };
        };
        element.Unloaded += (_, _) => Playing(false);
    }

    /// <summary>The menu title that says the state (§7).</summary>
    public static string MuteTitle => Loc.T(Muted ? "Activar sonidos" : "Silenciar sonidos");

    /// <summary>The files of the voices are beside the app.</summary>
    public static bool HasFiles => Directory.Exists(Root);

    static string Root => Path.Combine(AppContext.BaseDirectory, "Assets", "sounds");

    /// <summary>«Sin sonidos» in Windows' sound scheme: Ajustes explains why nüün is quiet.</summary>
    public static bool SystemSchemeSilent => !SoundSystem.SystemEffects();

    // ---------- The settings and the moment ----------

    /// <summary>The voice of the skin (§3); none while muted, so the player never opens the audio.</summary>
    static SoundTheme? Voice =>
        Muted ? null : SoundVoices.ForSkin(ThemeService.Current.Roles.Skin, ThemeService.Current.Roles.Dark);

    static SoundSettings Settings
    {
        get
        {
            var settings = SoundSettings.Default with
            {
                Enabled = !Muted, Volume = AppPreferences.SoundVolume, QuietWhilePlaying = AppPreferences.QuietWhilePlaying,
                WhileRecording = SoundCodes.Policy(AppPreferences.SoundWhileRecording) ?? SoundRecordingPolicy.KeepPlaying,
            };
            foreach (var channel in new[] { SoundCategory.Interface, SoundCategory.Alerts, SoundCategory.Notifications })
                settings = settings.WithMix(channel, AppPreferences.SoundLevel(channel.Name));
            return settings;
        }
    }

    static void Refresh(InterfaceSounds sounds)
    {
        sounds.Settings = Settings;
        sounds.Theme = Voice;
        sounds.Context = new SoundContext(
            Active: Win32.AppInFront(), SystemEffects: SoundSystem.SystemEffects(),
            // Read only when it can change the answer: a few small files of the apps that record.
            Recording: sounds.Settings.WhileRecording != SoundRecordingPolicy.KeepPlaying && RecordingSignal.Quiet(SuiteServices.Folders.Recording),
            Playback: playback > 0, ScreenReader: SoundSystem.ScreenReader());
    }
}
