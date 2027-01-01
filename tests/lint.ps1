using namespace Microsoft.CodeAnalysis.CSharp.Syntax
using namespace System.Management.Automation.Language

[CmdletBinding(PositionalBinding=$false)]
param(
    [Parameter(ValueFromRemainingArguments)][string[]]$Paths,
    [string]$MigrationBase
)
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

function Get-MigrationBase {
    # A push checkout can already have origin/main at the revision under test.
    if ($env:GITHUB_EVENT_NAME -eq 'pull_request' -or
        ($env:GITHUB_EVENT_NAME -eq 'push' -and $env:GITHUB_REF -eq 'refs/heads/main')) {
        $eventData = Get-Content -Raw -LiteralPath $env:GITHUB_EVENT_PATH | ConvertFrom-Json -AsHashtable
        if ($env:GITHUB_EVENT_NAME -eq 'pull_request') { return $eventData.pull_request.base.sha }
        return $eventData.before
    }
    $revision = git merge-base HEAD refs/remotes/origin/main
    if ($LASTEXITCODE) { throw 'Fetch origin/main and full history before linting.' }
    return $revision
}

$bases = @()
if (!$Paths) {
    $bases = @((Get-MigrationBase))
    if (!$bases.Count) { throw 'Missing C# migration base.' }
    if ($MigrationBase) { $bases += $MigrationBase }
    $Paths = @(Get-GitPaths ls-files -z --cached --others --exclude-standard -- ':(icase)*.ps1' ':(icase)*.psm1')
    $required = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $modified = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($base in $bases) {
        if ($base -notmatch '^[0-9a-f]{40}$') { throw 'Missing C# migration base.' }
        git merge-base --is-ancestor $base HEAD
        if ($LASTEXITCODE) { throw 'C# migration base is missing or unrelated. Fetch full history.' }
        $edited = @(Get-GitPaths diff -z --no-renames --diff-filter=MT --name-only $base -- ':(icase)*.cs')
        $modified.UnionWith([string[]]$edited)
    }

    # Always check additions, including moves and paths added since adoption.
    $adoption = '0285d82d82722a61254a0f68a3f687d2d1deb966'
    foreach ($revision in $bases + $adoption) {
        $added = @(Get-GitPaths diff -z --no-renames --diff-filter=A --name-only $revision -- ':(icase)*.cs')
        $required.UnionWith([string[]]$added)
    }
    $untracked = @(Get-GitPaths ls-files -z --others --exclude-standard -- ':(icase)*.cs')
    $required.UnionWith([string[]]$untracked)
    $modified.ExceptWith($required)
    $Paths += @($required) + @($modified)
}
$issues = foreach ($path in $Paths) {
    $file = Get-Item -LiteralPath $path
    switch ($file.Extension) {
        '.cs' {
            $current = Find-ConventionViolation $file.FullName ([IO.File]::ReadAllText($file.FullName))
            if (!$current -or !$bases.Count -or $required.Contains($path)) {
                $current
                continue
            }
            # Existing debt is exempt only if every trusted tree still had debt here.
            foreach ($base in $bases) {
                $previous = git show "${base}:$path"
                if ($LASTEXITCODE) { throw "Cannot read $path at $base" }
                if (!(Find-ConventionViolation $path ($previous -join "`n"))) {
                    $current
                    break
                }
            }
        }
        '.ps1' { Find-NativeFailure $file.FullName }
        '.psm1' { Find-NativeFailure $file.FullName }
        default { throw "Unsupported source path $path" }
    }
}
$issues
if ($issues) { exit 1 }
