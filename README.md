[![Donate](https://img.shields.io/badge/donate-paypal-brightgreen.svg)](http://klocmansoftware.weebly.com/donate.html)
[![GitHub release](https://img.shields.io/github/release/klocman/Bulk-Crap-Uninstaller.svg)](https://github.com/Klocman/Bulk-Crap-Uninstaller/releases)
[![license](https://img.shields.io/github/license/klocman/Bulk-Crap-Uninstaller.svg)](https://github.com/Klocman/Bulk-Crap-Uninstaller/blob/master/Licence.txt)

### [:warning: Looking for maintainers :warning:](https://github.com/Klocman/Bulk-Crap-Uninstaller/discussions/289)

# Bulk Crap Uninstaller
Bulk Crap Uninstaller (or BCUninstaller) is a free (as in speech) program uninstaller. It excels at removing large amounts of applications with minimal user input. It can clean up leftovers, detect orphaned applications, run uninstallers according to premade lists, and much more! Even though BCU was made with IT pros in mind, it can be used by anyone with a basic understanding of how applications are installed/uninstalled in Windows.

BCU is fully compatible with Windows Store Apps, Steam, Windows Features and has special support for many uninstalling systems (NSIS, InnoSetup, Msiexec, and many other). Check below for a full list of functions.

Bulk Crap Uninstaller is licensed under Apache 2.0 open source license, and can be used in both private and commercial settings for free and with no obligations, as long as no conditions of the license are broken.

[Visit the official homepage](https://www.bcuninstaller.com/) to see the full list of quirks and features!

[Read the online documentation](https://htmlpreview.github.io/?https://github.com/Klocman/Bulk-Crap-Uninstaller/blob/master/doc/BCU_manual.html) if you have any questions or issues (the help file included with all releases). If you didn't find an answer to your question, feel free to [open a new issue](https://github.com/Klocman/Bulk-Crap-Uninstaller/issues/new).

## AI agent interface (this fork): read-only inventory and preview plans

This fork adds **`BCU-agent`**, a machine-readable, model-agnostic interface over BCU's `UninstallTools` and Winget. The user-confirmed product scope is installation, uninstallation, and leftover cleanup (upgrades are deferred), with cleanup confirmed separately. The integrated CLI/MCP remains **read-only and preview-only**: it cannot install, uninstall, delete leftovers, elevate, or request UAC. The upstream GUI and console are unchanged.

An independent review of the first experimental executor found blockers in privileged-plan integrity, executable path resolution, and cleanup context. Those files and all mutating CLI/MCP actions were removed. A **separate experimental protected host** is now being implemented under `source/BCU-agent.Host` from a reviewed threat-model design; it is not a helper of the read-only plans and does not restore them. See [`docs/protected-execution-design.md`](docs/protected-execution-design.md). It has not been installed, signed for production, or run through real UAC/install/uninstall tests, and its end-to-end cleanup flow is not yet delivered. Actual software changes therefore remain manual for now.

### Build and test

The core library has COM references, so use Visual Studio's MSBuild, not plain `dotnet build`.

```powershell
$msbuild = & 'C:\Program Files (x86)\Microsoft Visual Studio\Installer\vswhere.exe' -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe'
& $msbuild source\BCU-agent.Tests\BCU-agent.Tests.csproj /restore /t:Build /p:Configuration=Release /p:Platform=AnyCPU /v:minimal
dotnet test source\BCU-agent.Tests\BCU-agent.Tests.csproj --no-build --no-restore --configuration Release -p:Platform=AnyCPU
.\bin\Release\AnyCPU\bcu-agent.exe help
```

### Read-only workflow

```text
inventory --refresh                    # local snapshot; later queries are fast
app --id <id>
winget-search --query <text>           # raw Winget evidence
inspect-installer --url ... --source-kind github|vendor
inspect-installer --file ...           # local .exe/.msi; never executed or risk-accepted

plan winget --id <winget-id>           # preview only; rejects already-installed packages
plan file --artifact <inst-...>        # preview only; allowance for unsigned is per preview plan, not execution permission
plan uninstall --app <id>              # preview only; exact snapshot targets
get-plan --id <plan-id>
audit [--limit N]
```

There is no `apply`, `plan cleanup`, or elevated worker command. `bcu-agent mcp` exposes the same read-only/preview operations as a local stdio MCP server with **9 tools**: `software_inventory`, `software_details`, `search_winget`, `inspect_installer`, `plan_winget_install`, `plan_file_install`, `plan_uninstall`, `get_plan`, `audit_tail`. It opens no network listener. Runtime data defaults to `%LOCALAPPDATA%\BCU-Agent` (inventory snapshot, preview plans, quarantine artifacts, logs, audit) and is not tracked by Git.

### Safety status and current limits

- Plans are preview documents only; they expire after 30 minutes and are never executed by this build. Protected/system components and entries without an uninstaller are rejected from an uninstall preview.
- Installer inspection is HTTPS-only, quarantines `.exe`/`.msi`, checks SHA256 and Authenticode/catalog trust, validates **every redirect hop** for GitHub sources, and never executes. Unsigned risk acknowledgement exists only on a preview plan payload and never changes the artifact's trust state.
- Winget plans are exact-id and absent-only. `winget.exe` is resolved only from the protected App Installer package directory and must have a valid Microsoft Authenticode signature (or an explicitly configured signed path); PATH and the current directory are never searched. The execution-side argument builder was removed; this build never calls `winget install`.
- Real external installer download could not be validated on the current machine because the active accelerator proxy fails TLS handshakes to GitHub and vendor hosts (curl fails identically). This is reported as `DOWNLOAD_FAILED` (exit 6), not success.
- The current implementation is Windows-focused (net8.0-windows, WinForms dependency inherited from UninstallTools).
- Deferred: real installation, uninstallation, leftover cleanup, UAC, upgrades, portable/archive installation, interactive installer automation, and failed-action remediation. Do not misrepresent preview plans as those capabilities.

### Experimental protected host (not production-ready)

`source/BCU-agent.Host` is a separate `requireAdministrator` WinForms executable. Its host-owned state machine accepts only high-level intent, freshly discovers applications, builds an immutable in-memory proposal, asks in its own window, launches only host-constructed mechanisms, and verifies with fresh discovery. It does not consume preview plans, artifacts or user-writable snapshots.

Implemented as an experimental, unit-tested slice: MSI uninstall and direct Inno/NSIS `.exe` uninstall confirmation/launch/verification; HTTPS `.msi/.exe` acquisition into administrator-protected staging, Authenticode/SHA256 checks, confirmation and install attribution; protected audit and single-instance lock. A standalone `FileQuarantineEngine` primitive now moves one captured ordinary file on the same volume to protected quarantine, writes a manifest, and restores it only when the original path is still absent and bytes match. It rejects hard-linked files (link count from the open handle must be one) as shared objects. It is **not wired into host UI or tied to uninstall candidates**. **Not yet implemented or verified:** candidate discovery using a host-owned immutable closure of the original live scanner inputs, cleanup UI/confirmation, directory/registry cleanup, host installer/provisioning, trusted production signing, real UAC or controlled VM validation. It is not exposed through the DSH MCP bundle. Do not run the build output as an executor or claim real software changes are delivered.

Full read-only contract and errors: [`docs/agent-interface.md`](docs/agent-interface.md). Research and dated environment observations: [`docs/research-and-design.md`](docs/research-and-design.md). Protected execution threat model and gates: [`docs/protected-execution-design.md`](docs/protected-execution-design.md). Agent rules and user decisions: [`AGENTS.md`](AGENTS.md).
## Download
You can get the latest version from the releases page. Alternatively you can download it from one of these hosts:
- [Download from dAppCDN](https://dappcdn.com/download/utilities/bulk-crap-uninstaller)
- [Download from SourceForge](https://sourceforge.net/projects/bulk-crap-uninstaller/)
- [Download from FossHub](https://www.fosshub.com/Bulk-Crap-Uninstaller.html)

#### What are the different variants?
- Setup - Installs BCU as a normal application. If your system is missing the required .NET runtime, it is automatically installed as well.
- Portable - Self-contained version that does not require the .NET runtime to run. It includes a runtime which is why the file size is so large.
- net - Stand-alone portable version that requires the .NET runtime to be installed. Much smaller file size than the full Portable version.

#### Nightly builds
If you want to get the latest features and fixes as soon as they are available, you can download a nightly build from the [actions page](https://github.com/Klocman/Bulk-Crap-Uninstaller/actions/workflows/ci.yaml).

## System requirements
#### BCUninstaller v6
- Earliest supported OS: Windows 10 (may work on Windows 7)
- Requirements: .NET 8 desktop runtime (not needed for portable)

To get this version download the latest release from the links below.

_*Note: Since none of the supported systems have x86 versions, v6 releases no longer include an x86 build. If you need one you can still compile it yourself, or you can use the AnyCPU build instead._

#### BCUninstaller v5
- Earliest supported OS: Windows 7 SP1 with all Platform Updates (KB2670838, KB2533623, etc.)
- Requirements: .NET 6 desktop runtime (not needed for portable)

If you get a DLL error on startup then try running Windows Update. If you get a framework error, install .NET6 either manually or through Windows Update.

To get this version download the [latest available 5.x release](https://github.com/Klocman/Bulk-Crap-Uninstaller/releases/tag/v5.9).

_*Note: The Portable version does not require the .NET6 runtime to be installed, since it is included (that's why the portable version is so large)._

#### BCUninstaller v1 - v4
- Earliest supported OS: Windows XP (XP support may be dodgy in later releases)
- Requirements: .Net Framework 4.5 (some versions can run on .Net Framework 3.5 with reduced functionality)

Make sure you have .Net Framework 4.5 installed with all available updates for your system (it is not installed on XP by default).

To get this version compile the [legacy 4.x branch](https://github.com/Klocman/Bulk-Crap-Uninstaller/tree/legacy-4.x) or download the [latest available 4.x release](https://github.com/Klocman/Bulk-Crap-Uninstaller/releases/tag/v4.16).

## How can I help?
Please check the [contribution](CONTRIBUTING.md) notes!

## Compiling
Development is done on Visual Studio 2022. The solution should just load and build without doing anything extra, provided necessary VS features are installed.
The installer is compiled with InnoSetup v6.4. To make a release you have to first run the `publish.bat` script.

## Screenshots
![preview](../gh-pages/assets/1.png)
![preview](../gh-pages/assets/4.png)
