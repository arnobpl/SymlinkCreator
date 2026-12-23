#Requires -Version 7.6
#Requires -RunAsAdministrator

[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $BundlePath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Import-Module (Join-Path $PSScriptRoot 'ScriptSupport.psm1') -Force
if ((Get-HostPlatform) -ne 'ARM64') {
    throw 'The MSIX launch test requires native Windows ARM64.'
}

function Read-PackageManifest {
    param([System.IO.Compression.ZipArchive] $Archive, [string] $Name)

    $entry = $Archive.GetEntry($Name)
    if ($null -eq $entry) { throw "Missing package entry '$Name'." }
    $reader = [System.IO.StreamReader]::new($entry.Open())
    try {
        [xml] $reader.ReadToEnd()
    }
    finally {
        $reader.Dispose()
    }
}

$projectPath = Join-Path (Split-Path -Parent $PSScriptRoot) 'SymlinkCreator.UI\SymlinkCreator.UI.csproj'
$bundleFile = (Resolve-Path -LiteralPath $BundlePath).ProviderPath
& dotnet restore $projectPath -p:Platform=ARM64
if ($LASTEXITCODE -ne 0) { throw 'Could not restore the ARM64 package dependencies.' }

$sdkArguments = @($projectPath, '-nologo', '-p:Configuration=Release', '-p:Platform=ARM64')
$sdkOutput = & dotnet msbuild @sdkArguments '-getProperty:MakePriExe' '-getItem:AppxPackageRegistration'
if ($LASTEXITCODE -ne 0) { throw 'Could not resolve SignTool and the Windows App Runtime package.' }
$sdk = $sdkOutput | ConvertFrom-Json
$sdkTools = Split-Path -Parent (Split-Path -Parent $sdk.Properties.MakePriExe)
$signTool = Join-Path $sdkTools 'arm64\signtool.exe'

$scratch = New-Item -ItemType Directory -Path (Join-Path ([System.IO.Path]::GetTempPath()) "symlinkcreator-arm64-$([guid]::NewGuid().ToString('N'))")
$testPackage = Join-Path $scratch.FullName 'arm64-test.msix'
$certificatePath = Join-Path $scratch.FullName 'arm64-test.cer'
$frameworkArchive = Join-Path $scratch.FullName 'DesktopAppInstaller_Dependencies.zip'
$frameworkPackage = Join-Path $scratch.FullName 'VCLibs.arm64.appx'
$certificate = $null
$packageName = $null
$appProcess = $null
try {
    $bundle = [System.IO.Compression.ZipFile]::OpenRead($bundleFile)
    try {
        $bundleManifest = Read-PackageManifest $bundle 'AppxMetadata/AppxBundleManifest.xml'
        $armPackage = @($bundleManifest.Bundle.Packages.Package | Where-Object {
                $_.Architecture -eq 'arm64' -and $_.Type -eq 'application'
            })
        if ($armPackage.Count -ne 1) { throw 'Expected one ARM64 application package in the bundle.' }
        $entry = $bundle.GetEntry($armPackage[0].FileName)
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $testPackage)
    }
    finally {
        $bundle.Dispose()
    }

    $archive = [System.IO.Compression.ZipFile]::OpenRead($testPackage)
    try {
        $manifest = Read-PackageManifest $archive 'AppxManifest.xml'
    }
    finally {
        $archive.Dispose()
    }
    $identity = $manifest.Package.Identity
    $application = $manifest.Package.Applications.Application
    if ($identity.ProcessorArchitecture -ne 'arm64' -or (Get-AppxPackage -Name $identity.Name)) {
        throw 'Expected an ARM64 package that is not already installed.'
    }
    $processName = [System.IO.Path]::GetFileNameWithoutExtension($application.Executable)
    $packageName = $identity.Name

    $dependencies = @(foreach ($dependency in $manifest.Package.Dependencies.PackageDependency) {
            $installed = Get-AppxPackage -Name $dependency.Name -PackageTypeFilter Framework | Where-Object {
                $_.Architecture -in 'Arm64', 'Neutral' -and $_.Publisher -eq $dependency.Publisher -and
                [version] $_.Version -ge [version] $dependency.MinVersion
            }
            if ($installed) { continue }

            if ($dependency.Name -eq 'Microsoft.VCLibs.140.00.UWPDesktop') {
                # Microsoft-signed 14.0.33728.0 framework from the WinGet catalog.
                $uri = 'https://github.com/microsoft/winget-cli/releases/download/v1.9.25180/DesktopAppInstaller_Dependencies.zip'
                $expectedHash = 'EEBA62F08531C8669B3E5FB895CE8800AE66D798739CDA2B4AEF2A1D80A5F3C5'
                Invoke-WebRequest -Uri $uri -OutFile $frameworkArchive
                if ((Get-FileHash -LiteralPath $frameworkArchive).Hash -ne $expectedHash) {
                    throw 'The Microsoft VCLibs dependency archive did not match its WinGet hash.'
                }
                $frameworks = [System.IO.Compression.ZipFile]::OpenRead($frameworkArchive)
                try {
                    $entry = $frameworks.GetEntry('arm64/Microsoft.VCLibs.140.00.UWPDesktop_14.0.33728.0_arm64.appx')
                    [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $frameworkPackage)
                }
                finally {
                    $frameworks.Dispose()
                }
                $frameworkPackage
                continue
            }

            $runtime = @($sdk.Items.AppxPackageRegistration | Where-Object {
                    $_.Architecture -eq 'arm64' -and $_.WindowsAppSDK -eq 'true' -and
                    [System.IO.Path]::GetFileNameWithoutExtension($_.FullPath) -eq $dependency.Name
                })
            if ($runtime.Count -ne 1) { throw "Could not resolve framework '$($dependency.Name)'." }
            $runtime[0].FullPath
        })

    $signing = @{
        Type              = 'CodeSigningCert'
        Subject           = $identity.Publisher
        CertStoreLocation = 'Cert:\CurrentUser\My'
        NotAfter          = (Get-Date).AddHours(2)
    }
    $certificate = New-SelfSignedCertificate @signing
    & $signTool sign /fd SHA256 /sha1 $certificate.Thumbprint $testPackage
    if ($LASTEXITCODE -ne 0) { throw 'Could not sign the temporary ARM64 package.' }
    Export-Certificate -Cert $certificate -FilePath $certificatePath | Out-Null
    Import-Certificate -FilePath $certificatePath -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null

    $install = @{ Path = $testPackage }
    if ($dependencies.Count -gt 0) { $install.DependencyPath = $dependencies }
    Add-AppxPackage @install
    $installedPackage = Get-AppxPackage -Name $packageName
    if ($installedPackage.Architecture -ne 'Arm64' -or [version] $installedPackage.Version -ne [version] $identity.Version) {
        throw 'The installed package does not match the bundle architecture and version.'
    }
    Write-Information "Installed $($installedPackage.PackageFullName)." -InformationAction Continue

    $executable = Join-Path $installedPackage.InstallLocation $application.Executable
    $applicationId = "$($installedPackage.PackageFamilyName)!$($application.Id)"
    Write-Information "Activating $applicationId from session $([System.Diagnostics.Process]::GetCurrentProcess().SessionId)." -InformationAction Continue
    Start-Process -FilePath "$env:SystemRoot\explorer.exe" -ArgumentList "shell:AppsFolder\$applicationId" -WindowStyle Hidden

    $deadline = [datetime]::UtcNow.AddSeconds(45)
    do {
        $appProcess = Get-Process -Name $processName -ErrorAction SilentlyContinue | Where-Object {
            $_.Path -eq $executable -and $_.MainWindowHandle -ne [IntPtr]::Zero
        } | Select-Object -First 1
        if ($null -ne $appProcess) { break }
        Start-Sleep -Milliseconds 500
    } while ([datetime]::UtcNow -lt $deadline)

    $expectedVersion = ([version] $identity.Version).ToString(3)
    if ($null -eq $appProcess -or $appProcess.WaitForExit(1000) -or $appProcess.MainWindowTitle -notlike "* v$expectedVersion") {
        throw "The installed ARM64 app '$applicationId' did not keep its versioned main window open."
    }

    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class Arm64SmokeTestNative
{
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWow64Process2(IntPtr process, out ushort processMachine, out ushort nativeMachine);
}
'@
    $processMachine = [uint16] 0
    $nativeMachine = [uint16] 0
    if (-not [Arm64SmokeTestNative]::IsWow64Process2($appProcess.Handle, [ref] $processMachine, [ref] $nativeMachine) -or
        $processMachine -ne 0 -or $nativeMachine -ne 0xAA64) {
        throw "The app process did not run natively on ARM64 (process $processMachine, OS $nativeMachine)."
    }
    Write-Information "Launched native ARM64 window '$($appProcess.MainWindowTitle)' (PID $($appProcess.Id))." -InformationAction Continue
}
finally {
    if ($null -ne $packageName) {
        Get-AppxPackage -Name $packageName | ForEach-Object {
            $package = $_
            $installedExecutable = Join-Path $package.InstallLocation $application.Executable
            Get-Process -Name $processName -ErrorAction SilentlyContinue |
                Where-Object { $_.Path -eq $installedExecutable } | Stop-Process -ErrorAction SilentlyContinue
            $package | Remove-AppxPackage -ErrorAction Continue
        }
    }
    if ($null -ne $certificate) {
        $trustEntry = "Cert:\LocalMachine\TrustedPeople\$($certificate.Thumbprint)"
        if (Test-Path -LiteralPath $trustEntry) { Remove-Item -LiteralPath $trustEntry -ErrorAction Continue }
        Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($certificate.Thumbprint)" -DeleteKey -ErrorAction Continue
    }
    foreach ($file in @($testPackage, $certificatePath, $frameworkArchive, $frameworkPackage)) {
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -ErrorAction Continue }
    }
    Remove-Item -LiteralPath $scratch.FullName -ErrorAction Continue
}
