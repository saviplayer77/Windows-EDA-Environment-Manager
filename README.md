# Windows EDA Environment Manager

A Windows desktop application for auditing and managing the development environment used for Electronic Design Automation (EDA), with an emphasis on VHDL toolchains.

The application checks whether configured tools and editor extensions are present and meet the approval rules in a JSON manifest. It also provides guided or package-manager-based remediation, smoke tests, operation history, and rollback workflows.

## Download

The latest release is available on GitHub.

**[Download Windows EDA Environment Manager v1.0.0](https://github.com/saviplayer77/Windows-EDA-Environment-Manager/releases/tag/v1.0.0)**

Download and extract the ZIP package, then launch `EDAEnvironmentManager.exe`. Keep `eda-tool-manifest.json` and the executable in the same directory.

## Overview

EDA projects often depend on several tools working together. Installing the applications is only one part of preparing a usable environment: the tools must also be discoverable, use acceptable versions, and work well enough to complete basic tasks.

Windows EDA Environment Manager brings these checks and workflows into one Windows Forms application. Its configuration is separated from much of the application logic through `eda-tool-manifest.json`, allowing tool paths, version requirements, remediation settings, and smoke-test definitions to be maintained in one place.

## Features

- **Environment auditing** – Detects configured EDA applications and evaluates their installation paths and versions against manifest rules.
- **Extension auditing** – Checks configured Visual Studio Code extensions against the approved extension IDs.
- **Manifest-driven configuration** – Defines tools, extension checks, expected paths, version requirements, remediation methods, and smoke-test settings in JSON.
- **Remediation** – Supports WinGet-based install, upgrade, reinstall, and uninstall operations where configured, as well as guided manual installation instructions.
- **Smoke testing** – Runs tool-specific checks to verify basic functionality after an application is approved.
- **Operation history** – Records supported installation and remediation operations, including version and package information used by rollback.
- **Rollback** – Uses recorded operation data to restore a previous package version when possible, uninstall a package that was not previously installed, or uninstall an extension installed through the application.
- **Logging** – Writes timestamped application and operation logs, with user-profile paths redacted in log messages.

## Supported environment configuration

The included `eda-tool-manifest.json` currently defines the following components:

| Component | Detection / approval configuration | Remediation | Smoke test |
|---|---|---|---|
| Visual Studio Code | Checks executable paths and a minimum approved version of `1.100.0` | WinGet package `Microsoft.VisualStudioCode` | Opens a test VHDL file and uses user confirmation |
| Vivado | Checks configured Xilinx/AMD Vivado paths and a minimum approved version of `2019.2` | Guided manual installation through AMD | Batch-mode Tcl test with an expected output marker |
| GHDL | Checks configured locations and versions from `5.0.1` through `6.0.0` (inclusive) | WinGet package `ghdl.ghdl.ucrt64.mcode` | Analyze, elaborate, and run a small VHDL test design |
| Surfer | Checks configured locations for `surfer.exe`; no version bounds are set in the supplied manifest | Guided manual installation from the official Surfer website | Opens a generated VCD waveform and checks expected signals with user confirmation |
| TerosHDL | Checks the configured approved VS Code extension IDs | VS Code extension installation workflow | Opens a VHDL file and checks the expected language/grammar conditions with user confirmation |

The manifest is the source of truth for these settings. The table describes the supplied configuration, not a guarantee that every tool is installed or available on every machine.

## Application workflow

1. Launch the application and select **Run Audit**.
2. The audit evaluates the configured tools and extension against the manifest.
3. Components that are not approved can expose a **Remediate** action when remediation is enabled in the manifest.
4. Once a component is approved, its action changes to **Smoke Test** when that test is enabled.
5. A successful smoke test marks that component as **Ready** for the current audit session.
6. Supported remediation operations are recorded in **Operation History**, where eligible records can be selected for rollback.

### Approval and readiness

The application distinguishes approval from readiness:

- **Approved** means the component was detected and passed the configured audit/approval checks.
- **Ready** means the component has also passed its configured smoke test during the current application session.

An approved component is therefore not automatically considered ready. The overall environment is reported as ready only when all components counted by the application have passed their approval and readiness requirements.

## Architecture

The project is a C# Windows Forms application. Its main responsibilities are divided across the following files:

| File | Responsibility |
|---|---|
| `Program.cs` | Application entry point, startup, and unhandled-exception logging |
| `StartupWindow.cs` | Initial application window and entry point to the audit interface |
| `AuditWindow.cs` | Main user interface; loads the manifest, displays audit results, coordinates remediation, smoke tests, history, and rollback interactions |
| `AuditService.cs` | Detects configured tools and extensions and evaluates their approval status |
| `RemediationService.cs` | Runs installation and package-management workflows, including WinGet operations and VS Code extension installation |
| `SmokeTestService.cs` | Performs tool approval checks and executes the configured smoke-test workflows |
| `RollbackManager.cs` | Performs rollback using the details stored in an operation-history record |
| `OperationHistoryRepository.cs` | Loads, appends, and updates operation history in JSON storage |
| `OperationHistoryForm.cs` | Displays recorded operations and exposes rollback actions for eligible records |
| `Logger.cs` | Provides session-based logging, operation IDs, exception logging, and user-profile path redaction |
| `eda-tool-manifest.json` | Defines the configured tools, extension rules, approved versions, paths, remediation, and smoke tests |
| `UnitTests/` | xUnit test project for application logic |

## Technology stack

- C#
- .NET 10 (`net10.0-windows`)
- Windows Forms
- System.Text.Json for manifest and operation-history serialization
- WinGet for configured package-management operations
- xUnit for unit testing

## Requirements

- Windows operating system capable of running .NET 10 Windows Desktop applications.
- .NET 10 SDK to build the project and run its tests.
- The EDA tools you want to audit, or permission to install them through the configured remediation workflows.
- WinGet for manifest entries that use WinGet remediation.
- Visual Studio Code's command-line interface for the extension installation and extension rollback workflows.

Vivado and Surfer use manual remediation instructions in the supplied manifest. Their installers are not downloaded or silently installed by this application.

## Building from Source

### 1. Clone the repository

```powershell
git clone <repository-url>
cd <repository-folder>
```

### 2. Build the application

From the directory containing `EDAEnvironmentManager.csproj`:

```powershell
dotnet restore
dotnet build .\EDAEnvironmentManager.csproj
```

### 3. Run the application

```powershell
dotnet run --project .\EDAEnvironmentManager.csproj
```

The project file copies `eda-tool-manifest.json` to the build output directory. Keep the manifest alongside the application output when running a built copy.

## Running the tests

The unit-test project is located in `UnitTests/` and targets `net10.0-windows`.

From the application project directory, run:

```powershell
dotnet test .\UnitTests\EDAEnvironmentManager.Tests.csproj
```

## Configuration

Edit `eda-tool-manifest.json` to change the configured environment. The supplied manifest includes:

- Tool names and type identifiers.
- Commands and executable names used for detection.
- Expected installation paths.
- Minimum and maximum approved versions, where applicable.
- Whether remediation and smoke-test actions are displayed.
- WinGet package IDs and target versions, or manual installation instructions.
- Smoke-test methods, test files, expected output, and other test settings.
- Approved VS Code extension IDs and extension smoke-test settings.

When changing a manifest entry, make sure its `type`, executable details, remediation settings, and smoke-test settings match the corresponding logic implemented by the application. The manifest is configuration; it does not automatically add support for arbitrary new tool types or smoke-test methods.

## Data and logs

The current implementation stores runtime data under the system temporary directory:

- **Operation history:** `%TEMP%\EDAEnvironmentManager\Operations\operation-history.json`
- **Application logs:** `%TEMP%\EDAEnvironmentManager\Logs\session_<timestamp>.log`
- **Smoke-test working files:** `%TEMP%\EDAEnvironmentManager\SmokeTests\...`

Operation history is stored as JSON and includes fields such as operation ID, component name, action, timestamp, previous version, installed version, location, status, reversibility, package ID, and details.

Logs are created per application session. User-profile paths appearing in log messages are replaced with `%USERPROFILE%` where the logger's redaction applies. Logging failures are intentionally prevented from interrupting the main application workflow.

## Rollback behavior and limitations

Rollback depends on the information captured when an operation is recorded:

- For a WinGet-managed application with a known previous version, the application attempts to reinstall that version.
- If the record indicates that the application was not previously installed, rollback attempts to uninstall the newly installed package.
- For a recorded VS Code extension installation, rollback attempts to uninstall the extension using the VS Code command-line interface.
- If required package or extension information is missing, rollback is blocked and the operation reports why.

Rollback is not a universal system restore. It does not recreate arbitrary files, settings, environment variables, or changes made outside the recorded operation. Manual installations are not automatically reversed by the package rollback workflow. Availability of an older package version also depends on the package source and WinGet. Review the operation details before confirming a rollback.

## Current scope

The included manifest and implementation focus on a Windows-based VHDL development environment built around Visual Studio Code, Vivado, GHDL, Surfer, and TerosHDL. Detection paths, supported version rules, and remediation behavior are specific to the supplied configuration and code.

## License

No license file is included in this project archive. Add a `LICENSE` file before redistributing the project under an open-source license.

## Author

Developed as a software project focused on improving the setup, auditing, and validation of a Windows EDA development environment.
