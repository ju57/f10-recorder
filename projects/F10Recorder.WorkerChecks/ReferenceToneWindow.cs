#nullable enable
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using Forms = System.Windows.Forms;

namespace F10Recorder;

internal static partial class ReplayCalibrationRun
{
    sealed class MeterWindow : Forms.Form
    {
        internal const int W = 600, H = 388;
        static readonly Color s_ground = Color.FromArgb(20, 20, 20), s_textColor = Color.FromArgb(242, 242, 242),
            s_muted = Color.FromArgb(184, 184, 184), s_signal = Color.FromArgb(118, 185, 0),
            s_caution = Color.FromArgb(232, 179, 90), s_rule = Color.FromArgb(61, 61, 61);
        readonly Forms.Timer _timer = new() { Interval = 80 };
        readonly Stopwatch _elapsed = new();
        readonly string _device;
        volatile MeterPoint? _point;
        volatile bool _cancelled;
        Thread? _owner;
        internal int ExitCode { get; private set; } = 3;

        internal MeterWindow(string root, string inputHash, string name)
        {
            _device = name;
            Text = "F10 · Microphone check";
            StartPosition = Forms.FormStartPosition.CenterScreen;
            AutoScaleMode = Forms.AutoScaleMode.None;
            FormBorderStyle = Forms.FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowIcon = false;
            ClientSize = new(W, H);
            BackColor = s_ground;
            DoubleBuffered = KeyPreview = true;
            var button = MeterButton();
            Controls.Add(button);
            void Stop()
            {
                _cancelled = true;
                button.Enabled = false;
                if (_owner == null || !_owner.IsAlive)
                {
                    Close();
                }
            }
            button.Click += (_, _) =>
            {
                if (_owner != null || _elapsed.Elapsed.TotalSeconds >= 30)
                {
                    Stop();
                    return;
                }
                _elapsed.Restart();
                SetStop(button);
                _owner = new Thread(() =>
                {
                    try
                    {
                        ExitCode = RunMeter(root, inputHash, p => _point = p, _elapsed, () => _cancelled);
                    }
                    catch (Exception error) { Console.Error.WriteLine(error.GetType().Name); }
                })
                {
                    Name = "F10 microphone meter"
                };
                _owner.SetApartmentState(ApartmentState.MTA);
                _owner.Start();
                Invalidate();
            };
            KeyDown += (_, e) =>
            {
                if (e.KeyCode == Forms.Keys.Escape)
                {
                    Stop();
                }
            };
            FormClosing += (_, e) =>
            {
                _cancelled = true;
                e.Cancel = _owner?.IsAlive == true;
            };
            Shown += (_, _) => { _elapsed.Start(); _timer.Start(); };
            _timer.Tick += (_, _) =>
            {
                if (_owner == null && _elapsed.Elapsed.TotalSeconds >= 30)
                {
                    Stop();
                }
                else if (_owner != null && !_owner.IsAlive)
                {
                    _owner.Join();
                    Close();
                }
                else if (_owner != null && _elapsed.Elapsed.TotalSeconds >= 20)
                {
                    Stop();
                }
                else
                {
                    Invalidate();
                }
            };
        }

        static Forms.Button MeterButton()
        {
            var button = new Forms.Button
            {
                Text = "Start",
                Bounds = new(W - 140, H - 62, 112, 40),
                BackColor = s_signal,
                ForeColor = s_ground,
                FlatStyle = Forms.FlatStyle.Flat,
                UseVisualStyleBackColor = false
            };
            button.FlatAppearance.BorderSize = 0;
            var font = new Font("Segoe UI Semibold", 15, GraphicsUnit.Pixel);
            button.Font = font;
            button.Disposed += (_, _) => font.Dispose();
            using var shape = new GraphicsPath();
            shape.AddRoundedRectangle(button.ClientRectangle, new Size(8, 8));
            button.Region = new Region(shape);
            return button;
        }

        static void SetStop(Forms.Button button)
        {
            button.Text = "Stop";
            button.BackColor = s_rule;
            button.ForeColor = s_textColor;
        }

        internal static void Preview(string path, MeterPoint? p)
        {
            using var bitmap = new Bitmap(W, H);
            using (var g = Graphics.FromImage(bitmap))
                Draw(g, "HyperX · Simulated microphone", p, p != null, false, 5);
            using var button = MeterButton();
            if (p != null)
            {
                SetStop(button);
            }
            button.DrawToBitmap(bitmap, button.Bounds);
            bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _cancelled = true;
                _timer.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override void OnPaint(Forms.PaintEventArgs e)
        {
            base.OnPaint(e);
            Draw(e.Graphics, _device, _point, _owner != null, _cancelled, (int)_elapsed.Elapsed.TotalSeconds);
        }

        internal static void Draw(Graphics g, string device, MeterPoint? p, bool running, bool stopping, int seconds)
        {
            g.Clear(s_ground);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            void Label(string value, int x, int y, int width, int size, Color color, bool bold = false, bool right = false)
            {
                using var font = new Font(bold ? "Segoe UI Semibold" : "Segoe UI", size, GraphicsUnit.Pixel);
                using var ink = new SolidBrush(color);
                using var format = new StringFormat
                {
                    Alignment = right ? StringAlignment.Far : StringAlignment.Near,
                    FormatFlags = StringFormatFlags.NoWrap,
                    Trimming = StringTrimming.EllipsisCharacter
                };
                g.DrawString(value, font, ink, new RectangleF(x, y, width, size + 12), format);
            }
            void Bar(int y, string title, string value, double fill, bool ok)
            {
                Color color = p == null ? s_muted : ok ? s_signal : s_caution;
                Label(title, 26, y, 350, 16, s_textColor, true);
                Label(value, 380, y - 2, 194, 18, color, true, true);
                using var brush = new SolidBrush(color);
                using var empty = new SolidBrush(s_rule);
                for (int i = 0; i < 34; i++)
                {
                    g.FillRectangle(i < Math.Round(34 * fill) ? brush : empty, 28 + i * 16, y + 31, 13, 12);
                }
            }
            Label("997 Hz microphone check", 24, 19, 400, 24, s_textColor, true);
            int left = Math.Max(0, (running ? 20 : 30) - seconds);
            Label(stopping ? "Stopping…" : running ? $"{left} s left" : $"Start within {left} s", 420, 26, 154, 14, s_muted, right: true);
            Label(device, 26, 56, 548, 14, s_muted);
            Bar(95, "997 Hz level   ·   minimum −60 dBFS", p?.MarkerDb is double db ? $"{db:F1} dBFS" : "—",
                Math.Clamp(((p?.MarkerDb ?? -90) + 90) / 90, 0, 1), p?.Loud == true);
            Bar(162, "997 Hz share   ·   minimum 10%", p == null ? "—" : $"{100 * p.Fraction:F2}%",
                Math.Clamp(p?.Fraction ?? 0, 0, 1), p is { Isolated: true, Fraction: >= .10 and <= 1.02 });
            string hint = stopping ? "Closing the microphone…" : !running ? "Play 997 Hz on your phone, then select Start." :
                p == null ? "Listening for the tone…" : !p.Loud ? "Move the phone speaker closer to the mic." :
                !p.Isolated ? "Other test tones detected. Keep the room quiet." :
                p.Consecutive == 0 ? "Adjust the angle and keep the room quiet." : "Hold the phone still at this volume.";
            Label(hint, 25, 234, 550, 19, s_textColor, true);
            Label(running ? $"{p?.Consecutive ?? 0} consecutive good readings   ·   Each lasts 0.8 seconds" :
                "Use a comfortable volume. The check lasts up to 20 seconds.", 26, 267, 548, 14, s_muted);
            Label("Levels only   ·   Esc to cancel", 26, 337, 395, 14, s_muted);
        }
    }
}
