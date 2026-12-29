using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace EDAEnvironmentManager
{
    internal interface IAppLogger
    {
        string BeginOperation(string kind);
        void Info(string category, string message, string? operationId = null);
        void Warn(string category, string message, string? operationId = null);
        void Error(string category, string message, Exception? ex = null, string? operationId = null);
    }

    internal sealed class AppLogger : IAppLogger, IDisposable
    {
        private readonly string _logsDirectory;
        private readonly string _sessionFilePath;
        private readonly object _sync = new();

        public AppLogger(string? logsDirectory = null)
        {
            if (!string.IsNullOrWhiteSpace(logsDirectory))
            {
                _logsDirectory = logsDirectory;
            }

           else
            {
                _logsDirectory = Path.Combine(
                    Path.GetTempPath(),
                    "EDAEnvironmentManager",
                    "Logs"
                );
            }

            Directory.CreateDirectory(_logsDirectory);

            // Include milliseconds to reduce filename collisions.
            string sessionStamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff");

            _sessionFilePath = Path.Combine(
                _logsDirectory,
                $"session_{sessionStamp}.log"
            );
        }

        public string LogsDirectory => _logsDirectory;

        public string BeginOperation(string kind)
        {
            string safeKind = string.IsNullOrWhiteSpace(kind)
                ? "op"
                : kind.Trim().ToLowerInvariant();

            string shortId = Guid.NewGuid().ToString("N")[..8];

            return $"{safeKind}-{shortId}";
        }

        public void Info(string category, string message, string? operationId = null)
            => Write("INFO", category, message, null, operationId);

        public void Warn(string category, string message, string? operationId = null)
            => Write("WARNING", category, message, null, operationId);

        public void Error(string category, string message, Exception? ex = null, string? operationId = null)
            => Write("ERROR", category, message, ex, operationId);

        private void Write(string level, string category, string message, Exception? ex, string? operationId)
        {
            DateTime now = DateTime.Now;

            string opPart = string.IsNullOrWhiteSpace(operationId)
                ? string.Empty
                : $" [op:{operationId}]";

            string cleanMessage = RedactUserProfile(message);

            var sb = new StringBuilder();

            sb.Append($"[{now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] [{category}]{opPart} {cleanMessage}");

            if (ex != null)
            {
                sb.AppendLine();
                sb.AppendLine("Exception Details:");
                sb.Append(RedactUserProfile(ex.ToString()));
            }

            try
            {
                lock (_sync)
                {
                    Directory.CreateDirectory(_logsDirectory);

                    using var stream = new FileStream(
                        _sessionFilePath,
                        FileMode.Append,
                        FileAccess.Write,
                        FileShare.ReadWrite
                    );

                    using var writer = new StreamWriter(
                        stream,
                        new UTF8Encoding(false)
                    );

                    writer.WriteLine(sb.ToString());
                }
            }
            catch
            {
                // Never let logging I/O failures break audits, installs, or rollbacks.
            }
        }

        private static string RedactUserProfile(string input)
        {
            if (string.IsNullOrEmpty(input))
                return input;

            string userProfile = Environment.GetFolderPath(
                Environment.SpecialFolder.UserProfile
            );

            if (string.IsNullOrWhiteSpace(userProfile))
                return input;

            return Regex.Replace(
                input,
                Regex.Escape(userProfile),
                "%USERPROFILE%",
                RegexOptions.IgnoreCase
            );
        }

        public void Dispose()
        {
        }
    }
}
