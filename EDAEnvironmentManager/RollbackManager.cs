using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace EDAEnvironmentManager
{
    internal sealed class RollbackResult
    {
        public bool Success { get; init; }
        public string ActionPerformed { get; init; } = "";
        public string RolledBackVersion { get; init; } = "Not installed";
        public string Details { get; init; } = "";
    }

    internal sealed class RollbackManager
    {
        private readonly RemediationService remediationService;

        public RollbackManager(RemediationService remediationService)
        {
            this.remediationService = remediationService;
        }

        public async Task<RollbackResult> RollbackAsync(
            OperationHistoryRecord record,
            EdaManifest? manifest,
            Action<string>? onOutput = null)
        {
            if (string.Equals(record.Action, "Extension Install", StringComparison.OrdinalIgnoreCase))
            {
                return await RollbackExtensionAsync(record, manifest, onOutput);
            }

            if (string.IsNullOrWhiteSpace(record.PackageId))
            {
                return new RollbackResult
                {
                    Success = false,
                    ActionPerformed = "Rollback Blocked",
                    RolledBackVersion = record.InstalledVersion,
                    Details = $"No PackageId is recorded for '{record.ToolName}', so automated rollback cannot run."
                };
            }

            bool hasKnownPreviousVersion =
                !string.IsNullOrWhiteSpace(record.PreviousVersion) &&
                !string.Equals(record.PreviousVersion, "Not installed", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(record.PreviousVersion, "Not Available", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(record.PreviousVersion, "Unknown", StringComparison.OrdinalIgnoreCase);

            if (!hasKnownPreviousVersion)
            {
                onOutput?.Invoke($"Uninstalling {record.PackageId} (no prior version to restore)...");
                var uninstall = await remediationService.UninstallWingetPackageAsync(record.PackageId, onOutput);
                return new RollbackResult
                {
                    Success = uninstall.ExitCode == 0,
                    ActionPerformed = "Uninstall",
                    RolledBackVersion = "Not installed",
                    Details = string.IsNullOrWhiteSpace(uninstall.Output)
                        ? $"WinGet uninstall exited with code {uninstall.ExitCode}."
                        : uninstall.Output
                };
            }

            string? targetLocation = NormalizeLocationDirectory(record.Location);
            onOutput?.Invoke(targetLocation == null
                ? $"Restoring {record.PackageId} to version {record.PreviousVersion}..."
                : $"Restoring {record.PackageId} to version {record.PreviousVersion} at '{targetLocation}'...");

            var restore = await remediationService.ReinstallWingetPackageAsync(
                record.PackageId,
                record.PreviousVersion,
                onOutput,
                targetLocation);

            return new RollbackResult
            {
                Success = restore.ExitCode == 0,
                ActionPerformed = "Restore Version",
                RolledBackVersion = record.PreviousVersion,
                Details = string.IsNullOrWhiteSpace(restore.Output)
                    ? $"WinGet restore exited with code {restore.ExitCode}."
                    : restore.Output
            };
        }

        private static string? NormalizeLocationDirectory(string? recordedLocation)
        {
            if (string.IsNullOrWhiteSpace(recordedLocation))
                return null;

            string expanded = Environment.ExpandEnvironmentVariables(recordedLocation.Trim());
            if (string.Equals(expanded, "Not Available", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(expanded, "Not installed", StringComparison.OrdinalIgnoreCase))
                return null;

            if (Directory.Exists(expanded))
                return expanded;

            string? parent = Path.GetDirectoryName(expanded);
            if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
                return parent;

            return expanded;
        }

        private static async Task<RollbackResult> RollbackExtensionAsync(
            OperationHistoryRecord record,
            EdaManifest? manifest,
            Action<string>? onOutput)
        {
            if (string.IsNullOrWhiteSpace(record.PackageId))
            {
                return new RollbackResult
                {
                    Success = false,
                    ActionPerformed = "Extension Uninstall Blocked",
                    RolledBackVersion = record.InstalledVersion,
                    Details = $"No extension ID was recorded for '{record.ToolName}'."
                };
            }

            string codeCmd = ResolveCodeCliPath(manifest, record.Location);
            if (!File.Exists(codeCmd))
            {
                return new RollbackResult
                {
                    Success = false,
                    ActionPerformed = "Extension Uninstall Blocked",
                    RolledBackVersion = record.InstalledVersion,
                    Details = $"Could not locate VS Code CLI at '{codeCmd}'."
                };
            }

            onOutput?.Invoke($"Running: \"{codeCmd}\" --uninstall-extension {record.PackageId}");

            var psi = new ProcessStartInfo
            {
                FileName = codeCmd,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("--uninstall-extension");
            psi.ArgumentList.Add(record.PackageId);

            var sb = new StringBuilder();
            using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };

            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                sb.AppendLine(e.Data);
                onOutput?.Invoke(e.Data);
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                sb.AppendLine(e.Data);
                onOutput?.Invoke(e.Data);
            };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync();

            return new RollbackResult
            {
                Success = process.ExitCode == 0,
                ActionPerformed = "Extension Uninstall",
                RolledBackVersion = "Not installed",
                Details = sb.Length > 0 ? sb.ToString() : $"code.cmd exited with code {process.ExitCode}."
            };
        }

        private static string ResolveCodeCliPath(EdaManifest? manifest, string? recordedLocation)
        {
            string? recordedDir = NormalizeLocationDirectory(recordedLocation);
            if (!string.IsNullOrWhiteSpace(recordedDir))
            {
                string candidate = Path.Combine(recordedDir, "bin", "code.cmd");
                if (File.Exists(candidate))
                    return candidate;
            }

            EdaTool? vsCodeTool = manifest?.Tools?.FirstOrDefault(
                t => string.Equals(t.Type, "vscode", StringComparison.OrdinalIgnoreCase) ||
                     t.Name.Contains("VS Code", StringComparison.OrdinalIgnoreCase) ||
                     t.Name.Contains("Visual Studio Code", StringComparison.OrdinalIgnoreCase));

            if (vsCodeTool?.ExpectedPaths != null)
            {
                foreach (string path in vsCodeTool.ExpectedPaths)
                {
                    string? dir = NormalizeLocationDirectory(path);
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    string candidate = Path.Combine(dir, "bin", "code.cmd");
                    if (File.Exists(candidate))
                        return candidate;
                }
            }

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "Programs", "Microsoft VS Code", "bin", "code.cmd");
        }
    }
}
