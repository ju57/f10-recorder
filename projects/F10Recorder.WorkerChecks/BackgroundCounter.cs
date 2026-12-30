#nullable enable
using System.Diagnostics;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace F10Recorder;

internal sealed class BackgroundCounter
{
    Process? _process;
    Task? _paints;
    internal int? ProcessId => _process?.Id;
    static string RuntimeHost => Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(),
        "..", "..", "..", "dotnet.exe"));
    internal static string Host => string.Equals(Environment.ProcessPath, RuntimeHost,
        StringComparison.OrdinalIgnoreCase) ? Path.Combine(AppContext.BaseDirectory, "F10Recorder.WorkerChecks.exe")
        : RuntimeHost;

    [DllImport("dwmapi.dll")]
    static extern int DwmFlush();

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(nint handle, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    static extern bool ShowWindow(nint handle, int command);

    internal void Command(string command)
    {
        var child = _process ?? throw new IOException("Missing counter.");
        child.StandardInput.WriteLine(command);
    }

    internal WindowCaptureChoice Start(string root)
    {
        // The real picker excludes the worker image, even in a different
        // process. Use the same assembly through the other pinned host.
        var start = new ProcessStartInfo(Host)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        };
        if (Host == RuntimeHost)
        {
            start.ArgumentList.Add(typeof(BackgroundCounter).Assembly.Location);
        }
        start.ArgumentList.Add("--bounded-recording-fixture");
        // Inherits the supervisor's kill-on-close job before its first instruction.
        _process = Process.Start(start) ?? throw new IOException("Counter did not start.");
        _process.StandardInput.WriteLine("start");
        string? line = _process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(2))
            .GetAwaiter().GetResult();
        if (!long.TryParse(line, out long handle))
        {
            throw new IOException("Missing counter window identity.");
        }
        _paints = RecordAsync(_process.StandardOutput, root);
        return WindowCaptureTarget.Inspect(new IntPtr(handle));
    }

    static async Task RecordAsync(StreamReader stream, string root)
    {
        using var paints = new StreamWriter(new FileStream(Path.Combine(root, "paint.csv"), FileMode.CreateNew,
            FileAccess.Write, FileShare.Read));
        int lines = 0;
        while (await stream.ReadLineAsync() is string line)
        {
            if (line.Length > 64 || ++lines > 4096)
            {
                throw new IOException("Controlled window paint log exceeded its limit.");
            }
            paints.WriteLine(line);
        }
    }

    internal static int Fixture()
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected || Console.ReadLine() != "start")
        {
            return 2;
        }
        var command = Task.Run(Console.ReadLine);
        bool closed = false;
        using var decoy = new WindowMeasurement.CounterWindow(background: true) { Number = WindowFootage.Decoy };
        using var form = new WindowMeasurement.CounterWindow(background: true);
        using var timer = new Forms.Timer { Interval = 8 };
        var lifetime = Stopwatch.StartNew();
        timer.Tick += (_, _) =>
        {
            if (command.IsCompleted)
            {
                string? action = command.GetAwaiter().GetResult();
                switch (action)
                {
                    case "minimize":
                        ShowWindow(form.Handle, 7); // SW_SHOWMINNOACTIVE
                        break;
                    case "decoy":
                        decoy.Show();
                        if (!SetWindowPos(decoy.Handle, 1, 0, 0, 0, 0, 0x13))
                        {
                            form.Close();
                            return;
                        }
                        break;
                    case "restore":
                        decoy.Hide();
                        ShowWindow(form.Handle, 4); // SW_SHOWNOACTIVATE
                        if (!SetWindowPos(form.Handle, 1, 0, 0, 0, 0, 0x13))
                        {
                            form.Close();
                            return;
                        }
                        break;
                    default:
                        closed = action == "close";
                        form.Close();
                        return;
                }
                command = Task.Run(Console.ReadLine);
            }
            if (lifetime.Elapsed.TotalSeconds > 29 || form.Number >= 4096)
            {
                form.Close();
                return;
            }
            if (form.Number == 0 && !SetWindowPos(form.Handle, 1, 0, 0, 0, 0, 0x13))
            {
                form.Close();
                return;
            }
            form.Number++;
            long before = Stopwatch.GetTimestamp();
            form.Refresh();
            Marshal.ThrowExceptionForHR(DwmFlush());
            if (form.Number == 1)
            {
                Console.WriteLine(form.Handle.ToInt64());
            }
            Console.WriteLine($"{form.Number},{before},{Stopwatch.GetTimestamp()}");
        };
        timer.Start();
        Forms.Application.Run(form);
        return closed ? 0 : 1;
    }

    internal void Close()
    {
        using var child = _process;
        if (child == null)
        {
            return;
        }
        if (!child.HasExited)
        {
            child.StandardInput.WriteLine("close");
            child.StandardInput.Close();
        }
        if (!child.WaitForExit(2000))
        {
            throw new IOException("Counter process did not exit.");
        }
        _paints?.WaitAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        if (child.ExitCode != 0)
        {
            throw new IOException("Counter process failed.");
        }
    }
}
