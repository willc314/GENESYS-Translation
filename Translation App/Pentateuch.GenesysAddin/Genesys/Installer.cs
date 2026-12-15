using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Pentateuch.Genesys;
using Vitech.Genesys.Client;
using Vitech.Genesys.Common;

namespace Pentateuch.GenesysAddin
{
    /// <summary>
    /// Puts the panel into GENESYS, or takes it out: a script folder "Pentateuch"
    /// with the script ScriptSource in it, and a "Pentateuch" group on the user's
    /// custom ribbon whose button runs that script. Installing again replaces both,
    /// so it is also how the script is pointed at a new build. Custom ribbon
    /// commands belong to a user, so the button appears for the user the installer
    /// logs in as.
    /// </summary>
    internal static class Installer
    {
        private const string FolderName = "Pentateuch";
        private const string GroupName = "Pentateuch";
        private const string CommandName = "Pentateuch";

        public static int Run(string[] args)
        {
            var install = args.Contains("--install");
            var user = Program.Option(args, "--user") ?? "Administrator";
            var password = Program.Option(args, "--password") ?? "admin";

            using (var client = new ClientModel())
            {
                var configuration = client.GetKnownRepositories().LocalRepository;
                try
                {
                    configuration.Login(new GenesysClientCredentials(user, password, AuthenticationType.GENESYS));
                }
                catch (Exception ex)
                {
                    throw new RepositoryException("could not log in to GENESYS as '" + user + "': " + ex.Message
                        + " (pass --user and --password if they are not GENESYS's defaults)", ex);
                }
                try
                {
                    var repository = configuration.GetRepository();
                    RemoveCommand(repository);
                    RemoveScripts(repository);
                    if (!install)
                    {
                        Console.WriteLine("Removed the Pentateuch script and its ribbon button for '" + user + "'.");
                        return 0;
                    }

                    var addinFolder = Path.GetDirectoryName(typeof(Installer).Assembly.Location);
                    var translator = Path.GetFullPath(Program.Option(args, "--translator") ?? PanelLauncher.DefaultTranslator());
                    if (!File.Exists(translator))
                        Console.WriteLine("Warning: no translator at " + translator + ". Build it, or set the path in the panel.");

                    var script = new Script(ScriptSource.ScriptName, ScriptType.Report, ScriptLanguageType.csharp);
                    script.Add(References(GenesysFolder(args), addinFolder));
                    script.Add(new ScriptText(ScriptSource.ScriptName + ".cs", ScriptSource.For(addinFolder, translator)));
                    script.Description = new Text("Opens the Pentateuch panel: translations between code and this project's behaviour models.");
                    var created = repository.CreateScript(script, Folder(repository), "Opens the Pentateuch panel.");

                    AddCommand(repository, created);
                    Console.WriteLine("Installed for '" + user + "'.");
                    Console.WriteLine("  script  " + FolderName + "\\" + created.Name + "  (id " + created.Id + ", script id " + created.Script.Id + ")");
                    Console.WriteLine("  panel   " + addinFolder);
                    Console.WriteLine("  translator " + translator);
                    Console.WriteLine("In GENESYS, the Pentateuch button is on the Custom ribbon tab. If it is not there yet, restart GENESYS.");
                    return 0;
                }
                finally
                {
                    try { configuration.Logout(); }
                    catch (Exception) { }
                }
            }
        }

        private static string GenesysFolder(string[] args)
        {
            var given = Program.Option(args, "--genesys") ?? Environment.GetEnvironmentVariable("GenesysInstallDir");
            if (!string.IsNullOrEmpty(given) && File.Exists(Path.Combine(given, "Vitech.Genesys.Client.dll"))) return given;
            var standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Vitech", "GENESYS 2026 University Edition");
            if (File.Exists(Path.Combine(standard, "Vitech.Genesys.Client.dll"))) return standard;
            return Path.GetDirectoryName(typeof(IProject).Assembly.Location);
        }

        private static List<ModuleReference> References(string genesys, string addin)
        {
            return new List<ModuleReference>
            {
                new ModuleReference("System", typeof(Uri).Assembly.Location),
                new ModuleReference("System.Core", typeof(Enumerable).Assembly.Location),
                new ModuleReference("Vitech.Genesys.Common", Path.Combine(genesys, "Vitech.Genesys.Common.dll")),
                new ModuleReference("Vitech.Genesys.Client", Path.Combine(genesys, "Vitech.Genesys.Client.dll")),
                new ModuleReference("Pentateuch.GenesysAddin", Path.Combine(addin, "Pentateuch.GenesysAddin.exe")),
            };
        }

        private static IEnumerable<IRepositoryFolder> AllFolders(IEnumerable<IRepositoryFolder> folders)
        {
            foreach (var folder in folders)
            {
                yield return folder;
                foreach (var child in AllFolders(folder.GetChildren())) yield return child;
            }
        }

        private static IRepositoryFolder FindFolder(Repository repository)
        {
            return AllFolders(repository.GetRootRepositoryFolders())
                .FirstOrDefault(f => !f.IsReportFolder && f.Name == FolderName);
        }

        private static IRepositoryFolder Folder(Repository repository)
        {
            var found = FindFolder(repository);
            if (found != null) return found;
            var scripts = repository.GetRootRepositoryFolders().FirstOrDefault(f => !f.IsReportFolder && f.Name == "Scripts");
            return scripts != null ? repository.CreateRepositoryFolder(FolderName, scripts) : repository.CreateRepositoryFolder(FolderName);
        }

        private static void RemoveScripts(Repository repository)
        {
            var folder = FindFolder(repository);
            if (folder == null) return;
            foreach (var script in folder.GetChildScripts().ToList())
                if (script.Name == ScriptSource.ScriptName) script.Delete();
        }

        private static void RemoveCommand(Repository repository)
        {
            var commands = repository.CurrentUser.GetCommands();
            var groups = commands.Groups.Where(g => g.Name == GroupName).ToList();
            if (groups.Count == 0) return;
            commands.BeginEdit();
            foreach (var group in groups) commands.Groups.Remove(group);
            commands.EndEdit();
            commands.Update();
        }

        private static void AddCommand(Repository repository, IReportScript script)
        {
            var commands = repository.CurrentUser.GetCommands();
            commands.BeginEdit();
            var group = new UserCommandGroup { Name = GroupName };
            if (group.Commands == null) group.Commands = new List<UserCommand>();
            group.Commands.Add(new UserCommand
            {
                Name = CommandName,
                Type = UserCommandType.ExecuteScript,
                ExecutionScriptId = script.Id
            });
            commands.Groups.Add(group);
            commands.EndEdit();
            commands.Update();
        }
    }
}
