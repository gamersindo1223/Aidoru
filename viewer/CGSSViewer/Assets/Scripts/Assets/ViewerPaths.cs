using System;
using System.IO;
using UnityEngine;

namespace CGSSViewer.Assets
{
    /// <summary>
    /// Where the viewer looks for its data.
    ///
    /// Resolution order (zero hardcoded drive paths):
    ///   1. <c>--root &lt;path&gt;</c> on the command line
    ///   2. <c>CGSS_ROOT</c> environment variable
    ///   3. a folder beside the executable that already has <c>Data/bundles.bin</c>
    ///   4. <c>viewer-root.txt</c> or <c>.env</c> (<c>CGSS_ROOT=...</c>) walking up parent folders
    ///   5. an ancestor directory containing <c>viewer/Data/bundles.bin</c> or <c>games/cgss.yaml</c>
    /// </summary>
    public static class ViewerPaths
    {
        static string _root;

        public static string Root => _root ??= ResolveRoot();

        public static string Data => Root + "/viewer/Data";
        public static string Cache => Root + "/cache";
        public static string Index => Data + "/bundles.bin";
        public static string Build => Root + "/viewer/Build";

        static string ResolveRoot()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i] == "--root") return Normalize(args[i + 1]);

            string envRoot = Environment.GetEnvironmentVariable("CGSS_ROOT");
            if (!string.IsNullOrWhiteSpace(envRoot) && Directory.Exists(envRoot.Trim()))
                return Normalize(envRoot);

            // In a player Application.dataPath is <build>/CGSSViewer_Data; in the
            // Editor it is <project>/Assets.
            string here = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            if (File.Exists(Path.Combine(here, "Data", "bundles.bin")))
                return Normalize(here);

            string cursor = here;
            for (int depth = 0; depth < 6 && !string.IsNullOrEmpty(cursor); depth++)
            {
                string txtOverride = TryReadRootFile(Path.Combine(cursor, "viewer-root.txt"));
                if (txtOverride != null) return txtOverride;

                string dotEnvOverride = TryReadDotEnvRoot(Path.Combine(cursor, ".env"));
                if (dotEnvOverride != null) return dotEnvOverride;

                if (File.Exists(Path.Combine(cursor, "viewer", "Data", "bundles.bin")) ||
                    File.Exists(Path.Combine(cursor, "games", "cgss.yaml")))
                    return Normalize(cursor);

                var parent = Directory.GetParent(cursor);
                cursor = parent?.FullName;
            }

            return Normalize(here);
        }

        static string TryReadRootFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                string text = File.ReadAllText(path).Trim();
                return text.Length > 0 ? Normalize(text) : null;
            }
            catch
            {
                return null;
            }
        }

        static string TryReadDotEnvRoot(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                foreach (string raw in File.ReadAllLines(path))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    if (!line.StartsWith("CGSS_ROOT=", StringComparison.Ordinal)) continue;
                    string val = line.Substring("CGSS_ROOT=".Length).Trim().Trim('"', '\'');
                    if (val.Length > 0) return Normalize(val);
                }
            }
            catch
            {
                // Ignore unreadable .env and continue walking upwards.
            }
            return null;
        }

        static string Normalize(string path)
        {
            return path.Trim().Replace('\\', '/').TrimEnd('/');
        }
    }
}
