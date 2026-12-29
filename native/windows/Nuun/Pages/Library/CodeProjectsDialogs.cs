using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nu9ve.WinUI;
using Nu9ve.WinUI.Controls;
using Nuun.Core.Engine;
using Nuun.Core.Library;
using Nuun.Core.Localization;
using Nuun.Ui;

namespace Nuun.Pages.Library;

/// <summary>
/// The sheets of «Código»: a commit with the paths the person picks (C4), a new group (C3) and renaming one. Each is a
/// dialog with the app's theme; nothing is committed, grouped or renamed until its button.
/// </summary>
public static class CodeProjectsDialogs
{
    static SkinDialog Dialog(MainWindow shell, string title, UIElement content, string primary) =>
        new(shell.Content.XamlRoot) { Title = title, Content = content, PrimaryButtonText = primary };

    static async Task ShowAsync(SkinDialog dialog)
    {
        // Only one dialog at a time: a second one is not shown.
        try { await dialog.ShowSafelyAsync(); }
        catch (System.Runtime.InteropServices.COMException) { }
    }

    /// <summary>
    /// A commit from nüün, so the terminal is not needed for it: the uncommitted paths to pick and a message. It uses
    /// the person's own git identity, hooks and signing, and commits only what is picked. What looks like a secret
    /// is never picked by default and needs an explicit «sí»; the engine refuses it otherwise too. «Commit» stays on
    /// this PC and «Commit y subir» also pushes it; what git does not track can go to .gitignore from its own row.
    /// </summary>
    public static async Task CommitAsync(AppState state, MainWindow shell, JsonNode? repo)
    {
        var path = J.S(repo, "path");
        var publishes = CodeProjects.State(repo) == "no_upstream";
        var canPush = CodeProjects.CanPushAfterCommit(repo);
        IReadOnlyList<JsonNode?> files = [];
        var picked = new HashSet<string>();
        var allowSecrets = false;
        var working = true;
        // The commit is made and only the push is left (it failed): the sheet stays to try again.
        var committed = false;
        var failure = UI.Colored("", "warning", 12);
        failure.IsTextSelectionEnabled = true;
        failure.TextWrapping = TextWrapping.Wrap;
        var ignored = UI.Text("", TextRole.Muted, 12);
        ignored.Visibility = Visibility.Collapsed;
        var list = UI.Column(Space.S4, LibraryKit.Spinner());
        var secrets = new CheckBox { Content = Loc.T("Sí, incluir lo que parece un secreto (un secreto va en la bóveda, no en git)"), Visibility = Visibility.Collapsed };
        secrets.Foreground = ThemeService.Current.Brush("warning");
        var message = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 80, PlaceholderText = Loc.T("Mensaje del commit") };
        AutomationProperties.SetName(message, Loc.T("Mensaje"));
        var title = UI.Columns((UI.Text(Loc.F("Commit en {0}", J.S(repo, "name")), TextRole.Heading), new GridLength(1, GridUnitType.Star)),
            (UI.Text(J.S(repo, "branch"), TextRole.Mono), GridLength.Auto));
        var all = UI.Button(Loc.T("Todos"));
        var none = UI.Button(Loc.T("Ninguno"));
        var scroll = new ScrollViewer
        {
            Content = list, MinHeight = 160, MaxHeight = 240, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, Space.S12, 0),
        };
        // A dialog's own buttons take no tooltip: what each one does is said here.
        var help = UI.Text("", TextRole.Muted, 12);
        help.TextWrapping = TextWrapping.Wrap;
        var content = UI.Column(Space.S12,
            title,
            UI.Columns((SectionHeader.Build(Loc.T("Cambios")), new GridLength(1, GridUnitType.Star)), (UI.Row(Space.S4, all, none), GridLength.Auto)),
            scroll, ignored, secrets,
            SectionHeader.Build(Loc.T("Mensaje")), message, failure, help);
        content.Width = 520;
        var dialog = Dialog(shell, Loc.T("Hacer commit"), content, Loc.T("Commit"));
        // Windows' own limit (548 with its margins) cuts these 520 on the right.
        dialog.Resources["ContentDialogMaxWidth"] = 620d;
        dialog.SecondaryButtonText = publishes ? Loc.T("Commit y publicar la rama") : Loc.T("Commit y subir");

        void Update()
        {
            var pickedSecrets = CodeProjects.PickedSecrets(files, picked);
            var ready = !working && CodeProjects.CanCommit(files, picked, message.Text, allowSecrets);
            var open = !working && !committed;
            secrets.Visibility = pickedSecrets && !committed ? Visibility.Visible : Visibility.Collapsed;
            scroll.IsEnabled = all.IsEnabled = none.IsEnabled = secrets.IsEnabled = open;
            message.IsReadOnly = !open;
            dialog.IsPrimaryButtonEnabled = committed ? !working : ready;
            dialog.IsSecondaryButtonEnabled = ready && canPush && !committed;
            help.Text = committed ? Loc.T("El commit ya está en este PC; falta subirlo.")
                : $"{Loc.T("Con tu nombre de git y tus hooks.")}\n{dialog.SecondaryButtonText}: {CodeProjects.PushHelp(repo)}";
        }
        void Fill()
        {
            list.Children.Clear();
            foreach (var file in files)
            {
                var filePath = J.S(file, "path");
                var name = new TextBlock { Text = filePath, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                ToolTipService.SetToolTip(name, filePath);
                var secret = J.B(file, "secret_like");
                var label = UI.Columns((UI.Text(CodeProjects.Mark(file), TextRole.Mono, 11), new GridLength(20)), (name, new GridLength(1, GridUnitType.Star)),
                    (secret ? (UIElement)UI.Row(Space.S4, UI.Icon("\uE192", 11, "warning"), UI.Colored(Loc.T("Parece un secreto"), "warning", 12)) : new Border(), GridLength.Auto));
                label.ColumnSpacing = Space.S4;
                var check = new CheckBox
                {
                    Content = label, IsChecked = picked.Contains(filePath), MinWidth = 0,
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                };
                AutomationProperties.SetName(check, secret ? $"{filePath}, {Loc.T("Parece un secreto")}" : filePath);
                check.Checked += (_, _) => { picked.Add(filePath); Update(); };
                check.Unchecked += (_, _) => { picked.Remove(filePath); Update(); };
                // Only what git does not track: ignoring a tracked file does nothing.
                if (!J.B(file, "untracked")) { list.Children.Add(check); continue; }
                var ignore = LibraryKit.MenuButton(null, "\uED1A", Loc.T("Agregar a .gitignore"), menu => IgnoreMenu(menu, filePath));
                AutomationProperties.SetName(ignore, $"{Loc.T("Agregar a .gitignore")}: {filePath}");
                var row = UI.Columns((check, new GridLength(1, GridUnitType.Star)), (ignore, GridLength.Auto));
                row.ColumnSpacing = Space.S4;
                list.Children.Add(row);
            }
            if (files.Count == 0) list.Children.Add(UI.Text(Loc.T("Sin cambios por commit."), TextRole.Muted, 12));
            Update();
        }
        // The file, each folder that holds it (the outermost first) and its extension.
        void IgnoreMenu(MenuFlyout menu, string filePath)
        {
            menu.Items.Add(LibraryKit.Item(Loc.T("Este archivo"), () => _ = IgnoreAsync("file", filePath)));
            foreach (var folder in CodeProjects.Folders(filePath))
                menu.Items.Add(LibraryKit.Item(Loc.F("Toda la carpeta {0}/", folder), () => _ = IgnoreAsync("folder", folder)));
            if (CodeProjects.Ending(filePath) is { } ending)
                menu.Items.Add(LibraryKit.Item(Loc.F("Todos los .{0}", ending), () => _ = IgnoreAsync("extension", ending)));
        }
        async Task IgnoreAsync(string kind, string target)
        {
            if (working || committed) return;
            working = true;
            failure.Text = "";
            Update();
            try
            {
                var reply = await state.Calls.WriteAsync("code_project_ignore", new JsonObject { ["path"] = path, ["kind"] = kind, ["target"] = target });
                var now = J.Arr(reply, "files").Select(J.Copy).ToList();
                picked = CodeProjects.PicksAfterIgnore(files, now, picked);
                files = now;
                CodeProjectsList.TakeRepo(reply);
                var pattern = J.S(reply, "pattern");
                ignored.Text = J.B(reply, "still_listed") ? Loc.F("«{0}» está en .gitignore, pero otra regla lo sigue mostrando.", pattern)
                    : Loc.F("Se agregó «{0}» a .gitignore; va en el commit si lo dejas marcado.", pattern);
                ignored.Visibility = Visibility.Visible;
            }
            catch (EngineFailure error) { failure.Text = LibraryKit.Explain(error); }
            working = false;
            Fill();
            // The row that had the keyboard may be gone.
            message.Focus(FocusState.Programmatic);
        }
        // Whether the sheet is done: the commit, and the push when it was asked for.
        async Task<bool> CommitNowAsync(bool pushing)
        {
            if (!committed)
            {
                var reply = await state.Calls.WriteAsync("code_project_commit",
                    CodeProjects.CommitParameters(path, message.Text, picked, allowSecrets && CodeProjects.PickedSecrets(files, picked)));
                CodeProjectsList.Apply(reply);
                if (!J.B(reply, "ok")) { failure.Text = J.S(reply, "message"); return false; }
                if (!pushing) return true;
                committed = true;
                dialog.PrimaryButtonText = Loc.T("Volver a subir");
                dialog.SecondaryButtonText = "";
                dialog.CloseButtonText = Loc.T("Cerrar");
            }
            var push = new JsonObject { ["path"] = path };
            if (publishes) push["publish"] = true;
            var pushed = await state.Calls.WriteAsync("code_project_push", push);
            CodeProjectsList.Apply(pushed);
            if (J.B(pushed, "ok")) return true;
            failure.Text = CodeProjects.NoteTitle(J.S(pushed, "reason")) + "\n" + J.S(pushed, "message");
            return false;
        }
        async void Go(bool pushing, ContentDialogButtonClickEventArgs e)
        {
            var deferral = e.GetDeferral();
            working = true;
            failure.Text = "";
            Update();
            try { e.Cancel = !await CommitNowAsync(pushing); }
            catch (EngineFailure error)
            {
                failure.Text = error.Code == "secret_like"
                    ? Loc.T("Lo elegido parece un secreto: confirma «Sí, incluir» o quítalo de la lista.")
                    : LibraryKit.Explain(error);
                e.Cancel = true;
            }
            finally
            {
                working = false;
                Update();
                deferral.Complete();
            }
        }
        all.Click += (_, _) => { picked = CodeProjects.AllButSecrets(files); Fill(); };
        none.Click += (_, _) => { picked.Clear(); Fill(); };
        secrets.Checked += (_, _) => { allowSecrets = true; Update(); };
        secrets.Unchecked += (_, _) => { allowSecrets = false; Update(); };
        message.TextChanged += (_, _) => Update();
        dialog.PrimaryButtonClick += (_, e) => Go(false, e);
        dialog.SecondaryButtonClick += (_, e) => Go(true, e);
        Update();
        dialog.Opened += async (_, _) =>
        {
            try
            {
                var reply = await state.Calls.ReadAsync("code_project_changes", new JsonObject { ["path"] = path });
                files = J.Arr(reply, "files").Select(J.Copy).ToList();
                // What is staged, if anything is; otherwise every change. Never what looks like a secret.
                picked = CodeProjects.DefaultPicks(files);
            }
            catch (EngineFailure error) { failure.Text = LibraryKit.Explain(error); }
            working = false;
            Fill();
        };
        await ShowAsync(dialog);
        await CodeProjectsList.EnsureLoadedAsync(state, force: true);
    }

    /// <summary>
    /// «Nuevo grupo»: a name and the repos the person picks. Repos that seem to go with the picked ones are listed
    /// apart as suggestions, never picked by nüün (decided 17 dic).
    /// </summary>
    public static async Task NewGroupAsync(AppState state, MainWindow shell, IEnumerable<string> initial)
    {
        var picked = new HashSet<string>(initial);
        var repos = CodeProjects.Sorted(CodeProjectsList.Repos, "pending");
        var groups = CodeProjectsList.GroupList;
        var name = new TextBox { PlaceholderText = Loc.T("Nombre del grupo") };
        AutomationProperties.SetName(name, Loc.T("Nombre del grupo"));
        var lists = new Border();
        var scroll = new ScrollViewer { Content = lists, MinHeight = 160, MaxHeight = 320 };
        var content = UI.Column(Space.S12, name, scroll,
            UI.Text(Loc.T("Un repo que ya está en otro grupo se mueve a este."), TextRole.Muted, 12));
        content.Width = 460;
        var dialog = Dialog(shell, Loc.T("Nuevo grupo"), content, Loc.T("Crear grupo"));

        UIElement Check(JsonNode? repo)
        {
            var key = J.S(repo, "key");
            var label = UI.Row(Space.S8, UI.Text(J.S(repo, "name")));
            if (groups.FirstOrDefault(g => J.S(g, "id") == J.S(repo, "group")) is { } group)
                label.Children.Add(UI.Text(J.S(group, "name"), TextRole.Muted, 12));
            var where = UI.Text(J.S(repo, "path"), TextRole.Muted, 12);
            where.TextTrimming = TextTrimming.CharacterEllipsis;
            where.MaxWidth = 220;
            label.Children.Add(where);
            var check = new CheckBox { Content = label, IsChecked = picked.Contains(key) };
            AutomationProperties.SetName(check, J.S(repo, "name"));
            check.Checked += (_, _) => { picked.Add(key); Draw(); };
            check.Unchecked += (_, _) => { picked.Remove(key); Draw(); };
            return check;
        }
        void Draw()
        {
            var suggested = CodeProjects.Suggestions(picked, repos).ToHashSet();
            var column = UI.Column(Space.S8);
            if (suggested.Count > 0)
            {
                column.Children.Add(SectionHeader.Build(Loc.T("Parecen ir juntos")));
                column.Children.Add(UI.Text(Loc.T("Misma carpeta o mismo dueño en el remoto que los que elegiste. No se agregan solos."), TextRole.Muted, 12));
                foreach (var repo in repos.Where(r => suggested.Contains(J.S(r, "key")))) column.Children.Add(Check(repo));
            }
            column.Children.Add(SectionHeader.Build(Loc.T("Repos")));
            foreach (var repo in repos.Where(r => !suggested.Contains(J.S(r, "key")))) column.Children.Add(Check(repo));
            lists.Child = column;
        }
        Draw();
        dialog.IsPrimaryButtonEnabled = false;
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = name.Text.Trim().Length > 0;
        var create = false;
        dialog.PrimaryButtonClick += (_, _) => create = true;
        await ShowAsync(dialog);
        if (!create || name.Text.Trim().Length == 0) return;
        await CodeProjectsList.GroupsAsync(state, "create", new JsonObject
        {
            ["name"] = name.Text.Trim(),
            ["repos"] = J.Array(picked.OrderBy(k => k, StringComparer.Ordinal)),
        });
    }

    public static async Task RenameGroupAsync(AppState state, MainWindow shell, JsonNode? group)
    {
        var name = new TextBox { Text = J.S(group, "name"), PlaceholderText = Loc.T("Nombre"), Width = 320 };
        AutomationProperties.SetName(name, Loc.T("Nombre"));
        var dialog = Dialog(shell, Loc.T("Renombrar grupo"), name, Loc.T("Renombrar"));
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = name.Text.Trim().Length > 0;
        var rename = false;
        dialog.PrimaryButtonClick += (_, _) => rename = true;
        await ShowAsync(dialog);
        if (!rename || name.Text.Trim().Length == 0) return;
        await CodeProjectsList.GroupsAsync(state, "rename", new JsonObject { ["id"] = J.S(group, "id"), ["name"] = name.Text.Trim() });
    }
}
