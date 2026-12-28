using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

namespace CompactAiUsageBar
{
    internal static class CodexQuotaProbe
    {
        public static Quota[] Read()
        {
            var quotas = new Quota[2];
            string cli = FindDesktopCli();
            if (cli == null) return quotas;
            var json = new JavaScriptSerializer();
            var clock = Stopwatch.StartNew();
            try
            {
                using (var child = Process.Start(new ProcessStartInfo(cli, "app-server")
                {
                    WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }))
                {
                    try
                    {
                        // Drain stderr without retaining diagnostic messages.
                        child.BeginErrorReadLine();
                        child.StandardInput.WriteLine("{\"method\":\"initialize\",\"id\":1,\"params\":{\"clientInfo\":{\"name\":\"compact_ai_usage_bar\",\"version\":\"1.0\"}}}");
                        if (ReadResult(child, json, clock, 1) == null) return quotas;
                        child.StandardInput.WriteLine("{\"method\":\"initialized\"}");
                        child.StandardInput.WriteLine("{\"method\":\"account/rateLimits/read\",\"id\":2}");
                        var result = ReadResult(child, json, clock, 2);
                        var limitsById = Object(result, "rateLimitsByLimitId");
                        var limits = Object(limitsById, "codex") ?? Object(result, "rateLimits");
                        if (limits == null) return quotas;
                        ReadWindow(Object(limits, "primary"), quotas);
                        ReadWindow(Object(limits, "secondary"), quotas);
                    }
                    finally
                    {
                        if (!child.HasExited) child.Kill();
                    }
                }
            }
            catch (IOException) { }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            catch (ArgumentException) { }
            catch (AggregateException) { }
            return quotas;
        }

        private static string FindDesktopCli()
        {
            string cli = null;
            foreach (var process in Process.GetProcessesByName("codex"))
            {
                using (process)
                {
                    if (cli != null) continue;
                    try
                    {
                        string path = process.MainModule.FileName;
                        if (path.IndexOf(@"\OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) >= 0 &&
                            path.EndsWith(@"\resources\codex.exe", StringComparison.OrdinalIgnoreCase)) cli = path;
                    }
                    catch (Win32Exception) { }
                    catch (InvalidOperationException) { }
                }
            }
            return cli;
        }

        private static Dictionary<string, object> ReadResult(Process child, JavaScriptSerializer json, Stopwatch clock, int id)
        {
            while (clock.ElapsedMilliseconds < 8000)
            {
                var read = child.StandardOutput.ReadLineAsync();
                if (!read.Wait(Math.Max(0, 8000 - (int)clock.ElapsedMilliseconds)) || read.Result == null) break;
                var message = json.DeserializeObject(read.Result) as Dictionary<string, object>;
                if (Field(message, "id") == id.ToString(CultureInfo.InvariantCulture)) return Object(message, "result");
            }
            return null;
        }

        internal static void ReadWindow(Dictionary<string, object> window, Quota[] quotas)
        {
            string minutes = Field(window, "windowDurationMins");
            int index = minutes == "10080" ? 0 : minutes == "300" ? 1 : -1;
            double used;
            if (index < 0 || !double.TryParse(Field(window, "usedPercent"), NumberStyles.Float,
                CultureInfo.InvariantCulture, out used) || double.IsNaN(used) || used < 0 || used > 100) return;
            long epoch;
            DateTimeOffset reset = DateTimeOffset.MinValue;
            if (long.TryParse(Field(window, "resetsAt"), out epoch) && epoch > 0 && epoch <= 253402300799)
                reset = new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(epoch);
            else if (used != 0) return;
            quotas[index] = new Quota { Used = used, Reset = reset };
        }

        private static Dictionary<string, object> Object(Dictionary<string, object> container, string key)
        {
            object value;
            return container != null && container.TryGetValue(key, out value) ? value as Dictionary<string, object> : null;
        }

        private static string Field(Dictionary<string, object> container, string key)
        {
            object value;
            return container != null && container.TryGetValue(key, out value) ?
                Convert.ToString(value, CultureInfo.InvariantCulture) : null;
        }
    }
}
