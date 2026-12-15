using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Phase = F10Recorder.PlaybackRecoveryController.Phase;

namespace F10Recorder;

internal sealed partial class GpuPacingSource
{
    // One writer on the presentation thread. Inspect the completed swap-chain
    // buffer before flipping, then require the display observation for this flip.
    // The WARP constructor has no window, swap chain or presentation path.
    internal sealed class RecoveryFrame : IDisposable
    {
        internal const int Width = 1000, Height = 180;
        const int Pitch = Width * 4;
        const uint Rgba8 = 28;
        readonly GpuPacingSource gpu;
        nint device, context, target, staging;
        readonly byte[] input = new byte[Pitch * Height], output = new byte[Pitch * Height];
        uint previous, refresh;
        readonly Dictionary<Phase, byte[]> labels = new();
        long last;
        int next;

        [StructLayout(LayoutKind.Sequential)]
        struct Description
        {
            public uint Width, Height, MipLevels, ArraySize, Format, Samples, Quality, Usage, Bind, Cpu, Misc;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Box { public uint Left, Top, Front, Right, Bottom, Back; }
        [StructLayout(LayoutKind.Sequential)]
        struct Mapping { public nint Data; public uint Pitch, Depth; }

        [DllImport("d3d11.dll")]
        static extern int D3D11CreateDevice(nint adapter, uint driver, nint software, uint flags,
            nint levels, uint count, uint sdk, out nint device, out uint level, out nint context);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int CreateTexture(nint self, ref Description description, nint initial, out nint result);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void Update(nint self, nint texture, uint index, ref Box box, nint data, uint pitch, uint depth);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void Copy(nint self, nint dest, uint sub, uint x, uint y, uint z, nint source, uint index, ref Box box);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int Map(nint self, nint resource, uint index, uint mode, uint flags, out Mapping mapped);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void Unmap(nint self, nint resource, uint index);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void Flush(nint self);

        internal static RecoveryFrame Software() => new(null);
        internal static RecoveryFrame ForCover(GpuPacingSource source) =>
            new(source ?? throw new ArgumentNullException(nameof(source)));

        RecoveryFrame(GpuPacingSource source)
        {
            gpu = source;
            try
            {
                var desc = new Description { Width = Width, Height = Height, MipLevels = 1, ArraySize = 1,
                    Format = Rgba8, Samples = 1 };
                if (gpu == null)
                {
                    // D3D_DRIVER_TYPE_WARP, never fall back to a physical adapter.
                    Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, 5, 0, 0, 0, 0, 7, out device, out _, out context));
                    Marshal.ThrowExceptionForHR(Method<CreateTexture>(device, 5)(device, ref desc, 0, out target));
                }
                else
                {
                    if (gpu.width != 1920 || gpu.height != 1080 || gpu.cover?.Expected is not uint count ||
                        count == 0 || gpu.cover.Displayed is not long timestamp || timestamp <= 0 ||
                        gpu.cover.Refresh is not uint initial || initial == 0)
                        throw new IOException("Missing verified recovery cover.");
                    previous = count;
                    refresh = initial;
                    last = timestamp;
                    device = gpu.device;
                    context = gpu.context;
                    Guid iid = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
                    Marshal.ThrowExceptionForHR(Method<GetBuffer>(gpu.swap, 9)(gpu.swap, 0, ref iid, out target));
                }
                desc.Usage = 3; // staging, CPU read only
                desc.Cpu = 0x20000;
                Marshal.ThrowExceptionForHR(Method<CreateTexture>(device, 5)(device, ref desc, 0, out staging));
            }
            catch { Dispose(); throw; }
        }

        // All channels in the stimulus are neutral. Convert GDI BGRA to RGBA
        // explicitly so platform text antialiasing cannot swap color channels.
        static void ReadPixels(Bitmap image, byte[] destination)
        {
            if (image.Width != Width || image.Height != Height)
                throw new InvalidDataException("Recovery image dimensions or lifetime.");
            var bits = image.LockBits(new System.Drawing.Rectangle(0, 0, Width, Height),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                if (bits.Stride != Pitch) throw new InvalidDataException("Recovery image stride.");
                Marshal.Copy(bits.Scan0, destination, 0, destination.Length);
            }
            finally { image.UnlockBits(bits); }
            for (int i = 0; i < destination.Length; i += 4)
                (destination[i], destination[i + 2]) = (destination[i + 2], destination[i]);
        }

        void CheckInstruction(Phase phase)
        {
            const int start = 64 * Pitch;
            if (!labels.TryGetValue(phase, out var expected))
            {
                using var image = new Bitmap(Width, Height);
                using var font = new Font(FontFamily.GenericSansSerif, 32, FontStyle.Bold, GraphicsUnit.Pixel);
                using (var g = Graphics.FromImage(image))
                {
                    g.Clear(Color.Black);
                    g.DrawString(PlaybackRecoveryStimulus.Instruction(phase), font, Brushes.White, 24, 84);
                }
                var data = new byte[Pitch * Height];
                ReadPixels(image, data);
                labels.Add(phase, expected = data[start..]);
            }
            if (!output.AsSpan(start).SequenceEqual(expected)) throw new InvalidDataException("Incorrect recovery instruction.");
        }

        void Upload(Bitmap image, CancellationToken stop)
        {
            if (target == 0) throw new ObjectDisposedException(nameof(RecoveryFrame));
            ReadPixels(image, input);
            var area = new Box { Right = Width, Bottom = Height, Back = 1 };
            stop.ThrowIfCancellationRequested();
            if (gpu != null)
            {
                gpu.WaitForMarkerSlot();
                gpu.clear(context, gpu.view, Black);
            }
            var pinned = GCHandle.Alloc(input, GCHandleType.Pinned);
            try { Method<Update>(context, 48)(context, target, 0, ref area, pinned.AddrOfPinnedObject(), Pitch, 0); }
            finally { pinned.Free(); }
            Method<Copy>(context, 46)(context, staging, 0, 0, 0, 0, target, 0, ref area);
            Method<Flush>(context, 111)(context);
            var map = Method<Map>(context, 14);
            long start = Stopwatch.GetTimestamp();
            Mapping data;
            while (true)
            {
                stop.ThrowIfCancellationRequested();
                if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 50) throw new IOException("Recovery readback timeout.");
                int hr = map(context, staging, 0, 1, 0x100000, out data); // READ, DO_NOT_WAIT
                if (hr == 0) break;
                if (hr != unchecked((int)0x887A000A)) throw new IOException($"Recovery readback HRESULT 0x{hr:X8}.");
                Thread.Yield();
            }
            try
            {
                if (data.Data == 0 || data.Pitch < Pitch) throw new IOException("Invalid recovery texture.");
                for (int y = 0; y < Height; y++)
                    Marshal.Copy(data.Data + checked((int)data.Pitch * y), output, y * Pitch, Pitch);
            }
            finally { Method<Unmap>(context, 15)(context, staging, 0); }
            if (!input.AsSpan().SequenceEqual(output)) throw new IOException("Recovery texture changed.");
        }

        internal static void Verify(ReadOnlySpan<byte> pixels, int id)
        {
            if ((uint)id >= 4096 || pixels.Length != Pitch * Height) throw new InvalidDataException("Recovery frame.");
            for (int y = 0; y < 64; y++)
                for (int bit = 0; bit < 12; bit++)
                {
                    bool bright = ((id & (1 << bit)) != 0) != (y >= 32);
                    int offset = y * Pitch + bit * 64;
                    for (int x = 0; x < 64; x += 4)
                        if (pixels[offset + x] != (bright ? 224 : 32))
                            throw new InvalidDataException($"Split recovery counter {id} at row {y}.");
                }
            int hits = 0;
            for (int x = 24; x < 994; x += 3)
                if (pixels[105 * Pitch + x * 4] > 100) hits++;
            if (hits < 10) throw new InvalidDataException("Missing recovery instruction.");
        }

        internal static long Confirm(uint previous, uint refresh, long last, long submit, DisplaySample sample, bool first)
        {
            if (sample.Hr != 0 || previous == uint.MaxValue || sample.Displayed <= refresh ||
                Stopwatch.GetElapsedTime(submit, sample.Observed).TotalMilliseconds >= PlaybackWait.DisplayDeadlineMs)
                throw new IOException("Unconfirmed recovery presentation.");
            long qpc = MarkerTimestamp(previous + 1, sample.Count, sample.Displayed, sample.Sampled,
                submit, sample.Sync, sample.Observed);
            if (qpc <= last || (!first && Stopwatch.GetElapsedTime(last, qpc).TotalMilliseconds > 50))
                throw new IOException("Invalid recovery display interval.");
            return qpc;
        }

        internal readonly record struct Receipt(int Id, long Submit, uint Count, uint Refresh, long Displayed, long Observed);
        internal Receipt? Publish(Bitmap image, int id, Phase phase, Action guard, PlaybackWait timer, CancellationToken stop)
        {
            if (id != next) throw new InvalidDataException("Recovery picture sequence.");
            guard();
            Upload(image, stop);
            Verify(output, id);
            CheckInstruction(phase);
            guard();
            stop.ThrowIfCancellationRequested();
            if (gpu == null) { next++; return null; }
            long start = Stopwatch.GetTimestamp();
            if (gpu.present(gpu.swap, 1, 0) != 0) throw new IOException("Recovery present failed.");
            uint expected = gpu.LastPresentCount();
            if (expected == 0 || expected != previous + 1) throw new IOException("Unexpected recovery present count.");
            DisplaySample matched = default;
            DisplaySample Read(int _)
            {
                stop.ThrowIfCancellationRequested();
                matched = gpu.SampleDisplay();
                if (matched.Count > expected) throw new IOException("Skipped recovery present.");
                return matched;
            }
            AwaitDisplay(1, expected, start, Read, DwmFlush, null, () => timer.PauseForDisplay(start));
            long displayed = Confirm(previous, refresh, last, start, matched, id == 0);
            guard();
            previous = expected;
            refresh = matched.Displayed;
            last = displayed;
            next++;
            return new(id, start, expected, matched.Displayed, displayed, matched.Observed);
        }

        // Keep the flip surface opaque while the private producer shuts down.
        // Never issue an operator prompt from this unscored cleanup path.
        internal void Withdraw(Bitmap image)
        {
            if (gpu == null) return;
            Upload(image, CancellationToken.None);
            if (gpu.present(gpu.swap, 1, 0) != 0) throw new IOException("Recovery withdrawal failed.");
        }

        public void Dispose()
        {
            if (staging != 0) Marshal.Release(staging);
            if (target != 0) Marshal.Release(target);
            if (gpu == null && context != 0) Marshal.Release(context);
            if (gpu == null && device != 0) Marshal.Release(device);
            staging = target = context = device = 0;
        }
    }
}
