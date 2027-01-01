using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls.Primitives;

namespace F10Recorder;

// This route cannot resume, save, open devices or register a microphone shortcut.
// The private receipt goes to a separate admission guard, never the account.
internal sealed class MicrophoneRehearsal(string receipt, string digest)
{
    internal static int Command(string[] args)
    {
        if (args is ["--microphone-rehearsal-plan"])
        {
            Console.WriteLine("--microphone-rehearsal <fresh-artifacts-folder> <private-receipt> <SHA256> " +
                "reads host and private storage metadata, uses detached controls, a paused virtual worker, " +
                "hidden message window and private pipe. Generates 60 seconds of PCM offline. " +
                "Allow 35 MB and 45 seconds. No recording, streams, hotkeys, installation or activation.");
            return 0;
        }
        if (args is not ["--microphone-rehearsal", var folder, var file, var hash])
        {
            return 2;
        }
        string artifacts = Path.GetFullPath("artifacts") + Path.DirectorySeparatorChar;
        string root = Path.GetFullPath(folder);
        string source = Path.GetFullPath(file);
        if (!root.StartsWith(artifacts, StringComparison.OrdinalIgnoreCase) ||
            !source.StartsWith(artifacts, StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(source) || File.Exists(root) || Directory.Exists(root))
        {
            return 2;
        }
        return MicrophoneWorkerChecks.Run(root, new(source, hash));
    }

    static void Check(bool ok, string error)
    {
        if (!ok)
        {
            throw new InvalidDataException(error);
        }
    }

    string _scope, _selected;
    readonly List<object> _trace = [];

    internal void Prepare(string root, string profile, Settings config, MicrophoneDevice device)
    {
        using var input = File.OpenRead(receipt);
        TrustedStorage.ValidateFile(receipt);
        Check(input.Length is > 0 and <= ReplayCalibrationCatalog.MaximumBytes, "Receipt size.");
        var bytes = new byte[input.Length];
        input.ReadExactly(bytes);
        Check(Convert.ToHexString(SHA256.HashData(bytes)) == digest, "Changed receipt.");
        var evidence = ReplayCalibrationCatalog.ReadEvidence<ReplayPlaybackReceipt>(bytes);
        config.CaptureMode = "monitor";
        config.DisplayIndex = -1;
        config.VideoCodec = "h264_nvenc";
        config.FramesPerSecond = 60;
        config.BitrateMbps = 20;
        config.ReplayMinutes = 1;
        config.SystemAudio = true;
        config.PlaybackEndpointId = evidence.Context.Endpoint;
        config.PlaybackEndpointName = "Measured playback";
        _selected = device.Id;
        new MicrophoneChoice(_selected, device.Name, "disabled").Store(config);
        config.Validate();
        var key = ReplayPlaybackKey.From(config);
        Check(Path.GetFileName(receipt) == key.FileName && !string.IsNullOrEmpty(key.Endpoint), "Endpoint mismatch.");
        _scope = CaptureSession.ReferenceRecipe(key, evidence.DisplayOutput).Scope(ReplayReferenceModel.ExporterIdentity, 1);
        string catalog = Path.Combine(root, "catalog");
        TrustedStorage.CreatePrivateDirectory(catalog);
        using (var copy = new FileStream(Path.Combine(catalog, key.FileName), FileMode.CreateNew, FileAccess.Write))
            copy.Write(bytes);
        ReplayCalibrationAvailability Read(ReplayPlaybackKey request)
        {
            Check(request == key, "Unexpected playback profile.");
            var current = ReplayCalibrationCatalog.LoadPlaybackFrom(catalog, request);
            Check(current.Model?.Playback?.FileHash == digest && current.Model.Scope == _scope,
                current.Reason ?? "Receipt scope mismatch.");
            return current;
        }
        string authority = Path.Combine(root, "storage");
        string cache = ReplayCacheLocations.Current(config, profile);
        Directory.CreateDirectory(cache);
        using var guard = new ReplayStorageCoordinator(new(profile, authority),
            new(authority, ReplayStorageSafety.MinimumBytes), playbackCatalog: Read);
        guard.RequireAdmission(cache, config.OutputDirectory, config);
        guard.RequireResume(cache, config.OutputDirectory, key);
    }

    internal async Task Exercise(string root, string profile, WorkerMicrophone source, WorkerRecorder client,
        UniformGrid meter, Func<string, Task> click, Func<Task> poll, CancellationToken token)
    {
        Check(client.Microphone.Choice.Mode == "disabled", "Expected an explicitly disabled profile.");
        using var file = new FileStream(Path.Combine(root, "mix.mka"), FileMode.CreateNew, FileAccess.Write);
        var writer = new TimestampedAudio(file, 48000, 2, "f32le");
        byte[] pcm = new byte[480 * 8];
        float[] mono = new float[480];
        int frame = 0;
        foreach (var action in new[] { MicrophoneAction.Enable, MicrophoneAction.Mute, MicrophoneAction.Unmute,
                    MicrophoneAction.Disable, MicrophoneAction.Enable })
        {
            token.ThrowIfCancellationRequested();
            var before = client.Microphone.Revision;
            var command = new MicrophoneCommand(before, action);
            if (action == MicrophoneAction.Disable)
            {
                await client.SetMicrophoneAsync(command);
            }
            else
            {
                await click(action + " microphone");
            }
            await poll();
            var state = client.Microphone;
            var saved = RecordingProfile.Load(profile);
            bool audible = command.TargetMode == "enabled";
            Check(state.Choice.Mode == command.TargetMode && state.Choice.Id == _selected &&
                state.Access == MicrophoneAccess.Available && state.Audible == audible &&
                state.Revision.Session == before.Session && state.Revision.Number > before.Number &&
                saved.State.Paused && saved.State.UserStopped && MicrophoneChoice.From(saved.Settings) == state.Choice &&
                client.MicrophoneShortcut == MicrophoneShortcutStatus.Inactive, "Unconfirmed transition " + action);
            int start = frame;
            // Keep the stimulus present even when the requested gate is closed.
            for (int block = 0; block < 1200; block++)
            {
                token.ThrowIfCancellationRequested();
                var stereo = MemoryMarshal.Cast<byte, float>(pcm.AsSpan());
                for (int i = 0; i < mono.Length; i++)
                {
                    MicrophoneChecks.Tone(stereo, mono, i, frame, true);
                }
                source.Mix(stereo, frame, mono, frame, state.Revision);
                writer.Write(pcm, 0, pcm.Length, frame);
                frame += mono.Length;
            }
            await poll();
            string level = AutomationProperties.GetHelpText(meter);
            Check(client.Microphone.Revision == state.Revision && !string.IsNullOrEmpty(level) &&
                (audible ? client.Microphone.Peak is > .24f and <= .25f && level != "Inactive" :
                    client.Microphone.Peak == null && level == "Inactive"), "Incorrect microphone meter.");
            _trace.Add(new { start, end = frame, action = action.ToString(), mode = state.Choice.Mode,
                via = action == MicrophoneAction.Disable ? "client" : "icon", revision = state.Revision.Number,
                persisted = saved.Settings.MicrophoneMode, level });
        }
    }

    internal void Complete(string root)
    {
        using var file = File.OpenRead(Path.Combine(root, "mix.mka"));
        File.WriteAllText(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new
        {
            workerJoined = true, capture = false, virtualInputs = true, privateAdmission = true,
            activated = false, receiptHash = digest, scope = _scope, exporter = ReplayReferenceModel.ExporterIdentity,
            AudioPacketClock.ResamplerFilter, mixHash = Convert.ToHexString(SHA256.HashData(file)), trace = _trace
        }));
    }
}
