using System;
using System.IO;
using UnityEngine;

namespace CGSSViewer.Assets
{
    /// <summary>
    /// Where the viewer looks for its data.
    ///
    /// Resolution order, so a downloaded cache works wherever it is dropped:
    ///   1. <c>--root &lt;path&gt;</c> on the command line
    ///   2. a folder beside the executable that already has <c>Data/bundles.bin</c>
    ///      and a <c>cache/</c> next to it -- the out-of-the-box layout
    ///   3. <c>viewer-root.txt</c> beside the executable, or in the project
    ///   4. the compiled-in default, G:/R/Aidoru
    /// </summary>
    public static class ViewerPaths
    {
        public const string DefaultRoot = "G:/R/Aidoru";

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
                if (args[i] == "--root") return args[i + 1].Replace('\\', '/').TrimEnd('/');

            // In a player Application.dataPath is <build>/CGSSViewer_Data; in the
            // Editor it is <project>/Assets.
            string here = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

            if (File.Exists(Path.Combine(here, "Data", "bundles.bin")))
                return here.Replace('\\', '/');

            foreach (var dir in new[] { here, Path.GetFullPath(Path.Combine(here, "..")) })
            {
                try
                {
                    string file = Path.Combine(dir, "viewer-root.txt");
                    if (!File.Exists(file)) continue;
                    string text = File.ReadAllText(file).Trim();
                    if (text.Length > 0) return text.TrimEnd('/', '\\');
                }
                catch
                {
                    // A missing or unreadable override just means "keep looking".
                }
            }
            return DefaultRoot;
        }
    }
}
