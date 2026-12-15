using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Pentateuch.Genesys;

namespace Pentateuch.GenesysAddin
{
    /// <summary>Opens the panel and returns once it is closed.</summary>
    public static class PanelLauncher
    {
        private static bool stylesEnabled;

        /// <summary>
        /// Call on the thread that may use repository: inside GENESYS, the thread the
        /// script runs on. Every call the panel or the translator makes into the
        /// repository is carried back to this thread.
        /// </summary>
        public static void Run(IGenesysRepository repository, string projectName, IList<Selected> selection, string translatorPath,
            Func<string, string> structureOf = null)
        {
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                EnableStyles();
                // A window-less control, made here, to marshal calls to this thread by.
                using (var marshal = new Control())
                {
                    marshal.CreateControl();
                    var api = new ControlApiThread(marshal);
                    var bound = new ThreadBoundRepository(repository, api);
                    using (var panel = new PanelForm(bound, projectName, selection, translatorPath, OnThread(api, structureOf)))
                        panel.ShowDialog();
                }
                return;
            }

            // No message loop here: the panel gets an STA thread of its own, and this
            // thread does the GENESYS calls it is handed until the panel closes.
            var queue = new QueueApiThread();
            var thread = new Thread(() =>
            {
                try
                {
                    EnableStyles();
                    Application.Run(new PanelForm(new ThreadBoundRepository(repository, queue), projectName, selection, translatorPath, OnThread(queue, structureOf)));
                }
                finally
                {
                    queue.Stop();
                }
            }) { Name = "Pentateuch panel" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            queue.Pump();
            thread.Join();
        }

        private static Func<string, string> OnThread(ApiThread thread, Func<string, string> function)
        {
            if (function == null) return null;
            return name => thread.Invoke(() => function(name));
        }

        private static void EnableStyles()
        {
            if (stylesEnabled) return;
            stylesEnabled = true;
            try { Application.EnableVisualStyles(); }
            catch (InvalidOperationException) { }
        }

        /// <summary>
        /// Where Pentateuch.Translator.exe is when nothing better is known: beside this
        /// repository's own build of it, the newest of Release and Debug.
        /// </summary>
        public static string DefaultTranslator()
        {
            var here = Path.GetDirectoryName(typeof(PanelLauncher).Assembly.Location) ?? "";
            // Pentateuch.GenesysAddin\bin\<configuration>\net48 -> the folder that holds the projects
            var src = Path.GetFullPath(Path.Combine(here, "..", "..", "..", ".."));
            var candidates = new[] { "Release", "Debug" }
                .Select(c => Path.Combine(src, "Pentateuch.Translator", "bin", c, "net10.0", "Pentateuch.Translator.exe"))
                .Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .ToList();
            return candidates.FirstOrDefault() ?? Path.Combine(src, "Pentateuch.Translator", "bin", "Release", "net10.0", "Pentateuch.Translator.exe");
        }
    }
}
