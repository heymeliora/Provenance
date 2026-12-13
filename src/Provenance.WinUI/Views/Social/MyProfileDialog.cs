using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Provenance.Common.Game;
using Provenance.Common.Install;
using Provenance.Common.Hook;
using Provenance.Common.PolFormat;
using Provenance.Common.Social;
using Provenance.WinUI.Views.Dialogs;
using Provenance.WinUI.Services;
using Serilog;

namespace Provenance.WinUI.Views.Social;

internal static class MyProfileDialog
{
    private const string NoMail = "No Mail address";
    private static readonly TimeSpan PollLimit = HookLimits.MyProfile + TimeSpan.FromSeconds(4);
    private static readonly TimeSpan RenameLimit = HookLimits.MyProfileRename + TimeSpan.FromSeconds(4);

    internal static async Task ChangePictureAsync(XamlRoot root, int pid, Func<bool> sessionAlive,
                                                   Func<PolSocialSnapshot?> snapshot, Func<bool> gameRunning,
                                                   PolRegion region)
    {
        var current = snapshot();
        if (!sessionAlive() || current is null || current.ProfileServerBusy || current.GameWrites is { Edits: false } || gameRunning())
        {
            await MessageDialog.ShowNoticeAsync(root, "Profile picture", gameRunning()
                ? "Close FINAL FANTASY XI before changing your profile picture." : HookFailures.Busy);
            return;
        }

        try
        {
            var viewer = PolPaths.TryGetInstallFolder(region, GameProduct.Viewer);
            if (viewer is null)
            {
                await MessageDialog.ShowNoticeAsync(root, "Profile picture", "Provenance couldn't find the PlayOnline profile pictures in the PlayOnline Viewer folder.");
                return;
            }
            var catalog = await Task.Run(() => ProfilePictureCatalog.Load(viewer));
            if (catalog is null)
            {
                await MessageDialog.ShowNoticeAsync(root, "Profile picture", "Provenance couldn't find the PlayOnline profile pictures in the PlayOnline Viewer folder.");
                return;
            }
            var selected = await PickPictureAsync(root, viewer, catalog, current.MyProfilePictureId);
            if (selected is null || selected == current.MyProfilePictureId) return;
            if (!sessionAlive() || gameRunning())
            {
                await MessageDialog.ShowNoticeAsync(root, "Profile picture", gameRunning()
                    ? "Close FINAL FANTASY XI before changing your profile picture." : HookFailures.ProfileEditor.SessionEnded);
                return;
            }

            var token = HookFiles.NewToken();
            if (!SocialRequests.SetProfilePicture(pid, selected.Value, token))
            {
                await MessageDialog.ShowNoticeAsync(root, "Profile picture", HookFailures.RequestWriteFailed);
                return;
            }
            var until = DateTime.UtcNow + HookLimits.Picture;
            string? state = null;
            while (DateTime.UtcNow < until && sessionAlive())
            {
                var job = SocialSnapshotFiles.TryRead(pid)?.PictureJob;
                if (job?.Token == token)
                {
                    state = job.State;
                    if (state == "saved" || state == "cancelled" || state.StartsWith("failed", StringComparison.Ordinal)) break;
                }
                await Task.Delay(250);
            }
            if (state == "saved")
                await MessageDialog.ShowNoticeAsync(root, "Profile picture", "Your profile picture is saved to PlayOnline.");
            else
            {
                if (state is null) HookFiles.Discard(pid, HookContract.Requests.Pic);
                var text = state switch
                {
                    null when !sessionAlive() => HookFailures.ProfileEditor.SessionEnded,
                    null => HookFailures.Friends.PictureNoAnswer,
                    "cancelled" => HookFailures.ProfileEditor.Cancelled,
                    "failed:handle changing" => HookFailures.Friends.PictureHandleChanging,
                    "failed:busy" => HookFailures.Busy,
                    _ => HookFailures.Friends.PictureRejected(SocialRequests.FailReason(state)),
                };
                await MessageDialog.ShowNoticeAsync(root, "Profile picture", text);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't change the PlayOnline profile picture");
            await MessageDialog.ShowNoticeAsync(root, "Profile picture", "Provenance couldn't change your profile picture. Try again.");
        }
    }

    private static async Task<int?> PickPictureAsync(XamlRoot root, string viewerFolder, ProfilePictureCatalog.Catalog catalog, int currentId)
    {
        var categories = new ComboBox { Header = "Category", ItemsSource = catalog.Categories, DisplayMemberPath = nameof(ProfilePictureCatalog.Category.Name), HorizontalAlignment = HorizontalAlignment.Stretch };
        var pictures = new ListView { SelectionMode = ListViewSelectionMode.Single, MinHeight = 160, MaxHeight = 360 };
        pictures.ItemsPanel = (ItemsPanelTemplate)XamlReader.Load("""
            <ItemsPanelTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <ItemsWrapGrid Orientation="Horizontal" MaximumRowsOrColumns="4" />
            </ItemsPanelTemplate>
            """);
        pictures.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                          xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <StackPanel Width="100" Spacing="4" Padding="6">
                    <Image Source="{Binding Image}" Width="64" Height="64" Stretch="Uniform" HorizontalAlignment="Center" />
                    <TextBlock Text="{Binding Label}" TextWrapping="Wrap" TextAlignment="Center" MaxLines="3" />
                </StackPanel>
            </DataTemplate>
            """);
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "Choose a profile picture",
            Content = new StackPanel { Spacing = 8, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Stretch, Children = { categories, pictures } },
            PrimaryButtonText = "Use picture",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        pictures.DoubleTapped += (_, _) =>
        {
            if (pictures.SelectedItem is not null) dialog.Hide();
        };
        async Task FillAsync()
        {
            if (categories.SelectedItem is not ProfilePictureCatalog.Category category) return;
            var choices = catalog.ProfilePictures.Where(pic => pic.CategoryKey == category.Key).ToArray();
            var rows = await Task.WhenAll(choices.Select(async picture => new PictureChoice(picture,
                string.Join(" — ", new[] { picture.Name, picture.Artist }.Where(s => s.Length > 0)),
                await ProfilePictureLoader.LoadAsync(viewerFolder, picture.Id))));
            if (categories.SelectedItem is not ProfilePictureCatalog.Category latest || latest.Key != category.Key) return;
            pictures.ItemsSource = rows;
            pictures.SelectedItem = rows.FirstOrDefault(row => row.Picture.Id == currentId);
            dialog.IsPrimaryButtonEnabled = pictures.SelectedItem is not null;
        }
        categories.SelectionChanged += async (_, _) => await FillAsync();
        pictures.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = pictures.SelectedItem is not null;
        var current = catalog.ProfilePictures.FirstOrDefault(pic => pic.Id == currentId);
        categories.SelectedItem = current is null ? catalog.Categories.FirstOrDefault()
            : catalog.Categories.FirstOrDefault(category => category.Key == current.CategoryKey);
        await FillAsync();
        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary && pictures.SelectedItem is null) return null;
        return (pictures.SelectedItem as PictureChoice)?.Picture.Id;
    }

    private sealed record PictureChoice(ProfilePictureCatalog.ProfilePicture Picture, string Label, ImageSource? Image);

    internal static async Task ShowAsync(XamlRoot root, int pid, Func<bool> sessionAlive,
                                         Func<PolSocialSnapshot?> snapshot, Func<bool> gameRunning)
    {
        using var cancel = new CancellationTokenSource();
        var status = new TextBlock { Text = "Loading your PlayOnline profile…", TextWrapping = TextWrapping.Wrap };
        var form = new StackPanel { Spacing = 10, Padding = new Thickness(12) };
        var scroll = new ScrollViewer { Content = status, MaxHeight = 620, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "Edit your PlayOnline profile",
            Content = scroll,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        ProfileForm? editor = null;
        bool busy = false;
        dialog.Closed += (_, _) => cancel.Cancel();
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            var deferral = args.GetDeferral();
            try
            {
                if (editor is null || busy) return;
                var problem = editor.Validate();
                if (problem is not null) { status.Text = problem; return; }
                if (editor.HandleChanged && !editor.ConfirmRename.IsChecked.GetValueOrDefault())
                { status.Text = "Confirm the handle rename before saving."; return; }
                if (!sessionAlive() || gameRunning())
                { status.Text = gameRunning() ? "Close FINAL FANTASY XI before editing your profile." : HookFailures.ProfileEditor.SessionEnded; return; }
                var latest = snapshot();
                if (latest?.ProfileServerBusy == true || latest?.GameWrites is { Edits: false })
                { status.Text = HookFailures.Busy; return; }

                busy = true;
                dialog.IsPrimaryButtonEnabled = false;
                editor.SetEnabled(false);
                var fields = editor.ChangedFields();
                var level = editor.Level == editor.SavedLevel ? PrivacyLevel.Keep : editor.Level;
                var noMail = fields.Any(f => f.Key == "z_mail" && f.Value == NoMail) ? NoMail : "";
                if (fields.Count > 0 || level != PrivacyLevel.Keep)
                {
                    status.Text = "Saving your profile…";
                    var token = HookFiles.NewToken();
                    if (!SocialRequests.SaveMyProfile(pid, token, level, fields, noMail))
                    { status.Text = HookFailures.RequestWriteFailed; return; }
                    var state = await WaitForJob(pid, token, "saved", sessionAlive, cancel.Token, PollLimit);
                    if (state != "saved")
                    { status.Text = FailText(state, saving: true); return; }
                    editor.AcceptSaved(fields);
                }

                if (editor.HandleChanged)
                {
                    if (gameRunning())
                    {
                        status.Text = "Your profile is saved. The handle wasn't renamed because FINAL FANTASY XI started.";
                        return;
                    }
                    status.Text = "Renaming your handle…";
                    var token = HookFiles.NewToken();
                    if (!SocialRequests.RenameHandle(pid, token, editor.Handle.Text.Trim(), editor.Profile.Key))
                    { status.Text = HookFailures.RequestWriteFailed; return; }
                    var state = await WaitForJob(pid, token, "saved", sessionAlive, cancel.Token, RenameLimit);
                    if (state != "saved") { status.Text = FailText(state, saving: false); return; }
                    editor.AcceptHandle();
                }

                status.Text = "Your profile is saved.";
                dialog.Hide();
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Log.Warning(ex, "Couldn't save the PlayOnline profile");
                status.Text = "Provenance couldn't save your profile. Try again.";
            }
            finally
            {
                busy = false;
                if (editor is not null) editor.SetEnabled(true);
                dialog.IsPrimaryButtonEnabled = editor is not null && sessionAlive();
                deferral.Complete();
            }
        };

        var show = dialog.ShowAsync().AsTask();
        try
        {
            if (!sessionAlive()) throw new InvalidOperationException(HookFailures.ProfileEditor.SessionEnded);
            if (gameRunning()) throw new InvalidOperationException("Close FINAL FANTASY XI before editing your profile.");
            if (snapshot()?.ProfileServerBusy == true) throw new InvalidOperationException(HookFailures.Busy);
            var loadToken = HookFiles.NewToken();
            if (!SocialRequests.RequestMyProfile(pid, loadToken)) throw new InvalidOperationException(HookFailures.RequestWriteFailed);
            var loaded = await WaitForJob(pid, loadToken, "ready", sessionAlive, cancel.Token, PollLimit);
            if (loaded != "ready") throw new InvalidOperationException(FailText(loaded, saving: false, loading: true));
            var profile = MyProfile.TryRead(pid);
            if (profile is null || profile.Token != loadToken) throw new InvalidDataException("Provenance couldn't read the profile PlayOnline sent.");
            editor = new ProfileForm(profile, form);
            status.Text = "Changes save to PlayOnline.";
            scroll.Content = form;
            dialog.IsPrimaryButtonEnabled = true;
            await show;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't load the PlayOnline profile");
            status.Text = ex.Message;
            scroll.Content = status;
            if (!cancel.IsCancellationRequested)
            {
                dialog.IsPrimaryButtonEnabled = false;
                await show;
            }
        }
    }

    private static async Task<string> WaitForJob(int pid, string token, string complete, Func<bool> sessionAlive,
                                                  CancellationToken cancel, TimeSpan limit)
    {
        var until = DateTime.UtcNow + limit;
        while (DateTime.UtcNow < until)
        {
            cancel.ThrowIfCancellationRequested();
            if (!sessionAlive()) return "failed:session ended";
            var job = SocialSnapshotFiles.TryRead(pid)?.MeJob;
            if (job?.Token == token)
            {
                if (job.State == complete) return complete;
                if (job.State == "cancelled" || job.State.StartsWith("failed", StringComparison.Ordinal)) return job.State;
            }
            await Task.Delay(250, cancel);
        }
        HookFiles.Discard(pid, complete == "ready" ? HookContract.Requests.MyProfile
            : limit == RenameLimit ? HookContract.Requests.Rename : HookContract.Requests.SaveProfile);
        return "timeout";
    }

    private static string FailText(string state, bool saving, bool loading = false) => state switch
    {
        "failed:session ended" => HookFailures.ProfileEditor.SessionEnded,
        "timeout" => loading ? HookFailures.ProfileEditor.LoadNoAnswer : HookFailures.ProfileEditor.SaveUnconfirmed,
        "cancelled" => HookFailures.ProfileEditor.Cancelled,
        "failed:handle changing" => loading ? HookFailures.ProfileEditor.LoadHandleChanging : HookFailures.ProfileEditor.SaveHandleChanging,
        "failed:no schema" => HookFailures.ProfileEditor.NoSchema,
        "failed:no profile" => HookFailures.ProfileEditor.NoProfile,
        "failed:not loaded" => HookFailures.ProfileEditor.NotLoaded,
        "failed:nothing to save" => HookFailures.ProfileEditor.NothingToSave,
        "failed:bad mail" => HookFailures.ProfileEditor.BadMail,
        "failed:mail too long" => HookFailures.ProfileEditor.MailTooLong,
        "failed:bad name" => HookFailures.ProfileEditor.BadName,
        "failed:word" => HookFailures.ProfileEditor.BadWord,
        "failed:-261" or "failed:-5429" => HookFailures.ProfileEditor.NameRejected,
        "failed:reloaded" => HookFailures.ProfileEditor.NameNotKept,
        "failed:busy" => HookFailures.Busy,
        "failed:unconfirmed" => HookFailures.Handles.Unconfirmed,
        "failed:mismatch" => HookFailures.ProfileEditor.MismatchHandle,
        "failed:write" => HookFailures.ProfileEditor.WriteFailed,
        "failed:timeout" => HookFailures.ProfileEditor.SaveUnconfirmed,
        _ when state.StartsWith("failed", StringComparison.Ordinal) => saving
            ? HookFailures.ProfileEditor.SaveFailed($" ({SocialRequests.FailReason(state)}).")
            : HookFailures.ProfileEditor.LoadFailed($" ({SocialRequests.FailReason(state)})."),
        _ => HookFailures.ProfileEditor.LoadNoAnswer,
    };

    private sealed record Option(long Code, string Text)
    {
        public override string ToString() => Text;
    }

    private sealed class ProfileForm
    {
        private MyProfile _profile;
        private readonly Dictionary<string, long> _saved = new(StringComparer.Ordinal);
        private readonly ComboBox _privacy;
        private readonly Dictionary<string, ComboBox> _fields = new(StringComparer.Ordinal);
        private readonly ProfileCascade _location, _interest0, _interest1, _interest2;
        private readonly TextBox _age, _mail;
        private readonly CheckBox _approximate;
        private string _savedMail = "";

        internal TextBox Handle { get; }
        internal MyProfile Profile => _profile;
        internal CheckBox ConfirmRename { get; }
        internal PrivacyLevel Level => _privacy.SelectedItem is Option o ? (PrivacyLevel)o.Code : SavedLevel;
        internal PrivacyLevel SavedLevel { get; private set; }
        internal bool HandleChanged => !string.Equals(Handle.Text.Trim(), _profile.Handle.Trim(), StringComparison.Ordinal);

        internal ProfileForm(MyProfile profile, StackPanel form)
        {
            _form = form;
            _profile = profile;
            foreach (var (name, field) in profile.Fields) if (name != "z_mail") _saved[name] = field.Value;
            long V(string name) => _saved.GetValueOrDefault(name);
            _privacy = new ComboBox { Header = "Who can see your profile", MinWidth = 280, ItemsSource = new[]
            {
                new Option((long)PrivacyLevel.Everyone, "Everyone on PlayOnline"),
                new Option((long)PrivacyLevel.FriendsOnly, "Friends only"),
                new Option((long)PrivacyLevel.Private, "Nobody (private)"),
            } };
            SavedLevel = profile.Level is >= PrivacyLevel.Private and <= PrivacyLevel.Everyone ? profile.Level : PrivacyLevel.Keep;
            _privacy.SelectedItem = ((Option[])_privacy.ItemsSource).FirstOrDefault(o => o.Code == (long)SavedLevel);

            Handle = new TextBox { Header = "Handle name", MaxLength = PolLimits.HandleName, Text = profile.Handle.Trim() };
            AutomationProperties.SetName(Handle, "PlayOnline handle name");
            ConfirmRename = new CheckBox { Content = "I understand friends will see this handle the next time their friend list loads.", Visibility = Visibility.Collapsed };
            Handle.TextChanged += (_, _) =>
            {
                ConfirmRename.IsChecked = false;
                ConfirmRename.Visibility = HandleChanged ? Visibility.Visible : Visibility.Collapsed;
            };

            _age = new TextBox { Header = "Age", MaxLength = 3, Text = V("z_age") > 0 ? V("z_age").ToString(CultureInfo.InvariantCulture) : "" };
            _approximate = new CheckBox { Content = "Show an approximate age", IsChecked = V("z_age_f") != 0 };
            _savedMail = profile.Fields.TryGetValue("z_mail", out var mail) && mail.Text != NoMail ? mail.Text.Trim() : "";
            _mail = new TextBox { Header = "Mail address", MaxLength = PolLimits.Mail, Text = _savedMail };
            _location = new ProfileCascade("Location", Table("z_area"), 3, V("z_area"));
            _interest0 = new ProfileCascade("Interest 1", Table("z_fav0"), 2, V("z_fav0"));
            _interest1 = new ProfileCascade("Interest 2", Table("z_fav0"), 2, V("z_fav1"));
            _interest2 = new ProfileCascade("Interest 3", Table("z_fav0"), 2, V("z_fav2"));

            form.Children.Add(_privacy);
            form.Children.Add(new TextBlock { Text = "Show your profile to everyone, friends only, or keep it private.", TextWrapping = TextWrapping.Wrap });
            form.Children.Add(Handle);
            if (profile.Hid.Length > 0) form.Children.Add(new TextBlock { Text = "H-ID " + profile.Hid });
            form.Children.Add(ConfirmRename);
            AddChoice("Sex", "z_sex", Table("z_sex"), V("z_sex"));
            AddChoice("Job", "z_job", Table("z_job"), V("z_job"));
            form.Children.Add(_age);
            form.Children.Add(_approximate);
            form.Children.Add(_mail);
            form.Children.Add(new TextBlock { Text = "Leave the mail address empty to hide it.", TextWrapping = TextWrapping.Wrap });
            form.Children.Add(_location.View);
            AddChoice("First language", "z_lang0", Table("z_lang0"), V("z_lang0"));
            AddChoice("Second language", "z_lang1", Table("z_lang0"), V("z_lang1"));
            AddChoice("Third language", "z_lang2", Table("z_lang0"), V("z_lang2"));
            form.Children.Add(_interest0.View);
            form.Children.Add(_interest1.View);
            form.Children.Add(_interest2.View);
        }

        private IReadOnlyList<MyProfileChoice> Table(string name) => _profile.Tables.TryGetValue(name, out var rows) ? rows : [];

        private void AddChoice(string title, string name, IReadOnlyList<MyProfileChoice> rows, long current)
        {
            var options = new List<Option> { new(0, "Not set") };
            options.AddRange(rows.Select(row => new Option(row.Code, row.Parts.LastOrDefault()?.Trim() ?? "")));
            if (current != 0 && options.All(option => option.Code != current)) options.Add(new Option(current, "Not set"));
            var picker = new ComboBox { Header = title, ItemsSource = options, MinWidth = 280,
                SelectedItem = options.FirstOrDefault(option => option.Code == current) };
            _fields[name] = picker;
            _form.Children.Add(picker);
        }

        private StackPanel _form = null!;

        internal void BindForm(StackPanel form) => _form = form;

        internal string? Validate()
        {
            var name = Handle.Text.Trim();
            if (name.Length == 0) return "Enter a handle name.";
            if (name.Length > PolLimits.HandleName) return $"A handle name can be {PolLimits.HandleName} characters at most.";
            if (name.Any(c => c < 0x20 || c > 0x7e)) return "A handle name can only use English letters, numbers and symbols.";
            var age = _age.Text.Trim();
            if (age.Length > 0 && !(age.All(char.IsAsciiDigit) && age.Length <= 3 && int.TryParse(age, out var n) && n >= 1))
                return "Age is a number from 1 to 999.";
            if (_mail.Text.Trim().Length > PolLimits.Mail) return HookFailures.ProfileEditor.MailTooLong;
            if (_mail.Text.Trim() != _savedMail && _mail.Text.Contains("***", StringComparison.Ordinal)) return "Type your whole mail address to change it.";
            var languages = new[] { Code("z_lang0"), Code("z_lang1"), Code("z_lang2") }.Where(v => v != 0).ToArray();
            if (languages.Length != languages.Distinct().Count()) return "Choose each language once.";
            if (_location.Invalid) return _location.ErrorText;
            if (_interest0.Invalid) return "Choose an item for interest 1.";
            if (_interest1.Invalid) return "Choose an item for interest 2.";
            if (_interest2.Invalid) return "Choose an item for interest 3.";
            return null;
        }

        internal List<KeyValuePair<string, string>> ChangedFields()
        {
            var values = new Dictionary<string, long>
            {
                ["z_age"] = int.TryParse(_age.Text.Trim(), out var age) ? age : 0,
                ["z_age_f"] = _approximate.IsChecked == true ? 1 : 0,
                ["z_sex"] = Code("z_sex"), ["z_job"] = Code("z_job"), ["z_area"] = _location.Code ?? 0,
                ["z_lang0"] = Code("z_lang0"), ["z_lang1"] = Code("z_lang1"), ["z_lang2"] = Code("z_lang2"),
                ["z_fav0"] = _interest0.Code ?? 0, ["z_fav1"] = _interest1.Code ?? 0, ["z_fav2"] = _interest2.Code ?? 0,
            };
            var result = values.Where(pair => _saved.GetValueOrDefault(pair.Key) != pair.Value)
                .Select(pair => new KeyValuePair<string, string>(pair.Key, pair.Value.ToString(CultureInfo.InvariantCulture))).ToList();
            var mail = _mail.Text.Trim();
            if (mail != _savedMail) result.Add(new("z_mail", mail.Length == 0 ? NoMail : mail));
            return result;
        }

        private long Code(string name) => _fields.TryGetValue(name, out var picker) && picker.SelectedItem is Option option ? option.Code : 0;

        internal void AcceptSaved(IEnumerable<KeyValuePair<string, string>> fields)
        {
            foreach (var (name, value) in fields)
                if (name == "z_mail") _savedMail = _mail.Text.Trim();
                else if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)) _saved[name] = parsed;
            SavedLevel = Level;
        }

        internal void AcceptHandle() => _profile = _profile with { Handle = Handle.Text.Trim() };

        internal void SetEnabled(bool enabled)
        {
            foreach (var picker in _fields.Values) picker.IsEnabled = enabled;
            foreach (var control in new Control[] { _privacy, Handle, _age, _approximate, _mail }) control.IsEnabled = enabled;
            _location.SetEnabled(enabled);
            _interest0.SetEnabled(enabled); _interest1.SetEnabled(enabled); _interest2.SetEnabled(enabled);
        }
    }

    private sealed class ProfileCascade
    {
        private readonly IReadOnlyList<MyProfileChoice> _rows;
        private readonly int _levels;
        private readonly string _notSet = "Not set";
        private readonly ComboBox _top = new() { MinWidth = 170 };
        private readonly ComboBox _mid = new() { MinWidth = 170 };
        private readonly ComboBox _leaf = new() { MinWidth = 170, DisplayMemberPath = nameof(Option.Text) };
        private readonly long _initial;
        private bool _touched, _setting;

        internal StackPanel View { get; }
        internal bool Invalid => IsSet && ((_levels >= 3 && _mid.SelectedItem is null) || _leaf.SelectedItem is null);
        internal string ErrorText => _levels >= 3 && _mid.SelectedItem is null ? "Choose the country and area of your location." : "Choose the area of your location.";
        internal long? Code => !_touched ? _initial : !IsSet ? 0 : _leaf.SelectedItem is Option option ? option.Code : null;
        private bool IsSet => _top.SelectedItem is string top && top != _notSet;

        internal ProfileCascade(string title, IReadOnlyList<MyProfileChoice> rows, int levels, long code)
        {
            _rows = rows; _levels = levels; _initial = code;
            var topNames = rows.Select(r => Part(r, 0)).Where(s => s.Length > 0).Distinct().ToList();
            _top.ItemsSource = new[] { _notSet }.Concat(topNames).ToArray();
            var initial = code == 0 ? null : rows.FirstOrDefault(r => r.Code == code);
            _top.SelectedItem = initial is null ? _notSet : Part(initial, 0);
            FillChildren(initial);
            _top.SelectionChanged += (_, _) => { if (!_setting) { _touched = true; FillChildren(null); } };
            _mid.SelectionChanged += (_, _) => { if (!_setting) { _touched = true; FillLeaves(); } };
            _leaf.SelectionChanged += (_, _) => { if (!_setting) _touched = true; };
            View = new StackPanel { Spacing = 6 };
            View.Children.Add(new TextBlock { Text = title });
            View.Children.Add(_top);
            if (levels >= 3) View.Children.Add(_mid);
            View.Children.Add(_leaf);
        }

        private void FillChildren(MyProfileChoice? initial)
        {
            _setting = true;
            try
            {
                _mid.ItemsSource = _rows.Where(r => Part(r, 0) == _top.SelectedItem as string).Select(r => Part(r, 1)).Where(s => s.Length > 0).Distinct().ToArray();
                _mid.SelectedItem = initial is null ? null : Part(initial, 1);
                FillLeaves(initial);
            }
            finally { _setting = false; }
        }

        private void FillLeaves(MyProfileChoice? initial = null)
        {
            IEnumerable<MyProfileChoice> rows = _rows.Where(r => Part(r, 0) == _top.SelectedItem as string);
            int part = 1;
            if (_levels >= 3) { rows = rows.Where(r => Part(r, 1) == _mid.SelectedItem as string); part = 2; }
            var options = rows.Select(r => new Option(r.Code, Part(r, part))).ToList();
            if (_initial != 0 && initial is not null && options.All(o => o.Code != _initial)) options.Add(new Option(_initial, "Not set"));
            _leaf.ItemsSource = options;
            _leaf.SelectedItem = initial is null ? null : options.FirstOrDefault(o => o.Code == initial.Code);
        }

        internal void SetEnabled(bool enabled) { _top.IsEnabled = _mid.IsEnabled = _leaf.IsEnabled = enabled; }
        private static string Part(MyProfileChoice row, int i) => i < row.Parts.Count ? row.Parts[i].Trim() : "";
    }
}
