using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Hook;
using Provenance.Common.Social;
using Serilog;

namespace Provenance.WinUI.Views.Dialogs;

internal static class HandlesDialog
{
    internal static async Task ShowAsync(XamlRoot root, int pid, Func<bool> loggedIn)
    {
        var handle = new ComboBox { Header = "Handle" };
        var character = new ComboBox { Header = "Character or Content ID" };
        var linked = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var link = new Button { Content = "Link to selected handle" };
        var activate = new Button { Content = "Make active" };
        var name = new TextBox { Header = "New handle name", MaxLength = PolLimits.HandleName };
        var create = new Button { Content = "Create handle" };
        var delete = new Button { Content = "Delete selected handle" };
        var up = new Button { Content = "Move character up" };
        var down = new Button { Content = "Move character down" };
        var saveOrder = new Button { Content = "Save character order" };
        var discardOrder = new Button { Content = "Cancel order changes" };
        var confirm = new Button { Content = "Confirm" };
        var cancel = new Button { Content = "Cancel change" };
        var panel = new StackPanel { Spacing = 8 };
        foreach (var element in new UIElement[] { handle, linked, character, up, down, saveOrder, discardOrder, activate, link, delete, name, create, status, confirm, cancel })
            panel.Children.Add(element);

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "Handle List",
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            CloseButtonText = "Close",
        };
        var running = false;
        PolSocialSnapshot? snapshot = null;
        IReadOnlyList<HandleGroup> groups = [];
        HandleCharacter[] characters = [];
        Func<Task>? pending = null;
        List<string>? draft = null;
        string? draftFrom = null;

        HandleGroup? SelectedHandle() => handle.SelectedIndex >= 0 ? groups[handle.SelectedIndex] : null;
        HandleCharacter? SelectedCharacter() => character.SelectedIndex >= 0 ? characters[character.SelectedIndex] : null;

        string Signature(PolSocialSnapshot snap) => string.Join(",", HandleOrder.Listed(snap.ContentIds)
            .Select(c => $"{c.Key}:{c.Handle}:{c.Order}"));

        HandleCharacter[] OrderableCharacters(HandleCharacter? content) =>
            content is null ? [] : characters.Where(c => c.Named && c.Record.Handle >= 0
                && c.Record.Handle == content.Record.Handle).ToArray();

        void RefreshActions()
        {
            var selected = SelectedHandle();
            var content = SelectedCharacter();
            var ready = !running && pending is null && loggedIn();
            handle.IsEnabled = character.IsEnabled = ready;
            var changing = ready && draft is null;
            activate.IsEnabled = changing && selected is { Handle.Active: false };
            link.IsEnabled = changing && selected is { Full: false } && content is not null && content.Record.Handle != selected.Handle.Slot;
            name.IsEnabled = create.IsEnabled = changing && snapshot is not null && groups.Count < HandleList.MaxHandles;
            delete.IsEnabled = changing && selected is { Handle.Active: false };
            var orderable = OrderableCharacters(content);
            int position = Array.IndexOf(orderable, content);
            up.IsEnabled = ready && position > 0;
            down.IsEnabled = ready && position >= 0 && position < orderable.Length - 1;
            saveOrder.Visibility = discardOrder.Visibility = draft is null ? Visibility.Collapsed : Visibility.Visible;
            saveOrder.IsEnabled = discardOrder.IsEnabled = ready;
            dialog.CloseButtonText = running ? "" : "Close";
            confirm.Visibility = cancel.Visibility = pending is null ? Visibility.Collapsed : Visibility.Visible;
            linked.Text = selected is null ? "" : selected.Characters.Count == 0 ? HandleList.NoCharactersText
                : string.Join(", ", selected.Characters.Select(c => c.Label));
        }

        void Reload()
        {
            var slot = SelectedHandle()?.Handle.Slot;
            var characterKey = SelectedCharacter()?.Record.Key;
            handle.SelectedIndex = -1;
            character.SelectedIndex = -1;
            snapshot = loggedIn() ? SocialSnapshotFiles.TryRead(pid) : null;
            if (draft is not null && (snapshot is null || Signature(snapshot) != draftFrom))
            {
                draft = null;
                draftFrom = null;
                status.Text = HookFailures.Handles.ListChanged;
            }
            var (rows, unlinked) = HandleList.Build(snapshot ?? PolSocialSnapshot.Empty, draft);
            groups = rows;
            characters = groups.SelectMany(group => group.Characters).Concat(unlinked.Where(c => !c.Orphan)).ToArray();
            handle.ItemsSource = groups.Select(g => g.Handle.Active ? $"{g.Handle.Name} (active)" : g.Handle.Name).ToArray();
            character.ItemsSource = characters.Select(c => c.Label).ToArray();
            var index = groups.ToList().FindIndex(g => g.Handle.Slot == slot || slot is null && g.Handle.Active);
            handle.SelectedIndex = groups.Count > 0 ? Math.Max(0, index) : -1;
            var characterIndex = Array.FindIndex(characters, c => c.Record.Key == characterKey);
            character.SelectedIndex = characters.Length > 0 ? Math.Max(0, characterIndex) : -1;
            RefreshActions();
        }

        async Task Send(HandleChange change, Func<string, bool> write, string success)
        {
            running = true;
            RefreshActions();
            try
            {
                var token = HookFiles.NewToken();
                if (!loggedIn() || !write(token))
                {
                    status.Text = "Provenance couldn't pass the change to PlayOnline.";
                    return;
                }
                status.Text = "Updating handle list...";
                var started = DateTime.UtcNow;
                DateTime? taken = null;
                while (loggedIn())
                {
                    var state = SocialSnapshotFiles.TryRead(pid)?.HandleJob.StateFor(token);
                    if (state == "saved" || state?.StartsWith("failed", StringComparison.Ordinal) == true)
                    {
                        status.Text = state == "saved" ? success : HandleList.Failed(change, state);
                        return;
                    }
                    var now = DateTime.UtcNow;
                    if (state == "working") taken ??= now;
                    if (taken is null && now - started >= HookLimits.HandleUntaken)
                    {
                        if (HookFiles.Withdraw(pid, HookContract.Requests.Handle) == Withdrawal.Withdrawn) break;
                        taken = now;
                    }
                    if (taken is { } time && now - time >= HookLimits.HandleWorking) break;
                    await Task.Delay(250);
                }
                status.Text = loggedIn() ? HandleList.Failed(change, "timeout") : HandleList.NotLoggedInText;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not update the PlayOnline handle list");
                status.Text = "Provenance couldn't update the PlayOnline handle list.";
            }
            finally
            {
                running = false;
                Reload();
            }
        }

        void Ask(string question, Func<Task> action)
        {
            status.Text = question;
            pending = action;
            RefreshActions();
        }

        handle.SelectionChanged += (_, _) => RefreshActions();
        character.SelectionChanged += (_, _) => RefreshActions();
        activate.Click += (_, _) =>
        {
            if (SelectedHandle() is not { } target) return;
            Ask(HandleList.SwitchQuestion(target.Handle, snapshot?.Chat is { RoomJob.State: "in" or "entering" }),
                () => Send(HandleChange.Switch, token => SocialRequests.SwitchHandle(pid, token, target.Handle),
                    HandleList.Done(HandleChange.Switch, target.Handle.Name, "")));
        };
        link.Click += (_, _) =>
        {
            if (snapshot is null || SelectedHandle() is not { } target || SelectedCharacter() is not { } content) return;
            Ask(HandleList.LinkQuestion(content, target.Handle, snapshot.Handles),
                () => Send(HandleChange.Link, token => SocialRequests.LinkCharacter(pid, token, target.Handle, content.Record),
                    HandleList.Done(HandleChange.Link, target.Handle.Name, content.Label)));
        };
        create.Click += (_, _) =>
        {
            var typed = name.Text.Trim();
            if (HandleList.NameProblem(typed) is { } problem)
            {
                status.Text = problem;
                name.Focus(FocusState.Programmatic);
                return;
            }
            Ask(HandleList.CreateQuestion(typed),
                () => Send(HandleChange.Create, token => SocialRequests.CreateHandle(pid, token, typed),
                    HandleList.Done(HandleChange.Create, typed, "")));
        };
        delete.Click += (_, _) =>
        {
            if (SelectedHandle() is not { Handle.Active: false } target) return;
            Ask(HandleList.DeleteQuestion,
                () => Send(HandleChange.Delete, token => SocialRequests.DeleteHandle(pid, token, target.Handle),
                    HandleList.Done(HandleChange.Delete, target.Handle.Name, "")));
        };

        void Move(int offset)
        {
            if (snapshot is null || SelectedCharacter() is not { } current) return;
            var orderable = OrderableCharacters(current);
            var position = Array.IndexOf(orderable, current);
            var next = position + offset;
            if (position < 0 || next < 0 || next >= orderable.Length) return;
            var saved = HandleOrder.Listed(snapshot.ContentIds).Where(c => c.Type == ContentIdType.Ffxi).Select(c => c.Key).ToList();
            var keys = draft ?? new List<string>(saved);
            var from = keys.IndexOf(current.Record.Key);
            var to = keys.IndexOf(orderable[next].Record.Key);
            if (from < 0 || to < 0) return;
            (keys[from], keys[to]) = (keys[to], keys[from]);
            draftFrom ??= Signature(snapshot);
            draft = keys.SequenceEqual(saved) ? null : keys;
            if (draft is null) draftFrom = null;
            status.Text = draft is null ? "" : HandleList.OrderChangedText;
            Reload();
        }

        up.Click += (_, _) => Move(-1);
        down.Click += (_, _) => Move(1);
        saveOrder.Click += async (_, _) =>
        {
            if (draft is null) return;
            var current = SocialSnapshotFiles.TryRead(pid);
            var changes = current is not null && Signature(current) == draftFrom
                ? HandleOrder.Changes(current.ContentIds, draft) : [];
            draft = null;
            draftFrom = null;
            if (changes.Count > 0)
                await Send(HandleChange.Reorder, token => SocialRequests.ReorderContentIds(pid, token, changes),
                    HandleList.Done(HandleChange.Reorder, "", ""));
            else
            {
                status.Text = HookFailures.Handles.ListChanged;
                Reload();
            }
        };
        discardOrder.Click += (_, _) =>
        {
            draft = null;
            draftFrom = null;
            status.Text = "";
            Reload();
        };
        confirm.Click += async (_, _) =>
        {
            var action = pending;
            pending = null;
            if (action is not null) await action();
        };
        cancel.Click += (_, _) =>
        {
            pending = null;
            status.Text = "";
            RefreshActions();
        };
        dialog.Closing += (_, args) => args.Cancel = running;
        Reload();
        if (snapshot is null) status.Text = HandleList.LoggedOutText;
        await dialog.ShowAsync();
    }
}
