using System;
using System.Linq;

namespace CompactAiUsageBar
{
    internal sealed class CodexWorkspace
    {
        public readonly string Folder;
        public readonly string Root;
        public readonly string Repository;

        public CodexWorkspace(string folder, object[] roots, string repository)
        {
            Folder = CleanFolder(folder);
            var usable = (roots ?? new object[0]).OfType<string>().Select(CleanFolder).Where(root => root != null);
            Root = Folder == null ? usable.FirstOrDefault() :
                usable.Where(root => ContainsFolder(root, Folder)).OrderByDescending(root => root.Length).FirstOrDefault();
            Root = Root ?? Folder;
            Folder = Folder ?? Root;
            Repository = RepositoryIdentity(repository);
        }

        public static string FolderName(string folder)
        {
            if (folder == null) return null;
            int slash = folder.LastIndexOf('/');
            return slash == folder.Length - 1 ? folder : folder.Substring(slash + 1);
        }

        private static string CleanFolder(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return null;
            string normalized = path.Trim().Replace('\\', '/').TrimEnd('/');
            return normalized.Length == 0 ? "/" : normalized;
        }

        private static bool ContainsFolder(string root, string folder)
        {
            return String.Equals(root, folder, StringComparison.OrdinalIgnoreCase) ||
                folder.StartsWith(root.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase);
        }

        private static string RepositoryIdentity(string remote)
        {
            if (String.IsNullOrWhiteSpace(remote)) return null;
            remote = remote.Trim();
            Uri uri;
            string host;
            string repository;
            if (remote.Contains("://") && Uri.TryCreate(remote, UriKind.Absolute, out uri) && !String.IsNullOrEmpty(uri.Host))
            {
                host = uri.Host;
                repository = uri.AbsolutePath.Trim('/');
            }
            else
            {
                int at = remote.IndexOf('@');
                int colon = remote.IndexOf(':', at + 1);
                if (at < 0 || colon <= at + 1) return null;
                host = remote.Substring(at + 1, colon - at - 1);
                repository = remote.Substring(colon + 1).Trim('/');
            }
            if (Uri.CheckHostName(host) == UriHostNameType.Unknown || repository.Length == 0) return null;
            if (repository.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                repository = repository.Substring(0, repository.Length - 4);
            return repository.Length == 0 ? null : host + "/" + repository;
        }
    }
}
