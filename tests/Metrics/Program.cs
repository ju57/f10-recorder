#nullable enable
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

while (Console.ReadLine() is string path)
{
    var root = CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetRoot();
    if (root.ContainsDiagnostics && root.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
    {
        throw new InvalidDataException($"Cannot parse {path}");
    }

    var methods = root.DescendantNodes().OfType<MethodDeclarationSyntax>()
        .Where(method => method.Body != null || method.ExpressionBody != null)
        .Select(Measure);
    var pragmas = root.DescendantTrivia().Select(t => t.GetStructure())
        .OfType<PragmaWarningDirectiveTriviaSyntax>()
        .Count(p => p.DisableOrRestoreKeyword.IsKind(SyntaxKind.DisableKeyword));
    var attributes = root.DescendantNodes().OfType<AttributeSyntax>()
        .Count(a => a.Name.GetLastToken().ValueText is "SuppressMessage" or "SuppressMessageAttribute"
            or "UnconditionalSuppressMessage" or "UnconditionalSuppressMessageAttribute");
    Console.WriteLine(JsonSerializer.Serialize(new { path, methods, suppressions = pragmas + attributes }));
}

static object Measure(MethodDeclarationSyntax method)
{
    var span = method.GetLocation().GetLineSpan();
    int decisions = 1;
    int depth = 0;
    foreach (var node in method.DescendantNodes())
    {
        if (Control(node))
        {
            depth = Math.Max(depth, node.AncestorsAndSelf().TakeWhile(n => n != method).Count(Control));
        }

        if ((Control(node) && node is not SwitchStatementSyntax) ||
            node is SwitchLabelSyntax or SwitchExpressionArmSyntax ||
            node.IsKind(SyntaxKind.LogicalAndExpression) || node.IsKind(SyntaxKind.LogicalOrExpression))
        {
            decisions++;
        }
    }

    return new
    {
        name = method.Identifier.ValueText,
        line = span.StartLinePosition.Line + 1,
        complexity = decisions,
        nesting = depth,
        lines = span.EndLinePosition.Line - span.StartLinePosition.Line + 1,
        parameters = method.ParameterList.Parameters.Count
    };
}

static bool Control(SyntaxNode node) => node is IfStatementSyntax or ForStatementSyntax
    or CommonForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax
    or CatchClauseSyntax or SwitchStatementSyntax or ConditionalExpressionSyntax;
