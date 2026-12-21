#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace F10Recorder.Build;

[Generator]
public sealed class ReplayStorageGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterSourceOutput(context.CompilationProvider, Emit);
    }

    // Let the same compiler resolve every instruction, constant, reference and
    // conditional branch. Unknown code participates by default. Never remove an
    // entire source file, even one containing only presentation code today.
    static void Emit(SourceProductionContext context, Compilation compilation)
    {
        if (compilation is not CSharpCompilation product || !product.Options.Deterministic)
        {
            return;
        }
        bool core = product.AssemblyName == "F10Recorder.Core";
        string name = core ? "ReplayPresentation" : "WindowStyles";
        var type = product.GetTypeByMetadataName("F10Recorder." + name);
        if (type?.DeclaringSyntaxReferences.Length != 1
            || type.DeclaringSyntaxReferences[0].GetSyntax(context.CancellationToken) is not ClassDeclarationSyntax ui
            || ui.BaseList != null || ui.Modifiers.Any(SyntaxKind.PartialKeyword)
            || !(core ? type.IsSealed : type.IsStatic) || type.DeclaredAccessibility != Accessibility.Internal
            || ui.DescendantNodes().OfType<ExtensionBlockDeclarationSyntax>().Any()
            || ui.DescendantNodes().OfType<ParameterSyntax>().Any(p => p.Modifiers.Any(SyntaxKind.ThisKeyword))
            || ui.DescendantNodes().OfType<AttributeSyntax>().Any(a => a.Name.ToString() != "DllImport"))
        {
            return;
        }
        var projected = product;
        foreach (var tree in product.SyntaxTrees)
        {
            var root = tree.GetCompilationUnitRoot(context.CancellationToken);
            // A new edge from storage, including Windows to Core or a using
            // alias, invalidates the separation even when an overload exists.
            if (root.DescendantNodes(n => n != ui).OfType<SimpleNameSyntax>()
                .Any(n => n.Identifier.ValueText is "ReplayPresentation" or "WindowStyles"))
            {
                return;
            }
            var stripped = tree == ui.SyntaxTree ? root.RemoveNode(ui, SyntaxRemoveOptions.KeepNoTrivia)! : root;
            var versions = stripped.AttributeLists.SelectMany(list => list.Attributes)
                .Where(a => a.Name.ToString() == "System.Reflection.AssemblyInformationalVersionAttribute")
                .SelectMany(a => a.ArgumentList!.Arguments).Select(a => a.Expression).OfType<LiteralExpressionSyntax>();
            stripped = stripped.ReplaceNodes(versions, (node, _) => WithoutRevision(node));
            if (stripped != root)
            {
                projected = projected.ReplaceSyntaxTree(tree, tree.WithRootAndOptions(stripped, tree.Options));
            }
        }
        using var buffer = new MemoryStream();
        if (!projected.Emit(buffer, cancellationToken: context.CancellationToken).Success)
        {
            return;
        }
        string hash = Convert.ToHexString(SHA256.HashData(buffer.ToArray()));
        context.AddSource("ReplayStorage.g.cs",
            $"[assembly: global::System.Reflection.AssemblyMetadata(\"F10.ReplayStorage.v1\", \"{hash}\")]");
    }

    static LiteralExpressionSyntax WithoutRevision(LiteralExpressionSyntax node)
    {
        string version = node.Token.ValueText;
        if (version.Length <= 41 || version[^41] != '+' || !version[^40..].All(char.IsAsciiHexDigit))
        {
            return node;
        }
        return SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(version[..^41]));
    }
}
