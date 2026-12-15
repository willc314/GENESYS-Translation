namespace Pentateuch.GenesysAddin
{
    /// <summary>
    /// The C# of the script the installer puts into GENESYS. It does as little as
    /// it can: it lets the add-in's assemblies be found in the folder they were
    /// built in, and hands the open project and the selection to AddinEntry.
    /// Written for an older C# than this project uses, because GENESYS compiles it
    /// with its own compiler.
    /// </summary>
    internal static class ScriptSource
    {
        public const string ScriptName = "PentateuchPanel";

        public static string For(string addinFolder, string translatorPath)
        {
            return Template
                .Replace("{ADDIN}", addinFolder.Replace("\"", "\"\""))
                .Replace("{TRANSLATOR}", (translatorPath ?? "").Replace("\"", "\"\""));
        }

        private const string Template = @"using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Vitech.Genesys.Client;

namespace Vitech.Genesys.Script.User
{
    // Opens the Pentateuch panel on the open project. Put here by
    //     Pentateuch.GenesysAddin.exe --install
    // Run that again to point it at a new build; do not edit the paths by hand.
    public class PentateuchPanel : MarshalByRefObject, IGenesysScript, ICommandEnablementGenesysScript
    {
        private const string AddinFolder = @""{ADDIN}"";
        private const string Translator = @""{TRANSLATOR}"";

        public bool CanExecute(ICommandEnablementScriptContext context)
        {
            return true;
        }

        public object Execute(IScriptContext context)
        {
            if (AppDomain.CurrentDomain.GetData(""Pentateuch.Resolve"") == null)
            {
                AppDomain.CurrentDomain.AssemblyResolve += Resolve;
                AppDomain.CurrentDomain.SetData(""Pentateuch.Resolve"", AddinFolder);
            }
            IList<IEntity> selected = null;
            ICommandEnablementScriptContext command = context as ICommandEnablementScriptContext;
            if (command != null) selected = command.SelectedEntities;
            return Open(context.Project, selected);
        }

        // Kept apart so that the add-in's types are looked for only once Resolve is in place.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static object Open(IProject project, IList<IEntity> selected)
        {
            return Pentateuch.GenesysAddin.AddinEntry.Run(project, selected, Translator);
        }

        private static Assembly Resolve(object sender, ResolveEventArgs e)
        {
            string name = new AssemblyName(e.Name).Name;
            string[] extensions = { "".dll"", "".exe"" };
            foreach (string extension in extensions)
            {
                string path = Path.Combine(AddinFolder, name + extension);
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        }
    }
}
";
    }
}
