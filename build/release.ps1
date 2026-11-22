<#
.SYNOPSIS
  Builds a SparkHelper release: win-arm64 zip(s) + SHA256SUMS.txt in ./dist.

.DESCRIPTION
  Two flavours, like G-Helper offers:
    SparkHelper-<ver>-win-arm64.zip       self-contained single-file exes (no .NET install needed)
    SparkHelper-<ver>-win-arm64-fx.zip    framework-dependent (small; needs the .NET 10 Desktop Runtime arm64)
  Both contain SparkHelper.exe (tray app), spark.exe (CLI + elevated tuning helper), tools/, README, LICENSE.

.EXAMPLE
  ./build/release.ps1                 # version from Directory.Build.props
  ./build/release.ps1 -Version 0.3.0  # override (CI passes the tag)
#>
[CmdletBinding()]
param(
    [string]$Version,
    [switch]$SkipFramework,
    [string]$Dotnet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    if (-not $Version) { $Version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version | Select-Object -First 1 }
    $Version = $Version.TrimStart('v')
    $dist = Join-Path $root 'dist'
    if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
    New-Item -ItemType Directory $dist | Out-Null

    & $Dotnet test SparkHelper.slnx -c Release
    if ($LASTEXITCODE -ne 0) { throw 'unit tests failed' }
    & $Dotnet run --project src/SparkHelper.Cli -c Release -- selftest
    if ($LASTEXITCODE -ne 0) { throw 'selftest failed' }

    $flavours = @(@{ Name = ''; Args = @('--self-contained', 'true') })
    if (-not $SkipFramework) { $flavours += @{ Name = '-fx'; Args = @('--self-contained', 'false') } }

    foreach ($f in $flavours) {
        $name = "SparkHelper-$Version-win-arm64$($f.Name)"
        $stage = Join-Path $dist $name
        foreach ($proj in 'SparkHelper.App', 'SparkHelper.Cli') {
            & $Dotnet publish "src/$proj" -c Release -r win-arm64 @($f.Args) `
                -p:PublishSingleFile=true -p:DebugType=none -p:Version=$Version -o $stage
            if ($LASTEXITCODE -ne 0) { throw "publish $proj failed" }
        }
        Copy-Item tools (Join-Path $stage 'tools') -Recurse
        Copy-Item README.md, CHANGELOG.md $stage
        if (Test-Path LICENSE) { Copy-Item LICENSE $stage }
        Get-ChildItem $stage -Filter *.pdb -Recurse | Remove-Item -Force
        Compress-Archive -Path (Join-Path $stage '*') -DestinationPath "$stage.zip" -CompressionLevel Optimal
        Remove-Item $stage -Recurse -Force
    }

    $sums = Get-ChildItem $dist -Filter *.zip | ForEach-Object { "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name }
    $sums | Set-Content (Join-Path $dist 'SHA256SUMS.txt') -Encoding ascii
    Get-ChildItem $dist | Format-Table Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } -AutoSize
}
finally { Pop-Location }
