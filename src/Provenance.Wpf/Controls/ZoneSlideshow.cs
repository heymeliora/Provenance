using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Serilog;

namespace Provenance.Wpf.Controls;

public sealed class ZoneSlideshow : Grid
{
    internal static readonly TimeSpan Hold = TimeSpan.FromSeconds(8);
    private readonly DispatcherTimer _timer = new() { Interval = Hold };
    private readonly ZoneOrder _order;
    private readonly Image _picture = Picture();

    public ZoneSlideshow() : this(Path.Combine(AppContext.BaseDirectory, "zones")) { }

    internal ZoneSlideshow(string folder)
    {
        _order = new ZoneOrder(ZoneOrder.Find(folder), Random.Shared);
        ClipToBounds = true;
        Children.Add(_picture);
        _timer.Tick += (_, _) => Next();
        IsVisibleChanged += (_, _) => { if (IsVisible) Start(); else _timer.Stop(); };
        Unloaded += (_, _) => _timer.Stop();
    }

    internal int Pictures => _order.Count;
    internal Image Showing => _picture;

    private void Start()
    {
        if (_order.Count == 0) return;
        if (_picture.Source is null) _picture.Source = Load(_order.Next());
        _timer.Start();
    }

    internal void Next()
    {
        _picture.Source = Load(_order.Next());
    }

    private static BitmapImage? Load(string? path)
    {
        if (path is null) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(path);
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e)
        {
            Log.Debug(e, "Could not load the zone picture {Path}", path);
            return null;
        }
    }

    private static Image Picture() => new() { Stretch = Stretch.UniformToFill };
}

internal sealed class ZoneOrder(IReadOnlyList<string> files, Random random)
{
    private readonly List<string> _round = [];
    private string? _last;

    public int Count => files.Count;

    public static IReadOnlyList<string> Find(string folder)
    {
        try { return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.jpg") : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    public string? Next()
    {
        if (files.Count == 0) return null;
        if (_round.Count == 0)
        {
            _round.AddRange(files.OrderBy(_ => random.Next()));
            if (_round.Count > 1 && _round[^1] == _last) (_round[0], _round[^1]) = (_round[^1], _round[0]);
        }
        _last = _round[^1];
        _round.RemoveAt(_round.Count - 1);
        return _last;
    }
}
