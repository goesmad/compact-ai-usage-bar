using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace CompactAiUsageBar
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
        public string Model;
        public long CompletedTokens;
        public Quota Weekly;
        public Quota FiveHour;
    }

    internal sealed class Snapshot
    {
        public Quota Quota;
        public long Tokens;
        public PromptEstimate Sol;
        public PromptEstimate Astra;
        public PromptEstimate Terra;
    }

    internal sealed class PromptEstimate
    {
        public string Model;
        public long Count;
    }

    // One point of use is the smallest change commonly reported in these logs.
    internal sealed class Calibration
    {
        public double Points;
        public double Tokens;

        public double PromptTokens;
        public int Prompts;
        public DateTimeOffset LastPrompt;

        public long? Estimate(double remaining)
        {
            if (Prompts == 0) return null;
            if (remaining <= 0) return 0;
            if (Points < 1 || Tokens <= 0) return null;
            return (long)Math.Min(999999999, Math.Floor(remaining * Tokens * Prompts / (Points * PromptTokens)));
        }
    }

    internal sealed class UsageLog
    {
        private static readonly Regex PromptModel = new Regex(@"^gpt-([0-9]+(?:\.[0-9]+)*)-(sol|astra|terra)(?:-|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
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
                        row.Model, WeeklyReset = row.Weekly == null ? 0 : row.Weekly.Reset.UtcTicks,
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
            var calibration = new Dictionary<string, Calibration>(StringComparer.Ordinal);
            Quota latest = null;
            string intervalModel = null;
            double intervalTokens = 0;

            foreach (Activity row in activity)
            {
                if (row.At < cutoff || row.At > now) continue;
                if (row.CompletedTokens > 0 && row.Model != null)
                {
                    var model = GetCalibration(calibration, row.Model);
                    model.PromptTokens += row.CompletedTokens;
                    model.Prompts++;
                    model.LastPrompt = row.At;
                }
                if (row.Tokens > 0)
                {
                    if (intervalTokens == 0) intervalModel = row.Model;
                    else if (intervalModel != row.Model) intervalModel = null;
                    intervalTokens += row.Tokens;
                }

                Quota next = weekly ? row.Weekly : row.FiveHour;
                if (next == null) continue;
                if (latest != null && latest.Reset == next.Reset && next.Used >= latest.Used && intervalModel != null)
                {
                    var model = GetCalibration(calibration, intervalModel);
                    model.Points += next.Used - latest.Used;
                    model.Tokens += intervalTokens;
                }
                latest = next;
                intervalModel = null;
                intervalTokens = 0;
            }

            var snapshot = new Snapshot { Quota = latest };
            if (latest == null || latest.Reset <= now) return snapshot;

            DateTimeOffset start = latest.Reset.AddMinutes(-minutes);
            snapshot.Tokens = activity.Where(row => row.At >= start && row.At <= now).Sum(row => row.Tokens);
            double remaining = 100 - latest.Used;
            foreach (var model in calibration.OrderByDescending(pair => pair.Value.LastPrompt))
            {
                var estimate = model.Value.Estimate(remaining);
                if (!estimate.HasValue) continue;
                if (snapshot.Sol == null && model.Key.StartsWith("SOL-", StringComparison.Ordinal))
                    snapshot.Sol = new PromptEstimate { Model = model.Key, Count = estimate.Value };
                if (snapshot.Astra == null && model.Key.StartsWith("ASTRA-", StringComparison.Ordinal))
                    snapshot.Astra = new PromptEstimate { Model = model.Key, Count = estimate.Value };
                if (snapshot.Terra == null && model.Key.StartsWith("TERRA-", StringComparison.Ordinal))
                    snapshot.Terra = new PromptEstimate { Model = model.Key, Count = estimate.Value };
                if (snapshot.Sol != null && snapshot.Astra != null && snapshot.Terra != null) break;
            }
            return snapshot;
        }

        private static Calibration GetCalibration(Dictionary<string, Calibration> calibration, string model)
        {
            Calibration result;
            if (!calibration.TryGetValue(model, out result))
            {
                result = new Calibration();
                calibration.Add(model, result);
            }
            return result;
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
            private string model;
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
                        model = null;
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
                    var match = PromptModel.Match(StringValue(payload, "model") ?? "");
                    model = match.Success ? match.Groups[2].Value.ToUpperInvariant() + "-" + match.Groups[1].Value : null;
                    return;
                }
                if (rootType != "event_msg") return;
                if (eventType == "task_started" || eventType == "turn_started")
                {
                    turn = turnId;
                    turnTokens = 0;
                    model = null;
                    return;
                }

                DateTimeOffset at;
                if (!DateTimeOffset.TryParse(StringValue(root, "timestamp"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out at)) return;

                if (eventType == "task_complete" || eventType == "turn_complete")
                {
                    if (turnTokens > 0 && model != null && (turn == turnId || turnId == null))
                        Rows.Add(new Activity { At = at, Ordinal = Integer(root, "ordinal"), Model = model, CompletedTokens = turnTokens });
                    turn = null;
                    model = null;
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
                        Model = model, Weekly = weekly, FiveHour = fiveHour });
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
