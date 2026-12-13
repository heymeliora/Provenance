using System.Collections.Concurrent;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Provenance.Common.PolFormat;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Provenance.WinUI.Services;

internal static class ProfilePictureLoader
{
    private static readonly ConcurrentDictionary<string, Task<ImageSource?>> Cache = new(StringComparer.OrdinalIgnoreCase);

    internal static Task<ImageSource?> LoadAsync(string viewerFolder, int pictureId)
    {
        var generation = ProfilePictureExtras.Generation;
        var key = $"{viewerFolder}|{generation}|{pictureId}";
        var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        return Cache.GetOrAdd(key, _ => LoadCoreAsync(viewerFolder, pictureId, dispatcher));
    }

    private static async Task<ImageSource?> LoadCoreAsync(string viewerFolder, int pictureId,
        Microsoft.UI.Dispatching.DispatcherQueue dispatcher)
    {
        if (pictureId < 0) return null;
        var path = ProfilePictureSheets.SheetPath(viewerFolder, ProfilePictureExtras.Folder, ProfilePictureSheets.SheetOf(pictureId));
        if (path is null) return null;
        try
        {
            var bytes = await Task.Run(() => ProfilePictureSheets.Decode(File.ReadAllBytes(path)));
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var cell = ProfilePictureSheets.Cell(pictureId);
            var transform = new BitmapTransform
            {
                Bounds = new BitmapBounds
                {
                    X = (uint)cell.X,
                    Y = (uint)cell.Y,
                    Width = (uint)cell.Width,
                    Height = (uint)cell.Height,
                },
            };
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            var pixels = data.DetachPixelData();
            var completion = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!dispatcher.TryEnqueue(async () =>
            {
                try
                {
                    using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8,
                        cell.Width, cell.Height, BitmapAlphaMode.Premultiplied);
                    var source = new SoftwareBitmapSource();
                    await source.SetBitmapAsync(bitmap);
                    completion.TrySetResult(source);
                }
                catch (Exception ex) { completion.TrySetException(ex); }
            })) return null;
            return await completion.Task;
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "Couldn't load PlayOnline profile picture {PictureId}", pictureId);
            return null;
        }
    }
}
