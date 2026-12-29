using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Nuun.Core.Engine;
using Nuun.Core.Library;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Nuun.Pages.Library;

/// <summary>
/// The state of Lo dicho (SpeechStore in SpeechView.swift): the search, what is in view and its player. One per window, so the
/// search is still there after a visit to another page; the video is open only while a view shows it.
/// </summary>
sealed class SpeechStore
{
    /// <summary>What the person asks for now; the answer on screen may still be of what was asked before.</summary>
    public SpeechFilter Filter { get; set; } = new();
    public SpeechAnswer Page { get; private set; } = SpeechAnswer.Empty;
    /// <summary>The words of the answer on screen.</summary>
    public SpeechQuery Asked { get; private set; } = new("");
    public bool Loading { get; private set; }
    public bool Loaded { get; private set; }
    /// <summary>The first search failed, so there is nothing to show.</summary>
    public bool Failed { get; private set; }
    /// <summary>This engine does not have the function.</summary>
    public bool Unsupported { get; private set; }
    /// <summary>Reading Clipper's and MEDIA's transcripts that are new.</summary>
    public bool Indexing { get; private set; }
    /// <summary>Why the last search failed; the next one that answers clears it.</summary>
    public string SearchError { get; private set; } = "";
    public string Status { get; set; } = "";

    public string? SelectedId { get; private set; }
    /// <summary>The line the person chose, which the transcript keeps in view.</summary>
    public int? Line { get; private set; }
    /// <summary>The line being said while the video plays.</summary>
    public int? PlayingLine { get; private set; }
    public SpeechClip? Clip { get; private set; }
    public MediaPlayer? Player => deck?.Player;
    /// <summary>This PC could not open the video.</summary>
    public bool Unplayable { get; private set; }
    /// <summary>It is heard and not seen: this PC lacks the decoder of its picture.</summary>
    public bool AudioOnly => deck is { AudioOnly: true };
    /// <summary>It was let go because its disk asked to leave, a moment ago.</summary>
    public bool Leaving => deck is null && Environment.TickCount64 < leavingUntil;
    /// <summary>The last video could be shown: its place is kept while the next one opens, and nothing jumps.</summary>
    public bool ShowsVideo { get; private set; } = true;

    /// <summary>Raised after a read, a choice or a new line: the view draws what changed.</summary>
    public event Action? Changed;
    /// <summary>Raised before the player closes: whoever shows it lets go of it.</summary>
    public event Action? Releasing;

    const long BetweenIndexings = 10 * 60 * 1000;
    /// <summary>How long a disk that asked to leave has before its video opens again: only if it stayed.</summary>
    const int ToLeave = 4000;

    string answer = "";
    int reads, clips;
    /// <summary>Of which selection <see cref="Clip"/> is.</summary>
    (string Id, int Clip) shown;
    bool reading, searchedAgain;
    long? indexedAt;
    long leavingUntil;
    Deck? deck;
    object? owner;
    bool hidden;

    public void Notify() => Changed?.Invoke();

    public SpeechGroup? Selected => Page.Groups.FirstOrDefault(group => group.Id == SelectedId);

    // ----- Who shows it: without a view on screen no file stays open -----

    bool Watching => owner is not null && !hidden;

    public bool Owns(object view) => ReferenceEquals(owner, view);

    /// <summary>A view came on screen. A page built again may arrive before the old one leaves: the last one has the video.</summary>
    public void Enter(object view)
    {
        if (Owns(view)) return;
        Forget();
        owner = view;
        hidden = false;
    }

    public void Leave(object view)
    {
        if (!Owns(view)) return;
        Forget();
        owner = null;
    }

    /// <summary>The window went to the notification area, or came back.</summary>
    public void Hide(AppState state, bool hides)
    {
        if (hidden == hides) return;
        hidden = hides;
        if (hides) { Forget(); Notify(); }
        else _ = RecheckAsync(state);
    }

    /// <summary>Closes the video, and whatever was being read will not open another.</summary>
    void Forget()
    {
        clips++;
        reading = false;
        Stop();
    }

    // ----- Searching -----

    static string Explain(EngineFailure failure) => SpeechText.Explain(failure.Code) ?? EngineWrites.Explain(failure);

    static double Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>Only the newest search lands, and only while what it asked is still what the person asks.</summary>
    public async Task SearchAsync(AppState state)
    {
        if (!state.Calls.IsLive) return;
        var ticket = ++reads;
        var filter = Filter;
        Loading = true;
        Notify();
        try
        {
            var data = await state.Calls.ReadAsync("speech_search", filter.Parameters(Now));
            if (ticket != reads || filter != Filter) return;
            var before = Selected?.Clip;
            var newWords = filter.Query != Asked.Typed;
            var text = data?.ToJsonString() ?? "";
            if (text != answer || !Loaded)
            {
                answer = text;
                Page = new SpeechAnswer(data);
            }
            if (newWords) Asked = new SpeechQuery(filter.Query);
            Loaded = true;
            Failed = Unsupported = false;
            SearchError = "";
            Follow(state, before, newWords);
        }
        catch (EngineFailure failure)
        {
            if (ticket != reads || filter != Filter) return;
            Unsupported = !Loaded && SpeechText.IsUnsupported(failure.Code);
            Failed = !Loaded;
            SearchError = Explain(failure);
        }
        finally { if (ticket == reads) { Loading = false; Notify(); } }
    }

    /// <summary>What stays in view after a search: the same video, on the new words; else the first result.</summary>
    void Follow(AppState state, int? before, bool newWords)
    {
        if (Selected is not { } now)
        {
            if (Page.Groups.Count > 0) _ = ShowAsync(state, Page.Groups[0], Page.Groups[0].FirstLine);
            else
            {
                SelectedId = null;
                Line = null;
                Clip = null;
                shown = default;
                Forget();
            }
        }
        // Read again since: its lines may be others.
        else if (now.Clip != before) _ = ShowAsync(state, now, Line);
        // Other words in the same video: where these ones are.
        else if (newWords && now.Hits.All(hit => hit.Line != Line)) _ = ShowAsync(state, now, now.FirstLine);
    }

    /// <summary>Looks for new transcripts, at most every ten minutes unless asked, and searches again.</summary>
    public async Task IndexAsync(AppState state, bool asked = false)
    {
        if (!state.Calls.IsLive || Indexing) return;
        if (!asked && indexedAt is { } last && Environment.TickCount64 - last < BetweenIndexings) return;
        Indexing = true;
        Notify();
        try
        {
            await state.Calls.ReadAsync("speech_refresh");
            indexedAt = Environment.TickCount64;
        }
        catch (EngineFailure failure)
        {
            // Another nüün is reading them; and what this engine cannot do, the search already says.
            if (failure.Code != "speech_busy" && !SpeechText.IsUnsupported(failure.Code)) Status = Explain(failure);
        }
        Indexing = false;
        Notify();
        if (indexedAt is not null) await SearchAsync(state);
    }

    // ----- What is in view -----

    /// <param name="wait">Milliseconds before reading it: with an arrow held down, only the last one is read.</param>
    public async Task ShowAsync(AppState state, SpeechGroup group, int? line, bool play = false, int wait = 0)
    {
        Line = line;
        PlayingLine = null;
        if (Clip is { } here && SelectedId == group.Id && shown == (group.Id, group.Clip))
        {
            if (deck is null && !Unplayable && here.Path.Length > 0) Open(state, here.Path);
            if (line is { } place) Jump(place, play);
            Notify();
            return;
        }
        SelectedId = group.Id;
        Clip = null;
        shown = default;
        Forget();
        var ticket = clips;
        reading = !group.IsNote;
        Notify();
        if (group.IsNote) return;
        if (wait > 0) await Task.Delay(wait);
        if (ticket != clips) return;
        try
        {
            var clip = new SpeechClip(await state.Calls.ReadAsync("speech_lines", Of(group)));
            if (ticket != clips) return;
            searchedAgain = false;
            Take(state, group, clip);
            if (Line is { } place) Jump(place, play);
        }
        catch (EngineFailure failure)
        {
            if (ticket != clips) return;
            // The index was read again since the search: the same video has another number there.
            if (failure.Code == "unknown_clip" && !searchedAgain)
            {
                searchedAgain = true;
                _ = SearchAsync(state);
            }
            else Status = Explain(failure);
        }
        reading = false;
        Notify();
    }

    static System.Text.Json.Nodes.JsonObject Of(SpeechGroup group) => new() { ["clip"] = group.Clip };

    void Take(AppState state, SpeechGroup group, SpeechClip clip)
    {
        Clip = clip;
        shown = (group.Id, group.Clip);
        ShowsVideo = clip.Path.Length > 0;
        if (ShowsVideo) Open(state, clip.Path);
    }

    /// <summary>
    /// Asks again where the video is, without touching what is read on screen: the view came back, or a disk came or went. With
    /// its video still there it does nothing.
    /// </summary>
    public async Task RecheckAsync(AppState state)
    {
        if (!Watching || reading || Selected is not { IsNote: false } group) return;
        if (Clip is not { } before || shown != (group.Id, group.Clip)) { await ShowAsync(state, group, Line); return; }
        if (Unplayable) return;
        var ticket = clips;
        // On a disk that just left, asking for a file may take a while.
        if (deck is { } open && await Task.Run(() => File.Exists(open.Path))) return;
        if (ticket != clips) return;
        ticket = ++clips;
        SpeechClip clip;
        try { clip = new SpeechClip(await state.Calls.ReadAsync("speech_lines", Of(group))); }
        catch (EngineFailure) { return; }
        if (ticket != clips || !Watching) return;
        // Its disk asked to leave a moment ago and has not left yet.
        if (clip.Path.Length > 0 && Environment.TickCount64 < leavingUntil) return;
        if (deck is null && clip.Path.Length == 0 && before.Path.Length == 0 && clip.Volumes.SequenceEqual(before.Volumes)) return;
        Stop();
        Take(state, group, clip);
        if (Line is { } line) Jump(line, false);
        Notify();
    }

    /// <summary>The next result, or the one before; null at either end.</summary>
    public SpeechGroup? Step(AppState state, int by)
    {
        var groups = Page.Groups;
        if (groups.Count == 0) return null;
        var now = 0;
        while (now < groups.Count && groups[now].Id != SelectedId) now++;
        var next = now == groups.Count ? 0 : Math.Clamp(now + by, 0, groups.Count - 1);
        if (next == now) return null;
        _ = ShowAsync(state, groups[next], groups[next].FirstLine, wait: 120);
        return groups[next];
    }

    /// <summary>The video in view, from the line chosen.</summary>
    public void Play(AppState state)
    {
        if (Selected is { IsNote: false } group) _ = ShowAsync(state, group, Line ?? group.FirstLine, play: true);
    }

    public void Jump(int line, bool play)
    {
        Line = line;
        PlayingLine = null;
        if (Clip?.StartOf(line) is { } start) deck?.Seek(start, play);
    }

    // ----- The player -----

    void Open(AppState state, string path)
    {
        Stop();
        if (!Watching) return;
        var queue = DispatcherQueue.GetForCurrentThread();
        try { deck = new Deck(path, queue, this, () => LetGo(state), () => _ = FailAsync(state)); }
        // A Windows without its media features has no player at all.
        catch (Exception error) when (error is COMException or UriFormatException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            Unplayable = true;
        }
    }

    void Stop()
    {
        Unplayable = false;
        PlayingLine = null;
        if (deck is not { } closing) return;
        deck = null;
        Releasing?.Invoke();
        closing.Dispose();
    }

    /// <summary>Its disk is about to leave: an open file would keep it. If in the end it stays, the video comes back.</summary>
    void LetGo(AppState state)
    {
        if (deck is null) return;
        leavingUntil = Environment.TickCount64 + ToLeave;
        Stop();
        Notify();
        _ = LaterAsync();

        async Task LaterAsync()
        {
            await Task.Delay(ToLeave + 100);
            await RecheckAsync(state);
        }
    }

    /// <summary>It did not open, or stopped in the middle: the disk left, or this PC cannot play it.</summary>
    async Task FailAsync(AppState state)
    {
        if (deck is not { } failed) return;
        var there = await Task.Run(() => File.Exists(failed.Path));
        if (deck != failed) return;
        Stop();
        Unplayable = there;
        Notify();
        if (!there) await RecheckAsync(state);
    }

    void Said(Deck from, TimeSpan time)
    {
        if (from != deck || Clip?.LineAt(time.TotalSeconds) is not { } line || line == PlayingLine) return;
        PlayingLine = line;
        Notify();
    }

    void Opened(Deck from)
    {
        if (from == deck) Notify();
    }

    /// <summary>
    /// One open video. Its events come from other threads and go to the window's; <see cref="Dispose"/> closes the file.
    /// </summary>
    sealed class Deck : IDisposable
    {
        readonly MediaSource source;
        readonly MediaPlaybackItem item;
        readonly SpeechStore store;
        readonly VolumeLeaving leaving;
        volatile bool closed;
        bool opened;
        double? pending;
        bool plays;

        public string Path { get; }
        public MediaPlayer Player { get; }
        public bool AudioOnly { get; private set; }

        public Deck(string path, DispatcherQueue queue, SpeechStore store, Action letGo, Action fail)
        {
            Path = path;
            this.store = store;
            source = MediaSource.CreateFromUri(new Uri(path));
            item = new MediaPlaybackItem(source);
            Player = new MediaPlayer { AutoPlay = false };
            // The keyboard's media keys and the system's overlay stay with the person's music.
            Player.CommandManager.IsEnabled = false;
            void Here(Action run) => queue.TryEnqueue(() => { if (!closed) run(); });
            Player.MediaOpened += (_, _) => Here(Ready);
            Player.MediaFailed += (_, _) => Here(fail);
            Player.PlaybackSession.PositionChanged += (session, _) =>
            {
                if (closed) return;
                try
                {
                    if (session.PlaybackState != MediaPlaybackState.Playing) return;
                    var time = session.Position;
                    Here(() => store.Said(this, time));
                }
                catch (Exception error) when (error is COMException or ObjectDisposedException) { /* It closed meanwhile. */ }
            };
            Player.Source = item;
            leaving = new VolumeLeaving(path, queue, () => { if (!closed) letGo(); });
        }

        void Ready()
        {
            opened = true;
            // Without the decoder of the picture (HEVC, very often) Windows opens it all the same, with sound only.
            AudioOnly = item.VideoTracks.Count > 0 && (Player.PlaybackSession.NaturalVideoWidth == 0
                || item.VideoTracks[0].SupportInfo.DecoderStatus is MediaDecoderStatus.UnsupportedSubtype or MediaDecoderStatus.UnsupportedEncoderProperties);
            if (pending is { } place) Seek(place, plays);
            store.Opened(this);
        }

        /// <summary>Before it opens, the last place asked for waits.</summary>
        public void Seek(double seconds, bool play)
        {
            if (!opened) { (pending, plays) = (seconds, play); return; }
            Player.PlaybackSession.Position = TimeSpan.FromSeconds(seconds);
            if (play) Player.Play();
        }

        public void Dispose()
        {
            if (closed) return;
            closed = true;
            leaving.Dispose();
            try
            {
                Player.Pause();
                Player.Source = null;
            }
            catch (COMException) { /* One that failed to open has nothing to stop. */ }
            source.Dispose();
            Player.Dispose();
        }
    }
}
