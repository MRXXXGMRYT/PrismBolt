[CmdletBinding()]
param(
    [string]$Version = '1.0.0',
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [string]$OutputDir = '',
    [switch]$FrameworkDependent,
    [switch]$SkipTests
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot

$Version = $Version.Trim()
if ($Version.StartsWith('v') -or $Version.StartsWith('V')) {
    $Version = $Version.Substring(1)
}
if ($Version -notmatch '^\d+\.\d+\.\d+([-.][0-9A-Za-z.-]+)?$') {
    throw "Version '$Version' is not a valid semantic version (expected MAJOR.MINOR.PATCH or MAJOR.MINOR.PATCH-prerelease)."
}

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot 'artifacts'
}
elseif (-not [System.IO.Path]::IsPathRooted($OutputDir)) {
    $OutputDir = Join-Path (Get-Location).Path $OutputDir
}
$OutputDir = [System.IO.Path]::GetFullPath($OutputDir)

$staging = Join-Path $OutputDir 'staging'
$payloadDir = Join-Path $staging 'payload'
$appOut = Join-Path $staging 'app'
$mcpOut = Join-Path $staging 'mcp'
$updaterOut = Join-Path $staging 'updater'
$installerOut = Join-Path $staging 'installer'
$zipPath = Join-Path $OutputDir 'PrismBolt-win-x64.zip'
$setupName = "PrismBolt-Setup-$Version.exe"
$setupPath = Join-Path $OutputDir $setupName
$sumsPath = Join-Path $OutputDir 'SHA256SUMS.txt'
$selfContained = 'true'
if ($FrameworkDependent) {
    $selfContained = 'false'
}

function Invoke-DotNet {
    param([string[]]$Arguments)
    Write-Host ("> dotnet " + ($Arguments -join ' '))
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments[0]) failed with exit code $LASTEXITCODE."
    }
}

function Publish-Project {
    param(
        [string]$ProjectPath,
        [string]$Destination,
        [string[]]$ExtraProperties = @()
    )

    $arguments = @(
        'publish',
        (Join-Path $repoRoot $ProjectPath),
        '-c', $Configuration,
        '-r', $Runtime,
        '--self-contained', $selfContained,
        "-p:Version=$Version",
        '-p:DebugType=none',
        '-p:DebugSymbols=false',
        '--nologo',
        '-v:minimal',
        '-o', $Destination
    )
    if ($ExtraProperties.Count -gt 0) {
        $arguments += $ExtraProperties
    }

    Invoke-DotNet $arguments
}

function Copy-Tree {
    param(
        [string]$Source,
        [string]$Destination
    )

    $sourceFull = (Resolve-Path -LiteralPath $Source).Path
    if (-not (Test-Path -LiteralPath $Destination)) {
        New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    }

    $destinationFull = (Resolve-Path -LiteralPath $Destination).Path
    $sourcePrefix = $sourceFull.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
    Get-ChildItem -LiteralPath $sourceFull -Recurse -File | ForEach-Object {
        $relative = $_.FullName.Substring($sourcePrefix.Length)
        $target = Join-Path $destinationFull $relative
        $parent = Split-Path -Parent $target
        if (-not (Test-Path -LiteralPath $parent)) {
            New-Item -ItemType Directory -Force -Path $parent | Out-Null
        }

        Copy-Item -LiteralPath $_.FullName -Destination $target -Force
    }
}

function Get-Sha256Lower {
    param([string]$Path)
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Format-Size {
    param([long]$Bytes)
    if ($Bytes -ge 1GB) {
        return ('{0:N2} GB' -f ($Bytes / 1GB))
    }
    if ($Bytes -ge 1MB) {
        return ('{0:N1} MB' -f ($Bytes / 1MB))
    }
    if ($Bytes -ge 1KB) {
        return ('{0:N1} KB' -f ($Bytes / 1KB))
    }
    return "$Bytes B"
}

if (-not (Test-Path -LiteralPath $OutputDir)) {
    New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
}
if (Test-Path -LiteralPath $staging) {
    Remove-Item -LiteralPath $staging -Recurse -Force
}
Get-ChildItem -LiteralPath $OutputDir -File -Filter 'PrismBolt-Setup-*.exe' -ErrorAction SilentlyContinue |
    Remove-Item -Force
foreach ($old in @($zipPath, $sumsPath)) {
    if (Test-Path -LiteralPath $old) {
        Remove-Item -LiteralPath $old -Force
    }
}

$completed = $false
try {
    Write-Host "PrismBolt release $Version ($Configuration, $Runtime, self-contained: $selfContained)"
    Write-Host "Repository: $repoRoot"
    Write-Host "Output:     $OutputDir"

    if (-not $SkipTests) {
        Write-Host ''
        Write-Host '== Running tests =='
        Invoke-DotNet @(
            'test',
            (Join-Path $repoRoot 'tests\PrismBolt.Tests\PrismBolt.Tests.csproj'),
            '-c', $Configuration,
            '--nologo',
            '-v:minimal'
        )
    }

    Write-Host ''
    Write-Host '== Publishing browser, MCP server, and updater =='
    New-Item -ItemType Directory -Force -Path $appOut, $mcpOut, $updaterOut, $payloadDir | Out-Null
    Publish-Project 'src\PrismBolt.App\PrismBolt.App.csproj' $appOut
    Publish-Project 'src\PrismBolt.Mcp\PrismBolt.Mcp.csproj' $mcpOut
    Publish-Project 'src\PrismBolt.Updater\PrismBolt.Updater.csproj' $updaterOut

    Copy-Tree $appOut $payloadDir
    Copy-Tree $mcpOut $payloadDir
    Copy-Tree $updaterOut $payloadDir

    # XML documentation files from NuGet packages are not needed at runtime.
    Get-ChildItem -LiteralPath $payloadDir -File -Filter '*.xml' | Remove-Item -Force
    Get-ChildItem -LiteralPath $payloadDir -File -Filter '*.pdb' | Remove-Item -Force -ErrorAction SilentlyContinue

    $versionPath = Join-Path $payloadDir 'version.txt'
    [System.IO.File]::WriteAllText(
        $versionPath,
        $Version + "`n",
        (New-Object System.Text.UTF8Encoding($false))
    )

    Write-Host ''
    Write-Host '== Validating payload =='
    foreach ($required in @(
        'PrismBolt.exe',
        'PrismBolt.Mcp.exe',
        'PrismBoltUpdater.exe',
        'version.txt',
        'Assets\AdBlock\easylist.txt',
        'Assets\AdBlock\easyprivacy.txt',
        'Assets\Readability\Readability.js'
    )) {
        $candidate = Join-Path $payloadDir $required
        if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            throw "The published payload is missing '$required'."
        }
    }

    $payloadFiles = Get-ChildItem -LiteralPath $payloadDir -Recurse -File
    Write-Host ("Payload files: {0} ({1})" -f $payloadFiles.Count, (Format-Size (($payloadFiles | Measure-Object -Property Length -Sum).Sum)))

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    Write-Host "== Creating $zipPath =="
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $payloadDir,
        $zipPath,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $false
    )

    $zip = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        $entryNames = @($zip.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
        foreach ($requiredEntry in @(
            'PrismBolt.exe',
            'PrismBolt.Mcp.exe',
            'PrismBoltUpdater.exe',
            'version.txt',
            'Assets/AdBlock/easylist.txt',
            'Assets/Readability/Readability.js'
        )) {
            if ($entryNames -notcontains $requiredEntry) {
                throw "The payload zip is missing '$requiredEntry'."
            }
        }
    }
    finally {
        $zip.Dispose()
    }

    Write-Host ''
    Write-Host '== Publishing installer with embedded payload =='
    New-Item -ItemType Directory -Force -Path $installerOut | Out-Null
    Publish-Project 'src\PrismBolt.Installer\PrismBolt.Installer.csproj' $installerOut @(
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true',
        "-p:PayloadZip=$zipPath"
    )

    $installerFiles = @(Get-ChildItem -LiteralPath $installerOut -File | Where-Object { $_.Extension -ne '.pdb' })
    if ($installerFiles.Count -ne 1 -or $installerFiles[0].Name -ne 'installer.exe') {
        $names = ($installerFiles | ForEach-Object { $_.Name }) -join ', '
        throw "Expected a single-file installer.exe publish output, found: $names"
    }

    Copy-Item -LiteralPath $installerFiles[0].FullName -Destination $setupPath -Force

    # Verify the installer reports the requested version and has the payload embedded.
    $versionOut = Join-Path $staging 'installer-version.stdout.txt'
    $versionErr = Join-Path $staging 'installer-version.stderr.txt'
    $versionProcess = Start-Process -FilePath $setupPath -ArgumentList @('--version') -Wait -PassThru -WindowStyle Hidden -RedirectStandardOutput $versionOut -RedirectStandardError $versionErr
    $reportedVersion = ''
    if (Test-Path -LiteralPath $versionOut) {
        $reportedVersion = ([System.IO.File]::ReadAllText($versionOut)).Trim()
    }
    if ($versionProcess.ExitCode -ne 0 -or $reportedVersion -ne $Version) {
        throw "Installer --version returned '$reportedVersion' (exit $($versionProcess.ExitCode)); expected '$Version'."
    }

    Write-Host ''
    Write-Host '== Writing SHA256SUMS.txt =='
    $setupHash = Get-Sha256Lower $setupPath
    $zipHash = Get-Sha256Lower $zipPath
    $sums = @(
        "$setupHash  $setupName",
        "$zipHash  PrismBolt-win-x64.zip"
    ) -join "`n"
    [System.IO.File]::WriteAllText(
        $sumsPath,
        $sums + "`n",
        (New-Object System.Text.UTF8Encoding($false))
    )

    $setupInfo = Get-Item -LiteralPath $setupPath
    $zipInfo = Get-Item -LiteralPath $zipPath
    Write-Host ''
    Write-Host '== Release artifacts =='
    Write-Host ("{0}  {1}  sha256={2}" -f $setupInfo.Name, (Format-Size $setupInfo.Length), $setupHash)
    Write-Host ("{0}  {1}  sha256={2}" -f $zipInfo.Name, (Format-Size $zipInfo.Length), $zipHash)
    Write-Host ("{0}  {1}" -f (Split-Path -Leaf $sumsPath), (Format-Size (Get-Item -LiteralPath $sumsPath).Length))
    $completed = $true
}
finally {
    if ($completed) {
        try {
            if (Test-Path -LiteralPath $staging) {
                Remove-Item -LiteralPath $staging -Recurse -Force
            }
        }
        catch {
            Write-Warning "Could not remove staging directory '$staging': $($_.Exception.Message)"
        }
    }
    else {
        Write-Warning "Release build failed. Staging files were kept at '$staging' for inspection."
    }
}
