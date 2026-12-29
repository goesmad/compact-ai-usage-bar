using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace CompactAiUsageBar
{
    internal sealed class CodexChatIndex
    {
        private readonly string path;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer();
        private Dictionary<string, string> titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private DateTime modified;
        private long length = -1;

        public CodexChatIndex(string path)
        {
            this.path = path;
        }

        public string Title(string id)
        {
            string title;
            return titles.TryGetValue(id, out title) ? title : null;
        }

        public bool Refresh()
        {
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || (file.LastWriteTimeUtc == modified && file.Length == length)) return false;
                var updated = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null) ReadTitle(updated, line);
                }
                titles = updated;
                modified = file.LastWriteTimeUtc;
                length = file.Length;
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private void ReadTitle(Dictionary<string, string> names, string line)
        {
            Dictionary<string, string> entry;
            try { entry = json.Deserialize<Dictionary<string, string>>(line); }
            catch (ArgumentException) { return; }
            catch (InvalidOperationException) { return; }

            string id;
            string title;
            if (entry == null || !entry.TryGetValue("id", out id) || String.IsNullOrWhiteSpace(id) ||
                !entry.TryGetValue("thread_name", out title)) return;

            if (String.IsNullOrWhiteSpace(title)) names.Remove(id);
            else names[id] = new string(title.Select(character => Char.IsControl(character) ? ' ' : character).ToArray()).Trim();
        }
    }
}
