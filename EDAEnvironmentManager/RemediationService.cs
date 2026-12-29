using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace EDAEnvironmentManager
{
    internal sealed class RemediationService
    {
        private readonly AuditService auditService;
        private readonly IAppLogger logger;
        private readonly Func<ProcessStartInfo, Action<string>?, Task<(int ExitCode, string Output)>>? processRunner;
        private readonly Func<string>? vsCodeCliResolver;

        internal sealed record ExtensionInstallResult(
            bool Success,
            string Message,
            string? ResolvedCliPath = null);

        public RemediationService()
            : this(null, null, null, null)
        {
        }

        public RemediationService(AuditService? auditService)
            : this(auditService, null, null, null)
        {
        }

        internal RemediationService(
            AuditService? auditService,
            Func<ProcessStartInfo, Action<string>?, Task<(int ExitCode, string Output)>>? processRunner,
            Func<string>? vsCodeCliResolver = null,
            IAppLogger? logger = null)
        {
            this.auditService = auditService ?? new AuditService();
            this.processRunner = processRunner;
            this.vsCodeCliResolver = vsCodeCliResolver;
            this.logger = logger ?? Program.Logger;
        }

        public Task<bool> InstallExtensionAsync(string extensionId)
            => InstallExtensionAsync(extensionId, cliPathOverride: null);

        public async Task<bool> InstallExtensionAsync(string extensionId, string? cliPathOverride)
        {
            ExtensionInstallResult result = await InstallExtensionWithPrerequisiteAsync(
                extensionId,
                cliPathOverride: cliPathOverride,
                requireApprovedVsCode: false);
            return result.Success;
        }

        public Task<ExtensionInstallResult> InstallExtensionWithApprovalAsync(
            string extensionId,
            EdaTool vsCodeTool)
        {
            ToolApprovalResult approval = VerifyToolInstallation(vsCodeTool);
            if (!approval.Approved || string.IsNullOrWhiteSpace(approval.InstalledPath))
            {
                const string message = "VS Code must be installed and approved before installing extensions.";
                logger.Warn("Installation", $"Blocked extension install for '{extensionId}': {message}");
                return Task.FromResult(new ExtensionInstallResult(false, message));
            }

            return InstallExtensionWithPrerequisiteAsync(
                extensionId,
                cliPathOverride: approval.InstalledPath,
                requireApprovedVsCode: true);
        }

        private async Task<ExtensionInstallResult> InstallExtensionWithPrerequisiteAsync(
            string extensionId,
            string? cliPathOverride,
            bool requireApprovedVsCode)
        {
            string resolvedId = string.IsNullOrWhiteSpace(extensionId)
                ? "teros-technology.teroshdl"
                : extensionId.Trim();

            try
            {
                if (requireApprovedVsCode && string.IsNullOrWhiteSpace(cliPathOverride))
                {
                    const string message = "VS Code must be installed and approved before installing extensions.";
                    logger.Warn("Installation", $"Blocked extension install for '{resolvedId}': {message}");
                    return new ExtensionInstallResult(false, message);
                }

                string? codeCli = ResolveCliPathForInstall(cliPathOverride, requireApprovedVsCode);
                if (string.IsNullOrWhiteSpace(codeCli))
                {
                    string message = requireApprovedVsCode
                        ? $"Approved VS Code install '{cliPathOverride}' is missing bin\\code.cmd."
                        : $"Could not find bin\\code.cmd for VS Code extension '{resolvedId}'.";
                    logger.Error("Installation", message);
                    return new ExtensionInstallResult(false, message);
                }

                logger.Info("Installation", $"Installing VS Code extension '{resolvedId}' using CLI '{codeCli}'.");

                var psi = new ProcessStartInfo
                {
                    FileName = codeCli,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                psi.ArgumentList.Add("--install-extension");
                psi.ArgumentList.Add(resolvedId);

                if (processRunner != null)
                {
                    var runnerResult = await processRunner(psi, null);
                    logger.Info("Installation", $"Extension CLI exited with code {runnerResult.ExitCode} for '{resolvedId}'.");
                    bool ok = runnerResult.ExitCode == 0;
                    return new ExtensionInstallResult(
                        ok,
                        ok ? $"Installed '{resolvedId}'." : $"Extension CLI exited with code {runnerResult.ExitCode}.",
                        codeCli);
                }

                using Process? process = Process.Start(psi);
                if (process == null)
                {
                    string message = $"Failed to start VS Code CLI '{codeCli}' for '{resolvedId}'.";
                    logger.Error("Installation", message);
                    return new ExtensionInstallResult(false, message, codeCli);
                }

                Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
                Task<string> errorTask = process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();
                string stdout = await outputTask;
                string stderr = await errorTask;

                if (process.ExitCode != 0)
                {
                    string message = $"Extension CLI failed for '{resolvedId}' (exit code {process.ExitCode}): {stderr}".Trim();
                    logger.Error("Installation", message);
                    return new ExtensionInstallResult(false, message, codeCli);
                }

                logger.Info("Installation", $"Extension CLI succeeded for '{resolvedId}'.");
                return new ExtensionInstallResult(true, $"Installed '{resolvedId}'.", codeCli);
            }
            catch (Exception ex)
            {
                logger.Error("Installation", $"Extension installation threw for '{resolvedId}'.", ex);
                return new ExtensionInstallResult(false, ex.Message);
            }
        }

        private string? ResolveCliPathForInstall(string? cliPathOverride, bool strictOverride)
        {
            if (!string.IsNullOrWhiteSpace(cliPathOverride))
                return ResolveBinCodeCmdFromPath(cliPathOverride.Trim());

            if (strictOverride)
                return null;

            if (vsCodeCliResolver != null)
                return vsCodeCliResolver();

            return ResolveVsCodeCliPath();
        }

        private static string? ResolveBinCodeCmdFromPath(string path)
        {
            string expanded = Environment.ExpandEnvironmentVariables(path.Trim());
            string fileName = Path.GetFileName(expanded);

            if (fileName.Equals("code.cmd", StringComparison.OrdinalIgnoreCase))
                return File.Exists(expanded) ? expanded : null;

            string? directory = Directory.Exists(expanded)
                ? expanded
                : Path.GetDirectoryName(expanded);

            if (string.IsNullOrWhiteSpace(directory))
                return null;

            string binCmd = Path.Combine(directory, "bin", "code.cmd");
            return File.Exists(binCmd) ? binCmd : null;
        }

        public Task<(int ExitCode, string Output)> InstallWingetPackageAsync(
            string packageId,
            string version,
            Action<string>? outputReceived = null,
            string? installLocation = null)
            => RunWingetAsync("install", packageId, version, outputReceived, installLocation);

        public Task<(int ExitCode, string Output)> UninstallWingetPackageAsync(
            string packageId,
            Action<string>? outputReceived = null)
            => RunWingetAsync("uninstall", packageId, version: null, outputReceived);

        public async Task<(int ExitCode, string Output)> ReinstallWingetPackageAsync(
            string packageId,
            string version,
            Action<string>? outputReceived = null,
            string? installLocation = null)
        {
            if (string.IsNullOrWhiteSpace(packageId))
                throw new ArgumentException("WinGet package ID is required.", nameof(packageId));

            string trimmedId = packageId.Trim();
            string? targetLocation = ResolveWingetLocationDirectory(installLocation);

            outputReceived?.Invoke("[Info] Uninstalling existing package for clean version pin...");
            var uninstallResult = await UninstallWingetPackageAsync(trimmedId, outputReceived);
            if (uninstallResult.ExitCode != 0)
            {
                logger.Warn("Installation", $"WinGet uninstall failed for '{trimmedId}' with exit code {uninstallResult.ExitCode}; aborting reinstall.");
                return uninstallResult;
            }

            outputReceived?.Invoke("");
            outputReceived?.Invoke(targetLocation == null
                ? $"[Info] Reinstalling '{trimmedId}' version '{version}'..."
                : $"[Info] Reinstalling '{trimmedId}' version '{version}' into '{targetLocation}'...");

            var installResult = await InstallWingetPackageWithLocationFallbackAsync(
                trimmedId,
                version,
                targetLocation,
                outputReceived);

            string combinedOutput = CombineOutputs(uninstallResult.Output, installResult.Output);
            return (installResult.ExitCode, combinedOutput);
        }

        public Task<(int ExitCode, string Output)> UpgradeWingetPackageAsync(
            string packageId,
            string version,
            Action<string>? outputReceived = null,
            string? installLocation = null)
            => RunWingetAsync("upgrade", packageId, version, outputReceived, installLocation);

        public async Task<(int ExitCode, string Output)> UpgradeOrInstallWingetPackageAsync(
            string packageId,
            string version,
            Action<string>? outputReceived = null,
            string? installLocation = null)
        {
            if (string.IsNullOrWhiteSpace(packageId))
                throw new ArgumentException("WinGet package ID is required.", nameof(packageId));

            string trimmedId = packageId.Trim();
            string? targetLocation = ResolveWingetLocationDirectory(installLocation);

            var upgradeResult = await UpgradeWingetPackageAsync(trimmedId, version, outputReceived, targetLocation);
            if (upgradeResult.ExitCode == 0)
                return upgradeResult;

            if (!ShouldFallbackToInstall(upgradeResult.ExitCode, upgradeResult.Output))
            {
                logger.Warn("Installation", $"WinGet upgrade failed for '{trimmedId}' with exit code {upgradeResult.ExitCode}; not falling back to install.");
                return upgradeResult;
            }

            logger.Info("Installation", $"WinGet upgrade could not update '{trimmedId}' (exit code {upgradeResult.ExitCode}); falling back to install.");
            outputReceived?.Invoke("[Info] Package not upgradable via WinGet; falling back to install...");

            var installResult = await InstallWingetPackageWithLocationFallbackAsync(
                trimmedId,
                version,
                targetLocation,
                outputReceived);

            string combinedOutput = CombineOutputs(upgradeResult.Output, installResult.Output);
            return (installResult.ExitCode, combinedOutput);
        }

        private async Task<(int ExitCode, string Output)> InstallWingetPackageWithLocationFallbackAsync(
            string packageId,
            string version,
            string? targetLocation,
            Action<string>? outputReceived)
        {
            var installResult = await InstallWingetPackageAsync(packageId, version, outputReceived, targetLocation);
            if (installResult.ExitCode == 0 || string.IsNullOrWhiteSpace(targetLocation))
                return installResult;

            logger.Warn(
                "Installation",
                $"WinGet install with --location '{targetLocation}' failed for '{packageId}' (exit code {installResult.ExitCode}); retrying with default location.");
            outputReceived?.Invoke("[Warn] Target location rejected or unsupported by installer; retrying with default WinGet location...");

            var retryResult = await InstallWingetPackageAsync(packageId, version, outputReceived, installLocation: null);
            return (retryResult.ExitCode, CombineOutputs(installResult.Output, retryResult.Output));
        }

        private static string CombineOutputs(string? first, string? second)
        {
            if (string.IsNullOrWhiteSpace(first))
                return second ?? "";
            if (string.IsNullOrWhiteSpace(second))
                return first;
            return first + Environment.NewLine + second;
        }

        private static string? ResolveWingetLocationDirectory(string? location)
        {
            if (string.IsNullOrWhiteSpace(location))
                return null;

            string expanded = Environment.ExpandEnvironmentVariables(location.Trim());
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

        private static bool ShouldFallbackToInstall(int exitCode, string? output)
        {
            // Common WinGet "not installed / no applicable upgrade" exit codes:
            // -1978335212 (0x8A150014): No package found matching input criteria
            // -1978335189 (0x8A15002B): No applicable upgrade found
            if (exitCode is -1978335212 or -1978335189)
                return true;

            if (string.IsNullOrWhiteSpace(output))
                return false;

            return output.Contains("No installed package found", StringComparison.OrdinalIgnoreCase)
                || output.Contains("No applicable upgrade found", StringComparison.OrdinalIgnoreCase)
                || output.Contains("No newer package versions are available", StringComparison.OrdinalIgnoreCase);
        }

        private static ProcessStartInfo CreateWingetStartInfo(
            string verb,
            string packageId,
            string? version,
            string? installLocation = null)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "winget.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            startInfo.ArgumentList.Add(verb);
            startInfo.ArgumentList.Add("--id");
            startInfo.ArgumentList.Add(packageId);
            startInfo.ArgumentList.Add("--exact");

            bool isUninstall = string.Equals(verb, "uninstall", StringComparison.OrdinalIgnoreCase);
            if (!isUninstall && !string.IsNullOrWhiteSpace(version))
            {
                startInfo.ArgumentList.Add("--version");
                startInfo.ArgumentList.Add(version);
            }

            string? targetLocation = !isUninstall ? ResolveWingetLocationDirectory(installLocation) : null;
            if (!string.IsNullOrWhiteSpace(targetLocation))
            {
                startInfo.ArgumentList.Add("--location");
                startInfo.ArgumentList.Add(targetLocation);
            }

            startInfo.ArgumentList.Add("--silent");
            startInfo.ArgumentList.Add("--disable-interactivity");

            if (!isUninstall)
            {
                startInfo.ArgumentList.Add("--accept-package-agreements");
                startInfo.ArgumentList.Add("--accept-source-agreements");
            }

            return startInfo;
        }

        private async Task<(int ExitCode, string Output)> RunWingetAsync(
            string verb,
            string packageId,
            string? version,
            Action<string>? outputReceived = null,
            string? installLocation = null)
        {
            if (string.IsNullOrWhiteSpace(packageId))
                throw new ArgumentException("WinGet package ID is required.", nameof(packageId));

            string trimmedId = packageId.Trim();
            string trimmedVersion = version?.Trim() ?? "";
            string? targetLocation = string.Equals(verb, "uninstall", StringComparison.OrdinalIgnoreCase)
                ? null
                : ResolveWingetLocationDirectory(installLocation);

            logger.Info(
                "Installation",
                $"Starting WinGet {verb} for '{trimmedId}' (version: {(string.IsNullOrWhiteSpace(trimmedVersion) ? "latest/default" : trimmedVersion)}{(targetLocation != null ? $", location: {targetLocation}" : "")}).");

            var startInfo = CreateWingetStartInfo(verb, trimmedId, trimmedVersion, targetLocation);

            if (processRunner != null)
            {
                var customResult = await processRunner(startInfo, outputReceived);
                logger.Info("Installation", $"WinGet {verb} runner completed for '{trimmedId}' with exit code {customResult.ExitCode}.");
                return customResult;
            }

            using var process = new Process { StartInfo = startInfo };
            if (!process.Start())
            {
                logger.Error("Installation", $"Failed to start winget.exe ({verb}) for '{trimmedId}'.");
                throw new InvalidOperationException("Windows could not start WinGet.");
            }

            var outputLines = new List<string>();
            Task outputTask = ReadOutputAsync(process.StandardOutput, "", outputLines, outputReceived);
            Task errorTask = ReadOutputAsync(process.StandardError, "[Error] ", outputLines, outputReceived);
            Task exitTask = process.WaitForExitAsync();
            await Task.WhenAll(outputTask, errorTask, exitTask);

            if (process.ExitCode == 0)
                logger.Info("Installation", $"WinGet {verb} completed with exit code 0 for '{trimmedId}'.");
            else
                logger.Error("Installation", $"WinGet {verb} failed for '{trimmedId}' with exit code {process.ExitCode}.");

            return (process.ExitCode, string.Join(Environment.NewLine, outputLines));
        }

        public ToolApprovalResult VerifyToolInstallation(EdaTool tool)
        {
            RefreshProcessPath(logger);
            ToolApprovalResult result = auditService.EvaluateToolApproval(tool);
            logger.Info("Installation", $"Tool verification for '{tool.Name}': Approved={result.Approved}, Version={result.Version}.");
            return result;
        }

        public async Task<(bool Approved, string? InstalledPath, string Version, string DisplayName)>
            VerifyExtensionInstallationAsync(
                EdaExtension extension,
                int maxRetries = 3,
                int delayMs = 350)
        {
            RefreshProcessPath(logger);
            var result = auditService.EvaluateExtensionApproval(extension);

            for (int attempt = 0; attempt < maxRetries && !result.Approved; attempt++)
            {
                logger.Warn("Installation", $"Extension '{extension.Name}' not yet detected; retry {attempt + 1}/{maxRetries} in {delayMs}ms.");
                await Task.Delay(delayMs);
                result = auditService.EvaluateExtensionApproval(extension);
            }

            logger.Info("Installation", $"Extension verification for '{extension.Name}': Approved={result.Approved}, Version={result.Version}.");
            return result;
        }

        private static async Task ReadOutputAsync(
            StreamReader reader,
            string prefix,
            List<string> outputLines,
            Action<string>? outputReceived)
        {
            while (true)
            {
                string? line = await reader.ReadLineAsync();
                if (line == null)
                    break;

                if (!string.IsNullOrWhiteSpace(line))
                {
                    string formattedLine = prefix + line;
                    lock (outputLines)
                        outputLines.Add(formattedLine);
                    outputReceived?.Invoke(formattedLine);
                }
            }
        }

        public static void RefreshProcessPath()
        {
            RefreshProcessPath(Program.Logger);
        }

        private static void RefreshProcessPath(IAppLogger log)
        {
            try
            {
                string machinePath = Environment.GetEnvironmentVariable(
                    "Path", EnvironmentVariableTarget.Machine) ?? "";
                string userPath = Environment.GetEnvironmentVariable(
                    "Path", EnvironmentVariableTarget.User) ?? "";

                string combinedPath = string.Join(";",
                    (machinePath + ";" + userPath)
                        .Split(';', StringSplitOptions.RemoveEmptyEntries)
                        .Distinct(StringComparer.OrdinalIgnoreCase));

                Environment.SetEnvironmentVariable(
                    "Path", combinedPath, EnvironmentVariableTarget.Process);

                log.Info("Installation", "Refreshed process PATH from Machine and User environment variables.");
            }
            catch (Exception ex)
            {
                log.Warn("Installation", $"Failed to refresh process PATH: {ex.Message}");
            }
        }

        public static string ResolveVsCodeCliPath()
            => ResolveVsCodeCliPath((IEnumerable<string>?)null);

        public static string ResolveVsCodeCliPath(IEnumerable<string>? expectedPaths)
        {
            IEnumerable<string> candidates = expectedPaths != null
                ? BuildBinCodeCmdCandidates(expectedPaths)
                : GetDefaultVsCodeCliCandidates();

            return ResolveVsCodeCliPathFromCandidates(candidates);
        }

        internal static string ResolveVsCodeCliPathFromCandidates(IEnumerable<string> candidatePaths)
        {
            foreach (string candidate in candidatePaths)
            {
                if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                    return candidate;
            }

            return GetDefaultVsCodeCliCandidates().First();
        }

        private static IEnumerable<string> BuildBinCodeCmdCandidates(IEnumerable<string> expectedPaths)
        {
            var results = new List<string>();
            foreach (string rawPath in expectedPaths)
            {
                if (string.IsNullOrWhiteSpace(rawPath))
                    continue;

                string? resolved = ResolveBinCodeCmdFromPath(rawPath);
                if (!string.IsNullOrWhiteSpace(resolved) &&
                    !results.Contains(resolved, StringComparer.OrdinalIgnoreCase))
                {
                    results.Add(resolved);
                }
            }

            return results;
        }

        private static IEnumerable<string> GetDefaultVsCodeCliCandidates()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            return new[]
            {
                Path.Combine(localAppData, "Programs", "Microsoft VS Code", "bin", "code.cmd"),
                Path.Combine(programFiles, "Microsoft VS Code", "bin", "code.cmd")
            };
        }

        [Obsolete("Use BuildExtensionTarget instead.")]
        public static EdaExtension BuildTerosExtensionTarget(EdaExtension source)
            => BuildExtensionTarget(source);

        public static EdaExtension BuildExtensionTarget(EdaExtension source)
        {
            const string fallbackExtensionId = "teros-technology.teroshdl";

            string primaryId = string.IsNullOrWhiteSpace(source.ExtensionId)
                ? fallbackExtensionId
                : source.ExtensionId.Trim();

            var approved = new List<string> { primaryId };
            if (source.ApprovedExtensions != null)
            {
                foreach (string id in source.ApprovedExtensions)
                {
                    if (!string.IsNullOrWhiteSpace(id) &&
                        !approved.Contains(id.Trim(), StringComparer.OrdinalIgnoreCase))
                        approved.Add(id.Trim());
                }
            }

            string resolvedName = string.IsNullOrWhiteSpace(source.Name)
                ? "Approved VHDL Extensions"
                : source.Name.Trim();

            string resolvedInstallationName = !string.IsNullOrWhiteSpace(source.InstallationName)
                ? source.InstallationName.Trim()
                : (!string.IsNullOrWhiteSpace(source.Name) ? source.Name.Trim() : "TerosHDL");

            return new EdaExtension
            {
                Name = resolvedName,
                InstallationName = resolvedInstallationName,
                Type = string.IsNullOrWhiteSpace(source.Type) ? "vscode-extension" : source.Type.Trim(),
                Editor = string.IsNullOrWhiteSpace(source.Editor) ? "Visual Studio Code" : source.Editor.Trim(),
                ExtensionId = primaryId,
                ApprovedExtensions = approved,
                CheckEnabled = true,
                Actions = source.Actions ?? new ComponentActions(),
                SmokeTest = source.SmokeTest
            };
        }

        public static string BuildWingetConfirmationMessage(
            string verb,
            string packageId,
            string? version = null,
            string? toolName = null,
            string? targetLocation = null)
        {
            string id = string.IsNullOrWhiteSpace(packageId) ? "this package" : packageId.Trim();
            string displayName = string.IsNullOrWhiteSpace(toolName) ? id : toolName.Trim();
            string resolvedLocation = ResolveWingetLocationDirectory(targetLocation) ?? "its default location";
            string verText = string.IsNullOrWhiteSpace(version)
                ? "the latest/default version"
                : $"version {version.Trim()}";

            return
                $"You are about to attempt remediating {displayName} using WinGet.\n\n" +
                "INSTALLATION DETAILS\n" +
                $"Tool: {displayName}\n" +
                $"Package ID: {id}\n" +
                $"Approved version: {verText}\n" +
                $"Target location: {resolvedLocation}\n" +
                "Installation method: WinGet\n\n" +
                "AGREEMENT NOTICE\n" +
                "The package and source agreements will be automatically accepted as part of this attempt.\n\n" +
                "Installation progress and available output will be displayed.";
        }

        public static string BuildWingetActionConfirmationMessage(
            string verb,
            string packageId,
            string? version = null,
            string? toolName = null,
            string? targetLocation = null)
        {
            string id = string.IsNullOrWhiteSpace(packageId) ? "this package" : packageId.Trim();
            string displayName = string.IsNullOrWhiteSpace(toolName) ? id : toolName.Trim();
            string resolvedLocation = ResolveWingetLocationDirectory(targetLocation) ?? "its default location";
            string verText = string.IsNullOrWhiteSpace(version)
                ? "the latest/default version"
                : $"version {version.Trim()}";

            return (verb ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "uninstall" =>
                    "WHAT THIS ACTION DOES\n" +
                    $"This will remove {displayName} ({id}) from your system (and may close running instances or affect dependent extensions).\n\n" +
                    $"Are you sure you want to uninstall {displayName}?",

                "upgrade" =>
                    "WHAT THIS ACTION DOES\n" +
                    $"This will update {displayName} ({id}) to {verText} using WinGet (which can briefly interrupt active work).\n\n" +
                    $"Are you sure you want to upgrade {displayName}?",

                "reinstall" =>
                    "WHAT THIS ACTION DOES\n" +
                    $"This will first uninstall the current {displayName} ({id}) package and then install {verText} into {resolvedLocation} for a clean version pin.\n\n" +
                    $"Are you sure you want to uninstall and reinstall {displayName}?",

                _ =>
                    "WHAT THIS ACTION DOES\n" +
                    $"This will install {displayName} ({id}, {verText}) into {resolvedLocation}.\n\n" +
                    $"Are you sure you want to install {displayName}?"
            };
        }

        public static string BuildManualInstructions(EdaTool tool)
        {
            var lines = new List<string> { $"Follow these steps to install {tool.Name}:" };
            List<string> instructions = tool.Remediation?.Instructions ?? new List<string>();

            if (instructions.Count == 0)
            {
                instructions = new List<string>
                {
                    $"Download and install {tool.Name} from its official source.",
                    "Ensure the executable is available on PATH or in a standard installation folder.",
                    "Confirm installation to continue to the smoke test."
                };
            }

            for (int i = 0; i < instructions.Count; i++)
                lines.Add($"{i + 1}.  {instructions[i]}");

            if (!string.IsNullOrWhiteSpace(tool.Remediation?.DownloadUrl))
                lines.Add("Official Website / Download URL:\n" + tool.Remediation.DownloadUrl +
                          "\n\nWould you like to open the download page in your browser now?");
            return string.Join(Environment.NewLine + Environment.NewLine, lines);
        }
    }
}
