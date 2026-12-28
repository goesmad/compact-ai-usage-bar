using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace CompactAiUsageBar
{
    internal sealed class CodexDesktopRequests
    {
        private readonly DateTimeOffset observingSince = DateTimeOffset.UtcNow;
        private readonly Dictionary<string, DateTimeOffset> seen = new Dictionary<string, DateTimeOffset>();
        private readonly string[] logRoots = FindLogRoots();

        private static string[] FindLogRoots()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string packages = Path.Combine(local, "Packages");
            var roots = new List<string> { Path.Combine(local, "Codex", "Logs") };
            if (Directory.Exists(packages))
            {
                try
                {
                    roots.AddRange(Directory.GetDirectories(packages, "OpenAI.Codex_*")
                        .Select(folder => Path.Combine(folder, @"LocalCache\Local\Codex\Logs")));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return roots.ToArray();
        }

        public bool Read(DateTimeOffset now)
        {
            var recent = now.AddSeconds(-30);
            foreach (string key in seen.Where(pair => pair.Value < recent).Select(pair => pair.Key).ToArray())
                seen.Remove(key);
            var cutoff = recent > observingSince ? recent : observingSince;
            bool found = false;
            foreach (string root in logRoots)
            {
                var days = new[] { now.ToLocalTime().Date, now.UtcDateTime.Date,
                    cutoff.ToLocalTime().Date, cutoff.UtcDateTime.Date };
                foreach (DateTime day in days.Distinct())
                {
                    string folder = Path.Combine(root, day.ToString("yyyy", CultureInfo.InvariantCulture),
                        day.ToString("MM", CultureInfo.InvariantCulture), day.ToString("dd", CultureInfo.InvariantCulture));
                    if (!Directory.Exists(folder)) continue;
                    try
                    {
                        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("codex-desktop-*.log")
                            .Where(file => file.LastWriteTimeUtc >= recent.UtcDateTime))
                            found |= ReadTail(file.FullName, cutoff, now);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            return found;
        }

        private bool ReadTail(string path, DateTimeOffset cutoff, DateTimeOffset now)
        {
            bool found = false;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream))
            {
                if (stream.Length > 256 * 1024)
                {
                    stream.Position = stream.Length - 256 * 1024;
                    reader.ReadLine();
                }
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    string id = GetRequestId(line);
                    if (id == null || seen.ContainsKey(id)) continue;
                    int space = line.IndexOf(' ');
                    DateTimeOffset at;
                    if (space <= 0 || !DateTimeOffset.TryParse(line.Substring(0, space), CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal, out at) || at < cutoff || at > now) continue;
                    seen.Add(id, at);
                    found = true;
                }
            }
            return found;
        }

        private static string GetRequestId(string line)
        {
            string key;
            if (line.Contains("[notifications-service] [desktop-notifications] forward show kind=question "))
                key = "notificationId=";
            else if (line.Contains("[electron-message-handler] [windows-review-request] reveal requested ") &&
                (line.Contains(" method=mcpServer/elicitation/request ") || line.Contains("/requestApproval ") ||
                    line.Contains(" method=item/tool/requestUserInput ")))
                key = "requestId=";
            else return null;
            int start = line.IndexOf(" " + key, StringComparison.Ordinal);
            if (start < 0) return null;
            start += key.Length + 1;
            int end = line.IndexOf(' ', start);
            return end < 0 ? line.Substring(start) : line.Substring(start, end - start);
        }
    }
}
