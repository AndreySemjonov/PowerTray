using System.Collections.Concurrent;
using System.Drawing;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PowerTray.Services;

// The icons of programs, by the name in the lists. Each file is opened once.
public sealed class AppIcons
{
    private readonly ConcurrentDictionary<string, ImageSource?> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ImageSource?> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private int _isLoading;

    public ImageSource? Find(string name) => _byName.GetValueOrDefault(name);

    public ImageSource? FindFile(string path) => _byPath.GetOrAdd(path, Read);

    // Reads the missing ones in the background: the first time these are hundreds of files.
    public async Task<bool> LoadAsync(IEnumerable<(string Name, int ProcessId)> apps)
    {
        (string Name, int ProcessId)[] missing = apps.Where(app => !_byName.ContainsKey(app.Name)).ToArray();
        if (missing.Length == 0 || Interlocked.Exchange(ref _isLoading, 1) == 1)
        {
            return false;
        }

        try
        {
            await Task.Run(() =>
            {
                foreach ((string name, int processId) in missing)
                {
                    // Windows does not tell the file of protected processes.
                    _byName[name] = ProcessReader.ReadImagePath(processId) is { } path ? _byPath.GetOrAdd(path, Read) : null;
                }
            });
            return true;
        }
        finally
        {
            _isLoading = 0;
        }
    }

    private static ImageSource? Read(string path)
    {
        try
        {
            using Icon? icon = Icon.ExtractAssociatedIcon(path);
            if (icon is null)
            {
                return null;
            }

            BitmapSource image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception) // Deleted or locked files have no icon; the row shows a plain one.
        {
            return null;
        }
    }
}
