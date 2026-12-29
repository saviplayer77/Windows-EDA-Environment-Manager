using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace EDAEnvironmentManager
{
    public partial class AuditWindow : Form
    {
        private const string DefaultUninstalledExtensionCardLabel = "VHDL Extensions";

        private FlowLayoutPanel resultsPanel = null!;
        private Button runAuditButton = null!;
        private Button operationHistoryButton = null!;
        private Label statusLabel = null!;
        private Label overallStatusLabel = null!;

        private readonly List<ResultCardState> componentCards = new();
        private readonly AuditService auditService = new();
        private readonly SmokeTestService smokeTestService = new();
        private readonly RemediationService remediationService = new();
        private readonly RollbackManager rollbackManager;
        private readonly OperationHistoryRepository historyRepository = new();
        private EdaManifest? manifest;
        private bool remediationInProgress;
        private Button? activeSmokeTestButton;
        private Button? activeRemediationButton;

        public AuditWindow()
        {
            rollbackManager = new RollbackManager(remediationService);

            Text = "EDA Environment Audit - Results";
            Size = new Size(1100, 780);
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(900, 600);
            BackColor = Color.FromArgb(245, 247, 250);

            BuildInterface();
            LoadManifest();
        }

        // ==================================================
        // INTERFACE
        // ==================================================

        private void BuildInterface()
        {
            Label title = new Label
            {
                Text = "Environment Audit",
                Font = new Font("Segoe UI", 24, FontStyle.Bold),
                ForeColor = Color.FromArgb(35, 45, 60),
                AutoSize = true,
                Location = new Point(35, 25)
            };

            Label description = new Label
            {
                Text = "Check installed EDA tools and their approved configurations.",
                Font = new Font("Segoe UI", 10.5f),
                ForeColor = Color.Gray,
                AutoSize = true,
                Location = new Point(38, 80)
            };

            runAuditButton = new Button
            {
                Text = "Run Audit",
                Size = new Size(140, 42),
                Location = new Point(35, 120),
                BackColor = Color.FromArgb(35, 110, 190),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };

            runAuditButton.FlatAppearance.BorderSize = 0;
            runAuditButton.Click += RunAuditButton_Click;

            operationHistoryButton = new Button
            {
                Text = "Operation History",
                Size = new Size(170, 42),
                Location = new Point(880, 120),
                BackColor = Color.FromArgb(70, 80, 95),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };

            operationHistoryButton.FlatAppearance.BorderSize = 0;
            operationHistoryButton.Click += OperationHistoryButton_Click;

            statusLabel = new Label
            {
                Text = "Ready to run audit.",
                Font = new Font("Segoe UI", 10.5f),
                AutoSize = true,
                Location = new Point(195, 133),
                ForeColor = Color.DimGray
            };

            overallStatusLabel = new Label
            {
                Text = "Overall Environment: Not Audited",
                Font = new Font("Segoe UI", 13, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(35, 178),
                ForeColor = Color.DimGray
            };

            resultsPanel = new FlowLayoutPanel
            {
                Location = new Point(35, 220),
                Size = new Size(1015, 490),
                AutoScroll = true,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                BackColor = Color.Transparent,
                Anchor = AnchorStyles.Top |
                         AnchorStyles.Bottom |
                         AnchorStyles.Left |
                         AnchorStyles.Right
            };

            Controls.Add(title);
            Controls.Add(description);
            Controls.Add(runAuditButton);
            Controls.Add(operationHistoryButton);
            Controls.Add(statusLabel);
            Controls.Add(overallStatusLabel);
            Controls.Add(resultsPanel);
        }

        // ==================================================
        // MANIFEST
        // ==================================================

        private void LoadManifest()
        {
            try
            {
                string manifestPath = Path.Combine(
                    AppContext.BaseDirectory,
                    "eda-tool-manifest.json"
                );

                if (!File.Exists(manifestPath))
                {
                    statusLabel.Text = "Manifest Not Found.";
                    manifest = null;
                    Program.Logger.Warn("Audit", $"Manifest not found at {manifestPath}.");
                    return;
                }

                string json = File.ReadAllText(manifestPath);

                manifest = JsonSerializer.Deserialize<EdaManifest>(
                    json,
                    new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    }
                );

                if (manifest == null)
                {
                    statusLabel.Text = "Could not read manifest.";
                    Program.Logger.Warn("Audit", "Manifest deserialized to null.");
                    return;
                }

                manifest.Tools ??= new List<EdaTool>();
                manifest.Extensions ??= new List<EdaExtension>();

                statusLabel.Text = "Manifest Found. Ready to audit.";
                Program.Logger.Info(
                    "Audit",
                    $"Manifest loaded ({manifest.Tools.Count} tools, {manifest.Extensions.Count} extensions)."
                );
            }
            catch (Exception ex)
            {
                manifest = null;
                statusLabel.Text = "Error loading manifest: " + ex.Message;
                Program.Logger.Error("Audit", "Failed to load manifest.", ex);
            }
        }

        // ==================================================
        // RUN AUDIT & HISTORY
        // ==================================================

        private void OperationHistoryButton_Click(object? sender, EventArgs e)
        {
            if (remediationInProgress)
                return;

            OperationHistoryForm? historyWindow = null;

            Task<bool> HandleRollbackCallback(OperationHistoryRecord record)
            {
                if (historyWindow == null || historyWindow.IsDisposed)
                    return Task.FromResult(false);

                return ExecuteRollbackFromHistoryAsync(record, historyWindow);
            }

            IReadOnlyList<OperationHistoryRecord> records = historyRepository.LoadAll();
            historyWindow = new OperationHistoryForm(records, HandleRollbackCallback);
            using (historyWindow)
            {
                historyWindow.ShowDialog(this);
            }
        }

        private async Task<bool> ExecuteRollbackFromHistoryAsync(
            OperationHistoryRecord record,
            OperationHistoryForm historyWindow)
        {
            string opId = Program.Logger.BeginOperation("rollback");
            WingetProgressForm? progressWindow = null;

            try
            {
                SetRemediationBusy(true);
                statusLabel.Text = $"Rolling back {record.ToolName}...";
                Program.Logger.Info(
                    "Rollback",
                    $"Starting rollback for '{record.ToolName}' (action={record.Action}, package={record.PackageId ?? "none"}, prev={record.PreviousVersion}).",
                    opId);

                progressWindow = new WingetProgressForm($"Rollback - {record.ToolName}");
                progressWindow.Show(historyWindow);
                progressWindow.SetStatus("Starting rollback...");
                progressWindow.AppendOutput($"Target: {record.ToolName}");
                progressWindow.AppendOutput($"Action: {record.Action}");
                progressWindow.AppendOutput($"Package/Extension ID: {record.PackageId ?? "N/A"}");
                progressWindow.AppendOutput($"Previous version: {record.PreviousVersion}");
                progressWindow.AppendOutput("");

                RollbackResult result = await Task.Run(
                    () => rollbackManager.RollbackAsync(
                        record,
                        manifest,
                        line => progressWindow?.AppendOutput(line)));

                if (!result.Success)
                {
                    progressWindow.SetStatus("Rollback failed.");
                    Program.Logger.Error("Rollback", $"Rollback failed for '{record.ToolName}': {result.Details}", operationId: opId);

                    historyRepository.Append(new OperationHistoryRecord
                    {
                        OperationId = opId,
                        ToolName = record.ToolName,
                        Action = "Rollback",
                        Timestamp = DateTime.Now,
                        PreviousVersion = record.InstalledVersion,
                        InstalledVersion = record.InstalledVersion,
                        Location = record.Location,
                        Status = "Failed",
                        IsReversible = false,
                        PackageId = record.PackageId,
                        Details = result.Details
                    });

                    historyWindow.RefreshRecords(historyRepository.LoadAll());

                    MessageBox.Show(
                        historyWindow,
                        $"Rollback for {record.ToolName} did not complete successfully.\n\n{result.Details}",
                        "Rollback Failed",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);

                    statusLabel.Text = $"Rollback failed for {record.ToolName}.";
                    return false;
                }

                RemediationService.RefreshProcessPath();
                historyRepository.MarkRolledBack(record.OperationId, result.RolledBackVersion);

                historyWindow.RefreshRecords(historyRepository.LoadAll());
                await RefreshComponentCardAfterRollbackAsync(record, opId);

                progressWindow.SetStatus("Rollback completed.");
                Program.Logger.Info("Rollback", $"Rollback succeeded for '{record.ToolName}' ({result.ActionPerformed}).", opId);

                MessageBox.Show(
                    historyWindow,
                    $"Rollback completed for {record.ToolName} ({result.ActionPerformed}).",
                    "Rollback Completed",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);

                statusLabel.Text = $"Rollback completed for {record.ToolName}.";
                return true;
            }
            catch (Exception ex)
            {
                Program.Logger.Error("Rollback", $"Rollback threw an exception for '{record.ToolName}'.", ex, opId);

                historyRepository.Append(new OperationHistoryRecord
                {
                    OperationId = opId,
                    ToolName = record.ToolName,
                    Action = "Rollback",
                    Timestamp = DateTime.Now,
                    PreviousVersion = record.InstalledVersion,
                    InstalledVersion = record.InstalledVersion,
                    Location = record.Location,
                    Status = "Failed",
                    IsReversible = false,
                    PackageId = record.PackageId,
                    Details = ex.Message
                });

                historyWindow.RefreshRecords(historyRepository.LoadAll());

                MessageBox.Show(
                    historyWindow,
                    $"An error occurred during rollback for {record.ToolName}:\n\n{ex.Message}",
                    "Rollback Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);

                statusLabel.Text = $"Rollback error for {record.ToolName}.";
                return false;
            }
            finally
            {
                if (progressWindow != null)
                {
                    if (!progressWindow.IsDisposed)
                        progressWindow.Close();
                    progressWindow.Dispose();
                }
                SetRemediationBusy(false);
            }
        }

        private async Task RefreshComponentCardAfterRollbackAsync(OperationHistoryRecord record, string? opId = null)
        {
            if (manifest == null || componentCards.Count == 0)
            {
                Program.Logger.Info("Audit", $"Skipped post-rollback card refresh for '{record.ToolName}' (manifest or cards not loaded).", opId);
                return;
            }

            EdaTool? matchingTool = manifest.Tools.FirstOrDefault(t =>
                string.Equals(t.Name, record.ToolName, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(record.PackageId) &&
                 string.Equals(t.Remediation?.PackageId, record.PackageId, StringComparison.OrdinalIgnoreCase)));

            if (matchingTool != null)
            {
                ToolApprovalResult latest = await Task.Run(() => auditService.EvaluateToolApproval(matchingTool));
                ResultCardState? state = componentCards.FirstOrDefault(c =>
                    string.Equals(c.ToolName, matchingTool.Name, StringComparison.OrdinalIgnoreCase));

                if (state != null)
                {
                    string displayedVersion = latest.Version == "Unknown" ? "Not Available" : latest.Version;
                    state.ResolvedPath = latest.InstalledPath;
                    state.IsApproved = latest.Approved;
                    state.IsReady = false;
                    state.SmokeTestFailed = false;
                    state.InstallationLabel.Text = "Installation Status: " + latest.InstallationStatus;
                    state.InstallationLabel.ForeColor = GetStatusColor(latest.InstallationStatus);
                    state.ApprovalLabel.Text = "Approval Status: " + (latest.Approved ? "Approved" : "Not Approved");
                    state.ApprovalLabel.ForeColor = GetStatusColor(latest.Approved ? "Approved" : "Not Approved");
                    state.VersionLabel.Text = "Version: " + displayedVersion;
                    state.VersionLabel.ForeColor = latest.Approved ? Color.ForestGreen : Color.Firebrick;
                    bool showReason = !latest.Approved && !string.IsNullOrWhiteSpace(latest.Reason);
                    state.ReasonLabel.Text = showReason ? "Reason: " + latest.Reason : "";
                    state.ReasonLabel.Visible = showReason;
                    state.PathLabel.Text = "Location: " + (latest.InstalledPath ?? "Not Available");
                    state.PathLabel.Location = new Point(20, showReason ? 158 : 118);

                    if (state.ActionButton != null && !state.ActionButton.IsDisposed)
                    {
                        state.ActionButton.Text = latest.Approved ? "Smoke Test" : "Remediate";
                        state.ActionButton.BackColor = latest.Approved
                            ? Color.FromArgb(35, 140, 90)
                            : Color.FromArgb(35, 110, 190);
                        state.ActionButton.Visible = true;
                        state.ActionButton.Enabled = true;
                    }
                }

                Program.Logger.Info(
                    "Audit",
                    $"Post-rollback tool audit for '{matchingTool.Name}': Approved={latest.Approved}, Version={latest.Version}, Path={latest.InstalledPath ?? "none"}.",
                    opId);

                UpdateOverallEnvironmentStatus();
                return;
            }

            EdaExtension? matchingExt = manifest.Extensions.FirstOrDefault(e =>
                (!string.IsNullOrWhiteSpace(record.PackageId) &&
                 (string.Equals(e.ExtensionId, record.PackageId, StringComparison.OrdinalIgnoreCase) ||
                  (e.ApprovedExtensions?.Any(id => string.Equals(id, record.PackageId, StringComparison.OrdinalIgnoreCase)) ?? false))) ||
                string.Equals(e.Name, record.ToolName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ResolveExtensionInstallLabel(e), record.ToolName, StringComparison.OrdinalIgnoreCase));

            if (matchingExt != null)
            {
                var eval = await Task.Run(() => auditService.EvaluateExtensionApproval(matchingExt));

                if (string.Equals(record.Action, "Extension Install", StringComparison.OrdinalIgnoreCase))
                {
                    for (int attempt = 0; attempt < 3 && eval.Approved; attempt++)
                    {
                        await Task.Delay(350);
                        eval = await Task.Run(() => auditService.EvaluateExtensionApproval(matchingExt));
                    }
                }

                ResultCardState? state = componentCards.FirstOrDefault(c => c.Extension == matchingExt);
                if (state != null)
                {
                    string updatedTitle = ResolveExtensionCardLabel(matchingExt, eval.Approved, eval.DisplayName);
                    state.ToolName = updatedTitle;

                    if (state.ActionButton?.Parent is Panel card)
                    {
                        foreach (Control c in card.Controls)
                        {
                            if (c is Label lbl && lbl.Font.Bold && lbl.Font.Size >= 12f)
                            {
                                lbl.Text = updatedTitle;
                                break;
                            }
                        }
                    }

                    state.ResolvedPath = eval.InstalledPath;
                    state.IsApproved = eval.Approved;
                    state.IsReady = false;
                    state.SmokeTestFailed = false;
                    state.InstallationLabel.Text = "Installation Status: " + (eval.Approved ? "Detected" : "Not Detected");
                    state.InstallationLabel.ForeColor = GetStatusColor(eval.Approved ? "Detected" : "Not Detected");
                    state.ApprovalLabel.Text = "Approval Status: " + (eval.Approved ? "Approved" : "Not Approved");
                    state.ApprovalLabel.ForeColor = GetStatusColor(eval.Approved ? "Approved" : "Not Approved");
                    state.VersionLabel.Text = "Version: " + eval.Version;
                    state.VersionLabel.ForeColor = eval.Approved ? Color.ForestGreen : Color.Firebrick;

                    string reasonText = eval.Approved
                        ? ""
                        : "No active approved extension entry with an existing folder was found.";
                    state.ReasonLabel.Text = reasonText;
                    state.ReasonLabel.Visible = !eval.Approved;

                    state.PathLabel.Text = "Location: " + (eval.InstalledPath ?? "Not Available");
                    state.PathLabel.Location = new Point(20, !eval.Approved ? 158 : 118);

                    if (state.ActionButton != null && !state.ActionButton.IsDisposed)
                    {
                        state.ActionButton.Text = eval.Approved ? "Smoke Test" : "Remediate";
                        state.ActionButton.BackColor = eval.Approved
                            ? Color.FromArgb(35, 140, 90)
                            : Color.FromArgb(35, 110, 190);
                        state.ActionButton.Visible = true;
                        state.ActionButton.Enabled = true;
                    }
                }

                Program.Logger.Info(
                    "Audit",
                    $"Post-rollback extension audit for '{matchingExt.Name}': Approved={eval.Approved}, Version={eval.Version}, Path={eval.InstalledPath ?? "none"}.",
                    opId);

                UpdateOverallEnvironmentStatus();
                return;
            }

            Program.Logger.Warn(
                "Audit",
                $"No manifest component matched rolled-back record '{record.ToolName}' (PackageId='{record.PackageId ?? "none"}').",
                opId);
        }

        private void RunAuditButton_Click(object? sender, EventArgs e)
        {
            if (remediationInProgress)
                return;

            if (manifest == null)
            {
                LoadManifest();

                if (manifest == null)
                    return;
            }

            string opId = Program.Logger.BeginOperation("audit");
            Program.Logger.Info("Audit", "Audit started.", opId);

            resultsPanel.Controls.Clear();
            componentCards.Clear();

            int totalComponents = 0;
            int approvedComponents = 0;

            foreach (EdaTool tool in manifest.Tools)
            {
                if (AddToolResult(tool, opId))
                    approvedComponents++;
                totalComponents++;
            }

            foreach (EdaExtension extension in manifest.Extensions)
            {
                if (AddExtensionResult(extension, opId))
                    approvedComponents++;
                totalComponents++;
            }

            UpdateOverallEnvironmentStatus();

            statusLabel.Text =
                $"Audit completed. {totalComponents} components checked.";

            Program.Logger.Info(
                "Audit",
                $"Audit completed: {approvedComponents}/{totalComponents} approved. Status={overallStatusLabel.Text}",
                opId
            );
        }

        private void UpdateOverallEnvironmentStatus()
        {
            if (componentCards.Count == 0)
            {
                overallStatusLabel.Text = "Overall Environment: Not Audited";
                overallStatusLabel.ForeColor = Color.DimGray;
                return;
            }

            bool anyNotApproved = componentCards.Any(c => !c.IsApproved);
            bool allReady = componentCards.All(c => c.IsReady);

            if (anyNotApproved)
            {
                overallStatusLabel.Text = "Overall Environment: Not Ready";
                overallStatusLabel.ForeColor = Color.Firebrick;
                return;
            }

            if (allReady)
            {
                overallStatusLabel.Text = "Overall Environment: Ready";
                overallStatusLabel.ForeColor = Color.ForestGreen;
                return;
            }

            overallStatusLabel.Text = "Overall Environment: Approved (Smoke Tests Required)";
            overallStatusLabel.ForeColor = Color.DarkGoldenrod;
        }

        // ==================================================
        // TOOL DETECTION & APPROVAL EVALUATION
        // ==================================================

        private bool AddToolResult(EdaTool tool, string? opId = null)
        {
            ToolApprovalResult result = auditService.EvaluateToolApproval(tool);

            string displayedVersion =
                result.Version == "Unknown"
                    ? "Not Available"
                    : result.Version;

            Program.Logger.Info(
                "Audit",
                $"Tool '{tool.Name}': Status={result.InstallationStatus}, Approved={result.Approved}, Version={displayedVersion}, Path={result.InstalledPath ?? "none"}" +
                (string.IsNullOrWhiteSpace(result.Reason) ? "" : $", Reason={result.Reason}"),
                opId
            );

            CreateResultCard(
                tool.Name,
                result.InstallationStatus,
                result.Approved ? "Approved" : "Not Approved",
                displayedVersion,
                result.InstalledPath,
                result.Reason,
                isApproved: result.Approved,
                tool: tool
            );

            return result.Approved;
        }

        // ==================================================
        // EXTENSION AUDIT & HELPERS
        // ==================================================

        private static string? ResolveExtensionId(EdaExtension extension)
        {
            if (!string.IsNullOrWhiteSpace(extension.ExtensionId))
                return extension.ExtensionId.Trim();

            return extension.ApprovedExtensions?
                .FirstOrDefault(id => !string.IsNullOrWhiteSpace(id))?
                .Trim();
        }

        private static string ResolveExtensionCardLabel(EdaExtension extension, bool isApproved, string? detectedDisplayName)
        {
            if (isApproved && !string.IsNullOrWhiteSpace(detectedDisplayName))
                return detectedDisplayName.Trim();

            return DefaultUninstalledExtensionCardLabel;
        }

        private static string ResolveExtensionInstallLabel(EdaExtension extension)
        {
            if (!string.IsNullOrWhiteSpace(extension.InstallationName))
                return extension.InstallationName.Trim();

            if (!string.IsNullOrWhiteSpace(extension.Name))
                return extension.Name.Trim();

            return ResolveExtensionId(extension) ?? DefaultUninstalledExtensionCardLabel;
        }

        private bool AddExtensionResult(EdaExtension extension, string? opId = null)
        {
            string installLabel = ResolveExtensionInstallLabel(extension);

            if (!extension.CheckEnabled)
            {
                Program.Logger.Info("Audit", $"Extension '{installLabel}': Check disabled in manifest.", opId);

                CreateResultCard(
                    DefaultUninstalledExtensionCardLabel,
                    "Not Checked",
                    "Not Checked",
                    "Not Available",
                    null,
                    "Extension check is disabled in the manifest.",
                    isApproved: true,
                    countsTowardReady: false,
                    extension: extension
                );

                return true;
            }

            var eval = auditService.EvaluateExtensionApproval(extension);
            string cardTitle = ResolveExtensionCardLabel(extension, eval.Approved, eval.DisplayName);

            Program.Logger.Info(
                "Audit",
                $"Extension '{cardTitle}' (install label '{installLabel}'): Approved={eval.Approved}, Version={eval.Version}, Path={eval.InstalledPath ?? "none"}",
                opId
            );

            CreateResultCard(
                cardTitle,
                eval.Approved ? "Detected" : "Not Detected",
                eval.Approved ? "Approved" : "Not Approved",
                eval.Version,
                eval.InstalledPath,
                eval.Approved
                    ? "Active extension entry found in extensions.json and folder exists."
                    : "No active approved extension entry with an existing folder was found.",
                isApproved: eval.Approved,
                extension: extension
            );

            return eval.Approved;
        }

        // ==================================================
        // RESULT CARDS
        // ==================================================

        private void CreateResultCard(
            string name,
            string installationStatus,
            string approvalStatus,
            string version,
            string? path,
            string reason = "",
            bool isApproved = false,
            bool countsTowardReady = true,
            EdaTool? tool = null,
            EdaExtension? extension = null)
        {
            Panel card = new Panel
            {
                Size = new Size(970, 195),
                BackColor = Color.White,
                Margin = new Padding(0, 0, 0, 16),
                BorderStyle = BorderStyle.FixedSingle
            };

            Label nameLabel = new Label
            {
                Text = name,
                Font = new Font("Segoe UI", 13, FontStyle.Bold),
                Location = new Point(20, 14),
                AutoSize = true
            };

            Label installationLabel = new Label
            {
                Text = "Installation Status: " + installationStatus,
                Font = new Font("Segoe UI", 9.5f),
                Location = new Point(20, 44),
                AutoSize = true,
                ForeColor = GetStatusColor(installationStatus)
            };

            Label approvalLabel = new Label
            {
                Text = "Approval Status: " + approvalStatus,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                Location = new Point(20, 68),
                AutoSize = true,
                ForeColor = GetStatusColor(approvalStatus)
            };

            Label versionLabel = new Label
            {
                Text = "Version: " + version,
                Font = new Font("Segoe UI", 9.5f),
                Location = new Point(20, 92),
                AutoSize = true,
                ForeColor = isApproved
                    ? Color.ForestGreen
                    : approvalStatus == "Not Approved"
                        ? Color.Firebrick
                        : Color.DimGray
            };

            bool showReason =
                !isApproved &&
                !string.IsNullOrWhiteSpace(reason);

            Label reasonLabel = new Label
            {
                Text = showReason ? "Reason: " + reason : "",
                Font = new Font("Segoe UI", 8.5f),
                Location = new Point(20, 118),
                AutoSize = true,
                MaximumSize = new Size(720, 0),
                ForeColor = Color.Firebrick,
                Visible = showReason
            };

            Label pathLabel = new Label
            {
                Text = "Location: " + (path ?? "Not Available"),
                Font = new Font("Segoe UI", 8.5f),
                Location = new Point(20, showReason ? 158 : 118),
                AutoSize = true,
                MaximumSize = new Size(720, 0),
                ForeColor = Color.Gray
            };

            bool showSmokeTest = isApproved && countsTowardReady;
            bool showRemediation = !isApproved;

            Button actionButton = new Button
            {
                Text = showSmokeTest ? "Smoke Test" : "Remediate",
                Location = new Point(770, 52),
                Size = new Size(165, 42),
                BackColor = showSmokeTest
                    ? Color.FromArgb(35, 140, 90)
                    : Color.FromArgb(35, 110, 190),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand,
                Visible = showSmokeTest || showRemediation,
                Enabled = showSmokeTest || showRemediation
            };

            actionButton.FlatAppearance.BorderSize = 0;

            var cardState = new ResultCardState
            {
                ToolName = name,
                ActionButton = actionButton,
                InstallationLabel = installationLabel,
                ApprovalLabel = approvalLabel,
                VersionLabel = versionLabel,
                ReasonLabel = reasonLabel,
                PathLabel = pathLabel,
                Extension = extension,
                ResolvedPath = path,
                IsApproved = isApproved,
                IsReady = !countsTowardReady,
                SmokeTestFailed = false
            };

            componentCards.Add(cardState);
            actionButton.Tag = cardState;

            actionButton.Click += (sender, e) =>
            {
                if (remediationInProgress)
                    return;

                bool isRemediationMode = string.Equals(
                    actionButton.Text,
                    "Remediate",
                    StringComparison.OrdinalIgnoreCase
                );

                EdaExtension? activeExtension = cardState.Extension ?? extension;

                if (isRemediationMode)
                {
                    activeRemediationButton = actionButton;

                    if (tool != null)
                        RunRemediation(tool);
                    else if (activeExtension != null)
                        RunExtensionRemediation(activeExtension);
                    else
                        RunRemediation(name);
                }
                else
                {
                    string? currentPath = cardState.ResolvedPath;

                    if (tool != null && currentPath == null)
                    {
                        ToolApprovalResult latest = auditService.EvaluateToolApproval(tool);
                        if (latest.Approved && latest.InstalledPath != null)
                        {
                            currentPath = latest.InstalledPath;
                            cardState.ResolvedPath = currentPath;
                        }
                    }
                    else if (activeExtension != null && currentPath == null)
                    {
                        var latestExt = auditService.EvaluateExtensionApproval(activeExtension);
                        if (latestExt.Approved && latestExt.InstalledPath != null)
                        {
                            currentPath = latestExt.InstalledPath;
                            cardState.ResolvedPath = currentPath;
                        }
                    }

                    if (tool != null && currentPath != null)
                    {
                        activeSmokeTestButton = actionButton;
                        RunToolSmokeTest(tool, currentPath);
                    }
                    else if (activeExtension != null && currentPath != null)
                    {
                        activeSmokeTestButton = actionButton;
                        RunExtensionSmokeTest(activeExtension, currentPath);
                    }
                    else
                    {
                        Program.Logger.Warn("SmokeTest", $"No smoke test path configured for '{name}'.");
                        MessageBox.Show(
                            this,
                            "No smoke test is configured or executable path was found for " + name + ".",
                            "Smoke Test",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information
                        );
                    }
                }
            };

            card.Controls.Add(nameLabel);
            card.Controls.Add(installationLabel);
            card.Controls.Add(approvalLabel);
            card.Controls.Add(versionLabel);
            card.Controls.Add(reasonLabel);
            card.Controls.Add(pathLabel);
            card.Controls.Add(actionButton);

            resultsPanel.Controls.Add(card);
        }

        private Color GetStatusColor(string status)
        {
            if (status == "Approved" || status == "Ready" || status == "Detected")
                return Color.ForestGreen;

            if (status == "Not Approved" || status == "Not Ready" || status == "Not Detected")
                return Color.Firebrick;

            return Color.DimGray;
        }

        // ==================================================
        // SMOKE TEST & REMEDIATION BUTTON STATE REPORTING
        // ==================================================

        private void ReportSmokeTestResult(bool success, string targetName = "", string? opId = null)
        {
            Button? button = activeSmokeTestButton;

            if (button == null || button.IsDisposed)
            {
                activeSmokeTestButton = null;
                return;
            }

            if (success)
            {
                if (button.Tag is ResultCardState state)
                {
                    state.IsReady = true;
                    state.SmokeTestFailed = false;
                    state.ApprovalLabel.Text = "Approval Status: Ready";
                    state.ApprovalLabel.ForeColor = GetStatusColor("Ready");
                    state.VersionLabel.ForeColor = Color.ForestGreen;
                    state.ReasonLabel.Visible = false;
                }

                button.Text = "Smoke Test";
                button.BackColor = Color.FromArgb(35, 140, 90);

                statusLabel.Text = "Smoke test passed. Component is Ready.";
                Program.Logger.Info("SmokeTest", $"Smoke test PASSED for '{targetName}'.", opId);
            }
            else
            {
                if (button.Tag is ResultCardState state)
                {
                    state.IsReady = false;
                    state.SmokeTestFailed = true;
                    state.ApprovalLabel.Text = "Approval Status: Not Ready";
                    state.ApprovalLabel.ForeColor = GetStatusColor("Not Ready");
                    state.VersionLabel.ForeColor = Color.Firebrick;
                }

                button.Text = "Remediate";
                button.BackColor = Color.FromArgb(35, 110, 190);

                statusLabel.Text =
                    "Smoke test failed. Remediation is available.";
                Program.Logger.Warn("SmokeTest", $"Smoke test FAILED for '{targetName}'.", opId);
            }

            UpdateOverallEnvironmentStatus();
            activeSmokeTestButton = null;
        }

        private void ReportRemediationResult(EdaTool tool, ToolApprovalResult result, string? opId = null)
        {
            Button? button = activeRemediationButton;
            activeRemediationButton = null;

            if (button == null || button.IsDisposed)
                return;

            string displayedVersion =
                result.Version == "Unknown"
                    ? "Not Available"
                    : result.Version;

            if (button.Tag is ResultCardState state)
            {
                state.ResolvedPath = result.InstalledPath;
                state.IsApproved = result.Approved;
                state.IsReady = false;
                state.SmokeTestFailed = false;

                state.InstallationLabel.Text =
                    "Installation Status: " + result.InstallationStatus;
                state.InstallationLabel.ForeColor =
                    GetStatusColor(result.InstallationStatus);

                string approvalStatus = result.Approved ? "Approved" : "Not Approved";
                state.ApprovalLabel.Text =
                    "Approval Status: " + approvalStatus;
                state.ApprovalLabel.ForeColor =
                    GetStatusColor(approvalStatus);

                state.VersionLabel.Text = "Version: " + displayedVersion;
                state.VersionLabel.ForeColor = result.Approved
                    ? Color.ForestGreen
                    : Color.Firebrick;

                bool showReason =
                    !result.Approved &&
                    !string.IsNullOrWhiteSpace(result.Reason);

                state.ReasonLabel.Text = showReason
                    ? "Reason: " + result.Reason
                    : "";
                state.ReasonLabel.Visible = showReason;

                state.PathLabel.Text =
                    "Location: " + (result.InstalledPath ?? "Not Available");
                state.PathLabel.Location =
                    new Point(20, showReason ? 158 : 118);
            }

            UpdateOverallEnvironmentStatus();

            if (result.Approved)
            {
                button.Text = "Smoke Test";
                button.BackColor = Color.FromArgb(35, 140, 90);
                button.Visible = true;
                button.Enabled = true;

                statusLabel.Text =
                    tool.Name + " is now Approved. Select Smoke Test to mark it Ready.";
                Program.Logger.Info("Installation", $"Post-install audit APPROVED '{tool.Name}' (v{displayedVersion}).", opId);
            }
            else
            {
                button.Text = "Remediate";
                button.BackColor = Color.FromArgb(35, 110, 190);

                statusLabel.Text =
                    tool.Name + " is still not approved after remediation.";
                Program.Logger.Warn("Installation", $"Post-install audit NOT APPROVED '{tool.Name}': {result.Reason}", opId);
            }
        }

        private void ReportExtensionRemediationResult(
            EdaExtension extension,
            (bool Approved, string? InstalledPath, string Version, string DisplayName) result,
            string? opId = null)
        {
            Button? button = activeRemediationButton;
            activeRemediationButton = null;

            if (button == null || button.IsDisposed)
                return;

            string installLabel = ResolveExtensionInstallLabel(extension);
            string? resolvedId = ResolveExtensionId(extension);
            string resolvedDisplayName = !string.IsNullOrWhiteSpace(result.DisplayName)
                ? result.DisplayName.Trim()
                : (!string.IsNullOrWhiteSpace(resolvedId)
                    ? auditService.GetExtensionDisplayName(resolvedId)
                    : installLabel);

            string updatedTitle = ResolveExtensionCardLabel(extension, result.Approved, resolvedDisplayName);

            if (button.Parent is Panel card)
            {
                foreach (Control c in card.Controls)
                {
                    if (c is Label lbl && lbl.Font.Bold && lbl.Font.Size >= 12f)
                    {
                        lbl.Text = updatedTitle;
                        break;
                    }
                }
            }

            string approvalStatus = result.Approved ? "Approved" : "Not Approved";

            if (button.Tag is ResultCardState state)
            {
                state.Extension = extension;
                state.ResolvedPath = result.InstalledPath;
                state.IsApproved = result.Approved;
                state.IsReady = false;
                state.SmokeTestFailed = false;

                state.InstallationLabel.Text =
                    "Installation Status: " + (result.Approved ? "Detected" : "Not Detected");
                state.InstallationLabel.ForeColor =
                    GetStatusColor(result.Approved ? "Detected" : "Not Detected");

                state.ApprovalLabel.Text = "Approval Status: " + approvalStatus;
                state.ApprovalLabel.ForeColor = GetStatusColor(approvalStatus);

                state.VersionLabel.Text = "Version: " + result.Version;
                state.VersionLabel.ForeColor = result.Approved ? Color.ForestGreen : Color.Firebrick;

                state.ReasonLabel.Visible = !result.Approved;
                state.PathLabel.Text = "Location: " + (result.InstalledPath ?? "Not Available");
                state.PathLabel.Location = new Point(20, !result.Approved ? 158 : 118);
            }

            UpdateOverallEnvironmentStatus();

            if (result.Approved)
            {
                button.Text = "Smoke Test";
                button.BackColor = Color.FromArgb(35, 140, 90);
                button.Visible = true;
                button.Enabled = true;
                statusLabel.Text = updatedTitle + " is now Approved. Select Smoke Test to mark it Ready.";
                Program.Logger.Info("Installation", $"Extension '{updatedTitle}' verified and Approved.", opId);
            }
            else
            {
                button.Text = "Remediate";
                button.BackColor = Color.FromArgb(35, 110, 190);
                statusLabel.Text = installLabel + " is still not approved after installation.";
                Program.Logger.Warn("Installation", $"Extension '{installLabel}' not detected after install.", opId);
            }
        }

        // ==================================================
        // SMOKE TEST DISPATCHER
        // ==================================================

        private void RunToolSmokeTest(
            EdaTool tool,
            string executablePath)
        {
            if (tool.SmokeTest == null || !tool.SmokeTest.Enabled)
            {
                activeSmokeTestButton = null;
                Program.Logger.Warn("SmokeTest", $"Smoke test disabled/missing for '{tool.Name}'.");

                MessageBox.Show(
                    this,
                    "Smoke test is disabled or not configured for " + tool.Name + ".",
                    "Smoke Test",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information
                );
                return;
            }

            if (string.Equals(
                tool.Type,
                "ghdl",
                StringComparison.OrdinalIgnoreCase))
            {
                RunGhdlSmokeTest(tool, executablePath);
            }
            else if (string.Equals(
                tool.Type,
                "surfer",
                StringComparison.OrdinalIgnoreCase))
            {
                RunSurferSmokeTest(tool, executablePath);
            }
            else if (string.Equals(
                tool.Type,
                "vscode",
                StringComparison.OrdinalIgnoreCase))
            {
                RunVsCodeSmokeTest(tool, executablePath);
            }
            else if (string.Equals(
                tool.Type,
                "vivado",
                StringComparison.OrdinalIgnoreCase))
            {
                RunVivadoSmokeTest(tool, executablePath);
            }
            else
            {
                activeSmokeTestButton = null;
                Program.Logger.Warn("SmokeTest", $"No smoke test implementation for tool type '{tool.Type}'.");

                MessageBox.Show(
                    this,
                    "No smoke-test implementation exists for " + tool.Name + ".",
                    "Smoke Test",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information
                );
            }
        }

        // ==================================================
        // VIVADO SMOKE TEST
        // ==================================================

        private async void RunVivadoSmokeTest(
            EdaTool tool,
            string executablePath)
        {
            string opId = Program.Logger.BeginOperation("smoke-vivado");
            SmokeTestSettings settings = tool.SmokeTest!;

            if (!string.Equals(
                settings.Method,
                "batch-tcl",
                StringComparison.OrdinalIgnoreCase))
            {
                activeSmokeTestButton = null;
                Program.Logger.Error("SmokeTest", $"Invalid Vivado smoke-test method '{settings.Method}'.", operationId: opId);

                MessageBox.Show(
                    this,
                    "The Vivado smoke-test method must be configured as 'batch-tcl'.",
                    "Smoke Test Configuration Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );
                return;
            }

            if (string.IsNullOrWhiteSpace(settings.TestFile) ||
                string.IsNullOrWhiteSpace(settings.ExpectedOutput))
            {
                activeSmokeTestButton = null;
                Program.Logger.Error("SmokeTest", "Vivado smoke-test configuration incomplete.", operationId: opId);

                MessageBox.Show(
                    this,
                    "The Vivado smoke-test configuration is incomplete.",
                    "Smoke Test Configuration Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );
                return;
            }

            if (settings.RequireUserConfirmation)
            {
                DialogResult confirmation = MessageBox.Show(
                    this,
                    "PURPOSE OF THE SMOKE TEST\n\n" +
                    "This test checks whether Vivado can launch in batch mode " +
                    "and execute a basic Tcl script.\n\n" +

                    "TEST PROCEDURE\n" +
                    "1. A test folder will be created in the EDAEnvironmentManager SmokeTests\\Vivado folder.\n" +
                    "2. A Tcl test script will be written into it.\n" +
                    "3. Vivado will execute the script in batch mode.\n" +
                    "4. The program will check the exit code and expected output.\n\n" +

                    "This test does not perform synthesis, implementation, " +
                    "or FPGA programming.\n\n" +

                    "Would you like to proceed?",
                    "Confirm Vivado Smoke Test",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question
                );

                if (confirmation != DialogResult.Yes)
                {
                    statusLabel.Text = "Vivado smoke test cancelled.";
                    activeSmokeTestButton = null;
                    Program.Logger.Info("SmokeTest", "Vivado smoke test cancelled by user.", opId);
                    return;
                }
            }

            try
            {
                statusLabel.Text = "Running Vivado smoke test...";
                Program.Logger.Info("SmokeTest", $"Running Vivado smoke test using {executablePath}.", opId);

                var result = await Task.Run(
                    () => smokeTestService.ExecuteVivadoSmokeTest(settings, executablePath)
                );

                MessageBox.Show(
                    this,
                    result.Details,
                    result.Success
                        ? "Smoke Test Passed"
                        : "Smoke Test Failed",
                    MessageBoxButtons.OK,
                    result.Success
                        ? MessageBoxIcon.Information
                        : MessageBoxIcon.Error
                );

                ReportSmokeTestResult(result.Success, tool.Name, opId);

                statusLabel.Text = result.Success
                    ? "Vivado smoke test passed. Vivado is Ready."
                    : "Vivado smoke test failed. Remediation is available.";
            }
            catch (Exception ex)
            {
                Program.Logger.Error("SmokeTest", "Vivado smoke test threw an exception.", ex, opId);

                MessageBox.Show(
                    this,
                    "An error occurred while running the Vivado smoke test:\n\n" +
                    ex.Message,
                    "Smoke Test Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );

                ReportSmokeTestResult(false, tool.Name, opId);
                statusLabel.Text = "Vivado smoke test failed. Remediation is available.";
            }
        }

        // ==================================================
        // VS CODE SMOKE TEST
        // ONLY CHECKS THAT VS CODE OPENS A FILE
        // ==================================================

        private void RunVsCodeSmokeTest(
            EdaTool tool,
            string executablePath)
        {
            string opId = Program.Logger.BeginOperation("smoke-vscode");
            SmokeTestSettings settings = tool.SmokeTest!;

            if (!string.Equals(
                settings.Method,
                "open-file",
                StringComparison.OrdinalIgnoreCase))
            {
                activeSmokeTestButton = null;
                Program.Logger.Error("SmokeTest", $"Invalid VS Code smoke-test method '{settings.Method}'.", operationId: opId);

                MessageBox.Show(
                    this,
                    "The VS Code smoke-test method must be configured as 'open-file'.",
                    "Smoke Test Configuration Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );
                return;
            }

            if (string.IsNullOrWhiteSpace(settings.TestFile))
            {
                activeSmokeTestButton = null;
                Program.Logger.Error("SmokeTest", "VS Code smoke-test filename missing.", operationId: opId);

                MessageBox.Show(
                    this,
                    "The VS Code smoke test does not have a test filename configured.",
                    "Smoke Test Configuration Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );
                return;
            }

            if (settings.RequireUserConfirmation)
            {
                DialogResult proceed = MessageBox.Show(
                    this,
                    "PURPOSE OF THE SMOKE TEST\n\n" +
                    "This test checks whether Visual Studio Code can launch and open a VHDL file.\n\n" +
                    "TEST PROCEDURE\n" +
                    "1. A small VHDL file will be created in the EDAEnvironmentManager SmokeTests\\VSCode folder.\n" +
                    "2. Visual Studio Code will be launched with that file.\n" +
                    "3. You will confirm whether the file is visible in the editor.\n\n" +
                    "This test does not compile the VHDL or check extension syntax highlighting.\n\n" +
                    "Would you like to proceed?",
                    "Confirm VS Code Smoke Test",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question
                );

                if (proceed != DialogResult.Yes)
                {
                    statusLabel.Text = "VS Code smoke test cancelled.";
                    activeSmokeTestButton = null;
                    Program.Logger.Info("SmokeTest", "VS Code smoke test cancelled by user.", opId);
                    return;
                }
            }

            try
            {
                statusLabel.Text = "Preparing VS Code smoke test...";

                string testDirectory = Path.Combine(
                    Path.GetTempPath(),
                    "EDAEnvironmentManager",
                    "SmokeTests",
                    "VSCode",
                    DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")
                );

                Directory.CreateDirectory(testDirectory);

                string safeFileName = Path.GetFileName(settings.TestFile);

                if (!string.Equals(
                    Path.GetExtension(safeFileName),
                    ".vhd",
                    StringComparison.OrdinalIgnoreCase))
                {
                    safeFileName += ".vhd";
                }

                string testFilePath =
                    Path.Combine(testDirectory, safeFileName);

                const string vhdlSource =
                    "library ieee;\n" +
                    "use ieee.std_logic_1164.all;\n\n" +
                    "entity smoke_test is\n" +
                    "end entity smoke_test;\n\n" +
                    "architecture test of smoke_test is\n" +
                    "begin\n" +
                    "    -- VS Code smoke test: file opened successfully.\n" +
                    "end architecture test;\n";

                File.WriteAllText(
                    testFilePath,
                    vhdlSource,
                    new UTF8Encoding(false)
                );

                ProcessStartInfo startInfo = new ProcessStartInfo
                {
                    FileName = executablePath,
                    WorkingDirectory = testDirectory,
                    UseShellExecute = true
                };

                startInfo.ArgumentList.Add(testFilePath);

                Program.Logger.Info("SmokeTest", $"Launching VS Code with {testFilePath}.", opId);

                Process? codeProcess = Process.Start(startInfo);

                if (codeProcess == null)
                {
                    throw new InvalidOperationException(
                        "Windows could not start Visual Studio Code."
                    );
                }

                statusLabel.Text =
                    "VS Code launched. Waiting for file confirmation...";

                DialogResult opened = MessageBox.Show(
                    this,
                    "Visual Studio Code has been launched with the generated VHDL file.\n\n" +
                    "Please check the VS Code window.\n\n" +
                    "Can you see '" + safeFileName + "' open in the editor?",
                    "Verify VS Code Smoke Test",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question
                );

                bool passed = opened == DialogResult.Yes;

                MessageBox.Show(
                    this,
                    passed
                        ? "VS Code successfully opened the test file according to your confirmation."
                        : "The test file was not confirmed as open in VS Code.",
                    passed
                        ? "Smoke Test Passed"
                        : "Smoke Test Failed",
                    MessageBoxButtons.OK,
                    passed
                        ? MessageBoxIcon.Information
                        : MessageBoxIcon.Warning
                );

                ReportSmokeTestResult(passed, tool.Name, opId);

                statusLabel.Text = passed
                    ? "VS Code smoke test passed. VS Code is Ready."
                    : "VS Code smoke test failed. Remediation is available.";
            }
            catch (Exception ex)
            {
                Program.Logger.Error("SmokeTest", "VS Code smoke test threw an exception.", ex, opId);

                MessageBox.Show(
                    this,
                    "An error occurred while running the VS Code smoke test:\n\n" +
                    ex.Message,
                    "Smoke Test Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );

                ReportSmokeTestResult(false, tool.Name, opId);
                statusLabel.Text = "VS Code smoke test failed. Remediation is available.";
            }
        }

        // ==================================================
        // VHDL EXTENSION SMOKE TEST
        // ==================================================

        private void RunExtensionSmokeTest(
            EdaExtension extension,
            string extensionFolder)
        {
            string opId = Program.Logger.BeginOperation("smoke-ext");
            SmokeTestSettings? settings = extension.SmokeTest;
            string extLabel = ResolveExtensionInstallLabel(extension);

            if (settings == null || !settings.Enabled)
            {
                activeSmokeTestButton = null;
                Program.Logger.Warn("SmokeTest", $"Extension smoke test disabled/missing for '{extLabel}'.", opId);

                MessageBox.Show(
                    this,
                    "The extension smoke test is disabled or not configured.",
                    "Smoke Test",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information
                );
                return;
            }

            string? testFilePath = null;

            try
            {
                DialogResult automatedConfirmation = MessageBox.Show(
                    this,
                    "AUTOMATED EXTENSION CHECKS\n\n" +
                    "This stage checks the installed VHDL extension.\n\n" +
                    "The following checks will be performed:\n\n" +
                    "1. Read the extension's package.json.\n" +
                    "2. Verify its approved extension ID.\n" +
                    "3. Check its VHDL language declaration.\n" +
                    "4. Check that both .vhd and .vhdl are declared.\n" +
                    "5. Check its VHDL grammar contribution.\n" +
                    "6. Verify that the grammar file exists.\n\n" +
                    "No test files will be created and VS Code will not be launched during these checks.\n\n" +
                    "Would you like to continue?",
                    "Automated Extension Checks",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question
                );

                if (automatedConfirmation != DialogResult.Yes)
                {
                    statusLabel.Text =
                        "Automated extension checks cancelled.";
                    activeSmokeTestButton = null;
                    Program.Logger.Info("SmokeTest", $"Automated checks cancelled for '{extLabel}'.", opId);
                    return;
                }

                statusLabel.Text =
                    "Starting automated extension checks...";
                Program.Logger.Info("SmokeTest", $"Starting automated checks for '{extLabel}' at {extensionFolder}.", opId);

                EdaTool? editor = manifest?.Tools.FirstOrDefault(
                    t => string.Equals(
                        t.Name,
                        extension.Editor,
                        StringComparison.OrdinalIgnoreCase)
                );

                if (editor == null)
                {
                    throw new Exception(
                        "The configured editor '" + extension.Editor +
                        "' could not be found in the manifest."
                    );
                }

                ToolApprovalResult editorApproval =
                    auditService.EvaluateToolApproval(editor);

                if (!editorApproval.Approved)
                {
                    throw new Exception(
                        "Visual Studio Code is not approved.\n\n" +
                        editorApproval.Reason +
                        "\n\nResolve the VS Code approval issues and rerun the audit."
                    );
                }

                string editorPath = editorApproval.InstalledPath!;

                if (!string.Equals(
                    settings.Method,
                    "open-vhdl-file",
                    StringComparison.OrdinalIgnoreCase))
                {
                    throw new Exception(
                        "The extension smoke-test method must be configured as 'open-vhdl-file'."
                    );
                }

                statusLabel.Text =
                    "Checking extension package.json...";

                string packagePath = Path.Combine(
                    extensionFolder,
                    "package.json"
                );

                if (!File.Exists(packagePath))
                {
                    throw new Exception(
                        "The installed extension does not contain package.json."
                    );
                }

                using JsonDocument document =
                    JsonDocument.Parse(File.ReadAllText(packagePath));

                JsonElement root = document.RootElement;

                StringBuilder results = new StringBuilder();

                results.AppendLine("AUTOMATED CHECK RESULTS");
                results.AppendLine("=======================\n");

                string publisher = GetJsonString(root, "publisher");
                string packageName = GetJsonString(root, "name");

                string installedId = publisher + "." + packageName;

                List<string> approvedIds =
                    extension.ApprovedExtensions ?? new List<string>();

                bool approvedId = approvedIds.Any(
                    id => string.Equals(
                        id,
                        installedId,
                        StringComparison.OrdinalIgnoreCase)
                );

                if (!approvedId &&
                    !string.Equals(
                        extension.ExtensionId,
                        installedId,
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new Exception(
                        "The installed extension ID does not match an approved extension ID.\n\n" +
                        "Detected ID: " + installedId
                    );
                }

                results.AppendLine("[PASS] Approved extension ID");
                results.AppendLine("       " + installedId + "\n");

                statusLabel.Text =
                    "Checking VHDL language declaration...";

                if (!root.TryGetProperty(
                    "contributes",
                    out JsonElement contributes))
                {
                    throw new Exception(
                        "The extension package does not contain a contributes section."
                    );
                }

                if (!contributes.TryGetProperty(
                    "languages",
                    out JsonElement languages) ||
                    languages.ValueKind != JsonValueKind.Array)
                {
                    throw new Exception(
                        "The extension does not declare any contributed languages."
                    );
                }

                string expectedLanguage =
                    string.IsNullOrWhiteSpace(settings.ExpectedLanguage)
                        ? "vhdl"
                        : settings.ExpectedLanguage;

                List<string> requiredExtensions = new List<string>
                {
                    ".vhd",
                    ".vhdl"
                };

                List<string> configuredExtensions =
                    settings.ExpectedExtensions ?? new List<string>();

                foreach (string requiredExtension in requiredExtensions)
                {
                    if (!configuredExtensions.Any(ext =>
                        string.Equals(ext, requiredExtension, StringComparison.OrdinalIgnoreCase)))
                    {
                        throw new Exception(
                            "The manifest must require both .vhd and .vhdl."
                        );
                    }
                }

                bool languageFound = false;

                foreach (JsonElement language in languages.EnumerateArray())
                {
                    string id = GetJsonString(language, "id");

                    if (!string.Equals(
                        id,
                        expectedLanguage,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    languageFound = true;

                    if (!language.TryGetProperty(
                        "extensions",
                        out JsonElement extensionsElement) ||
                        extensionsElement.ValueKind != JsonValueKind.Array)
                    {
                        throw new Exception(
                            "The VHDL language declaration has no file extensions."
                        );
                    }

                    List<string> declaredExtensions =
                        extensionsElement.EnumerateArray()
                        .Where(x => x.ValueKind == JsonValueKind.String)
                        .Select(x => x.GetString() ?? "")
                        .ToList();

                    foreach (string requiredExtension in requiredExtensions)
                    {
                        if (!declaredExtensions.Any(ext =>
                            string.Equals(ext, requiredExtension, StringComparison.OrdinalIgnoreCase)))
                        {
                            throw new Exception(
                                "The extension does not declare the required file extension: " +
                                requiredExtension
                            );
                        }

                        results.AppendLine(
                            "[PASS] File extension " + requiredExtension
                        );
                    }

                    break;
                }

                if (!languageFound)
                {
                    throw new Exception(
                        "The extension does not declare the expected language ID: " +
                        expectedLanguage
                    );
                }

                results.AppendLine(
                    "[PASS] VHDL language declaration (" +
                    expectedLanguage + ")\n"
                );

                if (settings.RequireGrammar)
                {
                    statusLabel.Text =
                        "Checking VHDL grammar contribution...";

                    if (!contributes.TryGetProperty(
                        "grammars",
                        out JsonElement grammars) ||
                        grammars.ValueKind != JsonValueKind.Array)
                    {
                        throw new Exception(
                            "The extension does not declare a grammar contribution."
                        );
                    }

                    bool grammarFound = false;

                    foreach (JsonElement grammar in grammars.EnumerateArray())
                    {
                        string grammarLanguage =
                            GetJsonString(grammar, "language");

                        string grammarPath =
                            GetJsonString(grammar, "path");

                        if (!string.Equals(
                            grammarLanguage,
                            expectedLanguage,
                            StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (string.IsNullOrWhiteSpace(grammarPath))
                            continue;

                        string fullGrammarPath = Path.GetFullPath(
                            Path.Combine(extensionFolder, grammarPath)
                        );

                        string fullExtensionPath =
                            Path.GetFullPath(extensionFolder) +
                            Path.DirectorySeparatorChar;

                        if (!fullGrammarPath.StartsWith(
                            fullExtensionPath,
                            StringComparison.OrdinalIgnoreCase))
                        {
                            throw new Exception(
                                "The grammar path points outside the extension folder."
                            );
                        }

                        if (!File.Exists(fullGrammarPath))
                        {
                            throw new Exception(
                                "The declared grammar file could not be found:\n" +
                                grammarPath
                            );
                        }

                        grammarFound = true;

                        results.AppendLine(
                            "[PASS] VHDL grammar contribution"
                        );

                        results.AppendLine(
                            "[PASS] Grammar file exists"
                        );

                        results.AppendLine(
                            "       " + grammarPath + "\n"
                        );

                        break;
                    }

                    if (!grammarFound)
                    {
                        throw new Exception(
                            "No valid grammar contribution was found for " +
                            expectedLanguage + "."
                        );
                    }
                }

                results.AppendLine(
                    "All configured automated checks passed."
                );

                statusLabel.Text =
                    "Automated extension checks passed.";
                Program.Logger.Info("SmokeTest", $"Automated checks PASSED for extension '{installedId}'.", opId);

                MessageBox.Show(
                    this,
                    results.ToString(),
                    "Automated Check Results",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information
                );

                DialogResult continueVisualTest = MessageBox.Show(
                    this,
                    "The automated extension checks have passed.\n\n" +
                    "Would you like to continue with the visual smoke test?\n\n" +
                    "If you select Yes, EDAEnvironmentManager will:\n\n" +
                    "1. Create a timestamped smoke-test folder.\n" +
                    "2. Generate a VHDL test file.\n" +
                    "3. Show you the Workspace Trust guidance.\n" +
                    "4. Ask whether you want to open VS Code.\n\n" +
                    "If you select No, the visual test will stop. No test file will be created and VS Code will not be launched.",
                    "Continue with Visual Smoke Test?",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question
                );

                if (continueVisualTest != DialogResult.Yes)
                {
                    statusLabel.Text =
                        "Automated checks passed. Visual test cancelled.";
                    activeSmokeTestButton = null;
                    Program.Logger.Info("SmokeTest", $"Visual smoke test cancelled for '{installedId}'.", opId);
                    return;
                }

                statusLabel.Text =
                    "Preparing VHDL visual smoke test...";

              string testDirectory = Path.Combine(
                    Path.GetTempPath(),
                    "EDAEnvironmentManager",
                    "SmokeTests",
                    "VHDLExtension",
                    DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")
                );
                Directory.CreateDirectory(testDirectory);

                string testFileName =
                    Path.GetFileName(settings.TestFile);

                if (string.IsNullOrWhiteSpace(testFileName))
                {
                    testFileName = "extension_smoke_test.vhd";
                }

                string testFileExtension =
                    Path.GetExtension(testFileName);

                if (!string.Equals(
                    testFileExtension,
                    ".vhd",
                    StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(
                    testFileExtension,
                    ".vhdl",
                    StringComparison.OrdinalIgnoreCase))
                {
                    testFileName += ".vhd";
                }

                testFilePath =
                    Path.Combine(testDirectory, testFileName);

                const string vhdlSource =
                    "library ieee;\n" +
                    "use ieee.std_logic_1164.all;\n\n" +
                    "entity extension_smoke_test is\n" +
                    "    port (\n" +
                    "        clk : in std_logic;\n" +
                    "        data : in std_logic_vector(7 downto 0)\n" +
                    "    );\n" +
                    "end entity extension_smoke_test;\n\n" +
                    "architecture rtl of extension_smoke_test is\n" +
                    "    signal internal_signal : std_logic := '0';\n" +
                    "begin\n" +
                    "    process(clk)\n" +
                    "    begin\n" +
                    "        if rising_edge(clk) then\n" +
                    "            internal_signal <= data(0);\n" +
                    "        end if;\n" +
                    "    end process;\n" +
                    "end architecture rtl;\n";

                File.WriteAllText(
                    testFilePath,
                    vhdlSource,
                    new UTF8Encoding(false)
                );

                statusLabel.Text =
                    "VHDL test file created. Waiting for VS Code launch decision...";

                DialogResult openVsCode = MessageBox.Show(
                    this,
                    "VHDL VISUAL SMOKE TEST\n\n" +
                    "Your VHDL test file has been created.\n\n" +
                    "WORKSPACE TRUST\n\n" +
                    "When VS Code opens the generated folder, you may see a Restricted Mode message at the top of the window.\n\n" +
                    "If you are comfortable trusting this generated smoke-test folder:\n" +
                    "1. Click Manage in the Restricted Mode notification.\n" +
                    "2. Select Trust for this smoke-test folder.\n\n" +
                    "Once the file is open, look at the VHDL code. The keywords, data types and comments should appear in different colours.\n\n" +
                    "You can return to EDAEnvironmentManager afterward to report whether the highlighting works.\n\n" +
                    "IMPORTANT:\n" +
                    "Only trust the generated folder if you are comfortable doing so. You can remain in Restricted Mode or cancel the test instead.\n\n" +
                    "Would you like to open Visual Studio Code and continue?",
                    "VHDL Smoke Test - Workspace Trust",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question
                );

                if (openVsCode != DialogResult.Yes)
                {
                    statusLabel.Text =
                        "Visual test cancelled before VS Code launch.";
                    activeSmokeTestButton = null;
                    Program.Logger.Info("SmokeTest", $"Visual test cancelled before launch; file retained at {testFilePath}.", opId);

                    MessageBox.Show(
                        this,
                        "The visual smoke test has been cancelled.\n\n" +
                        "Visual Studio Code was not launched.\n\n" +
                        "Your generated VHDL test file has been retained at:\n\n" +
                        testFilePath,
                        "Visual Test Cancelled",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information
                    );

                    return;
                }

                statusLabel.Text =
                    "Launching Visual Studio Code...";

                ProcessStartInfo startInfo = new ProcessStartInfo
                {
                    FileName = editorPath,
                    WorkingDirectory = testDirectory,
                    UseShellExecute = true
                };

                startInfo.ArgumentList.Add(testFilePath);

                Program.Logger.Info("SmokeTest", $"Launching VS Code for extension visual check with {testFilePath}.", opId);

                Process? process = Process.Start(startInfo);

                if (process == null)
                {
                    throw new Exception(
                        "Windows could not start Visual Studio Code."
                    );
                }

                statusLabel.Text =
                    "VS Code opened. Waiting for syntax-highlighting confirmation...";

                DialogResult highlighted = MessageBox.Show(
                    this,
                    "Does the VHDL syntax highlighting appear to be working correctly?\n\n" +
                    "Look for different colours applied to the VHDL keywords, data types and comments.\n\n" +
                    "Select Yes if the highlighting is working.",
                    "Verify VHDL Syntax Highlighting",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question
                );

                bool passed = highlighted == DialogResult.Yes;

                if (passed)
                {
                    MessageBox.Show(
                        this,
                        "VHDL extension smoke test passed!\n\n" +
                        "Automated metadata checks: Passed\n" +
                        "VS Code file opening: Confirmed\n" +
                        "Syntax highlighting: User confirmed\n\n" +
                        "Test file retained at:\n" + testFilePath,
                        "Smoke Test Passed",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information
                    );
                }
                else
                {
                    MessageBox.Show(
                        this,
                        "The automated extension checks passed, but syntax highlighting was not confirmed.\n\n" +
                        "Check that the VHDL extension is enabled and that the workspace is trusted if you chose to trust it.\n\n" +
                        "Test file retained at:\n" + testFilePath,
                        "Smoke Test Not Passed",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning
                    );
                }

                ReportSmokeTestResult(passed, extLabel, opId);

                statusLabel.Text = passed
                    ? "VHDL extension smoke test passed. Extension is Ready."
                    : "VHDL extension smoke test failed. Remediation is available.";
            }
            catch (Exception ex)
            {
                Program.Logger.Error("SmokeTest", $"Extension smoke test failed for '{extLabel}'.", ex, opId);

                string retainedFileMessage =
                    !string.IsNullOrWhiteSpace(testFilePath) &&
                    File.Exists(testFilePath)
                        ? "\n\nThe generated test file was retained at:\n" +
                          testFilePath
                        : "";

                MessageBox.Show(
                    this,
                    "The VHDL extension smoke test failed:\n\n" +
                    ex.Message +
                    retainedFileMessage,
                    "Extension Smoke Test Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );

                ReportSmokeTestResult(false, extLabel, opId);
                statusLabel.Text = "VHDL extension smoke test failed. Remediation is available.";
            }
        }

        private string GetJsonString(
            JsonElement element,
            string propertyName)
        {
            if (element.ValueKind == JsonValueKind.Object &&
                element.TryGetProperty(
                    propertyName,
                    out JsonElement value) &&
                value.ValueKind == JsonValueKind.String)
            {
                return value.GetString() ?? "";
            }

            return "";
        }

        // ==================================================
        // GHDL SMOKE TEST
        // ==================================================

        private async void RunGhdlSmokeTest(
            EdaTool tool,
            string executablePath)
        {
            string opId = Program.Logger.BeginOperation("smoke-ghdl");

            DialogResult confirmation = MessageBox.Show(
                this,
                "This smoke test will check whether GHDL can successfully " +
                "analyze, elaborate, and simulate a basic VHDL design.\n\n" +
                "The following actions will take place:\n\n" +
                "1. A test folder will be created inside the EDAEnvironmentManager SmokeTests\\GHDL folder.\n" +
                "2. A VHDL test file will be written into it.\n" +
                "3. GHDL will analyze, elaborate, and simulate the design.\n\n" +
                "Would you like to proceed?",
                "Confirm GHDL Smoke Test",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question
            );

            if (confirmation != DialogResult.Yes)
            {
                statusLabel.Text = "GHDL smoke test cancelled.";
                activeSmokeTestButton = null;
                Program.Logger.Info("SmokeTest", "GHDL smoke test cancelled by user.", opId);
                return;
            }

            try
            {
                SmokeTestSettings settings = tool.SmokeTest!;

                statusLabel.Text = "Running GHDL smoke test...";
                Program.Logger.Info("SmokeTest", $"Running GHDL smoke test using {executablePath}.", opId);

                var result = await Task.Run(
                    () => smokeTestService.ExecuteGhdlPipeline(settings, executablePath)
                );

                MessageBox.Show(
                    this,
                    result.Details,
                    result.Success ? "Smoke Test Passed" : "Smoke Test Failed",
                    MessageBoxButtons.OK,
                    result.Success
                        ? MessageBoxIcon.Information
                        : MessageBoxIcon.Error
                );

                ReportSmokeTestResult(result.Success, tool.Name, opId);

                statusLabel.Text = result.Success
                    ? "GHDL smoke test passed. GHDL is Ready."
                    : "GHDL smoke test failed. Remediation is available.";
            }
            catch (Exception ex)
            {
                Program.Logger.Error("SmokeTest", "GHDL smoke test threw an exception.", ex, opId);

                MessageBox.Show(
                    this,
                    "An error occurred while running the GHDL smoke test:\n\n" +
                    ex.Message,
                    "Smoke Test Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );

                ReportSmokeTestResult(false, tool.Name, opId);
                statusLabel.Text = "GHDL smoke test failed. Remediation is available.";
            }
        }

        // ==================================================
        // SURFER SMOKE TEST
        // ==================================================

        private async void RunSurferSmokeTest(
            EdaTool tool,
            string executablePath)
        {
            string opId = Program.Logger.BeginOperation("smoke-surfer");
            SmokeTestSettings settings = tool.SmokeTest!;

            if (string.IsNullOrWhiteSpace(settings.TestFile))
            {
                activeSmokeTestButton = null;
                Program.Logger.Error("SmokeTest", "Surfer smoke-test filename missing.", operationId: opId);

                MessageBox.Show(
                    this,
                    "The Surfer smoke test does not have a test filename configured.",
                    "Smoke Test Configuration Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );
                return;
            }

            if (!string.Equals(
                settings.WaveformFormat,
                "vcd",
                StringComparison.OrdinalIgnoreCase))
            {
                activeSmokeTestButton = null;
                Program.Logger.Error("SmokeTest", $"Unsupported Surfer waveform format '{settings.WaveformFormat}'.", operationId: opId);

                MessageBox.Show(
                    this,
                    "This Surfer smoke-test implementation currently supports VCD files only.",
                    "Smoke Test Configuration Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );
                return;
            }

            List<string> expectedSignals =
                (settings.ExpectedSignals ?? new List<string>())
                .Where(signal => !string.IsNullOrWhiteSpace(signal))
                .Select(signal => signal.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (expectedSignals.Count == 0)
            {
                activeSmokeTestButton = null;
                Program.Logger.Error("SmokeTest", "Surfer smoke test has no expected signals configured.", operationId: opId);

                MessageBox.Show(
                    this,
                    "Add at least one expected signal to the Surfer smoke-test configuration.",
                    "Smoke Test Configuration Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );
                return;
            }

            foreach (string signal in expectedSignals)
            {
                if (!Regex.IsMatch(
                    signal,
                    @"^[A-Za-z_][A-Za-z0-9_$]*$"))
                {
                    activeSmokeTestButton = null;
                    Program.Logger.Error("SmokeTest", $"Invalid Surfer signal name '{signal}'.", operationId: opId);

                    MessageBox.Show(
                        this,
                        "The expected signal name '" + signal +
                        "' is not a valid simple VCD signal name.",
                        "Smoke Test Configuration Error",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error
                    );
                    return;
                }
            }

            DialogResult confirmation = MessageBox.Show(
                this,
                "PURPOSE OF THE SMOKE TEST\n\n" +
                "This test checks whether Surfer can open a VCD file and display its waveform signals.\n\n" +
                "TEST PROCEDURE\n" +
                "1. Generate a sample VCD file containing test signals.\n" +
                "2. Launch Surfer with the generated VCD file.\n" +
                "3. Confirm that the waveform signals are visible.\n\n" +
                "EXPECTED RESULT\n" +
                "The generated signals should appear in Surfer's waveform display.\n\n" +
                "The generated test file will be retained inside the EDAEnvironmentManager SmokeTests\\Surfer folder.\n\n" +
                "Would you like to proceed?",
                "Confirm Surfer Smoke Test",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question
            );

            if (confirmation != DialogResult.Yes)
            {
                statusLabel.Text = "Surfer smoke test cancelled.";
                activeSmokeTestButton = null;
                Program.Logger.Info("SmokeTest", "Surfer smoke test cancelled by user.", opId);
                return;
            }

            try
            {
                statusLabel.Text = "Preparing Surfer smoke test...";

              string testDirectory = Path.Combine(
                    Path.GetTempPath(),
                    "EDAEnvironmentManager",
                    "SmokeTests",
                    "Surfer",
                    DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")
                );

                Directory.CreateDirectory(testDirectory);

                string safeFileName =
                    Path.GetFileName(settings.TestFile);

                if (!string.Equals(
                    Path.GetExtension(safeFileName),
                    ".vcd",
                    StringComparison.OrdinalIgnoreCase))
                {
                    safeFileName += ".vcd";
                }

                string testFilePath =
                    Path.Combine(testDirectory, safeFileName);

                string commandFilePath =
                    Path.Combine(testDirectory, "smoke_test.sucl");

                string vcdContent =
                    smokeTestService.CreateSurferTestVcd(expectedSignals);

                File.WriteAllText(
                    testFilePath,
                    vcdContent,
                    new UTF8Encoding(false)
                );

                File.WriteAllText(
                    commandFilePath,
                    "scope_add smoke_test" + Environment.NewLine,
                    new UTF8Encoding(false)
                );

                ProcessStartInfo startInfo = new ProcessStartInfo
                {
                    FileName = executablePath,
                    WorkingDirectory = testDirectory,
                    UseShellExecute = true,
                    Arguments =
                        "--command-file \"" + commandFilePath +
                        "\" \"" + testFilePath + "\""
                };

                Program.Logger.Info("SmokeTest", $"Launching Surfer with VCD {testFilePath}.", opId);

                Process? surferProcess = Process.Start(startInfo);

                if (surferProcess == null)
                {
                    throw new InvalidOperationException(
                        "Windows could not start Surfer."
                    );
                }

                statusLabel.Text =
                    "Surfer opened. Waiting for waveform inspection...";

                await Task.Delay(1800);

                DialogResult inspected = MessageBox.Show(
                    this,
                    "Surfer has been launched with the generated VCD file and the waveform command file.\n\n" +
                    "Please inspect the Surfer window and confirm that the waveform is displayed and that the test signals are visible.\n\n" +
                    string.Join("\n", expectedSignals.Select(signal => "• " + signal)) +
                    "\n\nCan you see the waveform and its signals?",
                    "Verify Surfer Waveform",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question
                );

                bool passed = inspected == DialogResult.Yes;

                if (passed)
                {
                    MessageBox.Show(
                        this,
                        "Surfer smoke test passed.\n\n" +
                        "Surfer was launched with the generated VCD file, and you confirmed " +
                        "that the waveform and expected signals were visible.\n\n" +
                        "VCD file retained at:\n" + testFilePath +
                        "\n\nCommand file retained at:\n" + commandFilePath,
                        "Smoke Test Passed",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information
                    );
                }
                else
                {
                    MessageBox.Show(
                        this,
                        "The Surfer smoke test was not confirmed.\n\n" +
                        "Check that Surfer opened the VCD file and that the expected signals are visible.\n\n" +
                        "Test file:\n" + testFilePath,
                        "Smoke Test Not Passed",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning
                    );
                }

                ReportSmokeTestResult(passed, tool.Name, opId);

                statusLabel.Text = passed
                    ? "Surfer smoke test passed. Surfer is Ready."
                    : "Surfer smoke test failed. Remediation is available.";
            }
            catch (Exception ex)
            {
                Program.Logger.Error("SmokeTest", "Surfer smoke test threw an exception.", ex, opId);

                MessageBox.Show(
                    this,
                    "An error occurred while running the Surfer smoke test:\n\n" +
                    ex.Message,
                    "Smoke Test Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );

                ReportSmokeTestResult(false, tool.Name, opId);
                statusLabel.Text = "Surfer smoke test failed. Remediation is available.";
            }
        }

        // ==================================================
        // REMEDIATION & EXTENSION INSTALLER
        // ==================================================

        private async void RunExtensionRemediation(EdaExtension extension)
        {
            if (remediationInProgress)
                return;

            string opId = Program.Logger.BeginOperation("ext");
            string installLabel = ResolveExtensionInstallLabel(extension);
            string? targetExtensionId = ResolveExtensionId(extension);

            if (string.IsNullOrWhiteSpace(targetExtensionId))
            {
                Program.Logger.Warn("Installation", $"No extension ID configured for '{installLabel}'; falling back to manual remediation.", opId);
                RunRemediation(installLabel);
                return;
            }

            EdaTool? editor = manifest?.Tools.FirstOrDefault(
                t => string.Equals(
                    t.Name,
                    extension.Editor,
                    StringComparison.OrdinalIgnoreCase)
            );

            if (editor == null)
            {
                activeRemediationButton = null;
                Program.Logger.Error("Installation", $"Editor '{extension.Editor}' not found in the manifest for '{targetExtensionId}'.", operationId: opId);

                MessageBox.Show(
                    this,
                    "The configured editor '" + extension.Editor +
                    "' could not be found in the manifest.",
                    "Dependency Configuration Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );

                return;
            }

            ToolApprovalResult editorApproval =
                auditService.EvaluateToolApproval(editor);

            if (!editorApproval.Approved || string.IsNullOrWhiteSpace(editorApproval.InstalledPath))
            {
                activeRemediationButton = null;
                string reason = string.IsNullOrWhiteSpace(editorApproval.Reason)
                    ? "VS Code must be installed and approved before installing extensions."
                    : editorApproval.Reason;
                Program.Logger.Warn("Installation", $"Blocked extension '{targetExtensionId}' install because editor '{editor.Name}' is not approved.", opId);

                MessageBox.Show(
                    this,
                    "Please remediate " + editor.Name +
                    " before remediating this extension.\n\n" +
                    editor.Name + " is currently not approved:\n" +
                    reason +
                    "\n\nPlease remediate " + editor.Name +
                    " first and rerun the audit.",
                    "Dependency Not Approved",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning
                );

                return;
            }

            string editorDir = Directory.Exists(editorApproval.InstalledPath)
                ? editorApproval.InstalledPath
                : (Path.GetDirectoryName(editorApproval.InstalledPath) ?? editorApproval.InstalledPath);
            string expectedCliPath = Path.Combine(editorDir, "bin", "code.cmd");

            DialogResult confirm = MessageBox.Show(
                this,
                installLabel + " (" + targetExtensionId + ") is not currently detected as an approved extension " +
                "for " + editor.Name + ".\n\n" +
                "Proceeding will invoke the " + editor.Name + " CLI (" + expectedCliPath +
                ") to install " + targetExtensionId + ", refresh the extension audit state, and allow you to run " +
                "a smoke test to verify readiness.\n\n" +
                "Would you like to install " + installLabel + " now?",
                installLabel + " Extension Installation",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question
            );

            if (confirm != DialogResult.Yes)
            {
                activeRemediationButton = null;
                statusLabel.Text = installLabel + " installation cancelled.";
                Program.Logger.Info("Installation", $"Extension '{targetExtensionId}' installation cancelled by user.", opId);
                return;
            }

            try
            {
                SetRemediationBusy(true);
                statusLabel.Text = "Installing " + installLabel + " extension...";
                Program.Logger.Info("Installation", $"Installing extension '{targetExtensionId}' via {editor.Name} CLI.", opId);

                RemediationService.ExtensionInstallResult installResult =
                    await remediationService.InstallExtensionWithApprovalAsync(targetExtensionId, editor);

                if (!installResult.Success)
                {
                    activeRemediationButton = null;
                    statusLabel.Text = installLabel + " installation failed.";
                    Program.Logger.Error("Installation", $"Extension CLI failed to install '{targetExtensionId}': {installResult.Message}", operationId: opId);

                    historyRepository.Append(new OperationHistoryRecord
                    {
                        OperationId = opId,
                        ToolName = installLabel,
                        Action = "Extension Install",
                        Timestamp = DateTime.Now,
                        PreviousVersion = "Not installed",
                        InstalledVersion = "Not available",
                        Location = editorApproval.InstalledPath,
                        Status = "Failed",
                        IsReversible = false,
                        PackageId = targetExtensionId,
                        Details = installResult.Message
                    });

                    MessageBox.Show(
                        this,
                        "Could not install " + targetExtensionId + " via " + editor.Name + " CLI.\n\n" +
                        installResult.Message,
                        "Extension Installation Failed",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error
                    );

                    return;
                }

                RemediationService.RefreshProcessPath();
                var updated = auditService.EvaluateExtensionApproval(extension);

                for (int attempt = 0; attempt < 3 && !updated.Approved; attempt++)
                {
                    await Task.Delay(350);
                    updated = auditService.EvaluateExtensionApproval(extension);
                }

                string resolvedDisplayName = !string.IsNullOrWhiteSpace(updated.DisplayName)
                    ? updated.DisplayName.Trim()
                    : auditService.GetExtensionDisplayName(targetExtensionId);

                var normalizedResult = (
                    updated.Approved,
                    updated.InstalledPath,
                    updated.Version,
                    resolvedDisplayName
                );

                historyRepository.Append(new OperationHistoryRecord
                {
                    OperationId = opId,
                    ToolName = resolvedDisplayName,
                    Action = "Extension Install",
                    Timestamp = DateTime.Now,
                    PreviousVersion = "Not installed",
                    InstalledVersion = updated.Approved ? updated.Version : "Not available",
                    Location = updated.InstalledPath ?? editorApproval.InstalledPath,
                    Status = updated.Approved ? "Successful" : "Failed",
                    IsReversible = updated.Approved,
                    PackageId = targetExtensionId,
                    Details = updated.InstalledPath ?? installResult.Message
                });

                ReportExtensionRemediationResult(extension, normalizedResult, opId);

                MessageBox.Show(
                    this,
                    updated.Approved
                        ? resolvedDisplayName + " (" + targetExtensionId + ") is installed and Approved.\n\nSelect Smoke Test on the card to mark it Ready."
                        : installLabel + " command completed, but the extension was not detected in extensions.json yet.",
                    updated.Approved ? "Extension Installed" : "Verification Incomplete",
                    MessageBoxButtons.OK,
                    updated.Approved ? MessageBoxIcon.Information : MessageBoxIcon.Warning
                );
            }
            catch (Exception ex)
            {
                activeRemediationButton = null;
                statusLabel.Text = installLabel + " installation error.";
                Program.Logger.Error("Installation", $"Extension install threw an exception for '{targetExtensionId}'.", ex, opId);

                historyRepository.Append(new OperationHistoryRecord
                {
                    OperationId = opId,
                    ToolName = installLabel,
                    Action = "Extension Install",
                    Timestamp = DateTime.Now,
                    PreviousVersion = "Not installed",
                    InstalledVersion = "Not available",
                    Location = editorApproval.InstalledPath,
                    Status = "Failed",
                    IsReversible = false,
                    PackageId = targetExtensionId,
                    Details = ex.Message
                });

                MessageBox.Show(
                    this,
                    "An error occurred while installing " + installLabel + ":\n\n" + ex.Message,
                    "Extension Installation Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );
            }
            finally
            {
                SetRemediationBusy(false);
            }
        }

        private void RunRemediation(string componentName)
        {
            activeRemediationButton = null;
            Program.Logger.Warn("Installation", $"Unimplemented remediation selected for '{componentName}'.");

            MessageBox.Show(
                this,
                "Remediation selected for " + componentName +
                ".\n\nRemediation functionality has not been implemented yet.",
                "Remediation",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information
            );
        }

        private void RunRemediation(EdaTool tool)
        {
            if (remediationInProgress)
                return;

            if (tool.Remediation == null)
            {
                activeRemediationButton = null;
                Program.Logger.Warn("Installation", $"No remediation settings configured for '{tool.Name}'.");

                MessageBox.Show(
                    this,
                    "No remediation instructions are configured for " +
                    tool.Name + ".",
                    "Remediation",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information
                );

                return;
            }

            string method = tool.Remediation.Method ?? "manual";

            if (string.Equals(
                method,
                "winget",
                StringComparison.OrdinalIgnoreCase))
            {
                RunWingetRemediation(tool);
            }
            else
            {
                RunManualRemediation(tool);
            }
        }

        // ==================================================
        // WINGET REMEDIATION
        // ==================================================

        private async void RunWingetRemediation(EdaTool tool)
        {
            if (remediationInProgress)
                return;

            string opId = Program.Logger.BeginOperation("winget");
            RemediationSettings settings = tool.Remediation!;
            if (string.IsNullOrWhiteSpace(settings.PackageId) ||
                string.IsNullOrWhiteSpace(settings.Version))
            {
                activeRemediationButton = null;
                Program.Logger.Error("Installation", $"WinGet remediation misconfigured for '{tool.Name}' (missing PackageId or Version).", operationId: opId);
                MessageBox.Show(this,
                    string.IsNullOrWhiteSpace(settings.PackageId)
                        ? "The WinGet package ID is missing from the manifest."
                        : "The WinGet installation version is missing from the manifest.",
                    "Remediation Configuration Error",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            bool smokeTestFailed = activeRemediationButton?.Tag is ResultCardState cardState &&
                                   cardState.SmokeTestFailed;

            ToolApprovalResult currentApproval =
                await Task.Run(() => auditService.EvaluateToolApproval(tool));
            bool isInstalled = !string.Equals(
                currentApproval.InstallationStatus,
                "Not Installed",
                StringComparison.OrdinalIgnoreCase);
            bool aboveMaxVersion = isInstalled && IsToolAboveMaximumVersion(tool, currentApproval);
            bool preferReinstall = isInstalled && (aboveMaxVersion || smokeTestFailed);
            bool preferUpgradeFirst = !preferReinstall && IsToolBelowMinimumVersion(tool, currentApproval);

            string actionVerb = preferReinstall ? "reinstall" : (preferUpgradeFirst ? "upgrade" : "install");
            string historyAction = preferReinstall ? "Reinstall" : (preferUpgradeFirst ? "Upgrade" : "Installation");

            string previousVersion = isInstalled ? currentApproval.Version : "Not installed";
            string? previousLocation = isInstalled ? currentApproval.InstalledPath : null;

            // 1. Original confirmation pop-up first
            string originalMessage = RemediationService.BuildWingetConfirmationMessage(
                actionVerb,
                settings.PackageId,
                settings.Version,
                tool.Name,
                previousLocation) + "\n\nWould you like to proceed?";

            DialogResult confirmation = MessageBox.Show(
                this,
                originalMessage,
                "Confirm " + tool.Name + " Installation",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question);

            if (confirmation != DialogResult.Yes)
            {
                statusLabel.Text = tool.Name + " remediation cancelled.";
                activeRemediationButton = null;
                Program.Logger.Info("Installation", $"WinGet remediation cancelled for '{tool.Name}' ({settings.PackageId}).", opId);
                return;
            }

            // 2. Second pop-up for uninstall + reinstall (above max or failed smoke test) or upgrade (below min)
            if (preferReinstall || preferUpgradeFirst)
            {
                string secondTitle = preferReinstall
                    ? "Confirm Uninstall and Reinstall"
                    : "Confirm Upgrade";

                string locationText = string.IsNullOrWhiteSpace(previousLocation)
                    ? "Default location"
                    : previousLocation;

                string reasonPrefix = aboveMaxVersion
                    ? "Current installed version (" + currentApproval.Version + ") exceeds the maximum approved version (" +
                      tool.MaximumApprovedVersion + ")."
                    : "The previous smoke test failed for " + tool.Name + " (installed version: " + currentApproval.Version + ").";

                string secondMessage = preferReinstall
                    ? reasonPrefix + "\n\n" +
                      "WinGet will uninstall the existing installation first, then reinstall version " + settings.Version +
                      " into " + locationText + ".\n\n" +
                      "Would you like to proceed with uninstall and reinstall?"
                    : "Current installed version (" + currentApproval.Version + ") is below the minimum approved version (" +
                      tool.MinimumApprovedVersion + ").\n\n" +
                      "WinGet will attempt an upgrade to version " + settings.Version +
                      " (with install fallback to " + locationText + " if untracked).\n\n" +
                      "Would you like to proceed with the upgrade?";

                DialogResult secondConfirmation = MessageBox.Show(
                    this,
                    secondMessage,
                    secondTitle,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question);

                if (secondConfirmation != DialogResult.Yes)
                {
                    statusLabel.Text = tool.Name + " remediation cancelled.";
                    activeRemediationButton = null;
                    Program.Logger.Info("Installation", $"WinGet {actionVerb} cancelled at second prompt for '{tool.Name}' ({settings.PackageId}).", opId);
                    return;
                }
            }

            WingetProgressForm? progressWindow = null;

            try
            {
                SetRemediationBusy(true);

                statusLabel.Text = preferReinstall
                    ? $"Uninstalling and reinstalling {tool.Name} through WinGet..."
                    : (preferUpgradeFirst
                        ? $"Attempting to upgrade {tool.Name} through WinGet..."
                        : $"Attempting to install {tool.Name} through WinGet...");

                Program.Logger.Info(
                    "Installation",
                    $"Starting WinGet {actionVerb} flow for '{tool.Name}' ({settings.PackageId} v{settings.Version}, current={currentApproval.Version}, smokeTestFailed={smokeTestFailed}, location={previousLocation ?? "default"}).",
                    opId);

                progressWindow = new WingetProgressForm(tool.Name);
                progressWindow.Show(this);
                progressWindow.SetStatus("Starting WinGet installation...");
                progressWindow.AppendOutput("Starting WinGet installation.");
                progressWindow.AppendOutput("Package ID: " + settings.PackageId);
                progressWindow.AppendOutput("Target version: " + settings.Version);
                progressWindow.AppendOutput("Target location: " + (previousLocation ?? "WinGet default"));
                if (preferReinstall)
                {
                    progressWindow.AppendOutput("Action: Uninstall existing package, then reinstall target version.");
                }
                else if (preferUpgradeFirst)
                {
                    progressWindow.AppendOutput("Action: Upgrade to target version (with install fallback if untracked).");
                }
                progressWindow.AppendOutput("");

                progressWindow.SetStatus($"WinGet is processing {tool.Name}. Waiting for installer output...");

                var result = preferReinstall
                    ? await remediationService.ReinstallWingetPackageAsync(
                        settings.PackageId,
                        settings.Version,
                        line => progressWindow?.AppendOutput(line),
                        previousLocation)
                    : (preferUpgradeFirst
                        ? await remediationService.UpgradeOrInstallWingetPackageAsync(
                            settings.PackageId,
                            settings.Version,
                            line => progressWindow?.AppendOutput(line),
                            previousLocation)
                        : await remediationService.InstallWingetPackageAsync(
                            settings.PackageId,
                            settings.Version,
                            line => progressWindow?.AppendOutput(line),
                            previousLocation));

                if (result.ExitCode == 0)
                {
                    progressWindow.SetStatus("WinGet completed successfully.");
                    progressWindow.AppendOutput("");
                    progressWindow.AppendOutput("WinGet reported that the remediation command completed successfully.");
                    Program.Logger.Info("Installation", $"WinGet exited with code 0 for '{tool.Name}' ({settings.PackageId}).", opId);
                    RemediationService.RefreshProcessPath();

                    ToolApprovalResult updatedApproval =
                        await Task.Run(() => auditService.EvaluateToolApproval(tool));
                    ReportRemediationResult(tool, updatedApproval, opId);

                    historyRepository.Append(new OperationHistoryRecord
                    {
                        OperationId = opId,
                        ToolName = tool.Name,
                        Action = historyAction,
                        Timestamp = DateTime.Now,
                        PreviousVersion = previousVersion,
                        InstalledVersion = updatedApproval.Version,
                        Location = updatedApproval.InstalledPath ?? previousLocation,
                        Status = updatedApproval.Approved ? "Successful" : "Failed",
                        IsReversible = updatedApproval.Approved,
                        PackageId = settings.PackageId,
                        Details = result.Output
                    });

                    MessageBox.Show(this,
                        updatedApproval.Approved
                            ? "WinGet remediated " + tool.Name + " successfully and it is now Approved.\n\n" +
                              "Package ID: " + settings.PackageId + "\n" +
                              "Detected version: " + updatedApproval.Version + "\n\nRun the Smoke Test to mark it Ready."
                            : "WinGet reported that the command finished, but " + tool.Name +
                              " is still not approved:\n\n" + updatedApproval.Reason,
                        updatedApproval.Approved ? "Remediation Completed" : "Verification Incomplete",
                        MessageBoxButtons.OK,
                        updatedApproval.Approved ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                }
                else
                {
                    progressWindow.SetStatus("Remediation failed. Exit code: " + result.ExitCode);
                    statusLabel.Text = "WinGet remediation failed. Exit code: " + result.ExitCode;
                    activeRemediationButton = null;
                    Program.Logger.Error("Installation", $"WinGet failed for '{tool.Name}' ({settings.PackageId}) with exit code {result.ExitCode}.", operationId: opId);

                    historyRepository.Append(new OperationHistoryRecord
                    {
                        OperationId = opId,
                        ToolName = tool.Name,
                        Action = historyAction,
                        Timestamp = DateTime.Now,
                        PreviousVersion = previousVersion,
                        InstalledVersion = "Not available",
                        Location = previousLocation,
                        Status = "Failed",
                        IsReversible = false,
                        PackageId = settings.PackageId,
                        Details = $"Exit code {result.ExitCode}\n{result.Output}"
                    });

                    MessageBox.Show(this,
                        "WinGet did not report a successful remediation.\n\n" +
                        "Exit code: " + result.ExitCode + "\n\nInstaller output:\n" +
                        (string.IsNullOrWhiteSpace(result.Output) ? "No output was returned." : result.Output),
                        "WinGet Remediation Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            catch (Exception ex)
            {
                statusLabel.Text = tool.Name + " remediation failed.";
                activeRemediationButton = null;
                Program.Logger.Error("Installation", $"WinGet remediation threw an exception for '{tool.Name}'.", ex, opId);

                historyRepository.Append(new OperationHistoryRecord
                {
                    OperationId = opId,
                    ToolName = tool.Name,
                    Action = historyAction,
                    Timestamp = DateTime.Now,
                    PreviousVersion = previousVersion,
                    InstalledVersion = "Not available",
                    Location = previousLocation,
                    Status = "Failed",
                    IsReversible = false,
                    PackageId = settings.PackageId,
                    Details = ex.Message
                });

                MessageBox.Show(this,
                    "An error occurred while attempting to remediate " + tool.Name +
                    " through WinGet.\n\n" + ex.Message +
                    "\n\nMake sure WinGet is available on this computer.",
                    "WinGet Remediation Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (progressWindow != null)
                {
                    if (!progressWindow.IsDisposed)
                        progressWindow.Close();
                    progressWindow.Dispose();
                }
                SetRemediationBusy(false);
            }
        }

        private static bool IsToolBelowMinimumVersion(EdaTool tool, ToolApprovalResult currentApproval)
        {
            if (string.IsNullOrWhiteSpace(tool.MinimumApprovedVersion))
                return false;

            if (Version.TryParse(NormalizeVersion(currentApproval.Version), out Version? currentVer) &&
                Version.TryParse(NormalizeVersion(tool.MinimumApprovedVersion), out Version? minVer))
            {
                return currentVer < minVer;
            }

            return currentApproval.Reason.Contains("below", StringComparison.OrdinalIgnoreCase)
                || currentApproval.Reason.Contains("older", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsToolAboveMaximumVersion(EdaTool tool, ToolApprovalResult currentApproval)
        {
            if (string.IsNullOrWhiteSpace(tool.MaximumApprovedVersion))
                return false;

            if (Version.TryParse(NormalizeVersion(currentApproval.Version), out Version? currentVer) &&
                Version.TryParse(NormalizeVersion(tool.MaximumApprovedVersion), out Version? maxVer))
            {
                return currentVer > maxVer;
            }

            return currentApproval.Reason.Contains("above", StringComparison.OrdinalIgnoreCase)
                || currentApproval.Reason.Contains("newer", StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeVersion(string? version)
        {
            if (string.IsNullOrWhiteSpace(version))
                return "";

            string trimmed = version.Trim();
            int dashIndex = trimmed.IndexOf('-');
            return dashIndex >= 0 ? trimmed[..dashIndex] : trimmed;
        }

        // ==================================================
        // REMEDIATION CONTROL LOCKING
        // ==================================================

        private void SetRemediationBusy(bool busy)
        {
            remediationInProgress = busy;

            runAuditButton.Enabled = !busy;
            operationHistoryButton.Enabled = !busy;

            foreach (Control control in resultsPanel.Controls)
            {
                if (control is Panel card)
                {
                    foreach (Control child in card.Controls)
                    {
                        if (child is Button button)
                            button.Enabled = !busy;
                    }
                }
            }
        }

        // ==================================================
        // MANUAL REMEDIATION
        // ==================================================

        private void RunManualRemediation(EdaTool tool)
        {
            activeRemediationButton = null;
            string opId = Program.Logger.BeginOperation("manual");

            string instructionsText =
                RemediationService.BuildManualInstructions(tool);

            string? downloadUrl = tool.Remediation?.DownloadUrl;

            Program.Logger.Info("Installation", $"Opened manual remediation guide for '{tool.Name}'.", opId);

            DialogResult dialogResult = MessageBox.Show(
                this,
                instructionsText,
                $"Remediation Guide: {tool.Name}",

                !string.IsNullOrWhiteSpace(downloadUrl)
                    ? MessageBoxButtons.YesNo
                    : MessageBoxButtons.OK,

                MessageBoxIcon.Information
            );

            if (dialogResult == DialogResult.Yes &&
                !string.IsNullOrWhiteSpace(downloadUrl))
            {
                try
                {
                    Program.Logger.Info("Installation", $"Opening download URL for '{tool.Name}': {downloadUrl}", opId);
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = downloadUrl!,
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    Program.Logger.Error("Installation", $"Failed to open download URL for '{tool.Name}'.", ex, opId);
                    MessageBox.Show(
                        this,
                        "Could not open the browser: " + ex.Message,
                        "Error",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error
                    );
                }
            }

            statusLabel.Text = tool.Name + " manual remediation guide opened.";
        }
    }

    // ==================================================
    // RESULT CARD STATE
    // ==================================================

    internal sealed class ResultCardState
    {
        public string ToolName { get; set; } = "";
        public Button? ActionButton { get; set; }
        public Label InstallationLabel { get; set; } = null!;
        public Label ApprovalLabel { get; set; } = null!;
        public Label VersionLabel { get; set; } = null!;
        public Label ReasonLabel { get; set; } = null!;
        public Label PathLabel { get; set; } = null!;
        public EdaExtension? Extension { get; set; }
        public string? ResolvedPath { get; set; }
        public bool IsApproved { get; set; }
        public bool IsReady { get; set; }
        public bool SmokeTestFailed { get; set; }
    }

    // ==================================================
    // TOOL APPROVAL RESULT
    // ==================================================

    public class ToolApprovalResult
    {
        public string? InstalledPath { get; set; }

        public string Version { get; set; } = "Not Available";

        public bool Approved { get; set; }

        public string InstallationStatus { get; set; } = "Not Installed";

        public string Reason { get; set; } = "";
    }

    // ==================================================
    // WINGET PROGRESS WINDOW
    // ==================================================

    public class WingetProgressForm : Form
    {
        private readonly Label statusLabel;
        private readonly ProgressBar progressBar;
        private readonly TextBox outputTextBox;

        private readonly StringBuilder outputLog = new StringBuilder();

        public WingetProgressForm(string toolName)
        {
            Text = "Installing " + toolName;
            Size = new Size(720, 470);
            MinimumSize = new Size(600, 380);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.FromArgb(245, 247, 250);

            ControlBox = false;

            Label headingLabel = new Label
            {
                Text = "Installing " + toolName,
                Font = new Font("Segoe UI", 17, FontStyle.Bold),
                ForeColor = Color.FromArgb(35, 45, 60),
                Location = new Point(25, 20),
                AutoSize = true
            };

            statusLabel = new Label
            {
                Text = "Preparing installation...",
                Font = new Font("Segoe UI", 9.5f),
                ForeColor = Color.DimGray,
                Location = new Point(28, 65),
                Size = new Size(640, 35),
                AutoEllipsis = true
            };

            progressBar = new ProgressBar
            {
                Location = new Point(28, 105),
                Size = new Size(640, 20),
                Style = ProgressBarStyle.Marquee,
                MarqueeAnimationSpeed = 30
            };

            Label outputHeading = new Label
            {
                Text = "Installer Output",
                Font = new Font("Segoe UI", 10, FontStyle.Bold),
                ForeColor = Color.FromArgb(35, 45, 60),
                Location = new Point(28, 145),
                AutoSize = true
            };

            outputTextBox = new TextBox
            {
                Location = new Point(28, 175),
                Size = new Size(640, 220),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                BackColor = Color.White,
                Font = new Font("Consolas", 9),
                Anchor = AnchorStyles.Top |
                         AnchorStyles.Bottom |
                         AnchorStyles.Left |
                         AnchorStyles.Right
            };

            Controls.Add(headingLabel);
            Controls.Add(statusLabel);
            Controls.Add(progressBar);
            Controls.Add(outputHeading);
            Controls.Add(outputTextBox);
        }

        public void SetStatus(string message)
        {
            if (IsDisposed || Disposing)
                return;

            if (InvokeRequired)
            {
                try
                {
                    BeginInvoke(new Action(() => SetStatus(message)));
                }
                catch (InvalidOperationException)
                {
                }

                return;
            }

            statusLabel.Text = message;
        }

        public void AppendOutput(string line)
        {
            if (IsDisposed || Disposing)
                return;

            if (InvokeRequired)
            {
                try
                {
                    BeginInvoke(new Action(() => AppendOutput(line)));
                }
                catch (InvalidOperationException)
                {
                }

                return;
            }

            outputLog.AppendLine(line);

            outputTextBox.AppendText(line + Environment.NewLine);

            const int maximumCharacters = 30000;

            if (outputTextBox.TextLength > maximumCharacters)
            {
                outputTextBox.Text =
                    outputTextBox.Text.Substring(
                        outputTextBox.TextLength - maximumCharacters
                    );

                outputTextBox.SelectionStart = outputTextBox.TextLength;
                outputTextBox.ScrollToCaret();
            }

            if (outputLog.Length > maximumCharacters)
            {
                outputLog.Remove(
                    0,
                    outputLog.Length - maximumCharacters
                );
            }

            outputTextBox.SelectionStart = outputTextBox.TextLength;
            outputTextBox.ScrollToCaret();
        }

        public string GetOutput()
        {
            if (IsDisposed)
                return outputLog.ToString();

            if (InvokeRequired)
            {
                try
                {
                    return (string)Invoke(
                        new Func<string>(() => outputLog.ToString())
                    );
                }
                catch (InvalidOperationException)
                {
                    return outputLog.ToString();
                }
            }

            return outputLog.ToString();
        }
    }

    // ==================================================
    // MANIFEST CLASSES
    // ==================================================

    public class EdaManifest
    {
        public string ManifestVersion { get; set; } = "";
        public List<EdaTool> Tools { get; set; } = new();
        public List<EdaExtension> Extensions { get; set; } = new();
    }

    public class EdaTool
    {
        public string Name { get; set; } = "";
        public string Type { get; set; } = "";
        public string Executable { get; set; } = "";
        public string WhereCommand { get; set; } = "";
        public string MinimumApprovedVersion { get; set; } = "";
        public string MaximumApprovedVersion { get; set; } = "";
        public string VersionArguments { get; set; } = "";
        public string FolderPattern { get; set; } = "";
        public string RelativeExecutablePath { get; set; } = "";

        public List<string> SearchRoots { get; set; } = new();
        public List<string> CommonPaths { get; set; } = new();
        public List<string> ExpectedPaths { get; set; } = new();

        public ComponentActions Actions { get; set; } = new();
        public SmokeTestSettings? SmokeTest { get; set; }
        public RemediationSettings? Remediation { get; set; }
    }

    public class EdaExtension
    {
        public string Name { get; set; } = "";
        public string InstallationName { get; set; } = "";
        public string Type { get; set; } = "";
        public string Editor { get; set; } = "";

        public List<string> ApprovedExtensions { get; set; } = new();

        public string ExtensionId { get; set; } = "";
        public bool CheckEnabled { get; set; }

        public ComponentActions Actions { get; set; } = new();
        public SmokeTestSettings? SmokeTest { get; set; }
    }

    public class SmokeTestSettings
    {
        public bool Enabled { get; set; }
        public string Method { get; set; } = "";
        public string TestFile { get; set; } = "";
        public string Entity { get; set; } = "";
        public string Standard { get; set; } = "";
        public string Source { get; set; } = "";
        public string ExpectedOutput { get; set; } = "";
        public string WaveformFormat { get; set; } = "";

        public bool RequireUserConfirmation { get; set; }
        public List<string> ExpectedSignals { get; set; } = new();

        public string ExpectedLanguage { get; set; } = "";
        public List<string> ExpectedExtensions { get; set; } = new();
        public bool RequireGrammar { get; set; }
    }

    public class RemediationSettings
    {
        public string Method { get; set; } = "manual";
        public string PackageId { get; set; } = "";
        public string Version { get; set; } = "";
        public string DownloadUrl { get; set; } = "";
        public List<string> Instructions { get; set; } = new();
    }

    public class ComponentActions
    {
        public bool ShowSmokeTest { get; set; }
        public bool ShowRemediation { get; set; }
    }
}
