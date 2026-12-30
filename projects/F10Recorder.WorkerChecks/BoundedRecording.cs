#nullable enable
using System.Text.Json;

namespace F10Recorder;

internal static class BoundedRecording
{
    internal static int Preview(string[] args)
    {
        if (args is not ["--bounded-recording-plan", var path, "active-save"]
            || !FunctionalCapture.TryOutput(path, out string root) || Path.Exists(root)
            || Path.GetDirectoryName(root) is not string parent || !Directory.Exists(parent)
            || Path.GetFileName(root).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || path.EndsWith('.') || path.EndsWith(' '))
        {
            Console.Error.WriteLine("Expected --bounded-recording-plan <fresh directory under artifacts> active-save");
            return 2;
        }
        BoundedVolume volume;
        try
        {
            volume = BoundedVolume.Plan(ReplayStorage.ObserveCapacity(root));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OverflowException
            or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine($"Cannot verify private storage: {error.Message}");
            return 2;
        }
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Scenario = "active-save",
            Profile = Path.Combine(root, "profile"),
            Source = "owned controlled window",
            Video = "1920x1080 60 FPS H.264 NVENC 20 Mbps",
            Audio = false,
            ReplayMinutes = 1,
            Saves = 1,
            CaptureSeconds = 30,
            Effects = "Preview only. Execution opens a window, records video and retains a private replay and evidence.",
            ProductionAdmission = false,
            IssuesCalibration = false,
            Output = root,
            Scratch = Path.Combine(root, "scratch"),
            Volumes = new[] { volume },
            ReservationPlan = new[]
            {
                new
                {
                    parent,
                    budget = volume.CommitmentBytes,
                    reserve = volume.MinimumFreeBytes,
                    shutdown = volume.CommitmentBytes - volume.StopBytes,
                    outputs = volume.Allocations.Where(row => row.Role is not ("observation" or "shutdown"))
                        .ToDictionary(row => row.Role, row => new { bytes = row.ReservedBytes })
                }
            },
            ObservationSeconds = FunctionalWatchdog.HeartbeatSeconds,
            ShutdownSeconds = FunctionalWatchdog.ShutdownSeconds,
            CanStart = false,
            Refusals = volume.Refusals(null, null)
        }));
        return 0;
    }
}
