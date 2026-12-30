using Avalonia;
using System.Security.Cryptography;
using System.Text;

// run.ps1 inspects this capability without executing an unknown Desktop.
[assembly: System.Reflection.AssemblyMetadata("F10DevelopmentLaunch", "3")]

namespace F10Recorder;

internal static class Program
{
    [STAThread]
    static async Task<int> Main(string[] args)
    {
        if (args is ["--build-info"])
        {
            Console.WriteLine(BuildIdentity.CurrentJson);
            return 0;
        }
        string defaultData = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F10Recorder")));
        string data = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Argument(args, "--data-dir") ?? defaultData));
        RecorderHost.Development = args.Contains("--development");
        if (RecorderHost.Development && Argument(args, "--data-dir") == null)
        {
            return 1;
        }
        data = WorkerIdentity.DataPath(data);
        defaultData = WorkerIdentity.DataPath(defaultData);
        if (RecorderHost.Development && string.Equals(data, defaultData, StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }
        if (args.Contains("--build-info"))
        {
            if (args is not ["--build-info", "--development", "--data-dir", _])
            {
                return 1;
            }
            Console.WriteLine(BuildIdentity.CurrentJson);
            return 0;
        }
        if (args.Contains("--development-quit"))
        {
            if (args is not ["--development", "--development-quit", var instance, var ui, "--data-dir", _] ||
                !Guid.TryParseExact(instance, "N", out _) || !int.TryParse(ui, out int uiId) || uiId <= 0 ||
                !long.TryParse(Environment.GetEnvironmentVariable("F10_DEVELOPMENT_QUIT_TICK"), out long issued) ||
                !Guid.TryParseExact(RecorderHost.DevelopmentLaunchId, "N", out _))
            {
                return 1;
            }
            var exit = new DevelopmentExit(instance, uiId, issued);
            if (!exit.IsCurrent(instance, uiId))
            {
                return 1;
            }
            try
            {
                var request = new WorkerRequest
                {
                    Command = "developmentQuit",
                    Exit = exit
                };
                var reply = await WorkerProtocol.CallAsync(data, request);
                return reply.Error == null ? 0 : 1;
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                return 1;
            }
        }
        if (RecorderHost.Development && !RecorderHost.TrySelectDevelopmentEngine())
        {
            return 1;
        }
        RecorderHost.Initialize(data);
        data = WorkerIdentity.DataPath(data);
        if (RecorderHost.Development && string.Equals(data, defaultData, StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }
        if (args.Contains("--ensure-media"))
        {
            return MediaDependency.Install(data, !args.Contains("--no-download"));
        }
        if (args.Contains("--recorder-worker"))
        {
            try
            {
                return RecorderWorker.Run(data, args.Contains("--paused"), nativeMicrophone: true);
            }
            catch (Exception ex)
            {
                Log.Write(ex.ToString());
                return 1;
            }
        }
        string suffix = !string.Equals(data, defaultData, StringComparison.OrdinalIgnoreCase) ? "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data.ToUpperInvariant())))[..16] : "";
        string controlTitle = HotkeyWindow.ControlTitle + suffix;
        if (args.Contains("--quit") || args.Contains("--pause") || args.Contains("--resume"))
        {
            if (args.Contains("--quit"))
            {
                var ui = Native.FindWindow(null, controlTitle + ".UI");
                if (ui != IntPtr.Zero)
                {
                    return Native.PostMessage(ui, HotkeyWindow.CommandMessage, new IntPtr(4), IntPtr.Zero) ? 0 : 1;
                }
                if (Native.FindWindow(null, controlTitle) == IntPtr.Zero)
                {
                    return 0;
                }
            }
            try
            {
                if (!args.Contains("--quit"))
                {
                    WorkerProtocol.EnsureWorker(data, args.Contains("--pause"), attachUi: false);
                }
                using var deadline = new CancellationTokenSource(args.Contains("--quit") ? 40000 : 5000);
                var reply = WorkerProtocol.CallAsync(
                    data,
                    new WorkerRequest
                    {
                        Command = args.Contains("--quit") ? "quit" : "pause",
                        Value = args.Contains("--pause")
                    },
                    deadline.Token).GetAwaiter().GetResult();
                return reply.Error == null ? 0 : 1;
            }
            catch (OperationCanceledException)
            {
                return args.Contains("--quit") ? 0 : 1;
            }
            catch (IOException ex)
            {
                Log.Write(ex.ToString());
                return 1;
            }
        }
        var ownership = ProfileOwnership.TryAcquireUi(data, out string boundData);
        if (boundData != null)
        {
            data = boundData;
        }
        Log.DirectoryPath = data;
        suffix = !string.Equals(data, defaultData, StringComparison.OrdinalIgnoreCase) ? "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data.ToUpperInvariant())))[..16] : "";
        controlTitle = HotkeyWindow.ControlTitle + suffix;
        if (ownership == null)
        {
            if (RecorderHost.Development)
            {
                return 2;
            }
            int command = args.Contains("--quit") ? 4 : args.Contains("--pause") ? 2 : args.Contains("--resume") ? 3 : args.Contains("--overlay") ? 5 : args.Contains("--screenshot") ? 6 : 1;
            var window = Native.FindWindow(null, controlTitle + ".UI");
            return window != IntPtr.Zero && Native.PostMessage(window, HotkeyWindow.CommandMessage, new IntPtr(command), IntPtr.Zero) ? 0 : 1;
        }
        Log.Write("Desktop build " + BuildIdentity.CurrentJson);
        App.DataDirectory = data;
        App.ControlTitle = controlTitle;
        App.Arguments = args;
        var builder = BuildAvaloniaApp();
        try
        {
            return builder.StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Log.Write(ex.ToString());
            return 1;
        }
        finally
        {
            // On timeout or forced desktop exit keep the profile pinned
            // until the writer finishes or the process exits, without waiting on the STA.
            _ = ReleaseProfileAsync(ownership, builder.Instance as App);
        }
    }

    private static async Task ReleaseProfileAsync(IDisposable ownership, App app)
    {
        try
        {
            using (ownership)
            {
                if (app != null)
                {
                    await app.CompleteStatusAsync().ConfigureAwait(false);
                }
            }
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError("UI profile shutdown failed: {0}", error.Message);
        }
    }

    static string Argument(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}
