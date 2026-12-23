# Microsoft Store package

This guide covers local MSIX builds, sideload testing, and the manual Partner Center handoff. Start with the [development prerequisites](Development.md#first-time-setup).

## Build

From the repository root on Windows, run:

```powershell
.\scripts\Build-MSIX.ps1
```

The build writes `SymlinkCreator-<version>-x64.msix`, `SymlinkCreator-<version>-arm64.msix`, and `SymlinkCreator-<version>.msixbundle` to `artifacts/msix/`. The version comes from `Directory.Build.props` with a fourth component of `0`. The build uses the pinned MakeAppx tool and normalizes package timestamps. Match the .NET SDK version and source commit when comparing hashes. CI saves the unsigned bundle as the `microsoft-store-msix` artifact.

The **Install and launch ARM64 MSIX** job downloads that bundle to a Windows ARM64 runner. It signs a temporary copy of the ARM64 package, installs it with its framework dependencies, and checks that the registered app runs natively and opens its versioned main window.

The MSIX bundles .NET 10 and declares dependencies on the shared `Microsoft.WindowsAppRuntime.2` and `Microsoft.VCLibs.140.00.UWPDesktop` framework packages. Rebuild the MSIX with a serviced .NET SDK to update the bundled runtime.

## Sideload and test

Use the package for the machine's native architecture. For a clean sideload machine, install the required framework packages first or supply their MSIX files to `Add-AppxPackage -DependencyPath`. See [Microsoft's dependency troubleshooting guide](https://learn.microsoft.com/windows/msix/msix-troubleshooting-guide).

In PowerShell, set the package path for the build you want to test. The commands create a temporary certificate with the package publisher as its subject and sign a separate copy. Run them as the user who will sideload the package. [Microsoft's signing guide](https://learn.microsoft.com/windows/msix/package/sign-msix-package-guide)

```powershell
$package = (Resolve-Path '.\artifacts\msix\SymlinkCreator-2.0.2.0-x64.msix').ProviderPath
$testPackage = Join-Path (Split-Path $package) 'SymlinkCreator-local-test.msix'
$testCertificate = [IO.Path]::ChangeExtension($testPackage, '.cer')
$makePri = dotnet msbuild .\SymlinkCreator.UI\SymlinkCreator.UI.csproj -nologo -p:Platform=x64 -getProperty:MakePriExe
$signTool = Join-Path (Split-Path $makePri) 'signtool.exe'
[xml]$manifest = Get-Content .\scripts\msix\AppxManifest.xml -Raw
$cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $manifest.Package.Identity.Publisher `
    -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddDays(7)
Copy-Item -LiteralPath $package -Destination $testPackage
& $signTool sign /fd SHA256 /sha1 $cert.Thumbprint $testPackage
if ($LASTEXITCODE -ne 0) { throw 'MSIX test signing failed.' }
Export-Certificate -Cert $cert -FilePath $testCertificate
$cert.Thumbprint
```

Open an administrator PowerShell window from the repository root and approve trusting this temporary certificate on the test machine:

```powershell
Import-Certificate -FilePath .\artifacts\msix\SymlinkCreator-local-test.cer `
    -CertStoreLocation Cert:\LocalMachine\TrustedPeople
```

Use a test account without an installed MSIX for this product. From the original, unelevated session, install the signed copy and launch **SymlinkCreator** from Start:

```powershell
Add-AppxPackage -Path $testPackage
```

Drag in a disposable file and folder with spaces or Unicode in their names. Create relative links in a separate writable folder on the same volume. Open both links and confirm they resolve to the original paths. Use a fresh destination folder for each run.

- With Developer Mode enabled, launch the package unelevated and verify both links are created without a UAC prompt. Select **Retain script** and verify that the generated Desktop `.cmd` file includes both links.
- Repeat with Developer Mode disabled using an account whose unelevated token lacks the **Create symbolic links** user right. Record whether a prompt appears for this package. If it prompts on the first link, verify approval creates both links. In a fresh destination, verify denial reports cancellation and the folder stays empty.

For an execution failure, check `%LOCALAPPDATA%\SymlinkCreator\Scripts` and the package's `LocalCache\Local` tree while the prompt is pending. The generated batch, wrapper, and stderr file must be accessible across the packaged UI and the elevated command process. Moving them to the default temp directory can still leave them under AppData. [MSIX AppData virtualization](https://learn.microsoft.com/windows/msix/desktop/desktop-to-uwp-behind-the-scenes#appdata-operations-on-windows-10-version-1903-and-later)

For pre-submission checks, open the [Windows SDK web installer](https://learn.microsoft.com/windows/apps/windows-sdk/downloads). Select **Windows App Certification Kit** and its required dependencies on the feature selection screen. In an administrator session for the same test account, run the kit against the installed package and review the report. [Windows App Certification Kit](https://learn.microsoft.com/windows/uwp/debug-test-perf/windows-app-certification-kit)

```powershell
$programFilesX86 = [Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
$appCert = Join-Path $programFilesX86 'Windows Kits\10\App Certification Kit\appcert.exe'
$packageFullName = (Get-AppxPackage -Name ArnobPaul.SymlinkCreator).PackageFullName
& $appCert reset
& $appCert test -packagefullname $packageFullName -reportoutputpath "$PWD\artifacts\msix\certification.xml"
```

After testing, close the app and remove the test registration and signing key in the original session:

```powershell
Get-AppxPackage -Name ArnobPaul.SymlinkCreator | Where-Object SignatureKind -eq Developer | Remove-AppxPackage
Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($cert.Thumbprint)" -DeleteKey
```

In the administrator session, remove the trust entry using the thumbprint printed above:

```powershell
Remove-Item -LiteralPath 'Cert:\LocalMachine\TrustedPeople\<thumbprint>'
```

### Verification status

The test-signed x64 MSIX installed and launched on Windows 11 Insider build 26300. With Developer Mode enabled, version 2.0.2 created relative links to a Unicode-named file and folder without a UAC prompt. Both links resolved to their targets, and the retained Desktop script contained both commands.

With Developer Mode disabled, the earlier x64 MSIX test required UAC. Approval created both relative links and retained the full Desktop script. Declining in a fresh destination reported cancellation and created no links.

Windows App Certification Kit 10.0.28000.3231 reported an overall warning for the x64 package. App resource validation passed after the MSIX resource map was generated from the package manifest. The optional blocked-executables check flagged process-launch references in the bundled runtime and the elevation fallback. The kit could not inspect DPI awareness, but the packaged window reported Per-Monitor V2 at runtime.

The GitHub Actions ARM64 smoke test installed version 2.0.2.0 from the Store bundle and confirmed that the app opened its main window as a native ARM64 process.

Interactive ARM64 link creation and UAC behavior, package launches on other Windows builds, clean framework dependency installation, and elevation with separate administrator credentials remain unverified.

## Partner Center handoff

In Partner Center, verify product `9N8WTRVCVRM1` and compare **Product identity** with [`scripts/msix/AppxManifest.xml`](../scripts/msix/AppxManifest.xml). Confirm the package version exceeds the latest uploaded version. Upload the original unsigned `.msixbundle` to **Packages** so the Store can sign it, then review the capability declaration and package validation results. [Partner Center package upload](https://learn.microsoft.com/windows/apps/publish/publish-your-app/msix/upload-app-packages)

In **Properties**, enter `https://github.com/arnobpl/SymlinkCreator/blob/main/docs/Privacy.md` as the privacy policy URL once it opens publicly without signing in. [Privacy policy text](Privacy.md) · [Partner Center privacy requirements](https://learn.microsoft.com/windows/apps/publish/publish-your-app/msix/support-info#privacy-policy)

In **Store listings**, upload the 1920 × 1080 PNG for the desktop screenshot. It is the same image shown in the README. [Desktop screenshot](assets/Screenshot.png)

Under **Submission options** → **Publishing hold options**, select **Don't publish this submission until I select Publish now**. Obtain explicit approval before submitting for certification. After certification, obtain explicit approval before selecting **Publish now**. [Partner Center publishing hold options](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/manage-submission-options)

The package declares `runFullTrust` and starts its UI at normal user privileges. It first tries to create links with its current permissions. If Windows reports that the required privilege is missing, the app requests elevation to create the remaining links via `mklink`. A protected destination can return **Access is denied** without a UAC prompt. Use a destination the signed-in user can write to. Microsoft's packaging guidance identifies elevation-dependent functionality and command utilities as potential barriers to Store certification. Certification of this package remains pending. [Microsoft packaging guidance](https://learn.microsoft.com/windows/msix/desktop/desktop-to-uwp-prepare)
