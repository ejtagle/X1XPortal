<#
.SYNOPSIS
  Packs a git repository (or plain directory) into packed.txt with base64 content
  and parseable headers.

.DESCRIPTION
  File enumeration:
    - If Root is a git working tree, uses `git ls-files` so .gitignore rules and
      the .git folder are respected automatically:
        default      : --cached --others --exclude-standard
                       (tracked files + untracked files that are NOT ignored)
        -TrackedOnly : --cached only
        -NoGit       : filesystem scan (skips .git and $ExcludeDirs manually)
    - $ExcludeDirs / $ExcludeFiles are applied as an additional filter on top of
      whatever git returned, so bin/obj/*.dll etc. are still excluded even if they
      are not listed in .gitignore.
    - The output file itself is always excluded from the scan.

.PARAMETER Root
    Repository/directory root. Defaults to the current directory. Run from the
    repo root for paths to match the git tree.

.PARAMETER OutFile
    Output path. Default: packed.txt in current directory.

.PARAMETER ExcludeDirs
    Directory names to exclude (matched against each path component).

.PARAMETER ExcludeFiles
    Filename wildcard patterns to exclude.

.PARAMETER MaxFileSizeBytes
    Files larger than this are skipped. Default 5 MB.

.PARAMETER ComputeSha256
    Emit a SHA256 line per file so unpack can verify bit-for-bit integrity.

.PARAMETER TrackedOnly
    Only git-tracked files (no untracked non-ignored files).

.PARAMETER NoGit
    Force filesystem scan even if git is available.

.EXAMPLE
  cd C:\src\X1XPortal
  .\pack.ps1 -ComputeSha256
#>
[CmdletBinding()]
param(
    [Parameter(Position=0)]
    [string]$Root = ".",

    [string]$OutFile = "packed.txt",

    [string[]]$ExcludeDirs = @(
        'bin','obj','.vs','.idea','packages','node_modules',
        'dist','build','__pycache__','.venv','venv','TestResults'
    ),

    [string[]]$ExcludeFiles = @(
        '*.dll','*.exe','*.pdb','*.nupkg','*.cache','packed.txt','packed*.txt'
    ),

    [long]$MaxFileSizeBytes = 5MB,

    [switch]$ComputeSha256,
    [switch]$TrackedOnly,
    [switch]$NoGit
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $Root -PathType Container)) {
    throw "Root not found: $Root"
}
$root = (Resolve-Path -LiteralPath $Root).Path.TrimEnd('\','/')

# .git is always skipped in the filesystem fallback path (git handles it itself)
$allExcludeDirs = @($ExcludeDirs) + @('.git') | Select-Object -Unique

# ---- helpers ----

function Get-RelativePath([string]$full, [string]$base) {
    return ($full.Substring($base.Length).TrimStart('\','/') -replace '\\','/')
}

function Test-Excluded {
    param($FileInfo, [string]$Base, [string[]]$ExDirs, [string[]]$ExFiles)
    $rel = Get-RelativePath $FileInfo.FullName $Base
    $parts = $rel -split '/'
    if ($parts.Length -gt 1) {
        foreach ($d in $parts[0..($parts.Length - 2)]) {
            if ($ExDirs -contains $d) { return $true }
        }
    }
    foreach ($pat in $ExFiles) {
        if ($FileInfo.Name -like $pat) { return $true }
    }
    return $false
}

function Get-RepoFiles {
    param([string]$Base, [bool]$TrackedOnly, [bool]$NoGit)

    if (-not $NoGit) {
        $git = Get-Command git -ErrorAction SilentlyContinue
        if ($git) {
            $isRepo = $false
            try {
                $r = & git -C $Base rev-parse --is-inside-work-tree 2>$null
                $isRepo = ($LASTEXITCODE -eq 0 -and (($r -join '') -match 'true'))
            } catch { $isRepo = $false }

            if ($isRepo) {
                $gitArgs = @('-C', $Base, '-c', 'core.quotepath=false', 'ls-files')
                if ($TrackedOnly) {
                    $gitArgs += '--cached'
                    $mode = 'git ls-files (tracked only)'
                } else {
                    $gitArgs += @('--cached', '--others', '--exclude-standard')
                    $mode = 'git ls-files (tracked + untracked, .gitignore respected)'
                }

                $lines = & git @gitArgs 2>$null
                if ($LASTEXITCODE -ne 0) {
                    Write-Warning "git ls-files failed (exit $LASTEXITCODE); falling back to filesystem scan"
                } else {
                    Write-Host "Enumeration: $mode" -ForegroundColor Cyan
                    $out = New-Object System.Collections.Generic.List[System.IO.FileInfo]
                    foreach ($line in $lines) {
                        if ([string]::IsNullOrWhiteSpace($line)) { continue }
                        $full = Join-Path $Base ($line -replace '/','\')
                        if (Test-Path -LiteralPath $full -PathType Leaf) {
                            $out.Add((Get-Item -LiteralPath $full))
                        }
                    }
                    return $out
                }
            }
        }
    }

    Write-Host "Enumeration: filesystem scan (.git and ExcludeDirs skipped manually)" -ForegroundColor Yellow
    $out = New-Object System.Collections.Generic.List[System.IO.FileInfo]
    foreach ($f in (Get-ChildItem -LiteralPath $Base -Recurse -File -Force)) {
        $out.Add($f)
    }
    return $out
}

function Get-Sha256Hex([byte[]]$bytes) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash($bytes))).Replace('-','').ToLowerInvariant() }
    finally { $sha.Dispose() }
}

# ---- main ----

if ([System.IO.Path]::IsPathRooted($OutFile)) { $outPath = $OutFile }
else { $outPath = Join-Path (Get-Location).Path $OutFile }
$outDir = Split-Path -Parent $outPath
if ($outDir -and -not (Test-Path -LiteralPath $outDir)) {
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
}

# Always exclude the output file itself from the scan
$outFileBase = Split-Path -Leaf $outPath
$allExcludeFiles = @($ExcludeFiles) + @($outFileBase) | Select-Object -Unique

$candidates = Get-RepoFiles -Base $root -TrackedOnly:$TrackedOnly -NoGit:$NoGit

$toPack = @()
foreach ($f in ($candidates | Sort-Object FullName)) {
    if (Test-Excluded $f $root $allExcludeDirs $allExcludeFiles) { continue }
    $toPack += $f
}

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$sw = New-Object System.IO.StreamWriter($outPath, $false, $utf8NoBom)
$written = 0
$skipped = 0
$totalBytes = 0

try {
    $sw.WriteLine("=== PACK_START ===")
    $sw.WriteLine("ROOT: $(Split-Path -Leaf $root)")
    $sw.WriteLine("GENERATED: $([DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ'))")
    $sw.WriteLine("ENUMERATION: $(if ($NoGit) {'filesystem'} elseif ($TrackedOnly) {'git-tracked-only'} else {'git'})")
    $sw.WriteLine("")

    foreach ($f in $toPack) {
        $rel = Get-RelativePath $f.FullName $root
        if ($f.Length -gt $MaxFileSizeBytes) {
            Write-Warning "Skipping large file ($($f.Length) bytes): $rel"
            $skipped++
            continue
        }

        $bytes = [System.IO.File]::ReadAllBytes($f.FullName)
        $b64 = [Convert]::ToBase64String($bytes)
        $totalBytes += $bytes.Length

        $sw.WriteLine("=== FILE: $rel ===")
        $sw.WriteLine("SIZE: $($bytes.Length)")
        if ($ComputeSha256) { $sw.WriteLine("SHA256: $(Get-Sha256Hex $bytes)") }
        $sw.WriteLine("---BEGIN---")
        for ($i = 0; $i -lt $b64.Length; $i += 76) {
            $len = [Math]::Min(76, $b64.Length - $i)
            $sw.WriteLine($b64.Substring($i, $len))
        }
        $sw.WriteLine("---END---")
        $sw.WriteLine("")
        $written++
    }

    $sw.WriteLine("FILES: $written")
    $sw.WriteLine("SKIPPED: $skipped")
    $sw.WriteLine("TOTAL_BYTES: $totalBytes")
    $sw.WriteLine("=== PACK_END ===")
}
finally {
    $sw.Dispose()
}

Write-Host "Packed $written file(s), skipped $skipped, $totalBytes bytes -> $outPath"
Write-Host "Size on disk: $((Get-Item $outPath).Length) bytes"