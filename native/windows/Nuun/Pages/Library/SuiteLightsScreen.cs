using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nu9ve.Theme;
using Nu9ve.WinUI;
using Nu9ve.WinUI.Controls;
using Nuun.Core.Localization;
using Nuun.Core.Suite;
using Nuun.Suite;
using Nuun.Ui;

namespace Nuun.Pages.Library;

/// <summary>
/// Controladores → «Luces de la suite» (Mac `SuiteLightsView`): the looks and groups every app sees, and what nüün shows
/// of them, edited as a draft. Nothing is written until «Revisar cambios…», and then the agent writes it.
/// </summary>
sealed class SuiteLightsScreen
{
    const string NewLook = "new-look", NewGroup = "new-group", LookTag = "look:", FavoriteTag = "fav:", GroupTag = "group:";
    static readonly GridLength Rest = new(1, GridUnitType.Star);

    readonly MainWindow shell;
    readonly SuiteLightsEditor editor = new(SuiteServices.LightsClient);
    readonly Border head = new(), banners = new(), body = new(), foot = new();
    readonly StackPanel lists = new() { Spacing = Space.S4 }, inspector = new() { Spacing = Space.S8 };
    /// <summary>The lists and the inspector, made once.</summary>
    readonly Grid work;
    readonly HashSet<string> chosen = [];
    string? selection;
    string newTitle = "";
    bool typing;

    public Grid Root { get; } = new() { RowSpacing = Space.S12 };

    public SuiteLightsScreen(MainWindow shell)
    {
        this.shell = shell;
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.RowDefinitions.Add(new RowDefinition { Height = Rest });
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        foreach (var (part, row) in new[] { (head, 0), (banners, 1), (body, 2), (foot, 3) })
        {
            Grid.SetRow(part, row);
            Root.Children.Add(part);
        }
        work = UI.Columns((SuiteKit.Scrolling(lists), Rest), (SuiteKit.Scrolling(inspector), new GridLength(310)));
        SuiteKit.Announce(foot);
        editor.Changed += Draw;
        // Every visit asks again whether the agent is there; what is being edited stays.
        Root.Loaded += (_, _) => { if (editor is { Base: null, Busy: false } && editor.IsAvailable) _ = editor.LoadAsync(); else Draw(); };
        Draw();
    }

    // ---------- Drawing ----------

    void Draw()
    {
        var again = UI.Button(Loc.T("Volver a leer"), Again, glyph: Glyphs.Refresh);
        again.IsEnabled = !editor.Busy;
        head.Child = UI.Columns(
            (UI.Column(Space.S2, UI.Text(Loc.T("Luces de la suite"), TextRole.Heading, 15),
                SuiteKit.Caption(Loc.T("Los looks y grupos que ven todas las apps, y lo que nüün muestra de ellos. Los escribe el agente, sólo después de revisar los cambios."))), Rest),
            (again, GridLength.Auto));
        banners.Child = editor.Error is { } error ? Banner.Build(BannerTone.Warning, HomeLights.ErrorText(error), editor.Dismiss) : null;

        if (editor.Base is null)
        {
            foot.Child = null;
            if (editor.Busy) { body.Child = Waiting(); return; }
            var missing = SuiteKit.LightsMissing;
            var column = UI.Column(Space.S8, EmptyState.Build("\uEA80", missing ?? Loc.T("No se pudieron leer las luces de la suite.")));
            if (missing is not null)
            {
                var see = UI.Button(Loc.T("Ver el agente de la suite"), () => shell.OpenSettings("suite"), glyph: Glyphs.Suite);
                see.HorizontalAlignment = HorizontalAlignment.Center;
                column.Children.Add(see);
            }
            body.Child = column;
            return;
        }
        if (!ReferenceEquals(body.Child, work)) body.Child = work;
        DrawLists();
        if (!typing) DrawInspector();
        DrawFoot();
    }

    static StackPanel Waiting()
    {
        var row = UI.Row(Space.S8, LibraryKit.Spinner(), SuiteKit.Caption(Loc.T("Leyendo las luces de la suite…")));
        row.HorizontalAlignment = HorizontalAlignment.Center;
        row.Margin = new Thickness(0, Space.S32, 0, 0);
        return row;
    }

    async void Again()
    {
        if (editor.Changes.Count > 0 && !await SkinDialog.ConfirmAsync(shell.Content.XamlRoot, Loc.T("Volver a leer"),
                Loc.T("Los cambios sin guardar se descartan."), Loc.T("Volver a leer"), destructive: true)) return;
        selection = null;
        await editor.LoadAsync();
    }

    void Select(string? next)
    {
        selection = next;
        DrawLists();
        DrawInspector();
    }

    /// <summary>An edit from a text field: the field stays as it is while the person writes.</summary>
    void Type(SuiteLightsLibrary draft)
    {
        typing = true;
        try { editor.Edit(draft); }
        finally { typing = false; }
    }

    // ---------- The lists ----------

    void DrawLists() => SuiteKit.KeepingFocus(lists, () =>
    {
        var draft = editor.Draft;
        lists.Children.Clear();
        lists.Children.Add(Header(Loc.T("Looks de la suite"), Loc.T("Nuevo look"), () => StartNew(NewLook, editor.LitFixtures)));
        foreach (var look in draft.Looks)
        {
            var tag = LookTag + look.Id;
            var trailing = UI.Row(Space.S8);
            if (draft.Favorites.Contains(look.Id)) trailing.Children.Add(Mark("\uE735", Loc.T("Favorito en nüün"), "warning"));
            if (look.Id == draft.RecordingLook) trailing.Children.Add(Mark(Glyphs.Capture, Loc.T("Look de grabación"), "danger"));
            if (editor.Base?.Looks.Any(old => old.Id == look.Id) == false) trailing.Children.Add(UI.Badge(Loc.T("Nuevo")));
            trailing.Children.Add(SuiteKit.Dot(look.Color));
            lists.Children.Add(SuiteKit.Row("\uEA80", look.Title.Length > 0 ? look.Title : Loc.T("Sin nombre"),
                look.Scene is not null ? Loc.T("Escena del puente") : SuiteKit.LightCount(look.Targets.Count), selection == tag, tag, () => Select(tag), trailing));
        }
        lists.Children.Add(Header(Loc.T("Grupos de la suite"), Loc.T("Nuevo grupo"), () => StartNew(NewGroup, [])));
        if (draft.Groups.Count == 0) lists.Children.Add(SuiteKit.Caption(Loc.T("Ningún grupo: un grupo junta luces de cualquier marca para pedirles algo de una vez.")));
        foreach (var group in draft.Groups)
        {
            var tag = GroupTag + group.Id;
            lists.Children.Add(SuiteKit.Row("\uF0E2", group.Title.Length > 0 ? group.Title : Loc.T("Sin nombre"), SuiteKit.LightCount(group.Members.Count),
                selection == tag, tag, () => Select(tag), editor.Base?.Group(group.Id) is null ? UI.Badge(Loc.T("Nuevo")) : null));
        }
        lists.Children.Add(SectionHeader.Build(Loc.T("Favoritos de nüün")));
        if (draft.Favorites.Count == 0) lists.Children.Add(SuiteKit.Caption(Loc.T("Sin favoritos: márcalos en el inspector de cada look.")));
        foreach (var id in draft.Favorites)
        {
            var tag = FavoriteTag + id;
            lists.Children.Add(SuiteKit.Row("\uE735", draft.Look(id)?.Title ?? id, draft.IsOwn(id) ? Loc.T("De nüün") : null, selection == tag, tag, () => Select(tag), role: "warning"));
        }
    });

    static Grid Header(string title, string add, Action action) =>
        UI.Columns((SectionHeader.Build(title), Rest), (UI.Button(add, action, glyph: Glyphs.Add), GridLength.Auto));

    static FontIcon Mark(string glyph, string name, string role)
    {
        var icon = UI.Icon(glyph, 12, role);
        ToolTipService.SetToolTip(icon, name);
        return icon;
    }

    void StartNew(string what, IReadOnlyList<string> lit)
    {
        newTitle = "";
        chosen.Clear();
        chosen.UnionWith(lit);
        Select(what);
    }

    // ---------- The inspector ----------

    void DrawInspector()
    {
        inspector.Children.Clear();
        string? Id(string prefix) => selection?.StartsWith(prefix, StringComparison.Ordinal) == true ? selection[prefix.Length..] : null;
        if (selection == NewLook) MakeLook();
        else if (selection == NewGroup) MakeGroup();
        else if (Id(FavoriteTag) is { } favorite && editor.Draft.Look(favorite) is { } marked) AboutLook(marked, asFavorite: true);
        else if (Id(LookTag) is { } id && editor.Draft.Look(id) is { } look) AboutLook(look, asFavorite: false);
        else if (Id(GroupTag) is { } groupId && editor.Draft.Group(groupId) is { } group) AboutGroup(group);
        else Add(SuiteKit.Caption(Loc.T("Elige un look o un grupo para editarlo.")));
    }

    void Add(params UIElement[] elements) { foreach (var element in elements) inspector.Children.Add(element); }

    void MakeLook()
    {
        var create = UI.Button(Loc.T("Crear"), () =>
        {
            var draft = editor.Draft.AddLook(newTitle, editor.Capture(chosen), out var id);
            selection = LookTag + id;
            editor.Edit(draft);
        }, prominent: true);
        void Check() => create.IsEnabled = newTitle.Trim().Length > 0 && editor.Capture(chosen).Count > 0;
        Add(SectionHeader.Build(Loc.T("Nuevo look")), SuiteKit.Line(Loc.T("Nombre"), newTitle, text => { newTitle = text; Check(); }),
            SuiteKit.Caption(Loc.T("Ajusta las luces antes de crearlo: se toma el estado confirmado de las que marques (encendido, brillo y color o temperatura según el foco).")),
            Lights(chosen, readable: true, (id, on) => { if (on) chosen.Add(id); else chosen.Remove(id); Check(); }), create);
        Check();
    }

    void MakeGroup()
    {
        var create = UI.Button(Loc.T("Crear"), () =>
        {
            var members = editor.Inventory.Fixtures.Select(fixture => fixture.Id).Where(chosen.Contains).ToList();
            var draft = editor.Draft.AddGroup(newTitle, members, out var id);
            selection = GroupTag + id;
            editor.Edit(draft);
        }, prominent: true);
        void Check() => create.IsEnabled = newTitle.Trim().Length > 0 && chosen.Count > 0;
        Add(SectionHeader.Build(Loc.T("Nuevo grupo")), SuiteKit.Line(Loc.T("Nombre"), newTitle, text => { newTitle = text; Check(); }),
            SuiteKit.Caption(Loc.T("Un grupo de la suite puede mezclar marcas: el agente reparte lo que se le pide a cada puente.")),
            Lights(chosen, readable: false, (id, on) => { if (on) chosen.Add(id); else chosen.Remove(id); Check(); }), create);
        Check();
    }

    void AboutLook(SuiteLook look, bool asFavorite)
    {
        var id = look.Id;
        var own = editor.Draft.IsOwn(id);
        Add(SectionHeader.Build(own ? Loc.T("Look de nüün") : Loc.T("Look de la suite")));
        if (own)
            Add(SuiteKit.Caption(Loc.T("Es propio de nüün (por ejemplo, una escena marcada como favorita en Inicio). Aquí sólo cambia si es favorito.")), UI.Text(look.Title, TextRole.Body, 13));
        else EditLook(look);
        if (asFavorite)
        {
            var at = editor.Draft.Favorites.ToList().IndexOf(id);
            Add(Movers(at, editor.Draft.Favorites.Count, by => editor.Edit(editor.Draft.MoveFavorite(id, by))));
        }
        else if (!own) Add(Movers(editor.Draft.Looks.ToList().FindIndex(other => other.Id == id), editor.Draft.Looks.Count, by => editor.Edit(editor.Draft.MoveLook(id, by))));
        Add(UI.Rule(), SuiteKit.Check(Loc.T("Favorito en nüün"), editor.Draft.Favorites.Contains(id), on => editor.Edit(editor.Draft.SetFavorite(id, on))));
        if (own) return;
        Add(SuiteKit.Check(Loc.T("Mostrar entre los elegidos de nüün"), editor.Draft.Show.Contains(id), on => editor.Edit(editor.Draft.SetShown(id, on))), UI.Rule());
        var can = editor.Draft.CanDeleteLook(id);
        if (!can) Add(SuiteKit.Caption(Loc.T("Es el look de grabación: el agente lo pone mientras algo graba. Para borrarlo, cambia antes el look de grabación en devyat.")));
        var delete = UI.Button(Loc.T("Borrar el look"), () => { selection = null; editor.Edit(editor.Draft.DeleteLook(id)); }, destructive: true);
        delete.IsEnabled = can;
        Add(delete);
    }

    void EditLook(SuiteLook look)
    {
        var id = look.Id;
        Add(SuiteKit.Line(Loc.T("Nombre"), look.Title, text => Type(editor.Draft.EditLook(id, now => now with { Title = HomeLights.CleanTitle(text) }))));
        var color = UI.Row(Space.S8, SuiteKit.ColorButton(Loc.T("Color del botón"), () => look.Color, hex => editor.Edit(editor.Draft.EditLook(id, now => now with { Color = hex }))));
        if (look.Color is not null) color.Children.Add(UI.Button(Loc.T("Sin color"), () => editor.Edit(editor.Draft.EditLook(id, now => now with { Color = null }))));
        Add(color, SuiteKit.Choice(Loc.T("Transición"), [("", Loc.T("Por omisión")), .. editor.Transitions.Select(each => (each.Id, each.Title))], look.Transition ?? "",
            next => Type(editor.Draft.EditLook(id, now => now with { Transition = next.Length > 0 ? next : null }))));
        Add(SuiteKit.Caption(look.Scene is { } scene ? Loc.F("Recuerda una escena del puente ({0}).", scene)
            : Loc.F("Pide a: {0}", string.Join(", ", look.Targets.Select(NameOf)))));
        // Only a look aimed at lights is taken again: one that names a group, a room or a zone would lose it.
        if (look.Targets.Any(target => editor.Inventory.Fixture(target) is null))
        {
            Add(SuiteKit.Caption(Loc.T("Pide a un grupo, una habitación o una luz que el agente no ve: sus estados se conservan.")));
            return;
        }
        var states = editor.Capture(look.Targets.Count == 0 ? editor.LitFixtures : look.Targets);
        var take = UI.Button(Loc.T("Tomar lo que muestran las luces ahora"), () =>
            editor.Edit(editor.Draft.Retake(id, editor.Capture(look.Targets.Count == 0 ? editor.LitFixtures : look.Targets))));
        ToolTipService.SetToolTip(take, Loc.T("Guarda el estado confirmado de sus luces (o de las encendidas, si es una escena)"));
        take.IsEnabled = states.Count > 0;
        Add(take);
    }

    void AboutGroup(SuiteGroup group)
    {
        var id = group.Id;
        var code = UI.Text(id, TextRole.Mono, 11);
        Add(SectionHeader.Build(Loc.T("Grupo de la suite")),
            SuiteKit.Line(Loc.T("Nombre"), group.Title, text => Type(editor.Draft.EditGroup(id, now => now with { Title = HomeLights.CleanTitle(text) }))), code,
            Lights(group.Members.ToHashSet(), readable: false, (light, on) => editor.Edit(editor.Draft.EditGroup(id, now =>
            {
                var members = now.Members.ToHashSet();
                if (on) members.Add(light); else members.Remove(light);
                // In the order of the lights; those the agent does not see now go last and stay.
                var seen = editor.Inventory.Fixtures.Select(fixture => fixture.Id).Where(members.Contains).ToList();
                return now with { Members = [.. seen, .. now.Members.Where(member => members.Contains(member) && !seen.Contains(member))] };
            }))));
        var gone = group.Members.Where(member => editor.Inventory.Fixture(member) is null).ToList();
        if (gone.Count > 0) Add(SuiteKit.Caption(Loc.F("El agente no ve ahora: {0}", string.Join(", ", gone))));
        if (group.Members.Count == 0) Add(SuiteKit.Note("\uE7BA", Loc.T("Un grupo necesita al menos una luz."), "warning"));
        Add(Movers(editor.Draft.Groups.ToList().FindIndex(other => other.Id == id), editor.Draft.Groups.Count, by => editor.Edit(editor.Draft.MoveGroup(id, by))), UI.Rule());
        var users = editor.Draft.LooksUsing(id);
        if (users.Count > 0) Add(SuiteKit.Caption(Loc.F("Lo usan: {0}. Para borrarlo, cambia antes esos looks.", string.Join(", ", users.Select(look => look.Title)))));
        var delete = UI.Button(Loc.T("Borrar el grupo"), () => { selection = null; editor.Edit(editor.Draft.DeleteGroup(id)); }, destructive: true);
        delete.IsEnabled = users.Count == 0;
        Add(delete);
    }

    static StackPanel Movers(int at, int count, Action<int> move)
    {
        var up = UI.Button(Loc.T("Subir"), () => move(-1), glyph: "\uE70E");
        up.IsEnabled = at > 0;
        var down = UI.Button(Loc.T("Bajar"), () => move(1), glyph: "\uE70D");
        down.IsEnabled = at >= 0 && at < count - 1;
        return UI.Row(Space.S8, up, down);
    }

    /// <param name="readable">Only the ones whose state can be taken.</param>
    StackPanel Lights(IReadOnlyCollection<string> on, bool readable, Action<string, bool> change)
    {
        var column = UI.Column(Space.S2, SuiteKit.Label(Loc.T("Luces")));
        foreach (var fixture in editor.Inventory.Fixtures.Where(fixture => !readable || (!fixture.ReadOnly && fixture.State.On is not null)))
        {
            var id = fixture.Id;
            var lit = fixture.State.On == true ? " · " + Loc.T("encendida") : "";
            column.Children.Add(SuiteKit.Check($"{fixture.Name} · {fixture.Brand}{lit}", on.Contains(id), now => change(id, now)));
        }
        if (column.Children.Count == 1) column.Children.Add(SuiteKit.Caption(Loc.T("El agente no ve ninguna luz.")));
        return column;
    }

    string NameOf(string target) => editor.Inventory.Fixture(target)?.Name ?? editor.Draft.Group(target)?.Title ?? editor.Inventory.NameOf(target);

    // ---------- Review ----------

    void DrawFoot()
    {
        var count = editor.Changes.Count;
        UIElement said = count > 0 ? SuiteKit.Caption(Loc.Count(count, "{0} cambio sin guardar", "{0} cambios sin guardar"))
            : editor.Saved is > 0 and var written ? SuiteKit.Note(Glyphs.Check, Loc.Count(written, "Guardado: {0} cambio", "Guardado: {0} cambios"), "success") : new Grid();
        var discard = UI.Button(Loc.T("Descartar"), () => { selection = null; editor.Discard(); });
        var review = UI.Button(Loc.T("Revisar cambios…"), Review, prominent: true);
        discard.IsEnabled = review.IsEnabled = count > 0 && !editor.Busy;
        foot.Child = UI.Columns((said, Rest), (UI.Row(Space.S8, discard, review), GridLength.Auto));
    }

    async void Review()
    {
        var lines = UI.Column(Space.S4);
        foreach (var change in editor.Changes) lines.Children.Add(UI.Text("· " + change, TextRole.Body, 13));
        var content = UI.Column(Space.S12,
            SuiteKit.Caption(Loc.T("Se escriben en las luces de la suite (las ven devyat y las demás apps) y en la selección de nüün, por el agente. Si otra app las cambió mientras editabas, no se escribe nada.")),
            new ScrollViewer { Content = lines, MaxHeight = 320, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        if (editor.Draft.Problem is { } problem) content.Children.Add(Banner.Build(BannerTone.Warning, problem));
        content.Width = 420;
        if (!await LibraryKit.AskAsync(shell, Loc.T("Revisar cambios"), content, Loc.T("Guardar"), Loc.T("Seguir editando"), canPrimary: () => editor.Draft.Problem is null)) return;
        if (await editor.SaveAsync()) Select(null);
    }
}
