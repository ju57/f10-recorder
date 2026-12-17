#nullable enable
namespace F10Recorder;

internal static partial class ReplayCalibrationCatalogChecks
{
    static void CheckExactAudioCuts(Action<string, bool> check)
    {
        var info = new ReplaySessionInfo("source", "manifest", 60, 20, 60, "h264_nvenc", ".ts", true, true);
        void Cut(string name, double origin, double start, double seconds, long first, long stop)
        {
            foreach (var layout in new[] { AudioTrackLayout.Mixed, AudioTrackLayout.Separate })
            {
                var args = ReplayExactExport.Arguments(info with
                {
                    TrackLayout = layout
                },
                    new(start, start + seconds, seconds), origin, "concat", "out");
                string filter = args[args.IndexOf("-af") + 1];
                var suffix = FormattableString.Invariant($"aselect=concatdec_select,asettb=1/48000,atrim=start_pts={first}:end_pts={stop},asetpts=PTS-{first}");
                check($"exact-{layout}-{name}", filter.EndsWith(suffix, StringComparison.Ordinal) &&
                    filter.Contains("8589934592") == (origin == 0 && start < 1) &&
                    args.Contains("0:a:1") == (layout == AudioTrackLayout.Separate));
            }
        }
        Cut("T01", 5.983333, 6.0716737, 60, 4240, 2884240);
        Cut("before-half", 0, .0883436, 60, 4240, 2884240);
        Cut("after-half", 0, .0883438, 60, 4241, 2884241);
        Cut("half", 0, .00003125, 60, 2, 2880002);
        Cut("near-zero", 0, .000001, 60, 0, 2880000);
        Cut("fractional-length", 0, .000009, 1.000009, 0, 48000);
        var silent = ReplayExactExport.Arguments(info with
        {
            RecordAudio = false
        },
            new(0, 60, 60), 0, "concat", "out");
        check("exact-video-only", silent.Contains("-an") && !silent.Contains("-af"));
    }
}
