using System.Diagnostics;
using System.Media;
using System.Text.Json;
using System.Runtime.InteropServices;
using System.Text;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace F10Recorder;

internal static class CalibrationPattern
{
    // The disarmed operator wait precedes the acquisition clock. The fixture's
    // own watchdog must cover both, including bounded publication/startup work.
    internal const int ManualLifetimeSeconds = CalibrationForeground.UserHandoffSeconds + 330 + 15;
    internal const int TimerIntervalMilliseconds = 16, SourceIdRange = 25_000;
    internal const int ReferenceSourceIdRange = 40_000;
    internal static bool LifetimeExpired(double seconds, int lifetimeSeconds) => seconds > lifetimeSeconds;
    internal static int MaximumAnimatedFrame(int lifetimeSeconds)
    {
        if (lifetimeSeconds is <= 0 or > 4800)
        {
            throw new IOException("Fixture lifetime exceeds its finite source contract.");
        }
        return checked((lifetimeSeconds * 1000 + TimerIntervalMilliseconds - 1) / TimerIntervalMilliseconds);
    }
    internal static int BarcodeFrameDivisor(int lifetimeSeconds)
        => checked((MaximumAnimatedFrame(lifetimeSeconds) + SourceIdRange) / SourceIdRange);
    internal static int BarcodeOffset(int frame, int lifetimeSeconds)
    {
        if (frame < 0 || frame > MaximumAnimatedFrame(lifetimeSeconds))
        {
            throw new IOException("Fixture frame exceeds its source contract.");
        }
        return frame / BarcodeFrameDivisor(lifetimeSeconds);
    }
    internal const string VideoOnlyRecipe = "GDI texture320x180-nearest-scale; static/translation/cut-every15frames; barcode=frame/divisor-bounded25000; no audio";
    internal static bool ValidLabel(string label) => label is "T01" or "T02" or "T03" or "H02" or "H01" or "H03";
    internal static int Run(string root, string label, bool manualHandoff = false, int? lifetimeSeconds = null,
        bool sourceReference = false, PresentationPlanBinding presentation = null, bool videoOnly = false,
        string namedEndpoint = null, bool microphone = false,
        WindowCanvas canvas = WindowCanvas.FullHd, bool automatic = false)
    {
        if (automatic && (!videoOnly || !manualHandoff || namedEndpoint != null || microphone))
        {
            return 2;
        }
        if (canvas != WindowCanvas.FullHd && (canvas != WindowCanvas.Native900 || !manualHandoff || sourceReference
            || presentation != null || videoOnly || namedEndpoint != null || microphone))
        {
            return 2;
        }
        if (!ValidLabel(label) || videoOnly && (sourceReference || presentation != null))
        {
            return 2;
        }
        if (microphone && namedEndpoint == null)
        {
            return 2;
        }
        if (namedEndpoint != null && (!manualHandoff || videoOnly || sourceReference || presentation != null || namedEndpoint.Length == 0))
        {
            return 2;
        }
        Forms.Application.SetUnhandledExceptionMode(Forms.UnhandledExceptionMode.ThrowException);
        CalibrationWakeLease wake = null;
        using var display = new CalibrationDesktop();
        try
        {
            CalibrationDesktop.RequireLocalDesktop();
            File.WriteAllText(Path.Combine(root, "fixture-desktop-before.json"), JsonSerializer.Serialize(display.Snapshot()));
            wake = new CalibrationWakeLease();
            display.AwaitDisplayOn();
            File.WriteAllText(Path.Combine(root, "fixture-desktop-admitted.json"), JsonSerializer.Serialize(display.Snapshot()));
            using var form = new Pattern(root, label, lifetimeSeconds ?? (manualHandoff ? ManualLifetimeSeconds : 350),
                activate: !manualHandoff, sourceReference, presentation, videoOnly, namedEndpoint, microphone, canvas, automatic);
            Forms.Application.Run(form);
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(root, "fixture-failure.json"), JsonSerializer.Serialize(new { error = ex.ToString(), desktop = display.Snapshot() }));
            return 1;
        }
        finally
        {
            wake?.Dispose();
            File.WriteAllText(Path.Combine(root, "fixture-display-exit.json"), JsonSerializer.Serialize(new
            { desktop = display.Snapshot(), previousExecutionState = wake?.Previous, restored = wake?.Restored }));
        }
    }

    // The full-screen diagnostic hides any instructions outside its window.
    // Only the explicit silent mode may release without a click.
    internal sealed class VideoHandoff(bool audio = false, bool microphone = false, string hybridCase = null, bool automatic = false)
    {
        readonly bool _automatic = automatic && !audio && !microphone && hybridCase == null;
        internal bool Waiting { get; private set; } = true;
        internal bool Clicked { get; set; }

        internal bool DrawPrompt(Drawing.Graphics graphics, Drawing.Rectangle bounds)
        {
            if (!Waiting)
            {
                return false;
            }
            graphics.Clear(Drawing.Color.FromArgb(20, 20, 20));
            using var heading = new Drawing.Font("Segoe UI Semibold", 24, Drawing.GraphicsUnit.Pixel);
            using var body = new Drawing.Font("Segoe UI", 16, Drawing.GraphicsUnit.Pixel);
            using var action = new Drawing.Font("Segoe UI Semibold", 18, Drawing.GraphicsUnit.Pixel);
            using var secondary = new Drawing.SolidBrush(Drawing.Color.FromArgb(184, 184, 184));
            using var green = new Drawing.SolidBrush(Drawing.Color.FromArgb(118, 185, 0));
            using var center = new Drawing.StringFormat { Alignment = Drawing.StringAlignment.Center };
            int x = bounds.Width / 2, y = bounds.Height / 2;
            bool generated = hybridCase != null && hybridCase != "H02";
            string title = hybridCase == null ? "F10 replay test" : $"F10 replay test · {hybridCase}";
            graphics.DrawString(title, heading, Drawing.Brushes.White, x, y - 104, center);
            graphics.DrawString(generated ? "Records the primary screen and selected playback. Stereo tones will play. Your microphone stays off."
                : microphone ? "Records the primary screen, all selected playback and your microphone. Stereo tones will play."
                : audio ? "Records the primary screen and selected playback audio. A repeating test tone will play."
                : "This test records the primary screen without audio. Notifications may appear.", body, secondary, x, y - 58, center);
            graphics.DrawString(generated ? "Keep the phone tone off. F10 generates the second track. Keep this screen focused."
                : microphone ? "Start 997 Hz on your phone. Keep it still near the unmuted microphone and keep this screen focused."
                : audio ? "Notifications may appear. Keep the pattern in front until it closes."
                : "Keep the pattern in front until it closes.", body, secondary, x, y - 32, center);
            graphics.DrawString(_automatic ? "Recording starts after five seconds of focus" : "Click anywhere to start recording",
                action, green, x, y + 22, center);
            graphics.DrawString("Press Esc to cancel", body, secondary, x, y + 62, center);
            return true;
        }

        internal void TryRelease(string root, string label, int pid, long hwnd, Func<bool> focused, Action repaint, Action beforeRelease = null)
        {
            if (!Waiting || (!_automatic && !Clicked) || !focused())
            {
                return;
            }
            string ready = Path.Combine(root, "foreground-handoff-ready.json");
            string response = Path.Combine(root, CalibrationForegroundRelease.FileName);
            if (!File.Exists(ready) || File.Exists(response))
            {
                return;
            }
            using var document = JsonDocument.Parse(File.ReadAllBytes(ready));
            if (_automatic && (!document.RootElement.TryGetProperty("automatic", out var mode) || !mode.GetBoolean()
                || document.RootElement.GetProperty("captureStarted").GetBoolean()))
            {
                return;
            }
            var release = document.RootElement.GetProperty("release").Deserialize<CalibrationForegroundRelease>();
            if (release?.Label != label || release.Pid != pid || release.Hwnd != hwnd)
            {
                return;
            }
            Clicked = false;
            Waiting = false;
            repaint();
            if (!focused()) { Waiting = true; repaint(); return; }
            beforeRelease?.Invoke();
            if (beforeRelease != null && !focused())
            {
                throw new IOException("Focus lost during audio handoff.");
            }
            using (var file = new FileStream(response + ".tmp", FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(file, release);
            File.Move(response + ".tmp", response);
        }
    }

    sealed class Pattern : Forms.Form
    {
        readonly VideoHandoff _handoff;
        readonly Forms.Timer _timer = new() { Interval = TimerIntervalMilliseconds };
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly Drawing.Bitmap _texture;
        readonly string _root, _label;
        readonly int _seed, _lifetimeSeconds, _maximumAnimatedFrame;
        readonly SoundPlayer _sound;
        NamedCalibrationTone _tone;
        readonly MemoryStream _wave;
        readonly bool _sourceReference;
        CalibrationSourceReference _reference;
        CalibrationPresentationReference _presentation;
        StreamWriter _paints;
        StreamWriter _prePaints;
        CalibrationReferencePhase.TextBudget _preBudget;
        readonly bool _nativeReference;
        long _armQpc,_preRows;double _preMaximumSeconds;double? _armCpu;
        int _frame;
        internal Pattern(string root, string label, int lifetimeSeconds, bool activate, bool sourceReference,
            PresentationPlanBinding presentationBinding, bool videoOnly, string namedEndpoint, bool microphone,
            WindowCanvas canvas, bool automatic)
        {
            if(presentationBinding!=null)
            {
                PresentationMethod.ValidateFixture(label,sourceReference,lifetimeSeconds);
            }
            this._root = root; this._label = label;
            this._sourceReference = sourceReference;
            _nativeReference=sourceReference&&presentationBinding!=null;
            this._lifetimeSeconds = lifetimeSeconds;
            _maximumAnimatedFrame = MaximumAnimatedFrame(lifetimeSeconds);
            FormBorderStyle = Forms.FormBorderStyle.None; StartPosition = Forms.FormStartPosition.Manual;
            var screen = Forms.Screen.PrimaryScreen.Bounds;
            Bounds = screen;
            if (canvas == WindowCanvas.Native900)
            {
                var (width, height) = canvas.Size();
                if (screen.Width != 1920 || screen.Height != 1080)
                {
                    throw new IOException("The Native window fixture requires the reviewed primary display.");
                }
                Bounds = new Drawing.Rectangle(screen.X + (screen.Width - width) / 2,
                    screen.Y + (screen.Height - height) / 2, width, height);
            }
            TopMost = true;
            DoubleBuffered = true;
            Text = "F10 bounded storage calibration " + label;
            if (videoOnly || namedEndpoint != null)
            {
                _handoff = new VideoHandoff(namedEndpoint != null, microphone, microphone ? label : null, automatic);
                bool closing = false;
                string stop = Path.Combine(Path.GetDirectoryName(root), "stop.request");
                if (automatic)
                {
                    MouseDown += (_, _) => File.WriteAllText(stop, "Mouse button during automatic fixture.");
                    KeyDown += (_, _) => File.WriteAllText(stop, "Keyboard during automatic fixture.");
                    FormClosing += (_, _) => closing = true;
                    Deactivate += (_, _) =>
                    {
                        if (!closing)
                        {
                            File.WriteAllText(stop, "Automatic fixture lost foreground.");
                        }
                    };
                }
                MouseClick += (_, e) => _handoff.Clicked = e.Button == Forms.MouseButtons.Left && ContainsFocus;
                Deactivate += (_, _) => _handoff.Clicked = false;
                _timer.Tick += (_, _) => {
                    _tone?.Pump();
                    if (!_handoff.Waiting || (!automatic && !_handoff.Clicked))
                    {
                        return;
                    }
                    if (automatic && File.Exists(stop))
                    {
                        return;
                    }
                    _handoff.TryRelease(root, label, Environment.ProcessId, Handle.ToInt64(), () => ContainsFocus, () => {
                        Refresh();
                        Marshal.ThrowExceptionForHR(DwmFlush());
                    }, namedEndpoint == null ? null : () => {
                        if (File.Exists(Path.Combine(Path.GetDirectoryName(root), "stop.request")))
                        {
                            throw new IOException("Cancelled before selected playback.");
                        }
                        _tone = NamedCalibrationTone.Start(root, namedEndpoint, stereoMarkers: microphone);
                    });
                };
                KeyDown += (_, e) => {
                    if (e.KeyCode == Forms.Keys.Escape)
                    {
                        File.WriteAllText(Path.Combine(Path.GetDirectoryName(root), "stop.request"), "Escape");
                    }
                };
            }
            _seed = label.StartsWith('T') ? 13579 : 24680;
            // The opaque v6 H03 texture painted faster in this format while
            // producing identical pixels through the existing scaled draws.
            _texture = presentationBinding?.Spec.AllowsAdjacentTransition == true
                ? new Drawing.Bitmap(320, 180, Drawing.Imaging.PixelFormat.Format32bppPArgb)
                : new Drawing.Bitmap(320, 180);
            var random = new Random(_seed);
            for (int y = 0; y < _texture.Height; y++)
            {
                for (int x = 0; x < _texture.Width; x++)
                {
                    _texture.SetPixel(x, y, Drawing.Color.FromArgb(random.Next(256), random.Next(256), random.Next(256)));
                }
            }
            if (!videoOnly && namedEndpoint == null)
            {
                _wave = new MemoryStream();
                using (var writer = new BinaryWriter(_wave, System.Text.Encoding.UTF8, true))
                {
                    writer.Write("RIFF"u8); writer.Write(36 + 48000 * 4); writer.Write("WAVEfmt "u8);
                    writer.Write(16); writer.Write((short)1); writer.Write((short)2); writer.Write(48000); writer.Write(192000);
                    writer.Write((short)4); writer.Write((short)16); writer.Write("data"u8); writer.Write(48000 * 4);
                    for (int n = 0; n < 48000; n++)
                    {
                        // Quiet one-second repeating chirp through the real output endpoint.
                        double t = n / 48000.0, envelope = Math.Min(1, Math.Min(t * 100, (1 - t) * 100));
                        short value = (short)(1200 * envelope * Math.Sin(2 * Math.PI * (220 * t + 110 * t * t)));
                        writer.Write(value); writer.Write(value);
                    }
                }
                _wave.Position = 0; _sound = new SoundPlayer(_wave);
            }
            _timer.Tick += (_, _) => {
                if (LifetimeExpired(_clock.Elapsed.TotalSeconds, lifetimeSeconds) || _frame >= _maximumAnimatedFrame)
                {
                    Close();
                }
                else if (sourceReference)
                {
                    if(presentationBinding!=null)
                    {
                        _presentation??=CalibrationPresentationIntegration.TryStart(root,presentationBinding,Environment.ProcessId,Handle,r=>{
                            _armQpc=Stopwatch.GetTimestamp();if(_armQpc<r.RequestedQpc)
                            {
                                throw new IOException("Future qualification request");
                            }
                            using(var process=Process.GetCurrentProcess()){double measured=process.TotalProcessorTime.TotalMilliseconds;if(!double.IsFinite(measured)||measured<0)
                            {
                                throw new IOException("Unknown pre-arm fixture CPU");
                            }
                            _armCpu=measured;}
                            _reference=new CalibrationSourceReference(root,_armQpc);
                            _paints=new StreamWriter(new FileStream(Path.Combine(root,"source-paints.csv"),FileMode.CreateNew,FileAccess.Write,FileShare.Read));
                            _paints.WriteLine("id,before_qpc,after_qpc");_prePaints.Flush();
                        });
                        _presentation?.Check();
                    }
                    _reference?.Check(); _frame++;
                    long before = Stopwatch.GetTimestamp(); Refresh();
                    Marshal.ThrowExceptionForHR(DwmFlush()); long after = Stopwatch.GetTimestamp();
                    bool qualified=!_nativeReference||_reference!=null;
                    var output=qualified?_paints:_prePaints;
                    CalibrationReferencePhase.WritePaint(output,_seed*256+_frame,before,after,Stopwatch.Frequency,
                        qualified && _presentation?.QualifySavedPictures!=true,qualified?null:_preBudget);
                    if(!qualified){_preRows++;_preMaximumSeconds=Math.Max(_preMaximumSeconds,(after-before)/(double)Stopwatch.Frequency);
                        if(_preRows>40000)
                        {
                            throw new IOException("Pre-admission diagnostic row bound");
                        }
                        }
                    if (_frame % 60 == 0)
                    {
                        output.Flush();
                    }
                }
                else if (_handoff?.Waiting != true) { _frame++; Invalidate(); }
            };
            Shown += (_, _) =>
            {
                if (activate)
                {
                    Activate();
                }
                if (sourceReference)
                {
                    if(_nativeReference){_prePaints=new StreamWriter(new FileStream(Path.Combine(root,"source-pre-admission.csv"),FileMode.CreateNew,FileAccess.Write,FileShare.Read),new UTF8Encoding(false));
                        _preBudget=new(CalibrationReferencePhase.PreAdmissionMaximumBytes);_preBudget.Write(_prePaints,"id,before_qpc,after_qpc"+_prePaints.NewLine);}
                    else {_paints = new StreamWriter(new FileStream(Path.Combine(root, "source-paints.csv"), FileMode.CreateNew, FileAccess.Write, FileShare.Read));
                        _paints.WriteLine("id,before_qpc,after_qpc"); _reference = new CalibrationSourceReference(root);}
                }
                else
                {
                    _sound?.PlayLooping();
                }
                _timer.Start();
                CalibrationFixturePublication.Publish(root, new
                { pid = Environment.ProcessId, hwnd = Handle.ToInt64(), width = Bounds.Width, height = Bounds.Height, label, seed = _seed, lifetimeSeconds,
                    maximumAnimatedFrame = _maximumAnimatedFrame, barcodeFrameDivisor = sourceReference ? 1 : BarcodeFrameDivisor(lifetimeSeconds),
                    sourceIdRange = sourceReference ? ReferenceSourceIdRange : SourceIdRange, timerIntervalMilliseconds = TimerIntervalMilliseconds,
                    recipe = microphone ? ReplayCalibrationRun.DualLiveFixture : namedEndpoint != null ? NamedCalibrationTone.Recipe : videoOnly ? VideoOnlyRecipe : sourceReference ? CalibrationSourceReference.Policy : "GDI texture320x180-nearest-scale; static/translation/cut-every15frames; barcode=frame/divisor-bounded25000; chirp48k-stereo16bit-1200peak", startedUtc = DateTime.UtcNow });
            };
        }
        protected override void OnPaint(Forms.PaintEventArgs e)
        {
            base.OnPaint(e);
            if (_handoff?.DrawPrompt(e.Graphics, ClientRectangle) == true)
            {
                return;
            }
            e.Graphics.InterpolationMode = Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            int mode = _label[^1] - '0';
            int shift = mode == 1 ? 0 : mode == 2 ? _frame * 7 % Width : (_frame / 15 * 173) % Width;
            e.Graphics.DrawImage(_texture, new Drawing.Rectangle(shift - Width, 0, Width, Height));
            e.Graphics.DrawImage(_texture, new Drawing.Rectangle(shift, 0, Width, Height));
            e.Graphics.FillRectangle(Drawing.Brushes.Black, 0, 0, 850, 96);
            int id = _seed * 256 + (mode == 1 ? 0 : _sourceReference ? _frame : BarcodeOffset(_frame, _lifetimeSeconds));
            for (int bit = 0; bit < 24; bit++)
            {
                bool white = (id & (1 << bit)) != 0;
                e.Graphics.FillRectangle(white ? Drawing.Brushes.White : Drawing.Brushes.Black, 16 + bit * 24, 8, 24, 24);
                e.Graphics.FillRectangle(white ? Drawing.Brushes.Black : Drawing.Brushes.White, 16 + bit * 24, 32, 24, 24);
            }
            e.Graphics.DrawString("F10 calibration " + _label + "  frame " + id, Forms.SystemInformation.MenuFont, Drawing.Brushes.White, 16, 64);
        }
        protected override void Dispose(bool disposing)
        {
            try
            {
                if (disposing)
                {
                    _timer.Stop();
                    try { try {_tone?.Dispose();_presentation?.Dispose();}finally{_reference?.Dispose();} }
                    finally {
                        _paints?.Dispose();_prePaints?.Dispose();_sound?.Stop();_sound?.Dispose();_wave?.Dispose();_texture.Dispose();_timer.Dispose();
                        if(_nativeReference)
                        {
                            using var process=Process.GetCurrentProcess();double cpu=process.TotalProcessorTime.TotalMilliseconds;
                            if(!double.IsFinite(cpu)||cpu<0||_armCpu.HasValue&&cpu<_armCpu.Value||process.PeakWorkingSet64<=0)
                            {
                                throw new IOException("Unknown whole-fixture CPU coverage");
                            }
                            // Diagnostic only, read after fixture closure: no readiness
                            // signal or rename that a sampler-held leaf could block.
                            File.WriteAllBytes(Path.Combine(_root,"source-pre-admission.json"),CalibrationReferencePhase.DiagnosticSummaryBytes(new{qualified=false,preRows = _preRows,preMaximumSeconds = _preMaximumSeconds,armQpc = _armQpc,
                                preAdmissionCsvBytes=_preBudget?.Bytes,qualificationArmAttempted=_armQpc>0,phaseCpuBoundaryMeasured=_armCpu.HasValue,audioReferenceReady=_reference!=null,nativeObserverCreated=_presentation!=null,
                                processCpuTotalMilliseconds=cpu,preArmProcessCpuMilliseconds=_armCpu??cpu,armedAttemptProcessCpuMilliseconds=_armCpu.HasValue?cpu-_armCpu.Value:(double?)null,
                                processPeakWorkingSetBytes=process.PeakWorkingSet64,seconds=_clock.Elapsed.TotalSeconds,
                                coverage="CPU from process birth through final Form.Dispose observation,including pre-arm/GDI/audio/native/cleanup;post-observation exit tail unmeasured,not zero. Peak whole process as observed;GPU unmeasured. No isolated-cost subtraction."}));
                        }
                    }
                }
            }
            finally { base.Dispose(disposing); }
        }
    }
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
}
