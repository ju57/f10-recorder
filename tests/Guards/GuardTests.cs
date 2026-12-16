using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

internal static class GuardTests
{
    internal static void Run()
    {
        static void Reject(Action action)
        {
            try
            {
                action();
            }
            catch (InvalidOperationException)
            {
                return;
            }
            throw new InvalidOperationException("Bad fixture passed the guard.");
        }

        if (Rules.CompareBaseline(["old"], ["old"]).Any() ||
            Rules.CompareBaseline(["old"], ["old", "old"]).Count() != 1 ||
            Rules.CompareBaseline(["old"], []).Count() != 1 ||
            Rules.CompareBaseline(["old"], ["new"]).Count() != 2)
        {
            throw new InvalidOperationException("Keep baseline instances exact, including duplicates and resolved cases.");
        }
        Rules.CheckProject("Core", "net10.0", [], []);
        Reject(() => Rules.CheckProject("Core", "net10.0-windows", [], []));
        Reject(() => Rules.CheckProject("Windows", "net10.0-windows", ["test.csproj"], []));
        Reject(() => Rules.CheckProject("Core", "net10.0", [], ["Avalonia.Desktop"]));
        Rules.CheckArguments(["-segment_time", "1"]);
        Reject(() => Rules.CheckArguments(["-segment_time", "1", "-segment_wrap", "2"]));
        Reject(() => Rules.CheckArguments(["-segment_time", "1", "-segment_wrap=2"]));

        const string example = """
            using System;
            using System.Threading.Tasks;
            using System.Runtime.InteropServices;
            using System.Threading.Channels;
            class Example
            {
                public int Result => 5;
                void Check(Task<int> task)
                {
                    _ = this.Result;
                    _ = NativeLibrary.GetMainProgramHandle();
                    task.Wait();
                    _ = task.Result;
                    task.GetAwaiter().GetResult();
                    try { Work(); } catch (Exception) { }
                    try { Work(); } catch (ArgumentException) { }
                    try { Work(); } catch { throw; }
                    _ = Channel.CreateUnbounded<int>();
                    _ = Channel.CreateBounded<int>(2);
                }
                #pragma warning disable CS0168
                [DllImport("test")]
                static extern void Work();
            }
            """;
        var loop = CSharpSyntaxTree.ParseText(
            "class Audio { void CaptureEndpoint() { Start(); while(true) { Read(); } } }",
            path: "src/LoopbackAudio.cs");
        var calls = loop.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>();
        if (!calls.Select(Rules.IsCaptureWork).SequenceEqual([false, true]))
        {
            throw new InvalidOperationException("Distinguish session setup from per-packet work.");
        }
        var tree = CSharpSyntaxTree.ParseText(example, path: "Example.cs");
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("Examples", [tree], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error);
        if (errors.Any())
        {
            throw new InvalidOperationException(errors.First().ToString());
        }
        var model = compilation.GetSemanticModel(tree);
        void Expect(string layer, params string[] expected)
        {
            var actual = Rules.Inspect(layer, model).Select(f => f.Split(' ')[0]).Order().ToList();
            if (!actual.SequenceEqual(expected.Order()))
            {
                throw new InvalidOperationException($"{layer} sensitivity failure: {string.Join(", ", actual)}");
            }
        }
        Expect("Core", "PlatformDependency", "UnboundedChannel", "Suppression", "NativeInterop", "EmptyBroadCatch");
        Expect("Windows", "Suppression", "EmptyBroadCatch", "UnboundedChannel");
        Expect("Desktop", "UnboundedChannel", "Suppression", "EmptyBroadCatch", "BlockingTaskWait", "BlockingTaskWait", "BlockingTaskWait");
    }
}
