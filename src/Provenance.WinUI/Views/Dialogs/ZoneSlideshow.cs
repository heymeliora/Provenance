using System.IO;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Serilog;

namespace Provenance.WinUI.Views.Dialogs;

/// <summary>Cycles through the bundled game-zone pictures while installation is in progress.</summary>
internal sealed class ZoneSlideshow : Grid
{
    private static readonly TimeSpan Hold = TimeSpan.FromSeconds(8);
    private readonly IReadOnlyList<string> _pictures;
    private readonly DispatcherQueueTimer _timer;
    private readonly Image _image = new() { Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill };
    private int _index;

    internal ZoneSlideshow()
    {
        Children.Add(_image);
        _pictures = FindPictures(Path.Combine(AppContext.BaseDirectory, "zones"));
        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = Hold;
        _timer.Tick += (_, _) => ShowNext();
        Unloaded += (_, _) => _timer.Stop();
    }

    internal void StartCycling()
    {
        if (_pictures.Count == 0) return;
        ShowNext();
        _timer.Start();
    }

    internal void StopCycling() => _timer.Stop();

    private void ShowNext()
    {
        if (_pictures.Count == 0) return;
        var path = _pictures[_index++ % _pictures.Count];
        try
        {
            _image.Source = new BitmapImage(new Uri(Path.GetFullPath(path)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Debug(ex, "Could not load the zone picture {Path}", path);
        }
    }

    private static IReadOnlyList<string> FindPictures(string folder)
    {
        try { return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.jpg") : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Debug(ex, "Could not read the zone picture folder {Folder}", folder);
            return [];
        }
    }
}
