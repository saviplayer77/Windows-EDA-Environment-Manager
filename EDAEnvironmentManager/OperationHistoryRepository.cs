using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace EDAEnvironmentManager
{
    public sealed class OperationHistoryRepository
    {
        private readonly string storagePath;
        private readonly object syncRoot = new();
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        public OperationHistoryRepository(string? storagePath = null)
        {
            this.storagePath = storagePath ?? Path.Combine(
                Path.GetTempPath(),
                "EDAEnvironmentManager",
                "Operations",
                "operation-history.json");
        }

        public IReadOnlyList<OperationHistoryRecord> LoadAll()
        {
            lock (syncRoot)
            {
                if (!File.Exists(storagePath))
                    return Array.Empty<OperationHistoryRecord>();

                string json = File.ReadAllText(storagePath);
                if (string.IsNullOrWhiteSpace(json))
                    return Array.Empty<OperationHistoryRecord>();

                var records = JsonSerializer.Deserialize<List<OperationHistoryRecord>>(json, JsonOptions);
                return records ?? new List<OperationHistoryRecord>();
            }
        }

        public void Append(OperationHistoryRecord record)
        {
            if (record == null)
                throw new ArgumentNullException(nameof(record));

            lock (syncRoot)
            {
                List<OperationHistoryRecord> records = LoadAllUnlocked();
                records.Add(record);
                SaveUnlocked(records);
            }
        }

        public void MarkRolledBack(string operationId, string rolledBackVersion)
        {
            if (string.IsNullOrWhiteSpace(operationId))
                return;

            lock (syncRoot)
            {
                List<OperationHistoryRecord> records = LoadAllUnlocked();
                int index = records.FindIndex(r =>
                    string.Equals(r.OperationId, operationId, StringComparison.OrdinalIgnoreCase));

                if (index < 0)
                    return;

                OperationHistoryRecord existing = records[index];
                records[index] = new OperationHistoryRecord
                {
                    OperationId = existing.OperationId,
                    ToolName = existing.ToolName,
                    Action = existing.Action,
                    Timestamp = existing.Timestamp,
                    PreviousVersion = existing.PreviousVersion,
                    InstalledVersion = rolledBackVersion,
                    Location = existing.Location,
                    Status = "Rolled back",
                    IsReversible = false,
                    PackageId = existing.PackageId,
                    Details = existing.Details
                };

                SaveUnlocked(records);
            }
        }

        private List<OperationHistoryRecord> LoadAllUnlocked()
        {
            if (!File.Exists(storagePath))
                return new List<OperationHistoryRecord>();

            string json = File.ReadAllText(storagePath);
            if (string.IsNullOrWhiteSpace(json))
                return new List<OperationHistoryRecord>();

            return JsonSerializer.Deserialize<List<OperationHistoryRecord>>(json, JsonOptions)
                   ?? new List<OperationHistoryRecord>();
        }

        private void SaveUnlocked(List<OperationHistoryRecord> records)
        {
            string? directory = Path.GetDirectoryName(storagePath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            string tempPath = storagePath + ".tmp";
            string json = JsonSerializer.Serialize(records, JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, storagePath, overwrite: true);
        }
    }
}
