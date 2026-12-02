using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Provenance.Common.Hook;
using Provenance.Common.PolFormat;
using Provenance.Common.Social;
using Serilog;

namespace Provenance.WinUI.Views.Social;

internal static class AddFriendDialog
{
    internal static async Task ShowAsync(XamlRoot root, int pid, Func<bool> canSearch, PolRegion region)
    {
        var kind = new ComboBox
        {
            Header = "Search by",
            ItemsSource = new[] { "PlayOnline handle", "Handle ID", "FINAL FANTASY XI character" },
            SelectedIndex = 0,
        };
        var query = new TextBox { Header = "Search term", MaxLength = PolLimits.HidSearch };
        var search = new Button { Content = "Search" };
        var results = new ListView { DisplayMemberPath = "Label", MaxHeight = 250 };
        var send = new Button { Content = "Send friend request" };
        var confirm = new Button { Content = "Confirm send", Visibility = Visibility.Collapsed };
        var cancel = new Button { Content = "Cancel request", Visibility = Visibility.Collapsed };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var panel = new StackPanel { Spacing = 8 };
        foreach (var item in new UIElement[] { kind, query, search, results, send, status, confirm, cancel })
            panel.Children.Add(item);

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "Add friend",
            Content = panel,
            CloseButtonText = "Close",
        };
        bool busy = false;
        string? searchToken = null;
        HitRow? recipient = null;
        var sent = new HashSet<string>(StringComparer.Ordinal);
        using var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;

        void Refresh()
        {
            var ready = !busy && recipient is null && canSearch();
            query.IsEnabled = kind.IsEnabled = search.IsEnabled = results.IsEnabled = ready;
            send.IsEnabled = ready && results.SelectedItem is HitRow { Hit.IsMe: false, Hit.IsFriend: false } row
                && row.Hit.Key.Length > 0 && !sent.Contains(row.Hit.Key);
            confirm.Visibility = cancel.Visibility = recipient is null ? Visibility.Collapsed : Visibility.Visible;
        }

        async Task<PolSocialSnapshot?> WaitAsync(Func<PolSocialSnapshot, string?> stateOf, string success, TimeSpan limit)
        {
            var deadline = DateTime.UtcNow + limit;
            while (canSearch() && DateTime.UtcNow < deadline)
            {
                if (SocialSnapshotFiles.TryRead(pid) is { } snapshot && stateOf(snapshot) is { } state
                    && (state == success || state.StartsWith("failed", StringComparison.Ordinal)))
                    return snapshot;
                await Task.Delay(250, token);
            }
            return null;
        }

        async Task RunAsync(Func<Task> action)
        {
            busy = true;
            Refresh();
            try { await action(); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Log.Warning(ex, "PlayOnline friend request operation failed");
                status.Text = "Provenance couldn't finish the request.";
            }
            finally
            {
                busy = false;
                if (!token.IsCancellationRequested) Refresh();
            }
        }

        search.Click += async (_, _) =>
        {
            var mode = (FriendSearchKind)kind.SelectedIndex;
            var value = query.Text.Trim();
            if (!FriendSearch.Ok(mode, value))
            {
                status.Text = "Enter a valid handle, handle ID, or character name for the selected search type.";
                return;
            }

            await RunAsync(async () =>
            {
                results.ItemsSource = null;
                var request = HookFiles.NewToken();
                searchToken = request;
                if (!canSearch() || !SocialRequests.Search(pid, request, mode, value))
                {
                    status.Text = "Provenance couldn't pass the search to PlayOnline.";
                    return;
                }
                status.Text = "Searching PlayOnline...";
                var snapshot = await WaitAsync(s => s.SearchJob.StateFor(request), "done", HookLimits.Search);
                if (snapshot?.SearchJob.State != "done")
                {
                    status.Text = snapshot is null ? HookFailures.Friends.SearchNoAnswer
                        : HookFailures.Friends.SearchRejected(SocialRequests.FailReason(snapshot.SearchJob.State));
                    return;
                }
                if (snapshot.Search.TooMany)
                {
                    status.Text = "Too many results. Enter a more specific search term.";
                    return;
                }
                var rows = snapshot.Search.Hits.Select(hit => new HitRow(hit, mode == FriendSearchKind.Character && hit.Name.Length == 0
                    ? FriendSearch.InitCap(value) : hit.Name)).ToArray();
                results.ItemsSource = rows;
                status.Text = rows.Length == 0 ? "No results found." : $"Showing {rows.Length} of {Math.Max(rows.Length, snapshot.Search.Total)} results.";
            });
        };
        results.SelectionChanged += (_, _) => Refresh();
        send.Click += (_, _) =>
        {
            if (results.SelectedItem is not HitRow row) return;
            recipient = row;
            status.Text = $"Send a friend request to {row.Name}?";
            Refresh();
        };
        cancel.Click += (_, _) =>
        {
            recipient = null;
            status.Text = "";
            Refresh();
        };
        confirm.Click += async (_, _) =>
        {
            if (recipient is not { } target) return;
            recipient = null;
            await RunAsync(async () =>
            {
                var snapshot = SocialSnapshotFiles.TryRead(pid);
                if (!canSearch() || snapshot?.SearchJob.StateFor(searchToken) != "done"
                    || !snapshot.Search.Hits.Any(h => h.Index == target.Hit.Index && h.Key == target.Hit.Key && !h.IsMe && !h.IsFriend))
                {
                    status.Text = "The search results changed. Search again before sending a request.";
                    return;
                }

                var viewer = PolPaths.TryGetInstallFolder(region, Provenance.Common.Install.GameProduct.Viewer);
                var strings = viewer is null ? null : PolStringTable.Load(viewer);
                var subject = strings?.GetValueOrDefault(0x46c9) ?? "Let's be friends!";
                var body = strings?.GetValueOrDefault(0x46e6) ?? "Would you like to be friends?";
                var request = HookFiles.NewToken();
                if (!SocialRequests.SendFriendRequest(pid, request, target.Hit.Index, target.Hit.Key, subject, body))
                {
                    status.Text = HookFailures.RequestWriteFailed;
                    return;
                }
                status.Text = $"Sending a friend request to {target.Name}...";
                var answer = await WaitAsync(s => s.SendStateFor(request), "sent", HookLimits.FriendRequest);
                if (answer?.SendStateFor(request) == "sent")
                {
                    sent.Add(target.Hit.Key);
                    status.Text = $"Friend request sent to {target.Name}.";
                }
                else status.Text = "PlayOnline didn't confirm that the friend request was sent.";
            });
        };

        Refresh();
        try { await dialog.ShowAsync(); }
        finally { lifetime.Cancel(); }
    }

    public sealed record HitRow(PolSearchHit Hit, string Name)
    {
        public string Label => Hit.World.Length > 0 ? $"{Name} ({Hit.World})" : Name;
    }
}
