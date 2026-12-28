#requires -Version 7.4
param([string]$Base, [string]$Candidate)

$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$ordinal = [StringComparer]::Ordinal

function Read-GitBytes([string[]]$Arguments, [string]$InputText = '') {
    $start = [Diagnostics.ProcessStartInfo]::new('git')
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $start.RedirectStandardInput = $true
    $start.RedirectStandardError = $true
    $start.Environment['GIT_NO_LAZY_FETCH'] = '1'
    $start.Environment['GIT_NO_REPLACE_OBJECTS'] = '1'
    foreach ($arg in $Arguments) { $start.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::Start($start)
    $bytes = [IO.MemoryStream]::new()
    try {
        $errors = $process.StandardError.ReadToEndAsync()
        $copy = $process.StandardOutput.BaseStream.CopyToAsync($bytes)
        $process.StandardInput.Write($InputText)
        $process.StandardInput.Close()
        $copy.GetAwaiter().GetResult() | Out-Null
        $process.WaitForExit()
        if ($process.ExitCode) { throw "git $($Arguments[0]) failed. $($errors.Result)" }
        return ,$bytes.ToArray()
    } finally {
        $bytes.Dispose()
        $process.Dispose()
    }
}

function Read-Tree([string]$Revision) {
    $id = $utf8.GetString((Read-GitBytes @('rev-parse','--verify','--end-of-options',"$Revision^{commit}"))).Trim()
    if ($id -cnotmatch '^[a-f0-9]{40,64}$') { throw 'Invalid commit' }
    $entries = $utf8.GetString((Read-GitBytes @('ls-tree','-rzlt','--full-tree',$id)))
    $total = 0L
    $paths = [Collections.Generic.Dictionary[string,string]]::new($ordinal)
    $docs = [Collections.Generic.List[string]]::new()
    $requests = [Collections.Generic.List[string]]::new()
    foreach ($entry in $entries.Split([char]0)) {
        if (!$entry) { continue }
        $info, $path = $entry -split "\t", 2
        $mode, $type, $hash, $size = $info -split ' +'
        if ($mode -in '120000','160000') { continue }
        $paths.Add($path, $type)
        if ($type -eq 'blob' -and $path -match '\.(md|markdown)$') {
            $total += [long]$size
            if ($total -gt 32MB) { throw "Markdown exceeds 32 MiB at $path" }
            $docs.Add($path)
            $requests.Add($hash)
        }
    }
    $documents = [Collections.Generic.Dictionary[string,string]]::new($ordinal)
    if ($docs.Count) {
        $data = Read-GitBytes @('cat-file','--batch') (($requests -join "`n") + "`n")
        $offset = 0
        foreach ($path in $docs) {
            $end = [Array]::IndexOf($data, [byte]10, $offset)
            if ($end -lt 0 -or $utf8.GetString($data,$offset,$end-$offset) -cnotmatch '^[a-f0-9]+ blob (\d+)$') {
                throw "Missing blob for $path"
            }
            $length = [int]$Matches[1]
            $offset = $end + 1
            try { $documents.Add($path, $utf8.GetString($data,$offset,$length).TrimStart([char]0xfeff)) }
            catch { throw "Cannot decode $path as UTF-8" }
            $offset += $length + 1
        }
    }
    return @{ Id=$id; Paths=$paths; Documents=$documents }
}

function New-Finding($Path, $Line, $Rule, $Value) {
    [pscustomobject]@{
        Key = ConvertTo-Json -Compress -InputObject @($Path,$Rule,$Value)
        Message = "$Path($Line) $Rule [$Value]"
    }
}

function Test-Link($Tree, $Headings, $Path, $Node) {
    $url = [string]$Node.Url
    if ($url -match '^([a-z][a-z0-9+.-]*:|//)') { return }
    $line = $Node.Line + 1
    $target, $fragment = $url -split '#', 2
    $target = [Uri]::UnescapeDataString(($target -split '\?', 2)[0])
    $parts = [Collections.Generic.List[string]]::new()
    if (!$target -and $Node.IsImage) { return New-Finding $Path $line 'missing image' $url }
    if (!$target) { $target = "/$Path" }
    if (!$target.StartsWith('/')) {
        foreach ($piece in $Path.Split('/')) { $parts.Add($piece) }
        $parts.RemoveAt($parts.Count - 1)
    }
    foreach ($piece in $target.Split('/')) {
        if (!$piece -or $piece -eq '.') { continue }
        if ($piece -eq '..') {
            if (!$parts.Count) { return New-Finding $Path $line 'outside tree' $url }
            $parts.RemoveAt($parts.Count - 1)
        } else { $parts.Add($piece) }
    }
    $resolved = $parts -join '/'
    $type = if (!$resolved) { 'tree' } else { $Tree.Paths[$resolved] }
    if ($Node.IsImage -and $type -ne 'blob') { New-Finding $Path $line 'missing image' $url }
    elseif (!$type -or ($target.EndsWith('/') -and $type -ne 'tree')) {
        New-Finding $Path $line 'missing target' $url
    } elseif ($fragment -and $Headings.ContainsKey($resolved) -and
              !$Headings[$resolved].Contains([Uri]::UnescapeDataString($fragment))) {
        New-Finding $Path $line 'missing heading' $url
    }
}

function Get-Findings($Tree) {
    $headings = [Collections.Generic.Dictionary[string,object]]::new($ordinal)
    $links = [Collections.Generic.List[object]]::new()
    foreach ($path in $Tree.Documents.Keys) {
        $content = $Tree.Documents[$path]
        $ids = [Collections.Generic.HashSet[string]]::new($ordinal)
        $headings.Add($path, $ids)
        $agentGuide = $path -cin @('AGENTS.md','docs/coding-standards.md','docs/agents/issue-tracker.md') -or
            $path -clike '.agents/skills/f10-*/SKILL.md'
        $line = 0
        foreach ($row in ($content -split '\r?\n')) {
            $line++
            if ($agentGuide) {
                foreach ($match in [regex]::Matches($row, '\$(f10-[\w-]+)')) {
                    $skill = $match.Groups[1].Value
                    if (!$Tree.Documents.ContainsKey(".agents/skills/$skill/SKILL.md")) {
                        New-Finding $path $line 'missing skill' $skill
                    }
                }
            }
            if ($row -match '[ \t]$' -and $row -notmatch '\S  $') {
                New-Finding $path $line 'trailing whitespace' $row.TrimEnd()
            }
        }
        if ($content -and !$content.EndsWith([char]10)) { New-Finding $path $line 'missing final newline' '' }
        $doc = [Markdig.Markdown]::Parse($content,$parser)
        foreach ($node in [Markdig.Syntax.MarkdownObjectExtensions]::Descendants($doc)) {
            if ($node -is [Markdig.Syntax.HeadingBlock]) {
                $null = $ids.Add([Markdig.Renderers.Html.HtmlAttributesExtensions]::GetAttributes($node).Id)
            } elseif ($node -is [Markdig.Syntax.Inlines.LinkInline]) {
                $links.Add(@($path,$node))
            } elseif ($node -is [Markdig.Syntax.FencedCodeBlock] -and !$node.ClosingFencedCharCount) {
                New-Finding $path ($node.Line + 1) 'unclosed fence' $node.FencedChar
            }
        }
    }
    foreach ($link in $links) { Test-Link $Tree $headings $link[0] $link[1] }
}

function Write-Diagnostic([string]$Message) {
    # Keep both current and legacy Actions commands inert in log output.
    [Console]::Error.WriteLine('markdown: ' + ($Message -replace '\p{Cc}', ' ').Replace('##[','##%5B'))
}

try {
    if (!$Base -or !$Candidate) { throw 'Provide -Base and -Candidate Git commits' }
    Add-Type -Path "$PSHOME/Markdig.Signed.dll"
    $builder = [Markdig.MarkdownPipelineBuilder]::new()
    $null = [Markdig.MarkdownExtensions]::UsePreciseSourceLocation($builder)
    $null = [Markdig.MarkdownExtensions]::UsePipeTables($builder)
    $null = [Markdig.MarkdownExtensions]::UseAutoIdentifiers($builder,[Markdig.Extensions.AutoIdentifiers.AutoIdentifierOptions]::GitHub)
    $parser = $builder.Build()
    $known = [Collections.Generic.Dictionary[string,int]]::new($ordinal)
    $before = Read-Tree $Base
    $after = Read-Tree $Candidate
    $baseline = @(Get-Findings $before)
    foreach ($item in $baseline) { $known[$item.Key]++ }
    $new = 0
    foreach ($item in (Get-Findings $after)) {
        if ($known[$item.Key] -gt 0) { $known[$item.Key]-- }
        else { Write-Diagnostic $item.Message; $new++ }
    }
    Write-Output "$($before.Id) ($($before.Documents.Count) docs) -> $($after.Id) ($($after.Documents.Count) docs), $($baseline.Count) baseline, $new new"
    if ($new) { exit 1 }
} catch {
    Write-Diagnostic $_.Exception.Message
    exit 2
}
exit 0
