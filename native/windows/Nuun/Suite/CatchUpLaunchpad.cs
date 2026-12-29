using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Nu9ve.WinUI;
using Nuun.Core.CatchUp;
using Nuun.Core.Localization;
using Nuun.Core.Shell;
using Nuun.Core.Suite;
using Nuun.Pages.FlowRun;

namespace Nuun.Suite;

/// <summary>
/// «Poner al día» on the suite's Launchpad (Mac `ControllerCatchup`): what nüün's screens mean for the buttons, and what
/// each press does. Green presses the screen's main button, one step at a time; red goes back, closes or stops. The
/// agent owns the device (nu9ve-surface-v1): without one, nothing here opens a MIDI port.
/// </summary>
public sealed class CatchUpLaunchpad
{
    static readonly TimeSpan FailedShows = TimeSpan.FromSeconds(1.5), FinishShows = TimeSpan.FromSeconds(1.8), WarnShows = TimeSpan.FromMilliseconds(700);

    readonly AppState state;
    readonly MainWindow shell;
    readonly SurfaceClient surface;
    readonly CatchUpMap? map;
    readonly DispatcherQueueTimer hold, warn;
    CatchUpCycle cycle = new();
    SurfacePhase held;
    string? warned;
    List<string> order = [];
    int page;
    bool applying, queued, left;

    CatchUpLaunchpad(AppState state, MainWindow shell, string agentFolder, string controllers)
    {
        this.state = state;
        this.shell = shell;
        map = CatchUpMap.Open(controllers, out var problem);
        Problem = problem;
        surface = new SurfaceClient(HomeLights.App, CatchUpCycle.Catalog(cycle.Color), cycle.States, agentFolder,
            action => shell.DispatcherQueue.TryEnqueue(() => action()));
        hold = Timer(() => { held = SurfacePhase.Idle; Refresh(); });
        warn = Timer(() => { warned = null; Refresh(); });
    }

    /// <summary>The launchpad of this run, or null when it has no agent's folder or no folder of maps (QA without its own).</summary>
    public static CatchUpLaunchpad? Attach(AppState state, MainWindow shell)
    {
        if (SuiteServices.Folders is not { AgentHome: { } agent, Controllers: { } controllers }) return null;
        var launchpad = new CatchUpLaunchpad(state, shell, agent, controllers);
        launchpad.Follow();
        return launchpad;
    }

    /// <summary>The connection, the devices or the map changed.</summary>
    public event Action? Changed;

    /// <summary>nüün's map is on, so the agent gives it its buttons.</summary>
    public bool Enabled => map?.Enabled == true;
    /// <summary>Why the map cannot be used, or null.</summary>
    public string? Problem { get; private set; }
    public bool Connected => surface.Connected;
    public IReadOnlyList<SurfaceDevice> Devices => surface.Devices;

    public void SetEnabled(bool on)
    {
        if (map is null) return;
        Problem = map.SetEnabled(on);
        Changed?.Invoke();
    }

    /// <summary>Everything off and goodbye, when nüün quits. It never holds the window more than a moment.</summary>
    public void Leave()
    {
        if (left) return;
        left = true;
        hold.Stop();
        warn.Stop();
        CatchUpState.Changed -= Queue;
        CatchUpState.Progressed -= Queue;
        ThemeService.Current.Changed -= OnTheme;
        try { surface.LeaveAsync(TimeSpan.FromMilliseconds(350)).Wait(TimeSpan.FromMilliseconds(900)); }
        catch (AggregateException) { /* The pipe broke while saying goodbye: the agent clears a client that is gone. */ }
    }

    void Follow()
    {
        CatchUpState.Changed += Queue;
        CatchUpState.Progressed += Queue;
        ThemeService.Current.Changed += OnTheme;
        state.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppState.Busy) or nameof(AppState.Operation) or nameof(AppState.Mode) or nameof(AppState.Plan)) Queue();
        };
        shell.PageChanged += Queue;
        shell.Activated += (_, e) =>
        {
            if (left || e.WindowActivationState == WindowActivationState.Deactivated) return;
            surface.Focus();
            Queue();
        };
        shell.AppWindow.Changed += (_, e) =>
        {
            if (left || !(e.DidVisibilityChange || e.DidPresenterChange || e.DidSizeChange)) return;
            surface.SetHidden(!shell.AppWindow.IsVisible);
            Queue();
        };
        surface.Changed += () => Changed?.Invoke();
        surface.Pressed += Press;
        surface.EffectDone += id =>
        {
            if (id != "catchup.done" || held != SurfacePhase.Finishing) return;
            hold.Stop();
            held = SurfacePhase.Idle;
            Refresh();
        };
        Refresh();
        surface.Start();
    }

    void OnTheme(bool _) => Queue();

    /// <summary>Several changes in one turn of the window's thread are one refresh.</summary>
    void Queue()
    {
        if (queued || left) return;
        queued = shell.DispatcherQueue.TryEnqueue(() => { queued = false; Refresh(); });
    }

    void Refresh()
    {
        if (left) return;
        var run = CatchUpState.Run;
        var running = run is { Stage: RunStage.Applying };
        SurfaceEffect? moment = null;
        if (running && !applying)
        {
            hold.Stop();
            held = SurfacePhase.Idle;
        }
        else if (applying && !running)
        {
            var failed = run is null || run.Failure is not null || CatchUpState.StepItems().Any(item => CatchUpState.OutcomeOf(item) is StepOutcome.Failed);
            held = failed ? SurfacePhase.Failed : SurfacePhase.Finishing;
            hold.Interval = failed ? FailedShows : FinishShows;
            hold.Start();
        }
        var started = running && !applying;
        var finished = applying && !running && held == SurfacePhase.Finishing;
        applying = running;

        cycle = Compose(run, running);
        if (started) moment = cycle.Burst;
        else if (finished) moment = cycle.Finish;
        surface.SetCatalog(CatchUpCycle.Catalog(cycle.Color));
        surface.Update(cycle.States);
        surface.SetEffects(cycle.Effects);
        if (moment is not null) surface.Play(moment);
    }

    CatchUpCycle Compose(CatchUpRun? run, bool running)
    {
        var accent = ThemeService.Current.Roles.ByName()["accent"];
        var pads = Pads(run);
        page = Math.Clamp(page, 0, Math.Max(0, (pads.Count - 1) / CatchUpCycle.PageSize));
        return new CatchUpCycle
        {
            Screen = Screen(run),
            Phase = running ? SurfacePhase.Running : held,
            Progress = CatchUpCycle.Step(running ? run?.Overall ?? 0 : 0),
            Count = CatchUpState.Items.Count(CatchUpState.Selectable),
            Busy = !running && (state.Busy || state.Operation is not null || CatchUpState.Updating),
            Advance = Advance(run),
            Pads = pads,
            Page = page,
            Warned = warned,
            Color = CatchUpCycle.Nearest(accent.Red, accent.Green, accent.Blue),
            Rgb = accent.ToHex().ToLowerInvariant(),
        };
    }

    SurfaceScreen Screen(CatchUpRun? run)
    {
        if (!shell.OnScreen) return SurfaceScreen.Other;
        return shell.CurrentPage switch
        {
            "home" => SurfaceScreen.Home,
            // The quick importer (compact) also says `ingest`, and shows no run.
            "ingest" when run is not null && state.Mode == WindowMode.Full => SurfaceScreen.Run,
            "processing" when run is not null => SurfaceScreen.Run,
            _ => SurfaceScreen.Other,
        };
    }

    SurfaceAdvance Advance(CatchUpRun? run)
    {
        if (run is null || run.Stage == RunStage.Applying) return SurfaceAdvance.Off;
        if (run.Stage == RunStage.Result) return SurfaceAdvance.Ready;
        if (run.Choosing is not null) return state.Plan?.Document is { Length: > 0 } ? SurfaceAdvance.Ready : SurfaceAdvance.Blocked;
        if (run.Focus is { } id)
            return CatchUpState.StepItems().FirstOrDefault(item => item.Id == id) is not { } step ? SurfaceAdvance.Off
                : CatchUpState.StepStateOf(step) == StepState.Loading ? SurfaceAdvance.Blocked : SurfaceAdvance.Ready;
        return FlowRunGate.Primary(CatchUpState.Steps()) switch
        {
            GatePrimary.Visit or GatePrimary.Apply => SurfaceAdvance.Ready,
            GatePrimary.Wait => SurfaceAdvance.Blocked,
            _ => SurfaceAdvance.Off,
        };
    }

    /// <summary>Inicio's list, or the rows of the review; a step's own page has none.</summary>
    List<PendingPad> Pads(CatchUpRun? run)
    {
        if (run is null)
        {
            order = [];
            return CatchUpState.Items.Select(item => Pad(item, CatchUpState.Selectable(item))).ToList();
        }
        if (run is not { Stage: RunStage.Review, Focus: null, Choosing: null }) return [];
        var rows = CatchUpState.StepItems().Concat(CatchUpState.Others()).GroupBy(item => item.Id).ToDictionary(group => group.Key, group => group.First());
        // A pad keeps its place when its row is checked or unchecked.
        order = [.. order.Where(rows.ContainsKey), .. rows.Keys.Where(id => !order.Contains(id))];
        return order.Select(id => Pad(rows[id], run.Ids.Contains(id) && rows[id].Blocked is null)).ToList();
    }

    static PendingPad Pad(CatchUpItem item, bool isChecked) => new(item.Id, item.Action switch
    {
        StepAction.Card => "blue",
        StepAction.Stalker => "purple",
        StepAction.Finals => "orange",
        StepAction.Work => "cyan",
        StepAction.Closure or StepAction.LocalRelease => "yellow",
        StepAction.Music or StepAction.Suite => "pink",
        _ => "white",
    }, isChecked, item.Blocked is not null);

    // ---------- Presses ----------

    void Press(string action)
    {
        if (left) return;
        // What the person sees now decides, not what the lights said a moment ago.
        Refresh();
        switch (action)
        {
            case CatchUpCycle.Start when cycle.CanStart:
                CatchUpState.StartCatchUp(state);
                shell.Navigate("ingest");
                shell.BringToFront();
                break;
            case CatchUpCycle.Confirm when cycle.CanConfirm && cycle.Advance == SurfaceAdvance.Ready:
                surface.Play(CatchUpCycle.Press(CatchUpCycle.ConfirmPad, "green"));
                Confirm();
                break;
            case CatchUpCycle.Cancel when cycle.CanCancel:
                Cancel();
                break;
            case CatchUpCycle.Resize when cycle.CanResize:
                shell.ToggleMode();
                break;
            case CatchUpCycle.Previous:
                page = Math.Max(0, page - 1);
                break;
            case CatchUpCycle.Next:
                page++;
                break;
            default:
                Toggle(action);
                break;
        }
        Queue();
    }

    void Confirm()
    {
        if (CatchUpState.Run is not { } run) return;
        if (run.Stage == RunStage.Result) { Close(); return; }
        if (run.Choosing is not null) { _ = CatchUpState.AddChosenPlanAsync(state, shell); return; }
        if (run.Focus is not null) { CatchUpState.Advance(state, shell); return; }
        switch (FlowRunGate.Primary(CatchUpState.Steps()))
        {
            case GatePrimary.Visit: CatchUpState.StartVisit(); break;
            case GatePrimary.Apply: _ = CatchUpState.ApplyAsync(state, shell); break;
        }
    }

    void Cancel()
    {
        if (cycle.Screen == SurfaceScreen.Home) { (shell.AppWindow.Presenter as OverlappedPresenter)?.Minimize(); return; }
        if (CatchUpState.Run is not { } run) return;
        if (run.Stage == RunStage.Applying) CatchUpState.Stop();
        else if (run.Choosing is not null) CatchUpState.ReturnToRun(shell);
        else if (run.Focus is not null) CatchUpState.Back();
        else Close();
    }

    void Close()
    {
        CatchUpState.End();
        shell.Navigate("home");
    }

    void Toggle(string action)
    {
        var shown = cycle.Shown;
        var slot = Enumerable.Range(0, shown.Count).FirstOrDefault(index => CatchUpCycle.Pending(index) == action, -1);
        if (slot < 0 || cycle.Busy || cycle.Phase == SurfacePhase.Running) return;
        var pad = shown[slot];
        if (pad.Blocked)
        {
            warned = pad.Id;
            warn.Stop();
            warn.Interval = WarnShows;
            warn.Start();
            return;
        }
        if (CatchUpState.Items.FirstOrDefault(item => item.Id == pad.Id) is { } item) _ = CatchUpState.SetIncludedAsync(state, item, !pad.Checked);
    }

    DispatcherQueueTimer Timer(Action tick)
    {
        var timer = shell.DispatcherQueue.CreateTimer();
        timer.IsRepeating = false;
        timer.Tick += (_, _) => tick();
        return timer;
    }

    /// <summary>One line for Biblioteca → Controladores: who answers and on which device.</summary>
    public string Status() =>
        Problem is { } problem ? problem
        : Connected ? Devices.Count > 0 ? Loc.F("El agente lo muestra en {0}.", string.Join(", ", Devices.Select(device => device.Port)))
            : Loc.T("El agente está conectado, sin un Launchpad a la vista.")
        : SuiteServices.Link?.Record() is null ? Loc.T("Sin el agente de la suite corriendo, los botones quedan apagados.")
        : !SuiteServices.Serves("surface_v1") ? Loc.T("El agente de esta máquina es anterior a los controladores: actualízalo en Ajustes → Suite.")
        : Loc.T("Conectando con el agente…");
}
