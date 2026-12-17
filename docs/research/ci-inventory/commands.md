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
| 8 | portable | 50 | `dotnet build tests/Metrics -c Release` |
| 8 | portable | 51 | `python3 -B -m unittest discover -s tests -p test_quality_metrics.py -v` |
| 8 | portable | 52 | `python3 -B tests/quality_metrics.py` |
| 9 | shared | 60 | `actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7.0.1` |
| 10 | shared | 63 | `actions/setup-dotnet@a98b56852c35b8e3190ac28c8c2271da59106c68 # v6.0.0` |
| 11 | shared | 67 | `dotnet restore projects/F10Recorder.Desktop/F10Recorder.Desktop.csproj --locked-mode` |
| 12 | shared | 69 | `dotnet build projects/F10Recorder.Desktop/F10Recorder.Desktop.csproj -c Release --no-restore -p:ContinuousIntegrationBuild=true` |
| 13 | shared | 71 | `dotnet run --project tests/Guards -c Release` |
| 14 | shared | 73 | `dotnet restore projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj --locked-mode` |
| 15 | shared | 75 | `dotnet build projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-restore -p:ContinuousIntegrationBuild=true` |
| 16 | storage | 79 | `python -m unittest discover -s tests -p test_recording_launch_coverage.py -v` |
| 16 | storage | 81 | `python -m unittest discover -s tests -p test_window_measurement.py -v` |
| 16 | storage | 83 | `python -m unittest discover -s tests -p 'test_artifact_*.py' -v` |
| 16 | storage | 85 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --recording-footprint-checks artifacts/recording-footprint-ci` |
| 16 | storage | 87 | `python tests/review-trial-copies.py artifacts/recording-footprint-ci/pass --verify-source artifacts/recording-footprint-ci/fixture` |
| 16 | storage | 89 | `python tests/review-trial-copies.py artifacts/recording-footprint-ci/interrupted` |
| 16 | storage | 91 | `python tests/review-trial-copies.py artifacts/recording-footprint-ci/partial --verify-source artifacts/recording-footprint-ci/fixture` |
| 17 | calibration | 114 | `python -m unittest discover -s tests -p test_confirmation_package.py -v` |
| 18 | calibration | 124 | `./tests/replay-confirmation-pure-checks.ps1 -Plan -Scope $scope -Root $output -Sdk $sdk -AssemblyPath $assembly` |
| 18 | calibration | 125 | `./tests/replay-confirmation-pure-checks.ps1 -Scope $scope -Root $output -Sdk $sdk -AssemblyPath $assembly` |
| 19 | desktop | 127 | `dotnet restore projects/F10Recorder.MigrationTests/F10Recorder.MigrationTests.csproj --locked-mode -p:NuGetAudit=true -p:NuGetAuditMode=all` |
| 20 | desktop | 129 | `dotnet build projects/F10Recorder.MigrationTests/F10Recorder.MigrationTests.csproj -c Release --no-restore -p:ContinuousIntegrationBuild=true` |
| 21 | desktop | 136 | `dotnet run --project projects/F10Recorder.MigrationTests/F10Recorder.MigrationTests.csproj -c Release --no-build -- "$output/normal" --profile-entry-ui` |
| 21 | desktop | 138 | `./tests/verify-profile-entry-report.ps1 -ReportPath "$output/normal/verification.json" -RunExitCode $normalExit -Mode Normal` |
| 21 | desktop | 139 | `dotnet run --project projects/F10Recorder.MigrationTests/F10Recorder.MigrationTests.csproj -c Release --no-build -- "$output/sensitivity" --profile-entry-ui --sensitivity-control` |
| 21 | desktop | 141 | `./tests/verify-profile-entry-report.ps1 -ReportPath "$output/sensitivity/verification.json" -RunExitCode $controlExit -Mode Sensitivity` |
| 22 | desktop | 144 | `dotnet run --project projects/F10Recorder.MigrationTests/F10Recorder.MigrationTests.csproj -c Release --no-build -- artifacts/storage-controls-ci --storage-controls-ui` |
| 23 | desktop | 146 | `dotnet run --project projects/F10Recorder.MigrationTests/F10Recorder.MigrationTests.csproj -c Release --no-build -- artifacts/storage-notice-ci --storage-notice-ui` |
| 24 | desktop | 148 | `dotnet run --project projects/F10Recorder.MigrationTests/F10Recorder.MigrationTests.csproj -c Release --no-build -- artifacts/playback-ui-ci --playback-ui` |
| 25 | desktop | 150 | `dotnet run --project projects/F10Recorder.MigrationTests/F10Recorder.MigrationTests.csproj -c Release --no-build -- artifacts/microphone-ui-ci --microphone-ui` |
| 26 | desktop | 152 | `dotnet run --project projects/F10Recorder.MigrationTests/F10Recorder.MigrationTests.csproj -c Release --no-build -- artifacts/microphone-worker-ci --microphone-worker` |
| 27 | desktop | 154 | `dotnet run --project projects/F10Recorder.MigrationTests/F10Recorder.MigrationTests.csproj -c Release --no-build -- artifacts/replay-actions-ci --replay-action-checks` |
| 28 | worker | 158 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-ownership artifacts/replay-ownership-ci` |
| 29 | worker | 166 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-manifest-stream artifacts/replay-manifest-ci` |
| 30 | worker | 168 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-output-validation artifacts/replay-output-ci` |
| 31 | calibration | 170 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-issue14-checks artifacts/replay-exact-admission-ci` |
| 32 | calibration | 175 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-publication-checks artifacts/replay-publication-ci` |
| 33 | calibration | 181 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-foreground-checks artifacts/replay-resource-ci` |
| 34 | calibration | 183 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-capture-evidence-checks artifacts/replay-capture-evidence-ci` |
| 35 | calibration | 185 | `./tests/replay-worker-latency-controller-checks.ps1` |
| 36 | worker | 187 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-staging-admission-checks artifacts/replay-staging-admission-ci` |
| 37 | worker | 189 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --staged-process-checks` |
| 38 | calibration | 191 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-startup-checks artifacts/replay-startup-ci` |
| 39 | calibration | 193 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-fixture-publication-checks artifacts/replay-fixture-publication-ci` |
| 40 | storage | 195 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-storage-races artifacts/replay-storage-races-ci` |
| 41 | calibration | 197 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-snapshot-inventory-checks artifacts/replay-snapshot-inventory-ci` |
| 42 | calibration | 199 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-frozen-history-checks artifacts/replay-frozen-history-ci` |
| 43 | calibration | 201 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-archive-checks artifacts/replay-archive-ci` |
| 44 | calibration | 203 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-timing-checks artifacts/replay-sampler-timing-ci` |
| 45 | calibration | 205 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-model-checks artifacts/replay-model-ci` |
| 46 | calibration | 207 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-duration-admission-checks` |
| 47 | calibration | 209 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-catalog-checks artifacts/replay-catalog-ci` |
| 48 | audio | 211 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --playback-storage artifacts/playback-storage-ci` |
| 49 | audio | 213 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --playback-acquisition-checks artifacts/playback-acquisition-ci` |
| 50 | storage | 215 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-volume-reservations artifacts/replay-volume-ci` |
| 51 | storage | 217 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-storage-contention artifacts/replay-contention-ci` |
| 52 | storage | 219 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-calibration-phase-checks artifacts/replay-phases-ci` |
| 53 | storage | 221 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-storage-safety artifacts/replay-storage-safety-ci` |
| 54 | storage | 223 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-storage-runtime artifacts/replay-storage-runtime-ci` |
| 55 | storage | 225 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-retirement artifacts/replay-retirement-ci` |
| 56 | storage | 227 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-storage-host-resume artifacts/replay-storage-host-resume-ci` |
| 57 | worker | 231 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --replay-producer-recovery artifacts/replay-producer-recovery-ci` |
| 58 | worker | 239 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --capture-status artifacts/capture-status-ci` |
| 59 | audio | 241 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --playback-packets artifacts/playback-packets-ci` |
| 60 | audio | 243 | `dotnet run --project projects/F10Recorder.LoopbackChecks/F10Recorder.LoopbackChecks.csproj -c Release -p:ContinuousIntegrationBuild=true -- artifacts/loopback-recovery-ci` |
| 61 | audio | 245 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --playback-switch-recovery-controls artifacts/playback-recovery-catalog-ci` |
| 62 | audio | 247 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --playback-recovery-check artifacts/playback-recovery-ci` |
| 63 | audio | 249 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --playback-recovery-monitor-check artifacts/playback-monitor-ci` |
| 64 | worker | 251 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --profile-status-transport artifacts/profile-status-transport-ci` |
| 65 | worker | 255 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --apply-acknowledgements artifacts/apply-acknowledgements-ci` |
| 65 | worker | 257 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --apply-acknowledgements artifacts/apply-acknowledgements-control-ci --sensitivity-control` |
| 66 | worker | 268 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --engine-capabilities artifacts/engine-capabilities-ci` |
| 66 | worker | 270 | `dotnet run --project projects/F10Recorder.WorkerChecks/F10Recorder.WorkerChecks.csproj -c Release --no-build -- --engine-capabilities artifacts/engine-capabilities-control-ci --sensitivity-control` |
| 67 | shared | 280 | `./tests/verification-launch-checks.ps1` |
| 68 | calibration | 284 | `python -m unittest discover -s tests -p test_experiment_contract.py -v` |
| 68 | calibration | 286 | `./tests/experiment-runtime-checks.ps1` |
| 69 | calibration | 290 | `python -m unittest discover -s tests -p test_pilot_collector.py -v` |
| 70 | storage | 295 | `./tests/pilot-storage-launch-checks.ps1` |
| 70 | storage | 299 | `./tests/pilot-storage.ps1 -Checks -NoBuild -Sdk (Get-Command dotnet).Source -AssemblyPath $assembly -ExpectedAssemblySha256 $assemblySha256` |
| 71 | storage | 306 | `./tests/pilot-storage.ps1 -Plan -ProcessChecks -Sdk (Get-Command dotnet).Source -AssemblyPath $assembly -ExpectedAssemblySha256 $assemblySha256` |
| 71 | storage | 307 | `./tests/pilot-storage.ps1 -ProcessChecks -NoBuild -Sdk (Get-Command dotnet).Source -AssemblyPath $assembly -ExpectedAssemblySha256 $assemblySha256` |
