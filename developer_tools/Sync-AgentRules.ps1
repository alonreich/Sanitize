$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$utf8 = [Text.UTF8Encoding]::new($false)
$pattern = '(?s)<!-- shared:start.*?<!-- shared:end -->'
$shared = [IO.File]::ReadAllText("$root\docs\agents\AGENTS.shared.md").Trim() -replace "`r`n", "`n"
$wrappers = 'Find_and_Remove_Comments.cmd', 'Sanitize_Check.cmd'
$drive = [IO.Path]::GetPathRoot($root)
$folders = @(Get-ChildItem (Split-Path $root) -Directory) + @(Get-ChildItem $drive -Directory) | Sort-Object FullName -Unique

foreach ($folder in $folders) {
    $agents = Join-Path $folder.FullName 'AGENTS.md'
    if (-not (Test-Path (Join-Path $folder.FullName '.git')) -or -not (Test-Path $agents)) { continue }
    if ([IO.File]::ReadAllText($agents) -notmatch $pattern) { continue }

    $changed = @()
    foreach ($name in 'AGENTS.md', 'CLAUDE.md', 'GEMINI.md') {
        $file = Join-Path $folder.FullName $name
        if (-not (Test-Path $file)) { continue }
        $old = [IO.File]::ReadAllText($file)
        $eol = if ($old.Contains("`r`n")) { "`r`n" } else { "`n" }
        $new = [regex]::Replace($old, $pattern, [Text.RegularExpressions.MatchEvaluator] { param($m) $shared -replace "`n", $eol })
        if ($new -cne $old) { [IO.File]::WriteAllText($file, $new, $utf8); $changed += $name }
    }

    $tools = Join-Path $folder.FullName 'developer_tools'
    [void][IO.Directory]::CreateDirectory($tools)
    foreach ($name in $wrappers) {
        $source = Join-Path $PSScriptRoot $name
        $target = Join-Path $tools $name
        if ($source -eq $target) { continue }
        $text = [IO.File]::ReadAllText($source)
        if (Test-Path $target) {
            $current = [IO.File]::ReadAllText($target)
            if ($current -ceq $text) { continue }
            if ($current -notmatch 'set "TOOL=') { "OWN TOOL  $($folder.Name)\developer_tools\$name (left as it is)"; continue }
        }
        [IO.File]::WriteAllText($target, $text, $utf8)
        $changed += "developer_tools\$name"
    }
    if ($changed) { "UPDATED   $($folder.Name): $($changed -join ', ')" } else { "SAME      $($folder.Name)" }
}
