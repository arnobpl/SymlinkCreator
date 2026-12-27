# Symlink Creator

[![CI](https://github.com/arnobpl/SymlinkCreator/actions/workflows/ci.yml/badge.svg)](https://github.com/arnobpl/SymlinkCreator/actions/workflows/ci.yml)
[![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![Release](https://img.shields.io/github/v/release/arnobpl/SymlinkCreator)](https://github.com/arnobpl/SymlinkCreator/releases/latest)
[![Website](https://img.shields.io/badge/Website-arnobpl.org-176DC1)](https://arnobpl.org/symlink-creator/)

Symlink Creator is a free, open-source Windows GUI for creating multiple file and folder symbolic links (symlinks) at once. Add multiple existing source paths, choose one destination folder, and let the app create the links for you without writing [`mklink`](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/mklink) commands or batch scripts by hand.

[<img src="https://get.microsoft.com/images/en-us%20dark.svg" alt="Get Symlink Creator from the Microsoft Store" width="200">](https://apps.microsoft.com/detail/9N8WTRVCVRM1)

![Symlink Creator showing multiple source paths and one destination folder](docs/assets/Screenshot.png "Symlink Creator for Windows")

**Batch workflow:** many sources → one destination folder → one link per source.

## Features

- **Batch symlink creation:** turn multiple source files and folders into links in one destination folder with a single operation.
- **Flexible input:** select files or folders, drag them from File Explorer, or drop text containing one path per line.
- **Target path control:** use relative targets when the source and destination are on the same drive, or use absolute targets when the links must remain independent of the destination's location.
- **Reviewable commands:** optionally retain the generated `.cmd` file on the Desktop for review or troubleshooting.
- **Reusable startup options:** preselect language, theme, path behavior, script retention, and success-dialog behavior from a Windows shortcut.
- **Localized interface:** available in English, Bengali, German, Spanish, French, Japanese, Korean, Brazilian Portuguese, and Simplified Chinese.
- **Free and open source:** released under the [MIT License](LICENSE).

## Get Symlink Creator

Symlink Creator runs on x64 and ARM64 PCs with Windows 10 or Windows 11.

### Install from the Microsoft Store

[Get Symlink Creator from the Microsoft Store](https://apps.microsoft.com/detail/9N8WTRVCVRM1). The free Store version requires Windows 10 build 19041 or later.

### Install via WinGet

> [!TIP]
> WinGet installs the required dependencies and adds the `symlinkcreator` command alias.

```powershell
winget install --id ArnobPaul.SymlinkCreator --exact
```

After installation, launch Symlink Creator from PowerShell:

```powershell
symlinkcreator
```

### Manual download

📦 [Download for x64](https://github.com/arnobpl/SymlinkCreator/releases/latest/download/Symlink.Creator.x64.zip)

📦 [Download for ARM64](https://github.com/arnobpl/SymlinkCreator/releases/latest/download/Symlink.Creator.arm64.zip)

🗂️ [View all releases](https://github.com/arnobpl/SymlinkCreator/releases)

Not sure which ZIP to choose? Open **Settings → System → About** and check **System type**. Choose x64 for an x64-based processor or ARM64 for an ARM-based processor.

#### Manual ZIP prerequisites

<details>
<summary>Show prerequisite commands</summary>

Before running the framework-dependent ZIP, install its prerequisites:

```powershell
winget source update
winget install --id Microsoft.DotNet.Runtime.10 --exact --source winget
winget install --id Microsoft.WindowsAppRuntime.2 --exact --source winget
$vcArchitecture = if ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64') { 'arm64' } else { 'x64' }
$vcRuntime = "Microsoft.VCRedist.2015+.$vcArchitecture"
winget install --id $vcRuntime --exact --source winget
```

</details>

After installing the prerequisites, extract the ZIP and run `SymlinkCreator.exe` from the extracted folder.

## New to symbolic links?

A symbolic link is a small filesystem entry that points to a file or folder somewhere else. Most applications can open the link as though the target existed at the link's location. The target's contents are not duplicated, and changes made through the link affect the original target.

| Option | How it behaves | Best suited for |
| --- | --- | --- |
| **Symbolic link** | Appears at a filesystem path and redirects applications to the original file or folder | Making the same content available from another path without duplicating it |
| **Windows shortcut (`.lnk`)** | Opens another item through Windows Shell, but remains a separate shortcut file | Launching files, folders, or applications interactively |
| **Copy** | Creates independent data that consumes additional storage and can diverge from the original | Keeping a separate version that must survive changes to the original |

Deleting a symbolic link removes the link, not its target. Moving or deleting the target breaks the link until its target path is restored. Software such as backup, cloud-sync, and game-management tools may choose whether to follow symbolic links, so verify their behavior before relying on a linked layout.

## Common use cases

- **Organize media in more than one collection.** Keep music or videos in an artist, album, or project structure while building a separate favorites collection from links. The same media stays in one place and does not consume storage twice.

- **Bring scattered content into one working folder.** Make selected files or folders appear together for a media server, development tool, or other application without reorganizing the originals. This is especially convenient when many links need to be created at once.

- **Move game or application data without changing its expected path.** After moving a folder to a faster or larger drive, create a folder symlink in the original parent directory. The application can continue using its familiar path while the data lives on the other drive.

- **Reuse shared development assets.** Keep common configuration, tools, SDKs, or large assets in one location and link them into the project directories where they are expected.

## How Symlink Creator works

For every source path, Symlink Creator plans a link with the same file or folder name inside the selected destination directory. It validates the paths and name collisions before creating links with its current permissions. If Windows reports that the required privilege is missing, the app requests administrator permission to create the remaining links using `mklink`. Each source stays in its original location.

## How to use Symlink Creator

1. Add one or more source files or folders:
   - Select them with **Add files** or **Add folders**.
   - Drag them from File Explorer into the source list.
   - Drop text containing one source path per line into the source list.
2. Enter an existing destination directory, or choose one with **Browse**. Symlink Creator creates one link for each source in this directory.
3. Choose the options you need:
   - Use relative paths when the source and destination are on the same drive.
   - Retain the generated command script on the Desktop after execution.
   - Hide the success dialog for unattended or repeated operations.
4. Select **Create symlinks**. Windows may ask for administrator permission.

Example newline-separated input:

```text
D:\TestingSymlinkCreator\Src\MyFile1.txt
D:\TestingSymlinkCreator\Src\MyFile2.txt
```

### Shortcut options

You can append these startup options to a Windows shortcut's target to configure how Symlink Creator behaves when it starts:

- `--no-elevation-warning` hides the drag-and-drop warning when Symlink Creator is launched as administrator.
- `--language <tag>` selects the app language for that launch. Use one of the locale-folder names under [`SymlinkCreator.UI/Strings`](SymlinkCreator.UI/Strings), such as `zh-CN`, `ja-JP`, `pt-BR`, or `ko-KR`. Windows language settings are unchanged.
- `--theme <dark|light>` overrides the Windows theme for that launch. The equals form such as `--theme=dark` is also supported. Omitting the option keeps following the Windows theme.
- `--absolute-paths` makes each symlink point to the source using its complete path, even when a shorter relative path could be used. This keeps the link target independent of the destination folder's location.
- `--retain-script` keeps a generated `.cmd` file on the Desktop after symlink creation. It contains the equivalent `mklink` commands for the full set of links.
- `--hide-success-dialog` skips the confirmation dialog after symlink creation succeeds. Error and canceled-operation dialogs are still shown.

For a WinGet installation, first find the command alias path in PowerShell:

```powershell
where.exe symlinkcreator
```

Copy the path that this command returns into the shortcut target, followed by the desired options. For example:

```text
"C:\Users\<username>\AppData\Local\Microsoft\WinGet\Links\symlinkcreator.exe" --language zh-CN --theme dark --absolute-paths --retain-script --hide-success-dialog
```

The three checkbox preferences apply only to that launch and can still be changed using the checkboxes. Theme selection, language selection, and elevation-warning suppression are startup-only options.

## Administrative rights

Windows Developer Mode or an assigned **Create symbolic links** user right can allow creation without a UAC prompt. You also need write access to the destination. [Windows symbolic-link API](https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-createsymboliclinkw) · [Windows security policy documentation](https://learn.microsoft.com/en-us/windows/security/threat-protection/security-policy-settings/create-symbolic-links)

If Windows reports **Access is denied**, choose a destination you can write to. To create links in a deliberately protected folder where administrators can write, open `SymlinkCreator.exe` from the portable ZIP using **Run as administrator**. File Explorer may block drag-and-drop into the elevated window. Use the app's file and folder pickers in that session.

## Development

Build, test, and release instructions are available in the [development and release guide](docs/Development.md).

For MSIX builds and local package testing, see the [Microsoft Store package guide](docs/Store.md).

## Privacy

See how SymlinkCreator handles file paths and generated scripts in the [privacy policy](docs/Privacy.md).

## License

Symlink Creator is available under the [MIT License](LICENSE).

## Support Symlink Creator

<details>
<summary>Show ways to support</summary>

Symlink Creator is free and open source. If it saves you time, you can support its continued maintenance.

<a href="https://ko-fi.com/arnobpl" target="_blank" rel="noopener"><img src="https://storage.ko-fi.com/cdn/kofi6.png?v=6" height="36" alt="Support Symlink Creator on Ko-fi"></a>

You can donate via [PayPal](https://paypal.me/arnobpl).

<img src="docs/assets/qr-paypal.jpg" alt="PayPal QR Code" width="200">

You can also send crypto tokens to the following addresses:

<table>
  <thead>
    <tr>
      <th>Blockchain</th>
      <th>QR Code and Address</th>
    </tr>
  </thead>
  <tbody>
    <tr>
      <td>Ethereum</td>
      <td>
        <img src="docs/assets/QR-Ethereum.png" alt="Ethereum QR Code" width="200"><br>
        <code>0x2536B9A9a6b49234db2006482f43d02BEE6FDd07</code>
      </td>
    </tr>
    <tr>
      <td>Bitcoin</td>
      <td>
        <img src="docs/assets/QR-Bitcoin.png" alt="Bitcoin QR Code" width="200"><br>
        <code>bc1qwhwqal63y629ltnyhvr0txl5xngnhh9dv9u5yf</code>
      </td>
    </tr>
  </tbody>
</table>

You can also support the project by starring the repository, sharing feedback, or telling others about Symlink Creator. Thank you for using Symlink Creator and sharing your thoughts.

</details>

Happy Symlinking!
