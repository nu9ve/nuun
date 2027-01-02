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
/// nu9ve-sound-v1 in nüün, the pair of the Mac's `AppSounds.nuun`: the core's <see cref="AppSounds"/> with where nüün keeps
/// its settings and what it knows of the moment, heard through <see cref="AppSoundsPlayer"/>. The views report what happened
/// (<see cref="Play"/>); the settings and the moment decide.
/// </summary>
/// <remarks>
/// <para>The files are path A of §4: `Assets\sounds\&lt;voice&gt;\&lt;gesture&gt;-&lt;n&gt;.wav`, made by
/// scripts\windows\export-sounds.ps1. That script lists the voices and the gestures nüün uses: a new signal here is a new
/// gesture there. Without the files (a build that did not make them) nüün is silent.</para>
/// <para>On and off is `app.interfaceSounds` in the theme record (it survives reinstalling, §7); the volume, the mix and
/// when to be quiet are in <see cref="AppPreferences"/>. Nothing sounds before <see cref="Attach"/>, which does nothing in
/// QA, and no audio opens while the sounds are off.</para>
/// </remarks>
public static class Sounds
{
    // Before `app`, which reads what is saved as soon as it is made.
    static readonly SoundCategory[] Channels = [SoundCategory.Interface, SoundCategory.Alerts, SoundCategory.Notifications];
    static readonly AppSounds app = new(new SoundSource
    {
        Settings = Saved, Save = Save,
        // No voice while muted, so the player never opens the audio.
        Look = () => ThemeService.Current.Preferences.InterfaceSounds ? AppSoundsPlayer.Look() : AppSoundsPlayer.Look() with { Voice = null },
        Moment = Moment,
        NoticeShown = () => AppPreferences.SoundNoticeShown, KeepNoticeShown = () => AppPreferences.SoundNoticeShown = true,
    });
    static DispatcherQueue? thread;
    static AppSoundsPlayer? player;
    static int playback;

    static Sounds()
    {
        app.Changed += () => MutedChanged?.Invoke();
        app.NoticeChanged += () =>
        {
            // After the gesture that sounded: it may be building the window's page.
            if (app.ShowsNotice && thread is not null) thread.TryEnqueue(() => NoticeChanged?.Invoke());
            else NoticeChanged?.Invoke();
        };
    }

    /// <summary>Raised when the settings change (the tray menu says in its title whether it is muted).</summary>
    public static event Action? MutedChanged;

    /// <summary>
    /// The first sound of this installation (§7): the window shows «Los sonidos de la interfaz están encendidos ·
    /// Silenciar · Ajustes» while <see cref="ShowsNotice"/>.
    /// </summary>
    public static event Action? NoticeChanged;

    public static bool ShowsNotice => app.ShowsNotice;
    /// <summary>The record says it, so it is right also where nothing is attached (QA, a build without its files).</summary>
    public static bool Muted => !ThemeService.Current.Preferences.InterfaceSounds;

    /// <summary>What Ajustes shows, and <see cref="Change"/> what it does: saved and applied at once.</summary>
    public static SoundSettings Settings => app.Settings;
    public static void Change(Func<SoundSettings, SoundSettings> edit) => app.Change(edit);

    /// <summary>The window's thread, after the theme. A new skin sounds `shift` in its own voice (§3).</summary>
    public static void Attach()
    {
        thread = DispatcherQueue.GetForCurrentThread();
        player ??= AppSoundsPlayer.Attach(app);
    }

    /// <summary>nüün is closing.</summary>
    public static void Detach()
    {
        player?.Dispose();
        player = null;
    }

    /// <summary>
    /// A view's signal. True when it sounds. <paramref name="direction"/> follows a move between tabs: −1 back, 1 forward.
    /// From another thread it goes to the window's, and answers false.
    /// </summary>
    public static bool Play(SoundCueKind kind, int direction = 0) => app.Play(kind, direction) is { Plays: true };

    /// <summary>
    /// The end of a long action (§2), also in the background. With <paramref name="lasted"/>, only when it was long enough
    /// for the person to be looking elsewhere: saving a preference does not sound.
    /// </summary>
    public static void JobEnded(bool failed, TimeSpan? lasted = null)
    {
        if (lasted is { } time && time < LongAction) return;
        if (app.JobsEnded(failed) is { Plays: true }) endSounded = Environment.TickCount64;
    }

    static readonly TimeSpan LongAction = TimeSpan.FromSeconds(5);
    static long? endSounded;

    /// <summary>An end sounded a moment ago: the notice of the same end does not sound over it.</summary>
    public static bool EndSounded => endSounded is { } at && Environment.TickCount64 - at < 3000;

    /// <summary>Whether a system notice may sound now: the settings, its channel's volume and who records (§6).</summary>
    public static bool NoticeAllowed => thread is { HasThreadAccess: true } ? app.NotificationSound().Plays : !Muted;

    /// <summary>«Silenciar sonidos» of the tray, Ctrl+Alt+S and Ajustes: durable, in the theme record.</summary>
    public static void ToggleMuted() => app.ToggleMuted();

    /// <summary>The first-sound line was answered or closed.</summary>
    public static void DismissNotice() => app.DismissNotice();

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
    public static bool HasFiles => AppSoundsPlayer.HasPack();

    /// <summary>«Sin sonidos» in Windows' sound scheme: Ajustes explains why nüün is quiet.</summary>
    public static bool SystemSchemeSilent => !SoundSystem.SystemEffects();

    // ---------- What is saved, and the moment ----------

    static SoundSettings Saved()
    {
        var settings = SoundSettings.Default with
        {
            Enabled = ThemeService.Current.Preferences.InterfaceSounds, Volume = AppPreferences.SoundVolume,
            QuietWhilePlaying = AppPreferences.QuietWhilePlaying,
            WhileRecording = SoundCodes.Policy(AppPreferences.SoundWhileRecording) ?? SoundRecordingPolicy.KeepPlaying,
        };
        foreach (var channel in Channels) settings = settings.WithMix(channel, AppPreferences.SoundLevel(channel.Name));
        return settings;
    }

    static void Save(SoundSettings next)
    {
        AppPreferences.SoundVolume = next.Volume;
        AppPreferences.QuietWhilePlaying = next.QuietWhilePlaying;
        AppPreferences.SoundWhileRecording = next.WhileRecording.Code();
        foreach (var channel in Channels) AppPreferences.SetSoundLevel(channel.Name, next.LevelOf(channel));
        // The last one: the theme's change reads everything again.
        var theme = ThemeService.Current;
        if (theme.Preferences.InterfaceSounds != next.Enabled) theme.Update(theme.Preferences with { InterfaceSounds = next.Enabled });
    }

    static SoundContext Moment() => new(
        Active: Win32.AppInFront(), SystemEffects: SoundSystem.SystemEffects(),
        // Read only when it can change the answer: a few small files of the apps that record.
        Recording: app.Settings.WhileRecording != SoundRecordingPolicy.KeepPlaying && RecordingSignal.Quiet(SuiteServices.Folders.Recording),
        Playback: playback > 0, ScreenReader: SoundSystem.ScreenReader());
}
