using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Mozg.Platform;

namespace Mozg.Core;

public sealed class CameraCaptureService
{
    private readonly string _runtimePath = Path.Combine(AppContext.BaseDirectory, "CameraRuntime", "MozgCamera.dll");
    private IntPtr _library;
    private GetCameraCountDelegate? _getCount;
    private GetCameraNameDelegate? _getName;
    private CaptureCameraDelegate? _capture;
    private readonly object _loadLock = new();

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate int GetCameraCountDelegate(StringBuilder error, int errorChars);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate int GetCameraNameDelegate(int index, StringBuilder output, int outputChars, StringBuilder error, int errorChars);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate int CaptureCameraDelegate(int index, [MarshalAs(UnmanagedType.LPWStr)] string outputPath, StringBuilder error, int errorChars);

    public IReadOnlyList<string> GetCameraNames()
    {
        EnsureLoaded();
        var error = new StringBuilder(512);
        var count = _getCount!(error, error.Capacity);
        if (count < 0) throw new InvalidOperationException(error.ToString());

        var names = new List<string>(count);
        for (var index = 0; index < count; index++)
        {
            var name = new StringBuilder(512);
            error.Clear();
            if (_getName!(index, name, name.Capacity, error, error.Capacity) != 0)
                throw new InvalidOperationException(error.ToString());
            names.Add(name.ToString());
        }

        return names;
    }

    public async Task<string> CaptureFirstCameraAsync(CancellationToken cancellationToken = default)
    {
        return await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureLoaded();

            var error = new StringBuilder(512);
            var count = _getCount!(error, error.Capacity);
            if (count < 0) throw new InvalidOperationException(error.ToString());
            if (count == 0) throw new InvalidOperationException("Windows не обнаружила доступных камер.");

            var directory = AppPaths.EnsureDirectory("Camera");
            var path = Path.Combine(directory, $"camera-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
            error.Clear();
            var result = _capture!(0, path, error, error.Capacity);
            if (result != 0)
            {
                TryDelete(path);
                throw new InvalidOperationException(error.ToString());
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                TryDelete(path);
                throw;
            }

            if (!File.Exists(path) || new FileInfo(path).Length < 1024)
            {
                TryDelete(path);
                throw new IOException("Камера не создала корректный кадр.");
            }

            foreach (var oldFrame in Directory.EnumerateFiles(directory, "camera-*.png")
                         .Where(file => !string.Equals(file, path, StringComparison.OrdinalIgnoreCase)))
            {
                try { File.Delete(oldFrame); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            return path;
        }, cancellationToken).ConfigureAwait(false);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void EnsureLoaded()
    {
        if (_library != IntPtr.Zero) return;
        lock (_loadLock)
        {
            if (_library != IntPtr.Zero) return;
            if (!File.Exists(_runtimePath))
                throw new FileNotFoundException("В сборке Mozg не найден встроенный модуль камеры.", _runtimePath);

            _library = NativeLibrary.Load(_runtimePath);
            _getCount = Marshal.GetDelegateForFunctionPointer<GetCameraCountDelegate>(
                NativeLibrary.GetExport(_library, "MozgGetCameraCount"));
            _getName = Marshal.GetDelegateForFunctionPointer<GetCameraNameDelegate>(
                NativeLibrary.GetExport(_library, "MozgGetCameraName"));
            _capture = Marshal.GetDelegateForFunctionPointer<CaptureCameraDelegate>(
                NativeLibrary.GetExport(_library, "MozgCaptureCamera"));
        }
    }
}
