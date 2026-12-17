# Commands in workflow order

| Step | Proposal | Line | Action or command |
| --- | --- | --- | --- |
| 1 | portable | 27 | `actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7.0.1` |
| 2 | portable | 31 | `actions/setup-dotnet@a98b56852c35b8e3190ac28c8c2271da59106c68 # v6.0.0` |
| 3 | portable | 36 | `python3 -B tests/lint_csharp.py` |
| 3 | portable | 37 | `python3 -B -m unittest discover -s tests -p test_lint_csharp.py -v` |
| 4 | portable | 39 | `dotnet restore projects/F10Recorder.CoreChecks/F10Recorder.CoreChecks.csproj --locked-mode` |
| 5 | portable | 41 | `dotnet run --project projects/F10Recorder.CoreChecks/F10Recorder.CoreChecks.csproj -c Release --no-restore -p:ContinuousIntegrationBuild=true -- artifacts/core-checks-ci` |
| 6 | portable | 43 | `python3 -m unittest discover -s tests -p 'test_artifact_*.py' -v` |
| 7 | portable | 45 | `python3 -I -B -m unittest discover -s .github/scripts -p 'test_codex_review.py' -v` |
| 8 | shared | 52 | `actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7.0.1` |
| 9 | shared | 55 | `actions/setup-dotnet@a98b56852c35b8e3190ac28c8c2271da59106c68 # v6.0.0` |
| 10 | shared | 59 | `dotnet restore projects/F10Recorder.Desktop/F10Recorder.Desktop.csproj --locked-mode` |
| 11 | shared | 61 | `dotnet build projects/F10Recorder.Desktop/F10Recorder.Desktop.csproj -c Release --no-restore -p:ContinuousIntegrationBuild=true` |
| 12 | shared | 63 | `dotnet run --project tests/Guards -c Release` |
| 13 | shared | 65 | `dotnet restore projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj --locked-mode` |
| 14 | shared | 67 | `dotnet build projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-restore -p:ContinuousIntegrationBuild=true` |
| 15 | storage | 71 | `python -m unittest discover -s tests -p test_recording_launch_coverage.py -v` |
| 15 | storage | 73 | `python -m unittest discover -s tests -p test_window_measurement.py -v` |
| 15 | storage | 75 | `python -m unittest discover -s tests -p 'test_artifact_*.py' -v` |
| 15 | storage | 77 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --recording-footprint-checks artifacts/recording-footprint-ci` |
| 15 | storage | 79 | `python tests/review-trial-copies.py artifacts/recording-footprint-ci/pass --verify-source artifacts/recording-footprint-ci/fixture` |
| 15 | storage | 81 | `python tests/review-trial-copies.py artifacts/recording-footprint-ci/interrupted` |
| 15 | storage | 83 | `python tests/review-trial-copies.py artifacts/recording-footprint-ci/partial --verify-source artifacts/recording-footprint-ci/fixture` |
| 16 | calibration | 106 | `python -m unittest discover -s tests -p test_confirmation_package.py -v` |
| 17 | calibration | 116 | `./tests/replay-confirmation-pure-checks.ps1 -Plan -Scope $scope -Root $output -Sdk $sdk -AssemblyPath $assembly` |
| 17 | calibration | 117 | `./tests/replay-confirmation-pure-checks.ps1 -Scope $scope -Root $output -Sdk $sdk -AssemblyPath $assembly` |
| 18 | desktop | 119 | `dotnet restore projects/F10Recorder.MigrationTests/F10Recorder.MigrationTests.csproj --locked-mode -p:NuGetAudit=true -p:NuGetAuditMode=all` |
| 19 | desktop | 121 | `dotnet build projects/F10Recorder.MigrationTests/F10Recorder.MigrationTests.csproj -c Release --no-restore -p:ContinuousIntegrationBuild=true` |
| 20 | desktop | 128 | `dotnet run --project projects/F10Recorder.MigrationTests/F10Recorder.MigrationTests.csproj -c Release --no-build -- "$output/normal" --profile-entry-ui` |
| 20 | desktop | 130 | `./tests/verify-profile-entry-report.ps1 -ReportPath "$output/normal/verification.json" -RunExitCode $normalExit -Mode Normal` |
| 20 | desktop | 131 | `dotnet run --project projects/F10Recorder.MigrationTests/F10Recorder.MigrationTests.csproj -c Release --no-build -- "$output/sensitivity" --profile-entry-ui --sensitivity-control` |
| 20 | desktop | 133 | `./tests/verify-profile-entry-report.ps1 -ReportPath "$output/sensitivity/verification.json" -RunExitCode $controlExit -Mode Sensitivity` |
| 21 | desktop | 136 | `dotnet run --project projects/F10Recorder.MigrationTests/F10Recorder.MigrationTests.csproj -c Release --no-build -- artifacts/storage-controls-ci --storage-controls-ui` |
| 22 | desktop | 138 | `dotnet run --project projects/F10Recorder.MigrationTests/F10Recorder.MigrationTests.csproj -c Release --no-build -- artifacts/storage-notice-ci --storage-notice-ui` |
| 23 | desktop | 140 | `dotnet run --project projects/F10Recorder.MigrationTests/F10Recorder.MigrationTests.csproj -c Release --no-build -- artifacts/playback-ui-ci --playback-ui` |
| 24 | desktop | 142 | `dotnet run --project projects/F10Recorder.MigrationTests/F10Recorder.MigrationTests.csproj -c Release --no-build -- artifacts/microphone-ui-ci --microphone-ui` |
| 25 | desktop | 144 | `dotnet run --project projects/F10Recorder.MigrationTests/F10Recorder.MigrationTests.csproj -c Release --no-build -- artifacts/microphone-worker-ci --microphone-worker` |
| 26 | desktop | 146 | `dotnet run --project projects/F10Recorder.MigrationTests/F10Recorder.MigrationTests.csproj -c Release --no-build -- artifacts/replay-actions-ci --replay-action-checks` |
| 27 | worker | 150 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-ownership artifacts/replay-ownership-ci` |
| 28 | worker | 158 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-manifest-stream artifacts/replay-manifest-ci` |
| 29 | worker | 160 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-output-validation artifacts/replay-output-ci` |
| 30 | calibration | 162 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-issue14-checks artifacts/replay-exact-admission-ci` |
| 31 | calibration | 167 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-publication-checks artifacts/replay-publication-ci` |
| 32 | calibration | 173 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-foreground-checks artifacts/replay-resource-ci` |
| 33 | calibration | 175 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-capture-evidence-checks artifacts/replay-capture-evidence-ci` |
| 34 | calibration | 177 | `./tests/replay-worker-latency-controller-checks.ps1` |
| 35 | worker | 179 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-staging-admission-checks artifacts/replay-staging-admission-ci` |
| 36 | worker | 181 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --staged-process-checks` |
| 37 | calibration | 183 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-startup-checks artifacts/replay-startup-ci` |
| 38 | calibration | 185 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-fixture-publication-checks artifacts/replay-fixture-publication-ci` |
| 39 | storage | 187 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-storage-races artifacts/replay-storage-races-ci` |
| 40 | calibration | 189 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-snapshot-inventory-checks artifacts/replay-snapshot-inventory-ci` |
| 41 | calibration | 191 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-frozen-history-checks artifacts/replay-frozen-history-ci` |
| 42 | calibration | 193 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-archive-checks artifacts/replay-archive-ci` |
| 43 | calibration | 195 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-timing-checks artifacts/replay-sampler-timing-ci` |
| 44 | calibration | 197 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-model-checks artifacts/replay-model-ci` |
| 45 | calibration | 199 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-duration-admission-checks` |
| 46 | calibration | 201 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-catalog-checks artifacts/replay-catalog-ci` |
| 47 | audio | 203 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --playback-storage artifacts/playback-storage-ci` |
| 48 | audio | 205 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --playback-acquisition-checks artifacts/playback-acquisition-ci` |
| 49 | storage | 207 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-volume-reservations artifacts/replay-volume-ci` |
| 50 | storage | 209 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-storage-contention artifacts/replay-contention-ci` |
| 51 | storage | 211 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-phase-checks artifacts/replay-phases-ci` |
| 52 | storage | 213 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-storage-safety artifacts/replay-storage-safety-ci` |
| 53 | storage | 215 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-storage-runtime artifacts/replay-storage-runtime-ci` |
| 54 | storage | 217 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-retirement artifacts/replay-retirement-ci` |
| 55 | storage | 219 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-storage-host-resume artifacts/replay-storage-host-resume-ci` |
| 56 | worker | 223 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-producer-recovery artifacts/replay-producer-recovery-ci` |
| 57 | worker | 231 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --capture-status artifacts/capture-status-ci` |
| 58 | audio | 233 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --playback-packets artifacts/playback-packets-ci` |
| 59 | audio | 235 | `dotnet run --project projects/F10Recorder.LoopbackChecks/F10Recorder.LoopbackChecks.csproj -c Release -p:ContinuousIntegrationBuild=true -- artifacts/loopback-recovery-ci` |
| 60 | audio | 237 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --playback-switch-recovery-controls artifacts/playback-recovery-catalog-ci` |
| 61 | audio | 239 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --playback-recovery-check artifacts/playback-recovery-ci` |
| 62 | audio | 241 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --playback-recovery-monitor-check artifacts/playback-monitor-ci` |
| 63 | worker | 243 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --profile-status-transport artifacts/profile-status-transport-ci` |
| 64 | worker | 247 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --apply-acknowledgements artifacts/apply-acknowledgements-ci` |
| 64 | worker | 249 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --apply-acknowledgements artifacts/apply-acknowledgements-control-ci --sensitivity-control` |
| 65 | worker | 260 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --engine-capabilities artifacts/engine-capabilities-ci` |
| 65 | worker | 262 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --engine-capabilities artifacts/engine-capabilities-control-ci --sensitivity-control` |
| 66 | shared | 272 | `./tests/verification-launch-checks.ps1` |
| 67 | calibration | 276 | `python -m unittest discover -s tests -p test_experiment_contract.py -v` |
| 67 | calibration | 278 | `./tests/experiment-runtime-checks.ps1` |
| 68 | calibration | 282 | `python -m unittest discover -s tests -p test_pilot_collector.py -v` |
| 69 | storage | 287 | `./tests/pilot-storage-launch-checks.ps1` |
| 69 | storage | 291 | `./tests/pilot-storage.ps1 -Checks -NoBuild -Sdk (Get-Command dotnet).Source -AssemblyPath $assembly -ExpectedAssemblySha256 $assemblySha256` |
| 70 | storage | 298 | `./tests/pilot-storage.ps1 -Plan -ProcessChecks -Sdk (Get-Command dotnet).Source -AssemblyPath $assembly -ExpectedAssemblySha256 $assemblySha256` |
| 70 | storage | 299 | `./tests/pilot-storage.ps1 -ProcessChecks -NoBuild -Sdk (Get-Command dotnet).Source -AssemblyPath $assembly -ExpectedAssemblySha256 $assemblySha256` |
