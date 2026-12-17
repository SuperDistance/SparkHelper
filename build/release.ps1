<#
.SYNOPSIS
  Builds a SparkHelper release: win-arm64 zip(s) + SHA256SUMS.txt in ./dist.

.DESCRIPTION
  Two flavours:
    SparkHelper-<ver>-win-arm64.zip       self-contained single-file exes (no .NET install needed)
    SparkHelper-<ver>-win-arm64-fx.zip    framework-dependent (small; needs the .NET 10 Desktop Runtime arm64)
  Both contain SparkHelper.exe (tray app), spark.exe (CLI + elevated tuning helper), documentation, and GPU tools.
  SHA256SUMS.txt covers the ZIPs from this invocation. Other files in the output directory are preserved.

.EXAMPLE
  ./build/release.ps1                 # version from Directory.Build.props
  ./build/release.ps1 -Version 0.3.0  # override (CI passes the tag)
  ./build/release.ps1 -OutputDirectory C:\temp\spark-release
#>
[CmdletBinding()]
param(
    [string]$Version,
    [switch]$SkipFramework,
    # Only verify that the packaged documentation links resolve inside the package; build nothing.
    [switch]$CheckOnly,
    [string]$Dotnet = 'dotnet',
    # Inside OneDrive the release zips (~1 GB per build) would be uploaded on every build: default to a local folder.
    [string]$OutputDirectory = $(if ((Split-Path $PSScriptRoot -Parent) -like '*\OneDrive*' -and $env:LOCALAPPDATA) { Join-Path $env:LOCALAPPDATA 'SparkHelper-dev\dist' } else { Join-Path (Split-Path $PSScriptRoot -Parent) 'dist' })
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $Version) {
    $Version = ([xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version |
        Select-Object -First 1
}

# Accept a version or its v-prefixed tag. Restrict the filename and MSBuild version to the same syntax.
$versionNumber = '(?:0|[1-9][0-9]*)'
$prereleaseId = '(?:0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*)'
if ($Version -cnotmatch "\Av?($versionNumber\.$versionNumber\.$versionNumber(?:-$prereleaseId(?:\.$prereleaseId)*)?)\z") {
    throw "Invalid release version '$Version'. Use 0.3.0 or v0.3.0, optionally with a suffix such as -rc.1."
}
$Version = $Matches[1]

# The documentation shipped inside both ZIPs.
$packageFiles = @(
    'README.md', 'CHANGELOG.md', 'LICENSE', 'CONTRIBUTING.md', 'SECURITY.md', 'CODE_OF_CONDUCT.md'
    'assets/brand/logo.svg'
    'docs/ARCHITECTURE.md', 'docs/CLI.md', 'docs/COMPATIBILITY.md', 'docs/FAQ.md', 'docs/FAN.md'
    'docs/POWER-BUDGET.md', 'docs/RESEARCH.md', 'docs/SUSTAINED.md', 'docs/THERMAL-PROVIDERS.md', 'docs/UNDERVOLT.md'
    'docs/images/screenshot.png', 'docs/images/settings.png', 'docs/images/sustained.png', 'docs/images/load-test.png'
    'docs/images/chart-speed-light.svg', 'docs/images/chart-speed-dark.svg', 'docs/images/chart-draw-light.svg'
    'docs/images/chart-draw-dark.svg', 'docs/images/chart-efficiency-light.svg', 'docs/images/chart-efficiency-dark.svg'
    'tools/readme_charts.py'
    'tools/gpu_load.py', 'tools/gpu_verify.py'
    'tools/linux-ec/README.md'
)
# Every relative link or image in a packaged Markdown file must point at something that is in the package, otherwise the
# link is dead inside an extracted release. Checked against the file list, before anything is built.
function Test-PackageLinks([string]$Root, [string[]]$Files) {
    $packaged = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in $Files) {
        $path = $file.Replace('\', '/')
        [void]$packaged.Add($path)
        while ($path.Contains('/')) { $path = $path.Substring(0, $path.LastIndexOf('/')); [void]$packaged.Add($path) }
    }
    $missing = foreach ($file in $Files | Where-Object { $_ -like '*.md' }) {
        $fullPath = Join-Path $Root $file
        if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) { throw "Packaged file '$file' does not exist." }
        $text = [IO.File]::ReadAllText($fullPath)
        $text = [regex]::Replace($text, '(?ms)^[ \t]*(```|~~~).*?^[ \t]*\1[ \t]*$', '')   # fenced code
        $text = [regex]::Replace($text, '`[^`\r\n]*`', '')                                # inline code
        $targets = @([regex]::Matches($text, '\]\(\s*(<[^>\r\n]*>|[^)\s]*)') | ForEach-Object { $_.Groups[1].Value.Trim('<', '>') }) +
            @([regex]::Matches($text, '(?i)\b(?:href|src)\s*=\s*["'']([^"'']*)["'']') | ForEach-Object { $_.Groups[1].Value })
        $directory = [IO.Path]::GetDirectoryName($file)
        foreach ($target in $targets | Sort-Object -Unique) {
            if ($target -eq '' -or $target.StartsWith('#') -or $target.StartsWith('//') -or $target -match '\A[A-Za-z][A-Za-z0-9+.-]*:') { continue }
            $relative = [Uri]::UnescapeDataString(($target -split '[#?]')[0])
            $parts = [Collections.Generic.List[string]]::new()
            if (-not $relative.StartsWith('/') -and $directory) { $parts.AddRange([string[]]($directory.Replace('\', '/') -split '/')) }
            $climbs = $false
            foreach ($part in $relative.Replace('\', '/') -split '/') {
                if ($part -eq '' -or $part -eq '.') { continue }
                if ($part -eq '..') { if ($parts.Count -eq 0) { $climbs = $true; break }; $parts.RemoveAt($parts.Count - 1) }
                else { $parts.Add($part) }
            }
            if ($climbs) { continue }   # leaves the repository, e.g. ../../issues
            $resolved = $parts -join '/'
            if ($resolved -ne '' -and -not $packaged.Contains($resolved)) { "$file -> $target (expected $resolved)" }
        }
    }
    if ($missing) {
        throw "Packaged Markdown links to files that are not in the package. Add them to `$packageFiles or fix the links:`n  " + ($missing -join "`n  ")
    }
}

Test-PackageLinks $root $packageFiles
if ($CheckOnly) { Write-Host "Package links OK ($($packageFiles.Count) files)."; return }

$outputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$dist = [IO.Directory]::CreateDirectory($outputPath)
$work = Join-Path $dist.FullName ('.release-' + [IO.Path]::GetRandomFileName())
[IO.Directory]::CreateDirectory($work) | Out-Null
$keepWork = $false

Push-Location $root
try {
    & $Dotnet test SparkHelper.slnx -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Unit tests failed.' }
    & $Dotnet run --project src/SparkHelper.Cli -c Release -- selftest
    if ($LASTEXITCODE -ne 0) { throw 'CLI selftest failed.' }

    $flavours = @(@{ Suffix = ''; SelfContained = 'true' })
    if (-not $SkipFramework) { $flavours += @{ Suffix = '-fx'; SelfContained = 'false' } }
    $projects = @(
        @{ Path = 'src/SparkHelper.App'; Exe = 'SparkHelper.exe' }
        @{ Path = 'src/SparkHelper.Cli'; Exe = 'spark.exe' }
    )
    $publishProperties = @(
        '-p:RuntimeIdentifier=win-arm64', '-p:PublishSingleFile=true', '-p:DebugType=none', "-p:Version=$Version"
    )

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archives = foreach ($f in $flavours) {
        $name = "SparkHelper-$Version-win-arm64$($f.Suffix)"
        $package = Join-Path $work $name
        [IO.Directory]::CreateDirectory($package) | Out-Null

        foreach ($project in $projects) {
            $publishDir = Join-Path $work "$([IO.Path]::GetFileNameWithoutExtension($project.Exe))$($f.Suffix)-publish"
            & $Dotnet publish $project.Path -c Release --self-contained $f.SelfContained @publishProperties -o $publishDir |
                Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Publish failed for $($project.Path)." }
            Copy-Item -LiteralPath (Join-Path $publishDir $project.Exe) -Destination $package
        }

        foreach ($file in $packageFiles) {
            $destination = Join-Path $package $file
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)) | Out-Null
            Copy-Item -LiteralPath $file -Destination $destination
        }

        if (-not $dotnetRuntime) {
            # Resolve the exact packs used by publish once (they are the same for every flavour), including installations with a custom NuGet cache.
            # Needs the win-arm64 restore that the first publish performs, so it cannot run before the loop.
            $assetJson = & $Dotnet msbuild src/SparkHelper.App -nologo -v:q -clp:ErrorsOnly `
                '-t:ResolveFrameworkReferences,ResolvePackageAssets' '-getItem:ResolvedRuntimePack,RuntimeCopyLocalItems' `
                -p:Configuration=Release -p:SelfContained=true @publishProperties
            if ($LASTEXITCODE -ne 0) {
                $assetJson | Out-Host
                throw 'Could not locate .NET redistribution notices.'
            }
            $assets = ($assetJson -join "`n" | ConvertFrom-Json).Items
            $dotnetRuntime = ($assets.ResolvedRuntimePack | Where-Object FrameworkName -EQ 'Microsoft.NETCore.App').PackageDirectory
            $desktopRuntime = ($assets.ResolvedRuntimePack | Where-Object FrameworkName -EQ 'Microsoft.WindowsDesktop.App').PackageDirectory
            $management = $assets.RuntimeCopyLocalItems | Where-Object NuGetPackageId -EQ 'System.Management'
            $managementPackage = $management.FullPath.Substring(0, $management.FullPath.Length - $management.PathInPackage.Length)
        }

        if ($f.SelfContained -eq 'true') {
            Copy-Item -LiteralPath (Join-Path $desktopRuntime 'LICENSE') -Destination (Join-Path $package 'LICENSE-WindowsDesktop.txt')
            Copy-Item -LiteralPath (Join-Path $dotnetRuntime 'THIRD-PARTY-NOTICES.TXT') `
                -Destination (Join-Path $package 'THIRD-PARTY-NOTICES-DotNet.txt')
        }
        Copy-Item -LiteralPath (Join-Path $dotnetRuntime 'LICENSE.TXT') -Destination (Join-Path $package 'LICENSE-DotNet.txt')
        Copy-Item -LiteralPath (Join-Path $managementPackage 'THIRD-PARTY-NOTICES.TXT') `
            -Destination (Join-Path $package 'THIRD-PARTY-NOTICES-System.Management.txt')

        $archive = Join-Path $work "$name.zip"
        [IO.Compression.ZipFile]::CreateFromDirectory($package, $archive, [IO.Compression.CompressionLevel]::Optimal, $false)
        Get-Item -LiteralPath $archive
    }

    $sums = $archives | ForEach-Object {
        '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name
    }
    $manifest = Join-Path $work 'SHA256SUMS.txt'
    [IO.File]::WriteAllText($manifest, (($sums -join "`n") + "`n"), [Text.Encoding]::ASCII)

    # Finish both builds and the manifest before replacing any existing outputs.
    $releaseFiles = @($archives) + (Get-Item -LiteralPath $manifest)
    $lockPath = Join-Path $dist.FullName '.sparkhelper-release.lock'
    $outputLock = [IO.FileStream]::new(
        $lockPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None,
        4096, [IO.FileOptions]::DeleteOnClose
    )
    $published = @()
    try {
        foreach ($file in $releaseFiles) {
            $destination = Join-Path $dist.FullName $file.Name
            $backup = "$($file.FullName).previous"
            if ([IO.File]::Exists($destination)) {
                [IO.File]::Replace($file.FullName, $destination, $backup)
            }
            else {
                [IO.File]::Move($file.FullName, $destination)
            }
            $published += @{ Destination = $destination; Backup = $backup }
        }
    }
    catch {
        $keepWork = $true
        foreach ($file in $published) {
            if ([IO.File]::Exists($file.Backup)) {
                [IO.File]::Replace($file.Backup, $file.Destination, "$($file.Backup).rollback")
            }
            else {
                [IO.File]::Delete($file.Destination)
            }
        }
        $keepWork = $false
        throw
    }
    finally { $outputLock.Dispose() }

    $published | ForEach-Object { Get-Item -LiteralPath $_.Destination } |
        Format-Table Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } -AutoSize
}
finally {
    Pop-Location
    if ($keepWork) {
        Write-Warning "Release recovery files remain in $work."
    }
    else {
        $resolvedWork = Get-Item -LiteralPath (Resolve-Path -LiteralPath $work).ProviderPath
        if ($resolvedWork.Parent.FullName.TrimEnd('\') -ne $dist.FullName.TrimEnd('\')) {
            throw "Release staging directory was outside $($dist.FullName)."
        }
        Remove-Item -LiteralPath $resolvedWork.FullName -Recurse -Force
    }
}
