using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace CompactAiUsageBar
{
    internal sealed class SubagentRatings
    {
        private readonly string path;
        private Dictionary<string, bool> ratings;

        public SubagentRatings()
            : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CompactAiUsageBar", "subagent-ratings.json"))
        {
        }

        internal SubagentRatings(string path)
        {
            this.path = path;
            ratings = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var saved = new JavaScriptSerializer().Deserialize<Dictionary<string, bool>>(File.ReadAllText(path));
                if (saved != null) ratings = new Dictionary<string, bool>(saved, StringComparer.OrdinalIgnoreCase);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
        }

        public bool? Get(string id)
        {
            bool rating;
            return ratings.TryGetValue(id, out rating) ? (bool?)rating : null;
        }

        public bool Save(string id, bool? rating)
        {
            if (Get(id) == rating) return true;
            var updated = new Dictionary<string, bool>(ratings, StringComparer.OrdinalIgnoreCase);
            if (rating.HasValue) updated[id] = rating.Value;
            else updated.Remove(id);

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string pending = path + ".tmp";
                File.WriteAllText(pending, new JavaScriptSerializer().Serialize(updated));
                if (File.Exists(path)) File.Replace(pending, path, null);
                else File.Move(pending, path);
                ratings = updated;
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
