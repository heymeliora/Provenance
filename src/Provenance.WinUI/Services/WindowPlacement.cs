using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Provenance.Common.Settings;
using Windows.Graphics;

namespace Provenance.WinUI.Services;

internal static class WindowPlacement
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(400);

    internal static void RestoreAndTrack(Window window, SettingsService settings, string key, int minWidth = 360, int minHeight = 300)
    {
        var appWindow = window.AppWindow;
        var save = window.DispatcherQueue.CreateTimer();
        save.Interval = SaveDelay;
        save.Tick += (_, _) =>
        {
            save.Stop();
            Save();
        };
        appWindow.Changed += OnChanged;
        appWindow.Closing += OnClosing;

        void OnChanged(AppWindow sender, AppWindowChangedEventArgs args)
        {
            if (!args.DidPositionChange && !args.DidSizeChange) return;
            save.Stop();
            save.Start();
        }

        void OnClosing(AppWindow sender, AppWindowClosingEventArgs args) => Save();

        void Save()
        {
            if (appWindow.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Restored }) return;
            var place = new WindowPlace
            {
                Left = appWindow.Position.X,
                Top = appWindow.Position.Y,
                Width = appWindow.Size.Width,
                Height = appWindow.Size.Height,
            };
            if (IsValid(place)) settings.SaveChange(s => s.WindowPlaces[key] = place);
        }

        window.Closed += (_, _) =>
        {
            Save();
            save.Stop();
            appWindow.Changed -= OnChanged;
            appWindow.Closing -= OnClosing;
        };

        if (!settings.Current.WindowPlaces.TryGetValue(key, out var saved) || !IsValid(saved)) return;
        var rectangle = new RectInt32((int)Math.Round(saved.Left), (int)Math.Round(saved.Top),
            (int)Math.Round(saved.Width), (int)Math.Round(saved.Height));
        var area = DisplayArea.GetFromRect(rectangle, DisplayAreaFallback.Primary);
        if (area is null || !HasVisibleTitleBar(rectangle, area.WorkArea)) return;
        var work = area.WorkArea;
        rectangle.Width = Math.Min(Math.Max(rectangle.Width, minWidth), work.Width);
        rectangle.Height = Math.Min(Math.Max(rectangle.Height, minHeight), work.Height);
        appWindow.MoveAndResize(rectangle, area);
    }

    internal static void Cascade(Window window, int offset)
    {
        if (offset <= 0) return;
        var appWindow = window.AppWindow;
        var position = appWindow.Position;
        var size = appWindow.Size;
        if (size.Width <= 0 || size.Height <= 0) return;
        var rectangle = new RectInt32(position.X, position.Y, size.Width, size.Height);
        var area = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
        if (area is null) return;

        var work = area.WorkArea;
        var shift = Math.Min(offset, 12) * 28;
        var maxLeft = Math.Max(work.X, work.X + work.Width - size.Width);
        var maxTop = Math.Max(work.Y, work.Y + work.Height - size.Height);
        var left = Math.Clamp(position.X + shift, work.X, maxLeft);
        var top = Math.Clamp(position.Y + shift, work.Y, maxTop);
        appWindow.MoveAndResize(new RectInt32(left, top, size.Width, size.Height), area);
    }

    private static bool IsValid(WindowPlace place) =>
        double.IsFinite(place.Left) && double.IsFinite(place.Top)
        && double.IsFinite(place.Width) && double.IsFinite(place.Height)
        && place.Width > 0 && place.Height > 0
        && place.Left >= int.MinValue && place.Left <= int.MaxValue
        && place.Top >= int.MinValue && place.Top <= int.MaxValue
        && place.Width <= int.MaxValue && place.Height <= int.MaxValue;

    private static bool HasVisibleTitleBar(RectInt32 window, RectInt32 workArea)
    {
        var left = Math.Max(window.X, workArea.X);
        var top = Math.Max(window.Y, workArea.Y);
        var right = Math.Min(window.X + window.Width, workArea.X + workArea.Width);
        var bottom = Math.Min(window.Y + Math.Min(window.Height, 40), workArea.Y + workArea.Height);
        return right - left >= 100 && bottom - top >= 30;
    }
}
