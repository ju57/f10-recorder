using namespace Microsoft.CodeAnalysis.CSharp.Syntax
using namespace System.Management.Automation.Language

[CmdletBinding(PositionalBinding=$false)]
param([Parameter(ValueFromRemainingArguments)][string[]]$Paths)
$ErrorActionPreference = 'Stop'

function Find-NativeFailure([string]$File) {
    $errors = $null
    $tree = [Parser]::ParseFile($File, [ref]$null, [ref]$errors)
    if ($errors) {
        foreach ($problem in $errors) {
            "${File}:$($problem.Extent.StartLineNumber): F10PS000 $($problem.Message)"
        }
        return
    }
    $native = '^(git|dotnet|python3?|pwsh|chmod)(\.exe)?$'
    $commands = $tree.FindAll({
        param($node)
        $node -is [CommandAst] -and $node.GetCommandName() -match $native
    }, $true)
    if (!$commands.Count) { return }
    $functions = $tree.FindAll({ param($n) $n -is [FunctionDefinitionAst] }, $true)
    $policies = $tree.FindAll({
        param($n)
        $n -is [AssignmentStatementAst] -and $n.Left -is [VariableExpressionAst] -and
            $n.Left.VariablePath.UserPath -match '(^|:)PSNativeCommandUseErrorActionPreference$'
    }, $true)
    foreach ($command in $commands) {
        if ($functions.Name -contains $command.GetCommandName()) { continue }
        $statement = $command.Parent
        if ($statement.Background -or $statement.PipelineElements[0] -ne $command) { continue }
        if ($statement.PipelineElements.Count -gt 1) {
            $filter = $statement.PipelineElements[1]
            if ($statement.PipelineElements.Count -ne 2 -or $filter -isnot [CommandAst] -or
                $filter.GetCommandName() -notin 'Out-String','Out-Null','ConvertFrom-Json','Tee-Object') { continue }
        }
        if ($statement.Parent -is [AssignmentStatementAst]) { $statement = $statement.Parent }
        $block = $statement.Parent
        if ($block -isnot [NamedBlockAst] -and $block -isnot [StatementBlockAst]) { continue }

        # A caller may consume the status outside a branch or function.
        $ignored = $block -eq $tree.EndBlock
        $first = $block.Statements.IndexOf($statement) + 1
        for ($i = $first; $i -lt $block.Statements.Count; $i++) {
            $next = $block.Statements[$i]
            $rhs = if ($next -is [AssignmentStatementAst]) { $next.Right } else { $next }
            if ($rhs.Find({
                param($node)
                $node -is [VariableExpressionAst] -and
                    ($node.VariablePath.UserPath -match '^(global:)?LASTEXITCODE$' -or
                        ($i -eq $first -and $node.VariablePath.UserPath -eq '?'))
            }, $false)) {
                $ignored = $false
                break
            }
            if ($next -is [ExitStatementAst] -and $next.Extent.Text -match '^exit\s+0\s*$') {
                $ignored = $true
                break
            }
            if ($next -is [AssignmentStatementAst] -and $next.Left -is [VariableExpressionAst] -and
                $next.Left.VariablePath.UserPath -match '^(global:)?LASTEXITCODE$') {
                $ignored = $true
                break
            }
            if ($rhs -is [PipelineAst] -and $commands.Contains($rhs.PipelineElements[0])) {
                $ignored = $true
                break
            }
        }
        if ($ignored) {
            $policy = $policies.Where({
                $_.Extent.EndOffset -le $command.Extent.StartOffset -and
                    $_.Parent.Extent.EndOffset -ge $command.Extent.EndOffset
            }, 'Last')
            if ($policy.Count -and $policy[0].Right.Extent.Text -ne '$false') {
                Write-Warning "${File}:$($command.Extent.StartLineNumber): Verify native error preferences handle $($command.GetCommandName())."
                continue
            }
            "${File}:$($command.Extent.StartLineNumber): F10PS001 Check or propagate the exit status of $($command.GetCommandName())."
        }
    }
}

function Get-SourceLine($Node) {
    $Node.GetLocation().GetLineSpan().StartLinePosition.Line + 1
}

function Find-ConventionViolation([string]$File, [string]$Source) {
    # Use the Roslyn syntax tree shipped with PowerShell. No project evaluation or restore.
    $root = [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText($Source).GetRoot()
    foreach ($node in $root.DescendantNodes()) {
        if ($node -is [FieldDeclarationSyntax]) {
            # Contract names can be fixed outside the current file.
            if ($node.Modifiers.Text -match '^(public|protected|internal|const|fixed)$' -or
                $node.AttributeLists.Count -or $node.Parent.AttributeLists.Count -or
                $node.Parent -is [InterfaceDeclarationSyntax]) { continue }
            $prefix = if ($node.Modifiers.Text -contains 'static') { 's_' } else { '_' }
            foreach ($variable in $node.Declaration.Variables) {
                $name = $variable.Identifier.ValueText
                if ($name -cnotmatch "^${prefix}\p{Ll}") {
                    $line = Get-SourceLine $variable
                    "${File}:${line}: F10CS002 Start private field '$name' with '${prefix}' and a lowercase letter."
                }
            }
        }
        if ($node -is [IfStatementSyntax] -or $node -is [ElseClauseSyntax] -or
            $node -is [WhileStatementSyntax] -or $node -is [DoStatementSyntax] -or
            $node -is [ForStatementSyntax] -or $node -is [CommonForEachStatementSyntax]) {
            if ($node.Statement -is [BlockSyntax]) { continue }
            if ($node -is [ElseClauseSyntax] -and $node.Statement -is [IfStatementSyntax]) { continue }
            $line = Get-SourceLine $node
            "${File}:${line}: F10CS001 Enclose the control flow body in braces."
        }
    }
}

function Get-GitPaths {
    $names = git @args
    if ($LASTEXITCODE) { throw "Cannot enumerate sources with git $args" }
    ($names -join "`n") -split "`0" | Where-Object { $_ }
}

if (!$Paths) {
    # The index still lists C# paths deleted in the working tree.
    $Paths = Get-GitPaths ls-files -z --cached --others --exclude-standard -- ':(icase)*.cs' ':(icase)*.ps1' ':(icase)*.psm1' |
        Where-Object { $_ -notlike '*.cs' -or (Test-Path -LiteralPath $_ -PathType Leaf) }
}
$issues = foreach ($path in $Paths) {
    $file = Get-Item -LiteralPath $path -Force
    switch ($file.Extension) {
        '.cs' { Find-ConventionViolation $file.FullName ([IO.File]::ReadAllText($file.FullName)) }
        '.ps1' { Find-NativeFailure $file.FullName }
        '.psm1' { Find-NativeFailure $file.FullName }
        default { throw "Unsupported source path $path" }
    }
}
$issues
if ($issues) { exit 1 }
