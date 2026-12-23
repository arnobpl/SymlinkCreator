#Requires -Version 7.6

[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Invoke-MakeAppx {
    param([string[]] $Arguments)

    $output = & $makeAppx @Arguments
    if ($LASTEXITCODE -ne 0) {
        $output | Out-Host
        throw "MakeAppx $($Arguments[0]) failed with exit code $LASTEXITCODE."
    }
}

function Write-PackageMap {
    param([string] $Layout, [string] $MappingPath, [string] $OrderedLayout)

    $relativePaths = @(Get-ChildItem -LiteralPath $Layout -File -Recurse -Force |
        ForEach-Object { [System.IO.Path]::GetRelativePath($Layout, $_.FullName) })
    [Array]::Sort($relativePaths, [StringComparer]::Ordinal)
    $entries = foreach ($relativePath in $relativePaths) {
        $sourcePath = Join-Path $Layout $relativePath
        if ($OrderedLayout) {
            # MakeAppx can read inputs in filesystem order even with a sorted map.
            # Populate a fresh layout in order so incremental publish copy order
            # does not influence the package.
            $orderedPath = Join-Path $OrderedLayout $relativePath
            [System.IO.Directory]::CreateDirectory((Split-Path -Parent $orderedPath)) | Out-Null
            [System.IO.File]::Copy($sourcePath, $orderedPath)
            [System.IO.File]::SetLastWriteTimeUtc($orderedPath, [datetime]::UnixEpoch)
            $sourcePath = $orderedPath
        }
        '"{0}" "{1}"' -f $sourcePath, $relativePath
    }
    # Use a BOM so mapping files support non-ASCII checkout paths.
    Set-Content -LiteralPath $MappingPath -Value (@('[Files]') + $entries) -Encoding Unicode
}

function Write-PackageTimestamp {
    param([string] $PackagePath)

    # MakeAppx emits ZIP64 records even for small packages. Normalize only the DOS
    # timestamps. Repacking with ZipArchive breaks the ZIP64 structure and can
    # change the local header sizes recorded in AppxBlockMap.xml.
    $stream = [System.IO.File]::Open($PackagePath, 'Open', 'ReadWrite', 'None')
    try {
        $reader = [System.IO.BinaryReader]::new($stream)
        $writer = [System.IO.BinaryWriter]::new($stream)
        $dosTimestamp = [uint32] 0x00210000 # 1980-01-01 00:00:00

        # The 20-byte ZIP64 locator precedes the 22-byte end record (no ZIP comment).
        $stream.Position = $stream.Length - 42
        if ($reader.ReadUInt32() -ne 0x07064B50) { throw "Missing MakeAppx ZIP64 locator in '$PackagePath'." }
        $stream.Position += 4
        $endRecord = $reader.ReadUInt64()
        $stream.Position = $endRecord
        if ($reader.ReadUInt32() -ne 0x06064B50) { throw "Missing ZIP64 end record in '$PackagePath'." }
        $stream.Position = $endRecord + 32
        $entryCount = $reader.ReadUInt64()
        $stream.Position += 8 # Skip central directory size.
        $entryPosition = $reader.ReadUInt64()

        for ($index = 0; $index -lt $entryCount; $index++) {
            $stream.Position = $entryPosition
            if ($reader.ReadUInt32() -ne 0x02014B50) { throw "Invalid ZIP directory entry in '$PackagePath'." }
            $stream.Position = $entryPosition + 28
            $nameLength = $reader.ReadUInt16()
            $extraLength = $reader.ReadUInt16()
            $commentLength = $reader.ReadUInt16()
            $stream.Position = $entryPosition + 42
            $headerPosition = [uint64] $reader.ReadUInt32()
            if ($headerPosition -eq [uint32]::MaxValue) {
                $stream.Position = $entryPosition + 46 + $nameLength
                if ($extraLength -lt 28 -or $reader.ReadUInt16() -ne 1 -or $reader.ReadUInt16() -lt 24) {
                    throw "Missing MakeAppx ZIP64 entry offsets in '$PackagePath'."
                }
                $stream.Position += 16 # Skip ZIP64 uncompressed and compressed sizes.
                $headerPosition = $reader.ReadUInt64()
            }

            $stream.Position = $headerPosition
            if ($reader.ReadUInt32() -ne 0x04034B50) { throw "Invalid ZIP local header in '$PackagePath'." }
            $stream.Position = $headerPosition + 10
            $writer.Write($dosTimestamp)
            $stream.Position = $entryPosition + 12
            $writer.Write($dosTimestamp)
            $entryPosition += 46 + $nameLength + $extraLength + $commentLength
        }
    }
    finally {
        $stream.Dispose()
    }
}

Import-Module (Join-Path $PSScriptRoot 'ScriptSupport.psm1') -Force
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$projectDirectory = Join-Path $repositoryRoot 'SymlinkCreator.UI'
$projectPath = Join-Path $projectDirectory 'SymlinkCreator.UI.csproj'
$sourceDirectory = Join-Path $PSScriptRoot 'msix'
$version = [version] (Get-ProjectVersion -BuildPropsPath (Join-Path $repositoryRoot 'Directory.Build.props'))
if ($version.Major -lt 1 -or $version.Build -lt 0 -or $version.Revision -ne -1 -or
    $version.Major -gt 65535 -or $version.Minor -gt 65535 -or $version.Build -gt 65535) {
    throw "Project version '$version' must have three Store-compatible components (major.minor.patch)."
}
$packageVersion = "$version.0"
$packageBaseName = "SymlinkCreator-$packageVersion"
$outputDirectory = Join-Path $repositoryRoot 'artifacts\msix'
$stagingDirectory = Join-Path $outputDirectory ".staging-$([guid]::NewGuid().ToString('N'))"
$packageDirectory = Join-Path $stagingDirectory 'packages'
$mappingPath = Join-Path $stagingDirectory 'files.txt'
$manifestTemplate = Get-Content -LiteralPath (Join-Path $sourceDirectory 'AppxManifest.xml') -Raw
$resourceRoot = Join-Path $projectDirectory 'Strings'
$priConfig = Join-Path $projectDirectory 'priconfig.xml'
$makePri = $null
$makeAppx = $null

Push-Location $repositoryRoot
try {
    New-Item -ItemType Directory -Path $packageDirectory -Force | Out-Null
    foreach ($architecture in 'x64', 'arm64') {
        $platform = if ($architecture -eq 'arm64') { 'ARM64' } else { 'x64' }
        $layout = Join-Path $stagingDirectory $architecture
        Write-Information "Publishing the $architecture Store application..." -InformationAction Continue
        & dotnet publish $projectPath --configuration Release --runtime "win-$architecture" --self-contained `
            -p:Platform=$platform -p:ContinuousIntegrationBuild=true -p:WindowsAppSdkBootstrapInitialize=false `
            --output $layout
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet publish for $architecture failed with exit code $LASTEXITCODE."
        }

        if ($null -eq $makeAppx) {
            $properties = & dotnet msbuild $projectPath -p:Configuration=Release -p:Platform=$platform `
                '-getProperty:MakePriExe,WinAppSDKPackageName,MicrosoftWindowsAppSDKFoundationAppXVersion'
            if ($LASTEXITCODE -ne 0) {
                throw 'Could not resolve the Windows SDK tools and Windows App Runtime dependency.'
            }
            $buildProperties = ($properties | ConvertFrom-Json).Properties
            $makePri = $buildProperties.MakePriExe
            $makeAppx = Join-Path (Split-Path -Parent $makePri) 'makeappx.exe'
            if (-not (Test-Path -LiteralPath $makeAppx -PathType Leaf)) {
                throw "MakeAppx.exe was not found in the pinned Windows SDK build tools at '$makeAppx'."
            }
            if (-not $buildProperties.WinAppSDKPackageName -or -not $buildProperties.MicrosoftWindowsAppSDKFoundationAppXVersion) {
                throw 'The Windows App Runtime package name or version is missing.'
            }
            $manifestTemplate = $manifestTemplate.Replace('__WINDOWS_APP_RUNTIME_NAME__', $buildProperties.WinAppSDKPackageName).
                Replace('__WINDOWS_APP_RUNTIME_VERSION__', $buildProperties.MicrosoftWindowsAppSDKFoundationAppXVersion)
        }

        $manifest = $manifestTemplate.Replace('__VERSION__', $packageVersion).Replace('__ARCHITECTURE__', $architecture)
        $manifestPath = Join-Path $layout 'AppxManifest.xml'
        Set-Content -LiteralPath $manifestPath -Value $manifest -Encoding utf8NoBOM
        # The Store package's resource map must be named after its manifest identity.
        $priPath = Join-Path $layout 'resources.pri'
        $priOutput = & $makePri new /pr $resourceRoot /cf $priConfig /mn $manifestPath /of $priPath /o 2>&1
        if ($LASTEXITCODE -ne 0) {
            $priOutput -replace '\x00' | Out-Host
            throw "MakePri failed for the $architecture Store package with exit code $LASTEXITCODE."
        }
        Copy-Item -Path (Join-Path $sourceDirectory 'Assets\*.png') -Destination (Join-Path $layout 'Assets')

        Write-PackageMap -Layout $layout -MappingPath $mappingPath -OrderedLayout "$layout-ordered"
        $packagePath = Join-Path $packageDirectory "$packageBaseName-$architecture.msix"
        # Parallel compression can change the ZIP and block map entry order.
        Invoke-MakeAppx -Arguments @('pack', '/np', '/f', $mappingPath, '/p', $packagePath)
        Write-PackageTimestamp -PackagePath $packagePath
    }

    Write-PackageMap -Layout $packageDirectory -MappingPath $mappingPath
    $bundlePath = Join-Path $stagingDirectory "$packageBaseName.msixbundle"
    Invoke-MakeAppx -Arguments @('bundle', '/f', $mappingPath, '/p', $bundlePath, '/bv', $packageVersion)
    Write-PackageTimestamp -PackagePath $bundlePath

    foreach ($package in @(Get-ChildItem -LiteralPath $packageDirectory -File) + (Get-Item -LiteralPath $bundlePath)) {
        $destination = Join-Path $outputDirectory $package.Name
        Move-Item -LiteralPath $package.FullName -Destination $destination -Force
        $hash = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash
        Write-Information "$destination (SHA-256 $hash)" -InformationAction Continue
    }
}
finally {
    Pop-Location
    if (Test-Path -LiteralPath $stagingDirectory -PathType Container) {
        $resolvedStaging = (Resolve-Path -LiteralPath $stagingDirectory).ProviderPath
        $resolvedOutput = (Resolve-Path -LiteralPath $outputDirectory).ProviderPath
        if ([System.IO.Path]::GetDirectoryName($resolvedStaging) -eq $resolvedOutput) {
            Remove-Item -LiteralPath $resolvedStaging -Recurse -Force
        }
    }
}
