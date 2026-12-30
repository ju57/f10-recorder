using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

GuardTests.Run();
// dotnet run sets the apphost's architecture-specific root to the selected CLI.
var root = Environment.GetEnvironmentVariable($"DOTNET_ROOT_{RuntimeInformation.ProcessArchitecture.ToString().ToUpperInvariant()}");
var host = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
var sdk = Path.GetFileName(Environment.ProcessPath) == host ? Environment.ProcessPath!
    : string.IsNullOrEmpty(root) ? host : Path.Combine(root, host);
string? windowsPath = null;
var findings = new List<string>();
foreach (string layer in new[] { "Core", "Windows", "Desktop" })
{
    string project = $"projects/F10Recorder.{layer}/F10Recorder.{layer}.csproj";
    var start = new ProcessStartInfo(sdk)
    {
        RedirectStandardOutput = true,
        ArgumentList =
        {
            "msbuild", project, "-p:Configuration=Release", "-p:ContinuousIntegrationBuild=true",
            "-p:BuildProjectReferences=false", "-t:ResolveReferences,GenerateGlobalUsings",
            "-getItem:Compile,ReferencePath,ProjectReference,PackageReference",
            "-getProperty:DefineConstants,TargetFramework,TargetPath,EnableNETAnalyzers,TreatWarningsAsErrors," +
                "NoWarn,WarningsNotAsErrors,RunAnalyzers,RunAnalyzersDuringBuild"
        }
    };
    using var process = Process.Start(start)!;
    string json = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode != 0)
    {
        throw new InvalidOperationException(json);
    }
    using var output = JsonDocument.Parse(json);
    var items = output.RootElement.GetProperty("Items");
    string Property(string key) => output.RootElement.GetProperty("Properties").GetProperty(key).GetString()!;
    IEnumerable<string> Paths(string key, string field = "FullPath") =>
        items.GetProperty(key).EnumerateArray().Select(i => i.GetProperty(field).GetString()!);

    Rules.CheckProject(layer, Property("TargetFramework"), Paths("ProjectReference"),
        Paths("PackageReference", "Identity"));
    if (Property("WarningsNotAsErrors").Length > 0 ||
        Property("EnableNETAnalyzers") != "true" || Property("TreatWarningsAsErrors") != "true" ||
        Property("RunAnalyzers").Equals("false", StringComparison.OrdinalIgnoreCase) ||
        Property("RunAnalyzersDuringBuild").Equals("false", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException($"{project}: restore analyzers and warnings as errors.");
    }
    foreach (string code in Property("NoWarn").Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries))
    {
        if (code is not ("1701" or "1702"))
        {
            findings.Add($"Suppression {layer} {code}");
        }
    }

    var options = new CSharpParseOptions(preprocessorSymbols: Property("DefineConstants").Split(';'));
    var trees = Paths("Compile").Select(path => CSharpSyntaxTree.ParseText(
        File.ReadAllText(path), options, Path.GetRelativePath(".", path).Replace('\\', '/'))).ToList();
    var compilation = CSharpCompilation.Create("F10Recorder." + layer, trees,
        Paths("ReferencePath").Select(path => MetadataReference.CreateFromFile(path)),
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
    foreach (var error in compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error))
    {
        throw new InvalidOperationException(error.ToString());
    }
    foreach (var tree in trees)
    {
        findings.AddRange(Rules.Inspect(layer, compilation.GetSemanticModel(tree)));
    }
    if (layer == "Windows")
    {
        windowsPath = Property("TargetPath");
    }
}

CheckReplay(windowsPath!);
foreach (var difference in Rules.CompareBaseline(File.ReadLines("tests/Guards/baseline.txt"), findings))
{
    Console.Error.WriteLine(difference);
    Environment.ExitCode = 1;
}
Console.WriteLine($"Checked three product layers and {findings.Count} diagnostic instances.");

static void CheckReplay(string assemblyPath)
{
    // Invoke only the pure argument builder. No session, device or FFmpeg process is started.
    var windows = Assembly.LoadFrom(assemblyPath);
    var builder = windows.GetType("F10Recorder.CaptureSession", true)!
        .GetMethod("CaptureCommand", BindingFlags.Static | BindingFlags.NonPublic)!;
    var type = builder.GetParameters()[0].ParameterType;
    foreach (var codec in new[] { "h264_nvenc", "hevc_nvenc", "av1_nvenc" })
    {
        foreach (var (synthetic, audio) in new[] { (true, true), (false, true), (false, false) })
        {
            var settings = Activator.CreateInstance(type)!;
            type.GetField("SystemAudio")!.SetValue(settings, audio);
            type.GetField("VideoCodec")!.SetValue(settings, codec);
            var arguments = (List<string>)builder.Invoke(null,
                [settings, synthetic, "graph", "session", "audio", audio ? 2 : 0])!;
            Rules.CheckArguments(arguments);
        }
    }
}
