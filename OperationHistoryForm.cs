using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace EDAEnvironmentManager
{
    public sealed class OperationHistoryRecord
    {
        public string OperationId { get; init; } = "";
        public string ToolName { get; init; } = "";
        public string Action { get; init; } = ""; // e.g. Upgrade, Installation, Uninstall, Extension Install
        public DateTime Timestamp { get; init; } = DateTime.Now;
        public string PreviousVersion { get; init; } = "Not installed";
        public string InstalledVersion { get; init; } = "Not available";
        public string? Location { get; init; }
        public string Status { get; init; } = "Successful"; // Successful, Failed, Rolled back
        public bool IsReversible { get; init; }
        public string? PackageId { get; init; }
        public string? Details { get; init; }
    }

    public class OperationHistoryForm : Form
    {
        private readonly List<OperationHistoryRecord> records;
        private readonly Func<OperationHistoryRecord, Task<bool>>? onRollbackRequested;

        private Label totalCountLabel = null!;
        private Label successfulCountLabel = null!;
        private Label reversibleCountLabel = null!;
        private FlowLayoutPanel cardsPanel = null!;

        public OperationHistoryForm(
            IEnumerable<OperationHistoryRecord>? historyRecords = null,
            Func<OperationHistoryRecord, Task<bool>>? onRollbackRequested = null)
        {
            records = historyRecords?.ToList() ?? new List<OperationHistoryRecord>();
            this.onRollbackRequested = onRollbackRequested;

            Text = "Operation History";
            Size = new Size(920, 660);
            MinimumSize = new Size(760, 500);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.FromArgb(245, 247, 250);

            BuildInterface();
            RenderHistory();
        }

        public void RefreshRecords(IEnumerable<OperationHistoryRecord> updatedRecords)
        {
            records.Clear();
            records.AddRange(updatedRecords);
            RenderHistory();
        }

        private void BuildInterface()
        {
            Label titleLabel = new Label
            {
                Text = "Operation History",
                Font = new Font("Segoe UI", 20, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 38, 50),
                Location = new Point(28, 20),
                AutoSize = true
            };

            Label exampleBadge = new Label
            {
                Text = records.Count == 0 ? "Empty" : "History",
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(75, 85, 100),
                BackColor = Color.FromArgb(232, 236, 242),
                Padding = new Padding(8, 4, 8, 4),
                AutoSize = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            exampleBadge.Location = new Point(ClientSize.Width - 95, 26);

            TableLayoutPanel statsGrid = new TableLayoutPanel
            {
                Location = new Point(28, 72),
                Size = new Size(ClientSize.Width - 56, 78),
                ColumnCount = 3,
                RowCount = 1,
                BackColor = Color.Transparent,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            statsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
            statsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
            statsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.34f));

            totalCountLabel = CreateStatValueLabel();
            successfulCountLabel = CreateStatValueLabel();
            reversibleCountLabel = CreateStatValueLabel();

            statsGrid.Controls.Add(CreateStatTile(totalCountLabel, "Total operations"), 0, 0);
            statsGrid.Controls.Add(CreateStatTile(successfulCountLabel, "Successful"), 1, 0);
            statsGrid.Controls.Add(CreateStatTile(reversibleCountLabel, "Can undo"), 2, 0);

            Label sectionLabel = new Label
            {
                Text = "Recent operations",
                Font = new Font("Segoe UI", 12, FontStyle.Bold),
                ForeColor = Color.FromArgb(35, 45, 60),
                Location = new Point(28, 164),
                AutoSize = true
            };

            cardsPanel = new FlowLayoutPanel
            {
                Location = new Point(28, 198),
                Size = new Size(ClientSize.Width - 56, ClientSize.Height - 270),
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                BackColor = Color.Transparent,
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };

            cardsPanel.SizeChanged += (_, _) => ResizeCards();

            Button closeButton = new Button
            {
                Text = "Close",
                Size = new Size(110, 36),
                Location = new Point(ClientSize.Width - 138, ClientSize.Height - 54),
                BackColor = Color.FromArgb(224, 228, 234),
                ForeColor = Color.FromArgb(35, 45, 60),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right
            };
            closeButton.FlatAppearance.BorderSize = 0;
            closeButton.Click += (_, _) => Close();

            Controls.Add(titleLabel);
            Controls.Add(exampleBadge);
            Controls.Add(statsGrid);
            Controls.Add(sectionLabel);
            Controls.Add(cardsPanel);
            Controls.Add(closeButton);
        }

        private static Label CreateStatValueLabel() => new Label
        {
            Text = "0",
            Font = new Font("Segoe UI", 22, FontStyle.Bold),
            ForeColor = Color.FromArgb(25, 32, 44),
            Location = new Point(0, 0),
            AutoSize = true
        };

        private static Panel CreateStatTile(Label valueLabel, string caption)
        {
            Panel tile = new Panel
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 12, 0),
                BackColor = Color.Transparent
            };

            Label captionLabel = new Label
            {
                Text = caption,
                Font = new Font("Segoe UI", 9.5f),
                ForeColor = Color.FromArgb(105, 115, 130),
                Location = new Point(0, 42),
                AutoSize = true
            };

            tile.Controls.Add(valueLabel);
            tile.Controls.Add(captionLabel);
            return tile;
        }

        private void RenderHistory()
        {
            int total = records.Count;
            int successful = records.Count(r =>
                string.Equals(r.Status, "Successful", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(r.Status, "Completed", StringComparison.OrdinalIgnoreCase));
            int reversible = records.Count(r => r.IsReversible);

            totalCountLabel.Text = total.ToString();
            successfulCountLabel.Text = successful.ToString();
            reversibleCountLabel.Text = reversible.ToString();

            cardsPanel.SuspendLayout();
            cardsPanel.Controls.Clear();

            if (records.Count == 0)
            {
                Panel emptyCard = new Panel
                {
                    Size = new Size(Math.Max(300, cardsPanel.ClientSize.Width - 24), 110),
                    BackColor = Color.White,
                    BorderStyle = BorderStyle.FixedSingle,
                    Margin = new Padding(0, 0, 0, 12)
                };

                Label emptyLabel = new Label
                {
                    Text = "No operations recorded yet. Remediations and upgrades will appear here once operation logging is connected.",
                    Font = new Font("Segoe UI", 10),
                    ForeColor = Color.DimGray,
                    Location = new Point(20, 22),
                    Size = new Size(emptyCard.Width - 40, 60)
                };

                emptyCard.Controls.Add(emptyLabel);
                cardsPanel.Controls.Add(emptyCard);
            }
            else
            {
                foreach (OperationHistoryRecord record in records.OrderByDescending(r => r.Timestamp))
                {
                    cardsPanel.Controls.Add(CreateOperationCard(record));
                }
            }

            cardsPanel.ResumeLayout();
            ResizeCards();
        }

        private Panel CreateOperationCard(OperationHistoryRecord record)
        {
            int cardWidth = Math.Max(360, cardsPanel.ClientSize.Width - 24);

            Panel card = new Panel
            {
                Size = new Size(cardWidth, 174),
                BackColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(0, 0, 0, 14),
                Tag = record
            };

            Label toolLabel = new Label
            {
                Text = record.ToolName,
                Font = new Font("Segoe UI", 13, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 38, 50),
                Location = new Point(20, 16),
                AutoSize = true
            };

            Label metaLabel = new Label
            {
                Text = $"{record.Action} · {record.Timestamp:dd MMM yyyy}",
                Font = new Font("Segoe UI", 9.5f),
                ForeColor = Color.FromArgb(115, 125, 140),
                Location = new Point(20, 46),
                AutoSize = true
            };

            Label prevLabel = new Label
            {
                Text = $"Previous version: {record.PreviousVersion}",
                Font = new Font("Segoe UI", 10),
                ForeColor = Color.FromArgb(45, 55, 70),
                Location = new Point(20, 78),
                AutoSize = true
            };

            Label installedLabel = new Label
            {
                Text = $"Installed version: {record.InstalledVersion}",
                Font = new Font("Segoe UI", 10),
                ForeColor = Color.FromArgb(45, 55, 70),
                Location = new Point(20, 108),
                AutoSize = true
            };

            Label locationLabel = new Label
            {
                Text = $"Location: {(string.IsNullOrWhiteSpace(record.Location) ? "Not available" : record.Location)}",
                Font = new Font("Segoe UI", 9.5f),
                ForeColor = Color.FromArgb(95, 105, 120),
                Location = new Point(20, 138),
                Size = new Size(Math.Max(240, cardWidth - 250), 22),
                AutoEllipsis = true,
                Name = "locationLabel"
            };

            bool isSuccess = string.Equals(record.Status, "Successful", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(record.Status, "Completed", StringComparison.OrdinalIgnoreCase);

            string statusText = string.Equals(record.Status, "Rolled back", StringComparison.OrdinalIgnoreCase)
                ? "Undone"
                : record.Status;

            Label statusPill = new Label
            {
                Text = statusText,
                Font = new Font("Segoe UI", 9, FontStyle.Bold),
                ForeColor = isSuccess ? Color.FromArgb(26, 138, 86) : Color.FromArgb(165, 55, 50),
                BackColor = isSuccess ? Color.FromArgb(223, 246, 234) : Color.FromArgb(252, 230, 229),
                Padding = new Padding(10, 5, 10, 5),
                AutoSize = true,
                Name = "statusPill"
            };
            statusPill.Location = new Point(cardWidth - statusPill.PreferredWidth - 20, 16);

            Button detailsButton = new Button
            {
                Text = "View details",
                Size = new Size(106, 34),
                Location = new Point(cardWidth - 216, 124),
                BackColor = Color.FromArgb(242, 244, 248),
                ForeColor = Color.FromArgb(110, 120, 135),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Name = "detailsButton"
            };
            detailsButton.FlatAppearance.BorderColor = Color.FromArgb(222, 226, 232);
            detailsButton.FlatAppearance.BorderSize = 1;
            detailsButton.Click += (_, _) => ShowDetails(record);

            bool canRollback = record.IsReversible &&
                               !string.Equals(record.Status, "Rolled back", StringComparison.OrdinalIgnoreCase) &&
                               !string.Equals(record.Status, "Undone", StringComparison.OrdinalIgnoreCase);

            Button rollbackButton = new Button
            {
                Text = "Undo",
                Size = new Size(92, 34),
                Location = new Point(cardWidth - 102, 124),
                BackColor = canRollback ? Color.FromArgb(180, 65, 55) : Color.FromArgb(245, 247, 250),
                ForeColor = canRollback ? Color.White : Color.FromArgb(150, 158, 170),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9, FontStyle.Bold),
                Enabled = canRollback,
                Cursor = canRollback ? Cursors.Hand : Cursors.Default,
                Name = "rollbackButton"
            };
            rollbackButton.FlatAppearance.BorderColor = Color.FromArgb(222, 226, 232);
            rollbackButton.FlatAppearance.BorderSize = canRollback ? 0 : 1;
            rollbackButton.Click += (_, _) => HandleRollback(record);

            card.Controls.Add(toolLabel);
            card.Controls.Add(metaLabel);
            card.Controls.Add(prevLabel);
            card.Controls.Add(installedLabel);
            card.Controls.Add(locationLabel);
            card.Controls.Add(statusPill);
            card.Controls.Add(detailsButton);
            card.Controls.Add(rollbackButton);

            return card;
        }

        private void ResizeCards()
        {
            int cardWidth = Math.Max(360, cardsPanel.ClientSize.Width - 24);

            foreach (Control control in cardsPanel.Controls)
            {
                if (control is not Panel card)
                    continue;

                card.Width = cardWidth;

                if (card.Controls["locationLabel"] is Label locationLbl)
                    locationLbl.Width = Math.Max(240, cardWidth - 250);

                if (card.Controls["statusPill"] is Label pill)
                    pill.Location = new Point(cardWidth - pill.PreferredWidth - 20, 16);

                if (card.Controls["detailsButton"] is Button detailsBtn)
                    detailsBtn.Location = new Point(cardWidth - 216, 124);

                if (card.Controls["rollbackButton"] is Button rollbackBtn)
                    rollbackBtn.Location = new Point(cardWidth - 102, 124);
            }
        }

        private void ShowDetails(OperationHistoryRecord record)
        {
            string statusDisplay = string.Equals(record.Status, "Rolled back", StringComparison.OrdinalIgnoreCase)
                ? "Undone"
                : record.Status;

            string message =
                $"Tool: {record.ToolName}\n" +
                $"Action: {record.Action}\n" +
                $"Date: {record.Timestamp:yyyy-MM-dd HH:mm:ss}\n" +
                $"Status: {statusDisplay}\n" +
                $"Previous version: {record.PreviousVersion}\n" +
                $"Installed version: {record.InstalledVersion}\n" +
                $"Location: {(string.IsNullOrWhiteSpace(record.Location) ? "Not available" : record.Location)}\n" +
                $"Package ID: {record.PackageId ?? "N/A"}\n" +
                $"Can undo: {(record.IsReversible ? "Yes" : "No")}\n" +
                $"Operation ID: {(string.IsNullOrWhiteSpace(record.OperationId) ? "N/A" : record.OperationId)}\n\n" +
                (string.IsNullOrWhiteSpace(record.Details) ? "No additional log details recorded." : record.Details);

            MessageBox.Show(this, message, $"Operation Details - {record.ToolName}", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private async void HandleRollback(OperationHistoryRecord record)
        {
            if (!record.IsReversible ||
                string.Equals(record.Status, "Rolled back", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(record.Status, "Undone", StringComparison.OrdinalIgnoreCase))
                return;

            DialogResult confirm = MessageBox.Show(
                this,
                $"Undo {record.ToolName} (change from {record.InstalledVersion} back to {record.PreviousVersion})?",
                "Confirm Undo",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);

            if (confirm != DialogResult.Yes)
                return;

            if (onRollbackRequested == null)
            {
                MessageBox.Show(
                    this,
                    "Undo handler is not connected yet.",
                    "Undo Unavailable",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            bool rolledBack = await onRollbackRequested(record);
            if (rolledBack)
            {
                int index = records.FindIndex(r =>
                    ReferenceEquals(r, record) ||
                    (!string.IsNullOrEmpty(r.OperationId) &&
                     r.OperationId == record.OperationId &&
                     r.Timestamp == record.Timestamp));

                if (index >= 0)
                {
                    records[index] = new OperationHistoryRecord
                    {
                        OperationId = record.OperationId,
                        ToolName = record.ToolName,
                        Action = record.Action,
                        Timestamp = record.Timestamp,
                        PreviousVersion = record.PreviousVersion,
                        InstalledVersion = record.PreviousVersion,
                        Location = record.Location,
                        Status = "Rolled back",
                        IsReversible = false,
                        PackageId = record.PackageId,
                        Details = record.Details
                    };
                }

                RenderHistory();
            }
        }
    }
}