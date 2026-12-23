# SymlinkCreator privacy policy

SymlinkCreator is published by Arnob Paul. The app has no sign-in, ads, analytics, or automatic error reporting. It does not send your selected paths or operation details to the publisher.

## File and folder paths

SymlinkCreator uses the source and destination paths you provide to check those locations and create the links you request. Paths can include personal information such as your Windows username. The app may display paths in its window or error messages. Each symbolic link stores its target path and stays at the destination until you remove it.

If you choose a network location, Windows may access that location to check paths or create links. If you use a synced folder, your sync service may sync files or links stored there.

## Scripts and diagnostics

If Windows requires administrator permission, SymlinkCreator uses temporary command scripts and an error-output file. They can contain file paths and error details. The app normally stores them in `SymlinkCreator\Scripts` under Windows local app data and removes them after the operation. Windows can redirect this folder for an MSIX installation. An interrupted run or a locked file can leave temporary files behind.

If you enable **Retain script**, the app saves a readable `.cmd` file containing the batch commands and paths to your Windows Desktop. It stays there until you delete it. You can inspect or delete retained scripts and leftover temporary files with File Explorer. Access to these files is governed by Windows folder permissions.

## Website and support

The **Project website** link in About opens your browser. Websites and services you visit handle their own data under their own policies.

You can contact the publisher about privacy through GitHub Issues. Issues are public, so remove personal file paths and other private information before posting. [SymlinkCreator issues](https://github.com/arnobpl/SymlinkCreator/issues)
