#nullable enable
using System.Diagnostics;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace F10Recorder;

internal sealed class BackgroundCounter
{
    readonly TaskCompletionSource<WindowCaptureChoice> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    volatile bool _closing;

    [DllImport("dwmapi.dll")]
    static extern int DwmFlush();

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(nint handle, nint after, int x, int y, int width, int height, uint flags);

    internal WindowCaptureChoice Start(string root)
    {
        var thread = new Thread(() =>
        {
            try
            {
                Show(root);
                _finished.SetResult();
            }
            catch (Exception error)
            {
                _ready.TrySetException(error);
                _finished.SetException(error);
            }
        })
        {
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return _ready.Task.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
    }

    void Show(string root)
    {
        using var form = new WindowMeasurement.CounterWindow(background: true);
        using var paints = new StreamWriter(new FileStream(Path.Combine(root, "paint.csv"), FileMode.CreateNew,
            FileAccess.Write, FileShare.Read));
        using var timer = new Forms.Timer { Interval = 8 };
        var lifetime = Stopwatch.StartNew();
        timer.Tick += (_, _) =>
        {
            if (_closing || lifetime.Elapsed.TotalSeconds > 29 || form.Number >= 4096)
            {
                form.Close();
                return;
            }
            if (form.Number == 0 && !SetWindowPos(form.Handle, 1, 0, 0, 0, 0, 0x13))
            {
                _ready.TrySetException(new IOException("Could not place fixture behind existing windows."));
                form.Close();
                return;
            }
            form.Number++;
            long before = Stopwatch.GetTimestamp();
            form.Refresh();
            Marshal.ThrowExceptionForHR(DwmFlush());
            paints.WriteLine($"{form.Number},{before},{Stopwatch.GetTimestamp()}");
            if (form.Number == 2)
            {
                _ready.TrySetResult(WindowCaptureTarget.Inspect(form.Handle));
            }
        };
        timer.Start();
        Forms.Application.Run(form);
    }

    internal void Close()
    {
        _closing = true;
        _finished.Task.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
    }
}
