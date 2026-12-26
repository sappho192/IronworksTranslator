# Publishing IronworksTranslator

IronworksTranslator releases are built with the .NET CLI so GitVersion can stamp the executable correctly, then packaged with Velopack for installable releases and in-app updates.

## Prerequisites

Install the Velopack CLI version used by the app:

```powershell
dotnet tool install --global vpk --version 1.2.0
```

If it is already installed, keep it aligned with the `Velopack` NuGet package:

```powershell
dotnet tool update --global vpk --version 1.2.0
```

## Build A Release

Stable releases are the default:

```powershell
.\publish-release.ps1
```

Beta releases must use a SemVer prerelease label:

```powershell
.\publish-release.ps1 -ReleaseChannel Beta -PrereleaseLabel beta.1
```

The script:

1. Cleans `bin` and `obj` unless `-SkipClean` is used.
2. Restores packages.
3. Builds Release with GitVersion and the selected release channel.
4. Reads `src\IronworksTranslator\obj\gitversion.json`.
5. Publishes the framework-dependent `win-x64` app, launcher, and MiLMMT native probe to `publish\IronworksTranslator ({PACKAGE_VERSION})`.
6. Runs `vpk pack` and writes Stable Velopack assets to `Releases` or Beta assets to `Releases\beta`.

Velopack settings used by the script:

- `packId`: `Sappho192.IronworksTranslator`
- `packTitle`: `IronworksTranslator`
- `mainExe`: `IronworksTranslator.Launcher.exe`
- Stable `channel`: `win`
- Beta `channel`: `beta`
- `runtime`: `win-x64`
- `framework`: `net10.0-x64-desktop`

## Launcher And Administrator Rights

Velopack launches `IronworksTranslator.Launcher.exe`, which runs as the invoking user and handles Velopack startup hooks. On normal startup, the launcher starts `IronworksTranslator.exe` with the Windows `runas` verb, so the real WPF translator app still runs with administrator rights.

This keeps per-user Velopack install/update flows separate from the app's FFXIV memory access requirement. Installer first-run and update restart should show a UAC prompt from the launcher. If the user cancels the UAC prompt, installation should still be considered complete; only the app launch is cancelled.

## Release Assets

Upload these Stable Velopack files from `Releases` to a normal GitHub release:

- `Sappho192.IronworksTranslator-win-Setup.exe`
- `Sappho192.IronworksTranslator-{VERSION}-full.nupkg`
- `Sappho192.IronworksTranslator-{VERSION}-delta.nupkg` when generated
- `releases.win.json`

Upload these Beta Velopack files from `Releases\beta` to a GitHub prerelease:

- `Sappho192.IronworksTranslator-beta-Setup.exe`
- `Sappho192.IronworksTranslator-{VERSION}-beta.N-beta-full.nupkg`
- `Sappho192.IronworksTranslator-{VERSION}-beta.N-beta-delta.nupkg` when generated
- `releases.beta.json`

Optional generated files such as `Sappho192.IronworksTranslator-win-Portable.zip`, `assets.win.json`, and `RELEASES` are not required for the in-app updater.

The model files are not part of the default app update package. The app stores downloaded model/tokenizer data under `%LocalAppData%\IronworksTranslator\data`.

## Stable And Beta Rules

- Stable builds use GitHub non-prerelease releases and the Velopack `win` channel.
- Beta builds use GitHub prereleases and the Velopack `beta` channel.
- Do not upload `releases.beta.json` or Beta `.nupkg` files to a Stable GitHub release.
- Do not upload `releases.win.json` or Stable `.nupkg` files to a Beta GitHub prerelease.
- Beta versions must use labels such as `1.1.5-beta.1` and `1.1.5-beta.2`.
- When promoting a tested Beta to Stable, publish the Stable version without the prerelease label, such as `1.1.5`.
- The first Beta channel does not provide automatic downgrade back to Stable. Beta testers should reinstall the latest Stable installer to return to Stable.
- The `1.2.0-beta.*` packages were reset before public use. Start the launcher-based Beta line at `1.2.1-beta.1`; do not rely on automatic updates from `1.2.0-beta.*`.

## User data profiles

Only the application publish step in `publish-release.ps1` sets
`IronworksOfficialPublish=true`. Its Release single-file output uses the existing
`IronworksTranslator` profile for Stable and Beta, including portable runs and
`-SkipVelopack`. The publisher isolates its RID build under `bin/Release/official`
and `obj/Release/official` to keep it out of local incremental builds.

Debug, local Release and ordinary `dotnet publish` use `IronworksTranslator.Debug`.
The first development launch imports the latest compatible installed settings once.
Only model storage is shared. Do not set the publisher property in local profiles.

## Settings Schema Compatibility

Persisted settings files are isolated by schema version so reinstalling an older
application does not make it parse settings written by a newer schema.

- The unversioned `%APPDATA%\IronworksTranslator\settings.yaml` is the legacy
  version 1 downgrade snapshot and must remain readable by released older builds.
- Current settings use `settings.v{N}.yaml`, where `N` is
  `AppPaths.SettingsSchemaVersion`.
- A new schema imports the newest earlier snapshot once and then writes only its
  own versioned file.
- Previous schema files must not be overwritten after migration.
- Increment `SettingsSchemaVersion` before shipping any persisted property or
  value change that an older application may not deserialize.
- Settings that can be represented safely may be normalized during import, but
  compatibility must not rely on predicting every future enum or property value.

For 2.1.0, the settings schema is version 3 (`settings.v3.yaml`). On first
startup, version 2 settings are imported without overwriting `settings.v2.yaml`.
The new NPC display destination, manual translation languages, and expanded
manual translation layout are saved only in the version 3 file.

Version 2.2.0 uses schema 4 (`settings.v4.yaml`) to persist
`ui_settings.last_release_notes_app_version`. It imports the latest earlier
settings snapshot without modifying it. After startup terms are accepted,
the newest release notes for the build's channel open automatically once per
app version, before the update check. The displayed version is recorded only
after the notes dialog closes successfully; failed or empty fetches are retried
on a later launch. Release versions retain prerelease labels and omit build
metadata, matching the packaged informational version.

Version 2.4.0 uses schema 5 (`settings.v5.yaml`) because the local translator
now persists `Ironworks_1B` and `Ironworks_4B` (`Ironworks Translator v0.2`)
as the selectable `MiLMMTModelSize` values while retiring stock `MiLMMT`
profiles to temporary fallback. It imports `settings.v4.yaml` (or the latest
earlier snapshot) once without overwriting it, preserves supported quantization
choices during migration, and keeps older builds able to read their preserved
`settings.v4.yaml` or legacy `settings.yaml`.

Version 2.5.0 uses schema 6 (`settings.v6.yaml`) because `MiLMMTQuantization`
now adds `Q5_K_M` (`Ironworks Translator 1B/4B v0.3` with `Q5_K_M` and `Q8_0`
as the selectable quantizations, while retiring `v0.2` profiles to temporary
fallback). It imports `settings.v5.yaml` (or the latest earlier snapshot) once
without overwriting it, migrates legacy `Q4_K_M` choices to the target size's
default quantization (`1B -> Q8_0`, `4B -> Q5_K_M`), and keeps older builds
able to read their preserved `settings.v5.yaml`.

## Useful Options

```powershell
.\publish-release.ps1 -SkipClean
.\publish-release.ps1 -CreateZip
.\publish-release.ps1 -SkipVelopack
.\publish-release.ps1 -ReleaseChannel Beta -PrereleaseLabel beta.1
.\publish-release.ps1 -OutputDir "publish" -VelopackOutputDir "Releases"
```

`-CreateZip` is only for a legacy zip artifact. The installer and in-app updater use Velopack assets.

## Verification

After publishing, verify the executable version:

```powershell
(Get-Item "publish\IronworksTranslator (1.2.1-beta.1)\IronworksTranslator.exe").VersionInfo.FileVersion
(Get-Item "publish\IronworksTranslator (1.2.1-beta.1)\IronworksTranslator.Launcher.exe").VersionInfo.FileVersion
```

For MiLMMT runtime-pack releases, also verify that the publish directory contains
`IronworksMiLMMTNativeProbe.exe`, `LICENSES\llama.cpp-MIT.txt`, and the separate
`runtimes\win-x64\native\milmmt-cuda` and `milmmt-vulkan` directories. Run the
bundled verifier before packaging, then run the probe against each published `llama.dll`
on supported hardware. CUDA must report a `CUDA*` buffer and Vulkan must report a
`Vulkan*` buffer; full raw-prompt model smoke remains a public-release gate.

### Automated Release Verification Scripts

Official verification scripts live under `tools\release-verification\` and emit structured JSON reports:

1. **Sharlayan.Lite official NuGet provenance gate** (run after restoring into a dedicated official-only `NUGET_PACKAGES` cache):

   ```powershell
   .\tools\release-verification\Verify-SharlayanProvenance.ps1 `
       -CacheDir "C:\tmp\ironworks-2.4.0-nuget" `
       -CheckBuiltDlls `
       -OutputPath "Releases\2.4.0\SHARLAYAN-PROVENANCE.json"
   ```

2. **Pre-upload package, native runtime-pack, and feed verification** (extracts the Velopack `full.nupkg`, re-checks `Sharlayan.Lite` provenance, verifies binaries/licenses/manifests/CUDA & Vulkan packs, checks `releases.<channel>.json`, optionally runs hardware native probes and writes `<Version>-sha256.txt`):

   ```powershell
   .\tools\release-verification\Verify-ReleasePackage.ps1 `
       -Version "2.4.0" `
       -ReleaseDir "Releases\2.4.0" `
       -PublishDir "publish\IronworksTranslator (2.4.0)" `
       -CacheDir "C:\tmp\ironworks-2.4.0-nuget" `
       -RunHardwareNativeProbe `
       -WriteSha256File
   ```

3. **Post-upload public GitHub Release verification** (checks release flags, `/releases/latest` for Stable, release notes body, cross-channel isolation, and anonymous download SHA-256/digest match):

   ```powershell
   .\tools\release-verification\Verify-PublicRelease.ps1 `
       -Version "2.4.0" `
       -ReleaseDir "Releases\2.4.0" `
       -NotesFile "Releases\2.4.0-release-notes.md"
   ```

For Beta releases, pass `-ReleaseChannel Beta` to `Verify-ReleasePackage.ps1` and `Verify-PublicRelease.ps1`.

For local update testing, build two different versions into the same `Releases` folder, install the older `Setup.exe`, then launch it and confirm it updates to the newer release.

After the update package download succeeds, verify that the Velopack `Packages` directory retains only the newest full `.nupkg`. Older full packages, delta packages, and incomplete `.partial` downloads are removed automatically before restart; this cleanup does not remove `Setup.exe`, installed application files, settings, logs, or model data.

For local Beta update testing, build two different Beta versions into `Releases\beta`, install the older `Sappho192.IronworksTranslator-beta-Setup.exe`, then launch it and confirm it updates to the newer Beta release.

## Why Not Visual Studio Publish?

Visual Studio builds may not run GitVersion correctly for this WPF project. Use `publish-release.ps1` for release builds so the app uses the installed user data profile.
