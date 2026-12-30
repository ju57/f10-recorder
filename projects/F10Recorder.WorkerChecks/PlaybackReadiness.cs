#nullable enable
using System.Runtime.InteropServices;

namespace F10Recorder;

// Keep the handle even if the constructor fails before returning its owner.
internal sealed class RenderLifetime
{
    Thread? _thread;
    internal void Track(Thread thread) => _thread = thread;
    internal bool Closed => _thread == null ||
        ((_thread.ThreadState & ThreadState.Unstarted) == 0 && _thread.Join(0));
}

internal sealed record PlaybackReadiness(bool Local, double? Idle, bool Connected, bool Muted, float Volume,
    float? Peak, uint Active)
{
    public bool Ready => Local && Idle is >= 5 and <= int.MaxValue / 1000d && Connected
        && !Muted && Volume is > 0 and <= 1 && Peak == 0 && Active == 0;
}

internal sealed partial class CalibrationSourceReference
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetScalar(nint self, out float value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetSession(nint self, int index, out nint session);

    // On the renderer's MTA. Only aggregate state is observed. No application
    // identities, sample data, volume setters or microphone endpoints.
    static PlaybackReadiness ReadPlayback(nint device, string endpoint)
    {
        nint volume = 0, manager = 0, sessions = 0;
        try
        {
            Guid endpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
            HR(Method<Activate>(device, 3)(device, in endpointVolume, 23, 0, out volume));
            HR(Method<GetScalar>(volume, 9)(volume, out float level));
            HR(Method<GetUInt>(volume, 15)(volume, out uint muted));

            Guid manager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
            HR(Method<Activate>(device, 3)(device, in manager2, 23, 0, out manager));
            HR(Method<GetFormat>(manager, 5)(manager, out sessions));
            HR(Method<GetUInt>(sessions, 3)(sessions, out uint count));
            if (count > 256)
            {
                throw new IOException("Unbounded playback session inventory.");
            }
            uint active = 0;
            for (int i = 0; i < count; i++)
            {
                HR(Method<GetSession>(sessions, 4)(sessions, i, out var session));
                try
                {
                    HR(Method<GetUInt>(session, 3)(session, out uint state));
                    if (state > 2)
                    {
                        throw new IOException("Unknown playback session state.");
                    }
                    if (state == 1)
                    {
                        active++;
                    }
                }
                finally
                {
                    Marshal.Release(session);
                }
            }
            HR(Method<GetUInt>(device, 6)(device, out uint deviceState));
            bool connected = deviceState == 1 && LoopbackAudio.PlaybackDevices()
                .SingleOrDefault(d => d.IsDefault)?.Id == endpoint;
            float? peak = LoopbackAudio.PlaybackPeak(endpoint);
            var desktop = CalibrationDesktop.ReadDesktop();
            return new(CalibrationDesktop.LocalDesktop(desktop), desktop.IdleSeconds, connected,
                muted != 0, level, peak, active);
        }
        finally
        {
            foreach (var pointer in new[] { sessions, manager, volume })
            {
                if (pointer != 0)
                {
                    Marshal.Release(pointer);
                }
            }
        }
    }
}
