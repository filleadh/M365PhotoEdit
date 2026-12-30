# Microsoft 365 Photo Manager

A native Windows WPF administrator tool for replacing Microsoft 365 user photos through Microsoft Graph. Supports individual updates, email/UPN-matched bulk updates, square crop/zoom/rotation previews, backups before replacing, cancellation, and result exports.

## Run

Open `artifacts\win-x64\M365PhotoEdit.App.exe` after publishing, or extract the release ZIP and run the executable. The self-contained Windows x64 build does not require installing .NET. Windows 10/11 x64 is the intended platform; this build is unsigned, so your organization's application-control policy or SmartScreen may require approval.

For development, install the .NET 10 SDK:

```powershell
dotnet run --project src\M365PhotoEdit.App
dotnet test M365PhotoEdit.sln --configuration Release
```

## Setup and permissions

See [INSTRUCTIONS.md](INSTRUCTIONS.md) for app registration, Graph permissions, the People Administrator role, and the photo update policy. The same instructions are shown on the app's **About** tab (embedded at build time).

Settings are stored only in `%LOCALAPPDATA%\M365PhotoEdit\settings.json`.

## Update one user

1. Configure and save a protected backup folder, then sign in.
2. On **One user**, search by the start of the display name, email, or UPN. Searches require two characters and return at most 200 results; narrow the query if it is too broad.
3. Select the intended directory user, click **Load selected user / refresh**, and verify the displayed UPN.
4. Choose a JPEG or PNG. Use zoom, horizontal/vertical positioning, and rotation to review the exact square replacement preview. For images with camera orientation metadata, check the preview and rotate manually if necessary.
5. Leave **Back up existing photo** selected (the default) or clear it, click **Upload photo**, verify the target in the confirmation, and approve.

When backup is selected, the app fetches the current photo again immediately before replacement and writes its original bytes to a unique backup file. If there is no current photo (Graph returns 404), it records that fact and proceeds without a backup. Any other read failure or backup failure prevents the upload. If backup is cleared, the current photo is not read or saved and cannot be recovered by this app. Successful uploads are reported as accepted by Graph; Teams, Outlook, and other Microsoft 365 caches may take time to reflect them. Use refresh to retrieve the current Graph photo.

## Bulk updates

- Select up to **200** JPEG/PNG files named after the exact user email or UPN, for example `alex.smith@contoso.com.jpg`.
- Click **Preflight and preview**. Each filename is resolved by exact UPN or `mail`, not fuzzy display name. Missing, ambiguous, invalid images, and multiple files targeting the same directory ID are blocked.
- Preflight creates immutable JPEG bytes using a centered square crop. Review the target UPNs and previews before applying. Bulk does not support per-row manual cropping; use the one-user workflow for those photos.
- A cancelled or incomplete preflight cannot be applied. Adding/removing files invalidates the preflight.
- Click **Upload ready photos** and confirm the count. Only ready rows upload, sequentially. Other rows are skipped; individual failures are retained and processing continues. With **Back up existing photos** selected (the default), each photo is backed up immediately before its upload.
- Export the results CSV for per-user outcomes and backup paths. Completed rows are not automatically repeated; run a new preflight if you intentionally want to retry or reapply.
- Cancellation cannot undo completed writes, and an in-flight write may complete even if the client cancels or times out. Refresh that user's photo before retrying. Bulk writes are not transactional and there is no automatic rollback.

## Backups and privacy

Backups default to `%LOCALAPPDATA%\M365PhotoEdit\Backups`. Files are named `username_date_time_ID.jpg`, for example `alex@contoso.com_2026-12-30_134931_a1b2c3d4.jpg` (user principal name, local date and time, random ID); original files never overwrite each other. Characters Windows does not allow are replaced with `-`, and very long names are shortened. Filenames identify people, so protect the folder. A backup is only finalized after its complete write. To restore, choose a saved photo in the one-user workflow and review it before uploading (the tool re-encodes it).

Photos, directory identifiers, and exported logs/results are personal data. Restrict folder access, use BitLocker or your organization's approved storage, and define retention/deletion policies. Backups are not encrypted by this app. Activity is held in memory unless you explicitly save it. No passwords, client secrets, or access tokens are written to disk; MSAL's token cache exists only in memory. Signing out clears the application's account cache, not your browser's Microsoft session.

## Troubleshooting

- **AADSTS50011 / redirect mismatch**: configure `http://localhost` on the Mobile and desktop platform.
- **Missing scopes / consent required**: verify all three delegated permissions and tenant-wide admin consent; sign out and sign in again.
- **Graph 403**: check delegated consent, active administrator role/PIM, administrative-unit scope, target restrictions, and tenant policies. A successful read does not prove write access.
- **Graph 429 / 503 / 504**: transient responses retry up to three times, honoring server delays up to 30 seconds per retry. Longer requested delays fail explicitly so you can retry later rather than retrying prematurely.
- **Backup access denied / disk full**: choose a writable protected folder and resolve storage errors. The upload will not proceed.
- **Large or corrupt image**: source images must be at most 30 MB and 40 million pixels. Uploads are normalized to a 648 x 648 JPEG on a white background, quality 90, and checked against Graph's 4 MB limit.
- **No photo**: only an actual Graph 404 is treated as a missing photo. Other HTTP errors include the Graph error code and request ID when supplied.

Sovereign clouds, personal Microsoft accounts, Azure AD B2C, unattended application-credential mode, photo deletion, and automatic rollback are not implemented.

## Publish

```powershell
dotnet publish src\M365PhotoEdit.App\M365PhotoEdit.App.csproj --configuration Release --runtime win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None --output artifacts\win-x64
Compress-Archive -Path artifacts\win-x64\M365PhotoEdit.App.exe,README.md,INSTRUCTIONS.md,LICENSE -DestinationPath artifacts\M365PhotoEdit-win-x64.zip -Force
```

The About tab shows the version (`<Version>` in the app project), a build number (UTC `yyyyMMdd.HHmm`), and the build date. Pass `-p:BuildNumber=123` to supply your own build number.

Tests exercise Graph request shapes, exact-match ambiguity, pagination safety, throttling, photo size/type rejection, backup persistence/errors, and image crop/JPEG output. They use fake HTTP responses and do not modify Microsoft 365. Live sign-in and tenant write behavior require your configured registration and an authorized operator.

After publishing, `.\tests\SmokeTest.ps1` launches that executable and checks window startup, tab navigation, and rejection of invalid configuration through Windows UI Automation. Run it in an interactive Windows desktop session. It does not save settings, sign in, or call Microsoft Graph, and it closes only the process it started.

## License

This project is licensed under the [MIT License](LICENSE), also available on the app's About tab. Third-party dependencies have their own license terms.
