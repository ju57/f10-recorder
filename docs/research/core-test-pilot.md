# Portable Core test pilot

Refs #118

**Keep CoreChecks and defer adding xUnit to CI.** Named discovery and failure
isolation helped with a small deterministic rule. Both runners caught the
same regression. Two examples do not justify migrating the integration
fixtures or maintaining another dependency graph yet.

## What failed

On Windows x64, SDK 10.0.401, Release, commit
`1412cded01a6d57a8087e8941aeda206b63735a3`, an unconfirmed worker join must
remain uncertain even if a later report claims success. In private copies of
[ReplayWorkerLifetime](../../projects/F10Recorder.Core/ReplayWorkerLifetime.cs)
I replaced the conditional transition from active to joined with an
unconditional write. The ordinary active-to-joined case should still pass.

| Observation | CoreChecks | xUnit on the isolated source |
| --- | --- | --- |
| Discovery | [Program](../../projects/F10Recorder.CoreChecks/Program.cs) calls the suite directly in the default and transport paths | VSTest listed both facts by method name and supports individual filters |
| Original | Full run exited 0 including the sticky uncertainty check | Two passed |
| Changed transition | Transport group stopped with an unhandled IOException at [the assertion](../../projects/F10Recorder.CoreChecks/ReplayWorkerLifetimeChecks.cs#L47), “A later report erased unconfirmed worker closure.” | Exit 1, UnconfirmedJoinStaysUnconfirmed expected False and got True at UnitTest1.cs line 12. ConfirmedJoinEndsActiveWork passed |
| Restored source | Tracked files stayed unchanged | Two passed again |

An initial incremental build after copying the older mutant returned two
passes. Force a rebuild after every swap. A green run alone cannot validate
that the faulty input was exercised.

## Coverage and cost

Coverlet's Cobertura report for the two original facts counted **7/8 lines
and 7/8 branches (87.5% each)** in the single Rule assembly. The missing
branch is the repeated Begin rejection and the missed line throws IOException.
These are instrumented Release sequence points and branch outcomes. Even full
branch coverage of Joined does not demonstrate every starting state or race.

The isolated source matched the original SHA-256
`197d885d666fc7d2773f29885e23f374c102c2e4d7edd6b92850c6607e22448e`.
The filter excludes test code and dependencies. No other Core files, actual
product assembly, CoreChecks execution, Windows, Desktop, worker processes,
native capture or qualification runs were measured. Those totals are unknown.
Use this as a reproducible sample only, with no percentage gate.

The [CoreChecks lock](../../projects/F10Recorder.CoreChecks/packages.lock.json)
has one project reference and no NuGet packages. The pilot added four direct
and ten transitive packages, one project reference and two private lock files
(4,069 and 66 bytes). The fresh package directory held 81,113,246 logical
bytes including archives, excluding HTTP cache and build outputs. No tracked
dependency or lock changes. Run times across these unequal suites would
not estimate CI savings.

For future adoption, budget a test project, locked restore, discovery and
result checks, collector configuration and report handling. Reference the real
Core project with reviewed internal access instead of maintaining a source
copy. Port one assertion group at a time and prove equivalent failure
sensitivity before considering removal. The two facts omit packet work,
index readers and diagnostic mutation in the existing suite. Keep those
fixtures and the [CI](../../.github/workflows/ci.yml) Ubuntu CoreChecks run,
Windows build, Guards and WorkerChecks independent. Native, audio and replay
qualification still require their dedicated harnesses. Downstream test and
CI planning can reuse the comparison without assuming a framework rollout.

## Reproduce

Use PowerShell 7 from a clean checkout of the candidate with the pinned SDK
on PATH and a fresh ignored directory. Obtain permission before restoring
packages. Use NuGet.org as the sole package source for the pilot.

```powershell
$root = "$PWD/artifacts/i118"
New-Item -ItemType Directory "$root/empty","$root/Rule" -Force | Out-Null
$env:DOTNET_CLI_HOME = "$root/home"
$env:NUGET_PACKAGES = "$root/packages"
$env:NUGET_HTTP_CACHE_PATH = "$root/http"
$env:NUGET_SCRATCH = "$root/temp"
$checks = 'projects/F10Recorder.CoreChecks'
$core = 'projects/F10Recorder.Core'
$file = 'ReplayWorkerLifetime.cs'
dotnet restore $checks --locked-mode --source "$root/empty"
dotnet run --project $checks -c Release --no-restore -p:ContinuousIntegrationBuild=true -- "$root/core"
foreach ($dir in $core,$checks,'src') {
    New-Item -ItemType Directory "$root/mutant/$dir" -Force | Out-Null
    Get-ChildItem "$dir/*" -File -Include *.cs,*.csproj,packages.lock.json |
        Copy-Item -Destination "$root/mutant/$dir"
}
$bad = "$root/mutant/$core/$file"
(Get-Content $bad -Raw).Replace('else Interlocked.CompareExchange(ref state, 2, 1);',
    'else Volatile.Write(ref state, 2);') | Set-Content $bad
dotnet restore "$root/mutant/$checks" --locked-mode --source "$root/empty"
dotnet run --project "$root/mutant/$checks" -c Release --no-restore -- "$root/failure" --transport-only
# Expect the specific exception above. Stop on any other failure.
Copy-Item "$core/$file" "$root/Rule"
Set-Location $root
dotnet new xunit -o XPilot --no-restore
```

Use the following files under that directory, replacing the template project
and test. The template supplies the package versions. The extra Rule library
keeps instrumentation separate from the test host.

`Rule/Rule.csproj`

~~~xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <InternalsVisibleTo Include="XPilot" />
  </ItemGroup>
</Project>
~~~

`XPilot/XPilot.csproj`

~~~xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <IsPackable>false</IsPackable>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="coverlet.collector" Version="6.0.4" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
  </ItemGroup>

  <ItemGroup>
    <Using Include="Xunit" />
    <ProjectReference Include="../Rule/Rule.csproj" />
  </ItemGroup>

</Project>
~~~

`XPilot/UnitTest1.cs`

~~~csharp
using F10Recorder;

public class LifetimeTests
{
    [Fact]
    public void UnconfirmedJoinStaysUnconfirmed()
    {
        var worker = new ReplayWorkerLifetime();
        worker.Begin();
        worker.Complete(false);
        worker.Complete(true);
        Assert.False(worker.Joined);
    }

    [Fact]
    public void ConfirmedJoinEndsActiveWork()
    {
        var worker = new ReplayWorkerLifetime();
        worker.Begin();
        Assert.True(worker.Started);
        Assert.False(worker.Joined);
        worker.Complete(true);
        Assert.True(worker.Joined);
    }
}
~~~

`scope.runsettings`

~~~xml
<RunSettings><DataCollectionRunSettings><DataCollectors>
<DataCollector friendlyName="XPlat Code Coverage">
<Configuration><Include>[Rule]*</Include></Configuration>
</DataCollector></DataCollectors></DataCollectionRunSettings></RunSettings>
~~~

`NuGet.Config`

~~~xml
<configuration><packageSources><clear/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>
~~~

Run in the same shell. Check each build succeeded before testing.

```powershell
dotnet restore XPilot --configfile NuGet.Config --use-lock-file
dotnet test XPilot -c Release --no-restore --list-tests
dotnet test XPilot -c Release --no-build --collect "XPlat Code Coverage" --settings scope.runsettings --results-directory pass
Get-Content (Get-ChildItem pass -Recurse -Filter coverage.cobertura.xml).FullName
foreach ($source in 'mutant','../..') {
    Copy-Item "$source/$core/$file" Rule -Force
    dotnet build XPilot -c Release --no-restore --no-incremental
    if ($LASTEXITCODE) { throw 'Build failed' }
    dotnet test XPilot -c Release --no-build
    $LASTEXITCODE # expect 1 then 0, with the named failure above
}
(Get-Content XPilot/packages.lock.json -Raw | ConvertFrom-Json).dependencies.'net10.0'.PSObject.Properties.Value | Group-Object type
(Get-ChildItem packages -Recurse -File | Measure-Object Length -Sum).Sum
```

Retain generated locks for subsequent locked restores. A fresh resolution
can change transitive versions and cache size.
