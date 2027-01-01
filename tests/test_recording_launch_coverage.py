"""Inventory maintained direct recording boundaries; fixtures that never open a device are named explicitly."""
import re
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
WORKER = ROOT / "projects/F10Recorder.WorkerChecks"
SELECTORS = re.compile(r"(?:--replay-(?:worker-latency-pilot-run|calibration-run|calibration-startup)|--pacing)\b|Start-Process[^\n]*F10Recorder\.Desktop")
DIRECT_CAPTURE = re.compile(r"new\s+CaptureSession\s*\(")
LAUNCHERS = {
    "replay-worker-latency-pilot.ps1": "managed ordinary worker",
    "replay-acceptance-pair.ps1": "managed ordinary worker",
    "replay-calibration.ps1": "managed calibration",
    "replay-composite-calibration.ps1": "managed calibration",
    "window-storage-owner.ps1": "bound selected-window controller with explicit foreground release",
    "replay-confirmation-owner.ps1": "sealed outer controller and managed calibration",
    "confirmation-controller/ProcessController.UnheldControls.ps1": "command-line identity matching only",
    "frame-pacing.ps1": "managed controlled-source frame pacing",
    "game-benchmark.ps1": "experiment contract and bounded guarded operator commands",
}
CAPTURE = {
    "WindowMeasurement.cs": "guarded owned window, coded system audio playback and loopback, private retained export",
    "WindowPrivacyChecks.cs": "guarded owned-window video, system audio only in explicit --window-av-checks, no desktop",
    "ReplayCalibrationRun.cs": "guarded calibration",
    "ReplayCalibrationStartup.cs": "managed startup capture",
    "FramePacingChecks.cs": "managed frame pacing",
    "SecurityChecks.cs": "guarded live system audio; remaining security cases synthetic",
    "ReplayManifestSoftwareChecks.cs": "software capture fixture",
    "ReplayIntegrationChecks.cs": "software capture fixture",
    "ReplayStorageRuntimeChecks.cs": "runtime storage fixtures",
}


def check_registered(files, pattern, registry):
    actual = {name for name, source in files.items() if pattern.search(source)}
    if actual != set(registry):
        raise AssertionError(f"Unreviewed recording boundary or stale registration: {actual ^ set(registry)}")


class RecordingBoundaryChecks(unittest.TestCase):
    def test_notice_measurement_cannot_select_a_ui_destination(self):
        source = (WORKER.parent / "F10Recorder.MigrationTests" / "Program.cs").read_text()
        main = source.split("static int Main(string[] args)", 1)[1]
        self.assertRegex(main, r"^\s*\{\s*if \(NoticeFixture.IsMeasurementCommand\(args\)\)")
        self.assertLess(main.index("return NoticeFixture.RunMeasurement(args);"), main.index("--target-notice-ui"))

    def test_minimize_selector_checked_before_other_dispatch(self):
        source = (WORKER / "Program.cs").read_text().split("internal static int Main(string[] args)", 1)[1]
        self.assertRegex(source, r"^\s*\{\s*if \(IsFunctionalWindowCommand\(args\)\)")
        self.assertLess(source.index("if (!TryFunctionalRoot(args,"), source.index("return 2;"))
        self.assertLess(source.index("return 2;"), source.index("WindowPrivacyChecks.Run("))
        self.assertLess(source.index("return 2;"), source.index("WindowMeasurement.Run("))

    def test_controller_owns_descendants_before_launch(self):
        for name, launch in (("WindowMeasurement.cs", "Process.Start(start)"),
                             ("WindowPrivacyChecks.cs", "fixture = !screenshots")):
            source = (WORKER / name).read_text()
            self.assertLess(source.index("FunctionalWatchdog.Start("), source.index(launch))
            self.assertIn("watch.Arm(source.StopCapture)", source)
            self.assertIn("trial.ConfirmStopped(session.CaptureProducerAbsent && session.HasExited, expected, "
                          "target.Read().Phase)", " ".join(source.split()))
            self.assertLess(source.index("trial.ConfirmStopped("), source.index("watch.Arm(null)"))

    def test_minimize_uses_only_the_guarded_standalone_path(self):
        source = (WORKER / "WindowPrivacyChecks.cs").read_text()
        branch = source[source.index("if (minimizeOnly)"):source.index("RecordingProfile.Load(data)")]
        self.assertIn('Observe(owned, "minimize", CapturePhase.TargetMinimized)', branch)
        self.assertIn("return 0;", branch)
        self.assertLess(source.index("footprint.Begin("), source.index("fixture = !screenshots"))
        self.assertLess(source.index("children.Add(fixture)"), source.index("if (minimizeOnly)"))
        self.assertLess(source.index("if (minimizeOnly)"), source.index("worker = Start("))
        ordered = ["trial.BeginCapture()", "new CaptureSession(", "session?.StopCapture()",
                   "session.CaptureExitCode == 0", "trial.ConfirmStopped("]
        self.assertEqual(sorted(map(source.index, ordered)), list(map(source.index, ordered)))

    def test_lost_window_can_only_attempt_a_vetoed_identity_check(self):
        source = " ".join((WORKER / "WindowPrivacyChecks.cs").read_text().split())
        self.assertEqual(len(DIRECT_CAPTURE.findall(source)), 2)
        self.assertIn("if (live) { Guard(); trial.BeginCapture(); } using var session = live ? new CaptureSession(", source)
        self.assertIn("if (!live && !screenshots) { CheckRejectedLaunch(target, current, expected); }", source)
        rejected = source.split("void CheckRejectedLaunch(", 1)[1]
        guard = 'Check(selector == "--window-identity-checks" && !config.SystemAudio && !live && !screenshots,'
        self.assertIn(guard, rejected.split("new CaptureSession(", 1)[0])
        self.assertIn("new CaptureSession(config, root, false, () => true, original, "
                      "() => binding.CheckLaunch(original, target.Read(), capture, attempt), "
                      "beforeLaunch: _ => throw new IOException(", rejected)

    def test_selected_window_lifetime_and_limits(self):
        source = " ".join((WORKER / "WindowMeasurement.cs").read_text().split())
        for launch in ("Process.Start(start)", "new WindowTones(", "new CaptureSession("):
            self.assertLess(source.index("footprint.Begin("), source.index(launch))
        self.assertIn("while (!stopping.Wait(30)) { Check(); }", source)
        self.assertIn("while (!save.Completion.Wait(30)) { Check(); }", source)
        steps = [
            "cache.StopWindowAcquisitionAsync(id, lost)",
            "while (!stopping.Wait(30)) { Check(); }",
            "Require(session.CaptureProducerAbsent && session.HasExited && !target.Read().Available",
            "Require(playbackBeforeStop && session.ContinuousPlayback",
            "cache.ConfirmStoppedHistory(id)",
            "cache.TrySave(id,",
        ]
        for earlier, later in zip(steps, steps[1:]):
            self.assertLess(source.index(earlier), source.index(later))
        self.assertIn("session.CaptureExitCode == 0", source)
        self.assertIn("_finish.Wait(TimeSpan.FromSeconds(", source)

    def test_inventory(self):
        tests = ROOT / "tests"
        check_registered({p.relative_to(tests).as_posix():p.read_text(encoding="utf-8-sig")
                          for p in tests.rglob("*.ps1")}, SELECTORS, LAUNCHERS)
        check_registered({p.name:p.read_text(encoding="utf-8-sig") for p in WORKER.glob("*.cs")}, DIRECT_CAPTURE, CAPTURE)

    def test_unregistered_producer_is_rejected(self):
        with self.assertRaisesRegex(AssertionError, "new-launcher"):
            check_registered({"new-launcher":"--replay-calibration-run"}, SELECTORS, {})

    def test_window_owner_binds_one_or_six_before_launch(self):
        owner = (ROOT / "tests/window-storage-owner.ps1").read_text()
        launch = owner.index("--replay-calibration-run")
        for guard in ("$Plan -eq $Run", "$hash -cne $ExpectedPlanSha256",
                      "$a.effects.realPrimaryMonitor -ne $false", "!$a.effects.selectedFixtureWindow",
                      "$a.effects.fixture.foregroundHandoffs -ne $captures",
                      "$grant.approvedCaptures -ne $captures", "$grant.approvedPlanSha256 -cne $hash"):
            self.assertLess(owner.index(guard), launch)
        self.assertIn("ProcessController.Flow.ps1", owner[launch:])

    def test_native_window_owner_binds_the_fixture_and_both_dimensions_before_launch(self):
        owner = (ROOT / "tests/window-storage-owner.ps1").read_text()
        launch = owner.index("--replay-calibration-run")
        for guard in ("selected-window-native-1600x900-fresh-v2", "clientWidth -ne 1600",
                      "clientHeight -ne 900", "selector -cne '--replay-native-window-fixture'",
                      "width=1600:height=900:resize_mode=scale_aspect", "crop=1600:804:0:96"):
            self.assertLess(owner.index(guard), launch)
        arguments = (ROOT / "tests/confirmation-controller/ProcessController.Arguments.ps1").read_text()
        self.assertIn("selected-window-native-1600x900-fresh-v2", arguments)
        self.assertIn("--replay-native-window-fixture", arguments)
        self.assertIn("--replay-calibration-duration-fixture", arguments)

    def test_owner_checks_precede_launch_and_cover_wait(self):
        source = (ROOT / "tests/confirmation-controller/ProcessController.Flow.ps1").read_text()
        def verify(text):
            start = text.index("Assert-RecordingSpace $recordingStorage -Admission")
            launch = text.index("[Diagnostics.Process]::Start")
            loop = text.index("while(-not(Join-ControllerProcess")
            poll = text.index("Assert-RecordingSpace $recordingStorage\n", loop)
            closed = text.index("$owned.WaitForExit();", loop)
            self.assertTrue(start < launch < loop < poll < closed)
            self.assertIn("Write-RecordingInventory $recordingStorage", text)
        verify(source)
        with self.assertRaises(ValueError):
            verify(source.replace("Assert-RecordingSpace $recordingStorage\n",""))

    def test_managed_capture_and_save_wait_paths(self):
        pilot = (WORKER/"ReplayWorkerLatencyPilot.cs").read_text()
        cal = (WORKER/"ReplayCalibrationRun.cs").read_text()
        self.assertIn("RecordingFootprint.Declare(", pilot)
        self.assertLess(pilot.index("using var disk=footprint.Begin"), pilot.index("Directory.CreateDirectory(root);"))
        self.assertIn("disk.Poll();", pilot.split("void Guard(bool foreground = true)")[1].split("WorkerReply Call")[0])
        self.assertIn("RecordingFootprint.Declare(", cal)
        self.assertLess(cal.index("using var disk = footprint.Begin"), cal.index("using (var currentEndpoint = new LoopbackAudio())"))
        self.assertIn("sampler.RecordingDisk=disk",cal)
        for marker in ["while (!save.Completion.IsCompleted)", "while (!legacySave.Completion.IsCompleted)"]:
            self.assertIn("sampler.Check()",cal.split(marker)[1][:200])

    def test_pacing_and_startup(self):
        pacing=(WORKER/"FramePacingChecks.cs").read_text()
        self.assertLess(pacing.index("footprint.Begin"),pacing.index("new CaptureSession("))
        self.assertIn("while (!save.Completion.IsCompleted) { disk.PollOutput();",pacing)
        startup=(WORKER/"ReplayCalibrationStartup.cs").read_text()
        self.assertLess(startup.index("footprint.Begin"),startup.index("new LoopbackAudio("))
        self.assertIn("sampler.RecordingDisk=disk;",startup)

    def test_game_worker_protocol_matches_both_directions(self):
        source = (ROOT / "projects/F10Recorder.Windows/WorkerProtocol.cs").read_text()
        version = re.search(r"internal const int Version = (\d+);", source).group(1)
        game = (ROOT / "tests/game-benchmark.ps1").read_text()
        self.assertIn(f"$protocolVersion = {version}\n", game)
        self.assertIn("Version=$protocolVersion;", game)
        self.assertIn("$reply.Version -ne $protocolVersion", game)

    def test_game_admission_and_save_wait(self):
        game=(ROOT/"tests/game-benchmark.ps1").read_text()
        self.assertLess(game.rindex("Check-GameStorage -VerifyWorker"), game.index("$null = Call-Worker 'pause' (-not $capture)"))
        self.assertIn("Save-Replay -Observe {Check-GameStorage}",game)
        self.assertIn("Assert-ExperimentStorage -Plan $plan -Root $evidence",game)
        self.assertIn("Save-GameInventory $Label",game)
        self.assertIn("disk.PollOutput();", (WORKER/"SecurityChecks.cs").read_text())

    def test_worker_and_closed_queue_use_guard_before_producers(self):
        worker = (WORKER / "Program.cs").read_text()
        self.assertLess(worker.index("footprint.Begin("), worker.index("Check(soakSeconds)"))
        for marker in ("while (soak.Elapsed.TotalSeconds < soakSeconds)", "while (clock.Elapsed.TotalSeconds < 20)"):
            for body in worker.split(marker)[1:]:
                self.assertIn("soakDisk.PollOutput();", body[:100])
        queue = (WORKER / "ClosedQueueChecks.cs").read_text()
        self.assertLess(queue.index("footprint.Begin("), queue.index("RunCase(root,"))
        self.assertLess(queue.index("RunCase(root,"), queue.index("copies.Finish(true"))
        self.assertIn("disk.PollOutput();", queue)

    def test_calibration_plan_writers_declare_storage(self):
        for name in ("Issue14Calibration", "Issue14NativeContinuation", "ReplayProductionQualification"):
            text = (WORKER / (name + ".cs")).read_text()
            self.assertLess(text.index("RecordingFootprint.Declare("), text.index("Write(path, new { plan = p"))
