using System;
using System.Linq;
using System.Windows.Forms;
using Pentateuch.Genesys;
using Pentateuch.Genesys.Fake;

namespace Pentateuch.GenesysAddin
{
    /// <summary>
    /// The add-in run as a program of its own, outside GENESYS.
    ///
    ///   Pentateuch.GenesysAddin.exe --install [--user U --password P] [--translator PATH] [--genesys DIR]
    ///       add the Pentateuch script and its button on GENESYS's custom ribbon, for user U
    ///   Pentateuch.GenesysAddin.exe --uninstall [--user U --password P]
    ///       take them out again
    ///   Pentateuch.GenesysAddin.exe --fake [--store FILE] [--translator PATH]
    ///       the panel on the in-memory stand-in: everything but GENESYS itself
    /// </summary>
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                if (args.Contains("--install") || args.Contains("--uninstall"))
                {
#if GENESYS
                    return Installer.Run(args);
#else
                    throw new RepositoryException("--install and --uninstall need a build with GenesysInstallDir set.");
#endif
                }
                if (args.Contains("--fake"))
                {
                    var store = Option(args, "--store");
                    using (var repository = store != null ? InMemoryGenesysRepository.OpenFile(store) : new InMemoryGenesysRepository())
                    {
                        repository.Connect("", "");
                        repository.OpenProject("fake");
                        PanelLauncher.Run(repository, "fake", null, Option(args, "--translator") ?? PanelLauncher.DefaultTranslator());
                    }
                    return 0;
                }
                MessageBox.Show(
                    "This is the Pentateuch panel for GENESYS. It opens from the Pentateuch button on GENESYS's custom ribbon.\n\n"
                    + "To add that button, run:\n    Pentateuch.GenesysAddin.exe --install\n\n"
                    + "To try the panel without GENESYS, run:\n    Pentateuch.GenesysAddin.exe --fake",
                    "Pentateuch", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 2;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Pentateuch.GenesysAddin: " + ex.Message);
                for (var inner = ex.InnerException; inner != null; inner = inner.InnerException)
                    Console.Error.WriteLine("  caused by " + inner.GetType().Name + ": " + inner.Message);
                return 1;
            }
        }

        internal static string Option(string[] args, string name)
        {
            var at = Array.IndexOf(args, name);
            return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
        }
    }
}
