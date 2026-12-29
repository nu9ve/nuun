using System.Text.Json.Nodes;
using Nuun.Core.Engine;
using Nuun.Core.Flows;
using Nuun.Core.Ingest;
using Nuun.Core.Library;
using Nuun.Pages.Flows;

namespace Nuun.Pages.Ingest;

/// <summary>
/// The flow Ingreso plans through (IngestFlowChoice.swift), over the state on screen: it reads the recipe, asks
/// <see cref="IngestFlow"/> what that flow means for the draft and gives `plan_document` its choices.
/// </summary>
sealed class IngestFlowChoice(AppState state)
{
    IngestDraft Draft => state.Draft;

    JsonNode? choicesFrom;
    string choicesKind = "";
    IReadOnlyList<FlowRules> choices = [];

    /// <summary>The flows that can start from this source; empty while the recipe was not read.</summary>
    public IReadOnlyList<FlowRules> Choices
    {
        get
        {
            if (!ReferenceEquals(choicesFrom, FlowData.Recipe) || choicesKind != Draft.SourceKind)
            {
                choicesFrom = FlowData.Recipe;
                choicesKind = Draft.SourceKind;
                choices = IngestFlow.Choices(FlowStore.Flows, choicesKind);
            }
            return choices;
        }
    }

    string Preset => IngestFlow.Preset(Draft, J.S(state.SelectedCard?.Hint, "family"));

    /// <summary>The flow this source goes through; null while the recipe was not read.</summary>
    public FlowRules? Rules => Choices is { Count: > 0 } all ? Draft.Flow.Rules(FlowStore.Flows, all, Preset) : null;

    public string Id => Rules?.Id ?? Preset;

    public FlowFilter? Filter => IngestFlow.Filter(Rules, Draft, state.SourceWorkVolume is not null);

    public (int Passing, int All) Passing => IngestFlow.Passing(Filter, Draft);

    public string? Blocker => IngestFlow.Blocker(Rules, Draft, Filter, state.ContentLoaded, state.VolumeNamed(state.Work));

    /// <summary>What a reviewed plan depends on besides the draft: the flow and its revision.</summary>
    public string Key => $"{Id}|{Rules?.Revision ?? 0}";

    IngestDisks Disks
    {
        get => new(state.Archive, state.Work);
        set { state.Archive = value.Archive; state.Work = value.Work; }
    }

    /// <summary>Prepares the controls for the flow in use. Returns true when something was prepared.</summary>
    public bool Sync()
    {
        if (state.Busy || state.Maqueta || state.Source is null || Rules is not { } rules) return false;
        var disks = Disks;
        if (!Draft.Flow.Prepare(Draft, rules, ref disks, state.SourceWorkVolume is not null,
                (id, role) => state.Volumes.FirstOrDefault(v => v.Id == id && v.Role == role)?.Name)) return false;
        Disks = disks;
        return true;
    }

    /// <summary>The person chose another flow for this source.</summary>
    public void Choose(string id)
    {
        if (state.Busy || id == Id) return;
        state.ChangePlanOptions(() =>
        {
            Draft.Flow.Chosen = id;
            Sync();
        });
    }

    /// <summary>Another source: the variant's disks do not go with it.</summary>
    public void Leave() => Disks = Draft.Flow.Leave(Disks);

    /// <summary>A draft set aside came back.</summary>
    public void Resume() => Disks = Draft.Flow.Resume(Draft, Rules, Disks);

    /// <summary>The disks to remember for the next time.</summary>
    public IngestDisks UsualDisks => Draft.Flow.Usual(Disks);

    /// <summary>The choices of Ingreso as a request through this flow; the engine refuses what the flow does not have.</summary>
    public JsonObject Request(bool archiveOnly)
    {
        bool? clean = Draft.SourceKind == "card"
            ? Draft.Cleanup && state.SelectedCard is not null && !Draft.HandycamArchiveOnly && Rules?.CleansCard != false : null;
        return FlowRules.Request(Id, archiveOnly, Draft.NoWork, Draft.DeferWork, state.Work, clean);
    }
}
