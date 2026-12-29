using System.Text.Json.Nodes;
using Nuun.Core.Engine;
using Nuun.Core.Library;
using Nuun.Core.Localization;

namespace Nuun.Core.Flows;

/// <summary>What the editor says of the engine's codes (FlowEditor.swift `flowProblem`, `flowTrialFailure` and `note`).</summary>
public static class FlowTexts
{
    /// <summary><paramref name="other"/> is the name of the other step of the problem.</summary>
    public static string Problem(string code, string other = "") => code switch
    {
        "loose" => Loc.T("No está conectado: nada llega a este paso"),
        "before_source" => Loc.T("Nada va antes de la fuente"),
        "out_of_order" => Loc.F("Va después de «{0}»", other),
        "backup_filtered" => Loc.T("El respaldo guarda todo: no puede ir después del filtro"),
        "filters_nothing" => Loc.T("El filtro no lleva a la copia para editar"),
        "filter_skipped" => Loc.T("También le llega todo por otra línea, sin pasar por el filtro"),
        "passes_nothing" => Loc.T("No deja pasar nada: elige al menos un tipo"),
        "cleans_early" => Loc.F("Limpiar va después de «{0}»: primero se verifica toda copia", other),
        "after_exit" => Loc.F("Una copia no puede ir después de «{0}»", other),
        "goes_around" => Loc.T("Las conexiones dan la vuelta: quita una"),
        "missing_step" => Loc.T("Falta un paso que siempre ocurre"),
        "no_title" => Loc.T("Ponle nombre a este flujo"),
        "long_title" => Loc.T("El nombre es demasiado largo"),
        "waits_for_nothing" => Loc.T("Espera su disco, pero empieza sin copiar nada: cambia una de las dos"),
        "unknown_block" => Loc.T("Este paso ya no existe en el preset"),
        _ => Loc.T("Esta opción no se puede usar aquí"),
    };

    public static string TrialFailure(EngineFailure failure) => failure.Code switch
    {
        "work_filter_empty" => Loc.T("El filtro no deja pasar nada de esta fuente a la copia para editar."),
        "camera_review_required" => Loc.T("Tiene archivos DJI por clasificar: ábrela en Ingreso, clasifícalos y vuelve a probar."),
        "empty_source" => Loc.T("No hay nada que respaldar en esta fuente."),
        "work_required" => Loc.T("Este flujo espera a que el disco de edición esté conectado."),
        "volume_offline" or "volume_replaced" or "unknown_volume" => Loc.T("Conecta el disco de respaldo para probar."),
        _ => EngineWrites.Explain(failure),
    };

    /// <summary>A failure of saving, activating, restoring or deleting a flow.</summary>
    public static string SaveFailure(EngineFailure failure) => failure.Code == "flow_changed"
        ? Loc.T("Este flujo cambió en otra ventana. Descarta tus cambios para ver el guardado.") : EngineWrites.Explain(failure);

    /// <summary>«Video · Fotos RAW · Audio»: what a filter lets through.</summary>
    public static string Filter(FlowFilter filter) => string.Join(" · ", new[]
    {
        ("video", Loc.T("Video")),
        ("photo", filter.Photos switch { "jpg" => Loc.T("Fotos JPG"), "raw" => Loc.T("Fotos RAW"), _ => Loc.T("Fotos") }),
        ("audio", Loc.T("Audio")),
    }.Where(kind => filter.Kinds.Contains(kind.Item1)).Select(kind => kind.Item2));

    /// <summary>What this flow changes in a node, in a few words. <paramref name="disk"/> names a disk by its id, or null when it is not known.</summary>
    public static string Note(JsonNode? block, FlowDraft draft, Func<string, string?> disk)
    {
        if (draft.IsOff(block)) return Loc.T("Apagado");
        var id = J.S(block, "id");
        if (id == "type")
            return Filter(new FlowFilter(new[] { "video", "photo", "audio" }.Where(kind => J.B(draft.Value(kind, block))), J.S(draft.Value("photos", block))));
        if (!draft.Blocks.TryGetValue(id, out var own)) return "";
        var words = new List<string>();
        if (J.S(own, "volume") is { Length: > 0 } volume) words.Add(disk(volume) ?? Loc.T("Otro disco"));
        if (J.S(own, "start") == "some") words.Add(Loc.T("Eliges archivos"));
        if (J.S(own, "start") == "none") words.Add(Loc.T("Empieza sin copiar"));
        if (J.OptionalBool(own, "start") == false) words.Add(Loc.T("Sin marcar"));
        if (J.S(own, "absent") == "wait") words.Add(Loc.T("Espera el disco"));
        return string.Join(" · ", words);
    }
}
