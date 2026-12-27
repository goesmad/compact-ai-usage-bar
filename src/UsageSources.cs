using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

namespace CompactAiUsageBar
{
    internal static class UsageSources
    {
        private static readonly int SessionId = Process.GetCurrentProcess().SessionId;
        private static readonly string ClaudeFeed = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CompactAiUsageBar", "claude-quota.json");

        public static bool CodexOpen()
        {
            return HasProcess("ChatGPT", process => process.MainWindowHandle != IntPtr.Zero &&
                process.MainModule.FileName.IndexOf(@"\OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) >= 0) ||
                HasProcess("Codex", process => process.MainWindowHandle != IntPtr.Zero);
        }

        public static bool ClaudeOpen()
        {
            return HasProcess("Claude", process => true);
        }

        private static bool HasProcess(string name, Predicate<Process> matches)
        {
            bool found = false;
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    if (found) continue;
                    try { found = process.SessionId == SessionId && matches(process); }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { }
                }
            }
            return found;
        }

        public static Quota[] ReadClaudeQuotas(DateTimeOffset now)
        {
            try
            {
                using (var stream = new FileStream(ClaudeFeed, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream))
                {
                    if (stream.Length > 16384) return new Quota[2];
                    return ParseClaudeQuotas(reader.ReadToEnd(), now);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            return new Quota[2];
        }

        internal static Quota[] ParseClaudeQuotas(string json, DateTimeOffset now)
        {
            var data = new JavaScriptSerializer().Deserialize<Dictionary<string, Dictionary<string, object>>>(json);
            return new[] { ParseWindow(data, "seven_day", now), ParseWindow(data, "five_hour", now) };
        }

        private static Quota ParseWindow(Dictionary<string, Dictionary<string, object>> data, string key, DateTimeOffset now)
        {
            Dictionary<string, object> window;
            object used, reset;
            double percent;
            long epoch;
            if (data == null || !data.TryGetValue(key, out window) || window == null ||
                !window.TryGetValue("used_percentage", out used) || !window.TryGetValue("resets_at", out reset) ||
                !double.TryParse(Convert.ToString(used, CultureInfo.InvariantCulture), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out percent) || double.IsNaN(percent) || percent < 0 || percent > 100 ||
                !long.TryParse(Convert.ToString(reset, CultureInfo.InvariantCulture), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out epoch) || epoch <= 0 || epoch > 253402300799)
                return null;
            DateTimeOffset at = new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(epoch);
            return at > now ? new Quota { Used = percent, Reset = at } : null;
        }
    }
}
