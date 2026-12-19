$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$utf8 = [Text.UTF8Encoding]::new($false)
$pattern = '(?s)<!-- shared:start.*?<!-- shared:end -->'
$shared = [IO.File]::ReadAllText("$root\docs\agents\AGENTS.shared.md").Trim() -replace "`r`n", "`n"
$wrappers = 'Find_and_Remove_Comments.cmd', 'Sanitize_Check.cmd', 'Run_Tests.cmd'
$drive = [IO.Path]::GetPathRoot($root)
$folders = @(Get-ChildItem (Split-Path $root) -Directory) + @(Get-ChildItem $drive -Directory) | Sort-Object FullName -Unique

function Read-Plain([string]$path) { [IO.File]::ReadAllText($path) -replace "`r`n", "`n" }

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
    $appJson = Join-Path $folder.FullName 'build\app.json'
    $sharedCi = -not ((Test-Path $appJson) -and (Read-Plain $appJson) -match '"sharedCi"\s*:\s*false')
    foreach ($wf in @('leak-check.yml') + @(if ($sharedCi) { 'ci.yml' })) {
        $ci = Join-Path $folder.FullName ".github\workflows\$wf"
        $ciText = Read-Plain "$root\docs\ci\$wf"
        $ciCurrent = if (Test-Path $ci) { Read-Plain $ci } else { '' }
        if ($ciCurrent -cne $ciText) {
            if ($ciCurrent -and -not ($ciCurrent.StartsWith('# Shared CI') -or $ciCurrent.Contains('SHARED_FROM: "Sanitization/docs/ci'))) { "OWN CI    $($folder.Name)\.github\workflows\$wf (left as it is)" }
            else { [void][IO.Directory]::CreateDirectory((Split-Path $ci)); [IO.File]::WriteAllText($ci, $ciText, $utf8); $changed += ".github\workflows\$wf" }
        }
    }
    foreach ($name in 'CLAUDE.md', 'GEMINI.md') {
        $file = Join-Path $folder.FullName $name
        if ((Test-Path $file) -and (Read-Plain $file).Trim() -ne '@AGENTS.md') { "NOT A POINTER $($folder.Name)\$name (should hold only @AGENTS.md)" }
    }
    $buildTool = Join-Path $folder.FullName 'build\RepoBuild'
    if ($folder.FullName -ne $root -and (Test-Path $buildTool)) {
        foreach ($source in @(Get-ChildItem "$root\build\RepoBuild" -File) + (Get-Item "$root\build\Bootstrap.ps1")) {
            $name = $source.FullName.Substring($root.Length + 1)
            $target = Join-Path $folder.FullName $name
            $text = Read-Plain $source.FullName
            if ((Test-Path $target) -and (Read-Plain $target) -ceq $text) { continue }
            if ((Test-Path $target) -and (git -C $folder.FullName status --porcelain -- $name)) { "LEFT      $($folder.Name)\$name (you have uncommitted changes in it)"; continue }
            [IO.File]::WriteAllText($target, ($text -replace "`n", "`r`n"), $utf8)
            $changed += $name
        }
        foreach ($extra in Get-ChildItem $buildTool -File | Where-Object { -not (Test-Path "$root\build\RepoBuild\$($_.Name)") }) { "EXTRA     $($folder.Name)\build\RepoBuild\$($extra.Name) (not in the master copy)" }
    }

    $hooks = git -C $folder.FullName rev-parse --path-format=absolute --git-path hooks
    $versioned = [bool](git -C $folder.FullName config core.hooksPath)
    [void][IO.Directory]::CreateDirectory($hooks)
    foreach ($name in 'leak-check', 'pre-commit', 'pre-push') {
        $text = Read-Plain "$PSScriptRoot\git-hooks\$name"
        $target = Join-Path $hooks $name
        $current = if (Test-Path $target) { Read-Plain $target } else { '' }
        if ($current -ceq $text) { continue }
        if ($name -eq 'leak-check') {
            if ($versioned -and -not (Select-String -Path (Join-Path $hooks 'pre-commit') -SimpleMatch 'leak-check' -Quiet)) { "OWN HOOKS $($folder.Name) (left as they are)"; break }
        }
        else {
            $ours = $current.Contains('"$(dirname "$0")/leak-check" --')
            $plainLfs = $current -match 'git lfs pre-push "\$@"' -and $current.Trim().Split("`n").Count -le 3
            if ($current -and -not $ours -and -not $plainLfs) {
                if (-not $current.Contains('leak-check')) { "OWN HOOK  $($folder.Name) $name (left as it is, without the leak check)" }
                continue
            }
        }
        [IO.File]::WriteAllText($target, $text, $utf8)
        $changed += "hook $name"
    }
    if ($changed) { "UPDATED   $($folder.Name): $($changed -join ', ')" } else { "SAME      $($folder.Name)" }
}
