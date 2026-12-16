using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

internal static class Rules
{
    internal static IEnumerable<string> CompareBaseline(IEnumerable<string> baseline, IEnumerable<string> actual)
    {
        var remaining = baseline.ToList();
        foreach (var finding in actual.Order(StringComparer.Ordinal))
        {
            if (!remaining.Remove(finding))
            {
                yield return "New violation: " + finding;
            }
        }
        foreach (string stale in remaining)
        {
            yield return "Remove resolved baseline entry: " + stale;
        }
    }

    internal static void CheckProject(string layer, string framework, IEnumerable<string> references,
        IEnumerable<string> packages)
    {
        string[] allowed = layer switch
        {
            "Core" => [],
            "Windows" => ["Core"],
            "Desktop" => ["Windows", "Core"],
            _ => throw new ArgumentOutOfRangeException(nameof(layer))
        };
        var paths = allowed.Select(name => Path.GetFullPath($"projects/F10Recorder.{name}/F10Recorder.{name}.csproj"));
        if (references.Except(paths).Any() ||
            (layer == "Core" && framework != "net10.0") ||
            (layer != "Desktop" && packages.Any(name => name.StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase))))
        {
            throw new InvalidOperationException($"Check the {layer} framework and dependencies. Keep UI in Desktop and native code in Windows.");
        }
    }

    internal static void CheckArguments(List<string> args)
    {
        if (!args.Contains("-segment_time") || args.Any(arg =>
            arg.TrimStart('-').Split('=', ':')[0] == "segment_wrap"))
        {
            throw new InvalidOperationException("Keep complete replay segments without -segment_wrap.");
        }
    }

    internal static IEnumerable<string> Inspect(string layer, SemanticModel model)
    {
        var root = model.SyntaxTree.GetRoot();
        string Key(string rule, SyntaxNode node)
        {
            // Stable across line shifts and whitespace. Bind legacy exceptions to their actual operation.
            string tokens = string.Join(" ", node.DescendantTokens().Select(t => t.Text));
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tokens)));
            var owner = model.GetEnclosingSymbol(node.SpanStart);
            return $"{rule} {root.SyntaxTree.FilePath} {owner} {hash[..16]}";
        }

        foreach (var directive in root.DescendantTrivia().Where(t => t.IsDirective))
        {
            if (directive.GetStructure() is PragmaWarningDirectiveTriviaSyntax warning &&
                warning.DisableOrRestoreKeyword.IsKind(SyntaxKind.DisableKeyword))
            {
                yield return Key("Suppression", warning);
            }
        }
        foreach (var node in root.DescendantNodes())
        {
            if (node is CatchClauseSyntax clause && clause.Block.Statements.Count == 0 &&
                (clause.Declaration == null ||
                 model.GetTypeInfo(clause.Declaration.Type).Type?.ToDisplayString() == "System.Exception"))
            {
                yield return Key("EmptyBroadCatch", clause.Parent!);
            }
            if (node is AttributeSyntax attribute)
            {
                string? type = model.GetSymbolInfo(attribute).Symbol?.ContainingType.ToDisplayString();
                if (type is "System.Diagnostics.CodeAnalysis.SuppressMessageAttribute" or
                    "System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessageAttribute")
                {
                    yield return Key("Suppression", node);
                }
                if (layer == "Core" && type is "System.Runtime.InteropServices.DllImportAttribute" or
                    "System.Runtime.InteropServices.LibraryImportAttribute" or "System.Runtime.InteropServices.ComImportAttribute")
                {
                    yield return Key("NativeInterop", node);
                }
            }
            if (layer == "Core" && node is SimpleNameSyntax name &&
                model.GetSymbolInfo(name).Symbol is INamedTypeSymbol symbol && IsPlatformType(symbol))
            {
                yield return Key("PlatformDependency", node);
            }

            bool hot = IsCaptureWork(node);
            if (hot && node is ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax)
            {
                Advisory(node, "array allocation");
            }
            if (node is not (InvocationExpressionSyntax or MemberAccessExpressionSyntax or MemberBindingExpressionSyntax))
            {
                continue;
            }

            var member = model.GetSymbolInfo(node).Symbol;
            if (member == null || (node is not InvocationExpressionSyntax && member is not IPropertySymbol))
            {
                continue;
            }
            string? typeName = member.ContainingType?.OriginalDefinition.ToDisplayString();
            bool wait = member.Name switch
            {
                "Wait" or "WaitAny" or "WaitAll" or "Result" =>
                    typeName is "System.Threading.Tasks.Task" or "System.Threading.Tasks.Task<TResult>" or
                        "System.Threading.Tasks.ValueTask<TResult>",
                "GetResult" => typeName?.StartsWith("System.Runtime.CompilerServices.", StringComparison.Ordinal) == true &&
                    typeName.Contains("TaskAwaiter", StringComparison.Ordinal),
                _ => false
            };
            if (layer == "Desktop" && wait)
            {
                yield return Key("BlockingTaskWait", node);
            }
            if (member.Name == "CreateUnbounded" &&
                typeName == "System.Threading.Channels.Channel")
            {
                yield return Key("UnboundedChannel", node);
            }
            if (hot && (wait || node is InvocationExpressionSyntax &&
                (typeName is "System.IO.File" or "System.IO.FileStream" or "F10Recorder.Log" ||
                 member.Name is "Run" or "Sleep" or "ToArray")))
            {
                Advisory(node, member.Name);
            }
        }
    }

    private static bool IsPlatformType(INamedTypeSymbol symbol)
    {
        string ns = symbol.ContainingNamespace.ToDisplayString();
        return ns.Split('.')[0] is "Avalonia" or "Windows" ||
            ns == "Microsoft.Win32" && symbol.Name.StartsWith("Registry", StringComparison.Ordinal) ||
            ns == "System.Runtime.InteropServices" && symbol.Name == "NativeLibrary" ||
            ns.StartsWith("System.Windows.", StringComparison.Ordinal);
    }

    internal static bool IsCaptureWork(SyntaxNode node)
    {
        if (node.SyntaxTree.FilePath is not ("src/LoopbackAudio.cs" or "src/AudioPacketBuffer.cs"))
        {
            return false;
        }
        var method = node.FirstAncestorOrSelf<MethodDeclarationSyntax>();
        return method?.Identifier.Text == "Add" ||
            (method?.Identifier.Text == "CaptureEndpoint" && node.FirstAncestorOrSelf<WhileStatementSyntax>() != null);
    }

    private static void Advisory(SyntaxNode node, string operation)
    {
        var span = node.GetLocation().GetLineSpan();
        Console.WriteLine($"Advisory: inspect {operation} on capture path {span.Path}:{span.StartLinePosition.Line + 1}.");
    }
}
