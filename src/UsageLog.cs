using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace TokenSpendWatcher
{
    internal sealed class Quota
    {
        public DateTimeOffset Reset;
        public double Used;
    }

    internal sealed class Activity
    {
        public DateTimeOffset At;
        public long Ordinal;
        public long Tokens;
        public int Family;
        public long CompletedTokens;
        public Quota Weekly;
        public Quota FiveHour;
    }

    internal sealed class Snapshot
    {
        public DateTimeOffset Now;
        public Quota Quota;
        public long Tokens;
        public long? Sol;
        public long? Astra;
    }

    // One point of use is the smallest change commonly reported in these logs.
    internal sealed class Calibration
    {
        public double Points;
        public double Tokens;

        public long? Estimate(double remaining, double averagePrompt)
        {
            if (remaining <= 0) return 0;
            if (Points < 1 || Tokens <= 0 || averagePrompt <= 0) return null;
            return (long)Math.Min(999999999, Math.Floor(remaining * Tokens / Points / averagePrompt));
        }
    }

    internal sealed class UsageLog
    {
        public const int Sol = 1;
        public const int Astra = 2;
        private const int Mixed = -1;
        private readonly string directory;
        private readonly Dictionary<string, Session> sessions = new Dictionary<string, Session>(StringComparer.OrdinalIgnoreCase);
        private List<Activity> activity = new List<Activity>();

        public UsageLog(string directory)
        {
            this.directory = directory;
        }

        public void Refresh(DateTimeOffset now)
        {
            var cutoff = now.AddDays(-28);
            var activeFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool changed = false;
            if (Directory.Exists(directory))
            {
                foreach (string path in Directory.EnumerateFiles(directory, "rollout-*.jsonl", SearchOption.AllDirectories))
                {
                    var file = new FileInfo(path);
                    if (file.LastWriteTimeUtc < cutoff.UtcDateTime) continue;
                    activeFiles.Add(path);
                    Session session;
                    if (!sessions.TryGetValue(path, out session))
                    {
                        session = new Session();
                        sessions.Add(path, session);
                    }
                    try { changed |= session.Read(file); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }

            foreach (string path in sessions.Keys.Where(path => !activeFiles.Contains(path)).ToArray())
            {
                sessions.Remove(path);
                changed = true;
            }

            if (changed)
            {
                // Forked sessions can contain copies of the original session's history.
                activity = sessions.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                    .SelectMany(pair => pair.Value.Rows)
                    .GroupBy(row => new { row.At, row.Ordinal, row.Tokens, row.CompletedTokens,
                        row.Family, WeeklyReset = row.Weekly == null ? 0 : row.Weekly.Reset.UtcTicks,
                        FiveHourReset = row.FiveHour == null ? 0 : row.FiveHour.Reset.UtcTicks,
                        WeeklyUsed = row.Weekly == null ? -1 : row.Weekly.Used,
                        FiveHourUsed = row.FiveHour == null ? -1 : row.FiveHour.Used })
                    .Select(group => group.First())
                    .OrderBy(row => row.At).ThenBy(row => row.Ordinal).ToList();
            }
        }

        public Snapshot Summarize(DateTimeOffset now, bool weekly)
        {
            int minutes = weekly ? 10080 : 300;
            var cutoff = now.AddDays(-28);
            var calibration = new[] { new Calibration(), new Calibration(), new Calibration() };
            var promptTokens = new double[3];
            var promptCount = new int[3];
            Quota latest = null;
            int intervalFamily = 0;
            double intervalTokens = 0;

            foreach (Activity row in activity)
            {
                if (row.At < cutoff || row.At > now) continue;
                if (row.CompletedTokens > 0 && row.Family > 0)
                {
                    promptTokens[row.Family] += row.CompletedTokens;
                    promptCount[row.Family]++;
                }
                if (row.Tokens > 0)
                {
                    int family = row.Family > 0 ? row.Family : Mixed;
                    intervalFamily = intervalFamily == 0 || intervalFamily == family ? family : Mixed;
                    intervalTokens += row.Tokens;
                }

                Quota next = weekly ? row.Weekly : row.FiveHour;
                if (next == null) continue;
                if (latest != null && latest.Reset == next.Reset && next.Used >= latest.Used && intervalFamily > 0)
                {
                    calibration[intervalFamily].Points += next.Used - latest.Used;
                    calibration[intervalFamily].Tokens += intervalTokens;
                }
                latest = next;
                intervalFamily = 0;
                intervalTokens = 0;
            }

            var snapshot = new Snapshot { Now = now, Quota = latest };
            if (latest == null || latest.Reset <= now) return snapshot;

            DateTimeOffset start = latest.Reset.AddMinutes(-minutes);
            snapshot.Tokens = activity.Where(row => row.At >= start && row.At <= now).Sum(row => row.Tokens);
            double remaining = 100 - latest.Used;
            snapshot.Sol = calibration[Sol].Estimate(remaining, promptCount[Sol] == 0 ? 0 : promptTokens[Sol] / promptCount[Sol]);
            snapshot.Astra = calibration[Astra].Estimate(remaining, promptCount[Astra] == 0 ? 0 : promptTokens[Astra] / promptCount[Astra]);
            return snapshot;
        }

        private sealed class Session
        {
            private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
            private static readonly Encoding Utf8 = new UTF8Encoding(false);
            public readonly List<Activity> Rows = new List<Activity>();
            private readonly byte[] buffer = new byte[65536];
            private readonly MemoryStream line = new MemoryStream();
            private bool oversized;
            private long offset;
            private long total;
            private long turnTokens;
            private string turn;
            private int family;
            private DateTime modified;

            public bool Read(FileInfo file)
            {
                if (file.Length == offset && file.LastWriteTimeUtc == modified) return false;
                using (var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (stream.Length < offset || (stream.Length == offset && file.LastWriteTimeUtc != modified))
                    {
                        Rows.Clear();
                        offset = total = turnTokens = 0;
                        turn = null;
                        family = 0;
                        line.SetLength(0);
                        oversized = false;
                    }
                    stream.Position = offset;
                    long remaining = stream.Length - offset;
                    while (remaining > 0)
                    {
                        int count = stream.Read(buffer, 0, (int)Math.Min(remaining, buffer.Length));
                        if (count == 0) break;
                        ReadLines(count);
                        offset += count;
                        remaining -= count;
                    }
                }
                modified = file.LastWriteTimeUtc;
                return true;
            }

            private void ReadLines(int count)
            {
                int start = 0;
                while (start < count)
                {
                    int end = Array.IndexOf(buffer, (byte)'\n', start, count - start);
                    int length = (end < 0 ? count : end) - start;
                    if (line.Length + length > 1024 * 1024) oversized = true;
                    if (!oversized) line.Write(buffer, start, length);
                    if (end < 0) break;

                    if (!oversized)
                    {
                        string text = Utf8.GetString(line.GetBuffer(), 0, (int)line.Length);
                        ReadLine(text);
                    }
                    line.SetLength(0);
                    oversized = false;
                    start = end + 1;
                }
            }

            private void ReadLine(string text)
            {
                if (!text.Contains("token_count") && !text.Contains("turn_context") &&
                    !text.Contains("task_complete") && !text.Contains("turn_complete") &&
                    !text.Contains("task_started") && !text.Contains("turn_started")) return;

                Dictionary<string, object> root;
                try { root = Json.DeserializeObject(text.TrimStart('\uFEFF')) as Dictionary<string, object>; }
                catch (ArgumentException) { return; }
                catch (InvalidOperationException) { return; }

                var payload = Object(root, "payload");
                string rootType = StringValue(root, "type");
                string eventType = StringValue(payload, "type");
                string turnId = StringValue(payload, "turn_id");
                if (rootType == "turn_context")
                {
                    if (turn != turnId) turnTokens = 0;
                    turn = turnId;
                    string model = StringValue(payload, "model") ?? "";
                    string[] modelParts = model.ToLowerInvariant().Split('-', '_', '.');
                    family = modelParts.Contains("sol") ? Sol : modelParts.Contains("astra") ? Astra : 0;
                    return;
                }
                if (rootType != "event_msg") return;
                if (eventType == "task_started" || eventType == "turn_started")
                {
                    turn = turnId;
                    turnTokens = 0;
                    family = 0;
                    return;
                }

                DateTimeOffset at;
                if (!DateTimeOffset.TryParse(StringValue(root, "timestamp"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out at)) return;

                if (eventType == "task_complete" || eventType == "turn_complete")
                {
                    if (turnTokens > 0 && family > 0 && (turn == turnId || turnId == null))
                        Rows.Add(new Activity { At = at, Ordinal = Integer(root, "ordinal"), Family = family, CompletedTokens = turnTokens });
                    turn = null;
                    family = 0;
                    turnTokens = 0;
                    return;
                }
                if (eventType != "token_count") return;

                var info = Object(payload, "info");
                var totalUsage = Object(info, "total_token_usage");
                long cumulative = Integer(totalUsage, "total_tokens");
                long last = Integer(Object(info, "last_token_usage"), "total_tokens");
                long delta = 0;
                if (totalUsage != null)
                {
                    delta = total > 0 && cumulative >= total ? cumulative - total : last > 0 ? last : cumulative;
                    total = cumulative;
                }
                else
                {
                    delta = last;
                    total += last;
                }
                turnTokens += delta;

                Quota weekly = null;
                Quota fiveHour = null;
                var limits = Object(payload, "rate_limits");
                string bucket = StringValue(limits, "limit_id");
                if (bucket == null || bucket == "codex")
                {
                    foreach (string key in new[] { "primary", "secondary" })
                    {
                        var window = Object(limits, key);
                        Quota quota = ReadQuota(window);
                        if (quota == null) continue;
                        long minutes = Integer(window, "window_minutes");
                        if (minutes == 10080) weekly = quota;
                        if (minutes == 300) fiveHour = quota;
                    }
                }

                if (delta > 0 || weekly != null || fiveHour != null)
                    Rows.Add(new Activity { At = at, Ordinal = Integer(root, "ordinal"), Tokens = delta,
                        Family = family, Weekly = weekly, FiveHour = fiveHour });
            }

            private static Quota ReadQuota(Dictionary<string, object> window)
            {
                long seconds = Integer(window, "resets_at");
                object used;
                double percent;
                if (seconds <= 0 || seconds > 253402300799 ||
                    window == null || !window.TryGetValue("used_percent", out used) || used == null ||
                    !double.TryParse(Convert.ToString(used, CultureInfo.InvariantCulture), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out percent) || double.IsNaN(percent) || double.IsInfinity(percent))
                    return null;
                return new Quota { Used = Math.Max(0, Math.Min(100, percent)),
                    Reset = new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(seconds) };
            }

            private static Dictionary<string, object> Object(Dictionary<string, object> data, string key)
            {
                object value;
                return data != null && data.TryGetValue(key, out value) ? value as Dictionary<string, object> : null;
            }

            private static string StringValue(Dictionary<string, object> data, string key)
            {
                object value;
                return data != null && data.TryGetValue(key, out value) ? value as string : null;
            }

            private static long Integer(Dictionary<string, object> data, string key)
            {
                object value;
                long number;
                return data != null && data.TryGetValue(key, out value) &&
                    long.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out number) ? number : 0;
            }
        }
    }
}
