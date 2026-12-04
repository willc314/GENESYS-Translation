using System;
using System.Collections.Generic;
using System.Linq;
using Vitech.Genesys.Client;
using Vitech.Genesys.Common;

namespace GenesysSchemaCheck
{
    /// <summary>
    /// Reads a GENESYS project's schema and reports, for each entity class the
    /// Translation Tool needs, whether it can be reached by its definition and
    /// whether it can be reached by name.
    ///
    /// Written to answer one question. CM-2 requires the tool to work from the
    /// schema the project actually defines, because C-7 holds that a project may
    /// alias its classes. V-13 is the verification test. 
    ///
    /// Read only.
    /// </summary>
    internal static class Program
    {
        private const string Usage =
@"GENESYS schema probe

  GenesysSchemaCheck --project NAME [--user U] [--password P] [--class X]... [--all]

  --class X   a class to report on, repeatable. Defaults to the five the
              Translation Tool uses.
  --all       also list every class the schema defines.

Read only.";

        private static readonly string[] ToolClasses = { "Function", "Exit", "State", "Transition", "DomainSet" };

        private static int Main(string[] args)
        {
            if (args.Length == 0 || args.Contains("--help") || args.Contains("-h"))
            {
                Console.WriteLine(Usage);
                return args.Length == 0 ? 2 : 0;
            }

            try { return Run(args); }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message);
                for (var inner = ex.InnerException; inner != null; inner = inner.InnerException)
                    Console.Error.WriteLine("  caused by " + inner.GetType().Name + ": " + inner.Message);
                return 1;
            }
        }

        private static int Run(string[] args)
        {
            var projectName = Option(args, "--project", null);
            if (projectName == null) { Console.Error.WriteLine("--project is required."); return 2; }

            var classes = Options(args, "--class").ToArray();
            if (classes.Length == 0) classes = ToolClasses;

            using (var client = new ClientModel())
            {
                var configuration = client.GetKnownRepositories().LocalRepository;
                // Do not gate on configuration.Status here: it reads Unknown immediately
                // after a successful login, and Vitech's own samples go straight on.
                configuration.Login(new GenesysClientCredentials(
                    Option(args, "--user", "Administrator"),
                    Option(args, "--password", "admin"),
                    AuthenticationType.GENESYS));

                var project = configuration.GetRepository().GetProject(projectName);
                if (project == null) { Console.Error.WriteLine("No project named '" + projectName + "'."); return 1; }

                var schema = project.Schema;
                Console.WriteLine("project            " + projectName);
                Console.WriteLine("base schema        " + schema.BaseSchemaName + " " + schema.BaseSchemaVersion);
                Console.WriteLine("unique names       " + project.UniqueEntityNames);
                Console.WriteLine();

                var renamedOrAliased = new List<string>();
                var reachableByName = new List<string>();
                var reachableByDefinition = new List<string>();

                foreach (var name in classes)
                {
                    Console.WriteLine(name);

                    var id = DefinitionId(name);
                    if (id == null)
                    {
                        Console.WriteLine("   the Client API has no definition constant for this class");
                        Console.WriteLine();
                        continue;
                    }

                    string shown = null;
                    var byDefinition = "no";
                    try
                    {
                        // var, not the interface: the right GetFolder overload is then chosen
                        // without this file depending on which vendor namespace declares it.
                        var definition = schema.GetEntityDefinition(id.Value);
                        if (definition == null)
                        {
                            Console.WriteLine("   the schema does not define it");
                            Console.WriteLine();
                            continue;
                        }

                        var current = Text(definition, "Name");
                        var alias = Text(definition, "Alias");
                        shown = string.IsNullOrEmpty(alias) ? current : alias;

                        Console.WriteLine("   definition       resolves by id");
                        Console.WriteLine("   name             " + current
                                          + (current != name ? "   (renamed from " + name + ")" : ""));
                        Console.WriteLine("   alias            " + (string.IsNullOrEmpty(alias) ? "none" : alias));
                        var essential = Text(definition, "IsEssential") ?? Text(definition, "Essential");
                        if (essential != null)
                            Console.WriteLine("   essential        " + essential
                                              + ("True".Equals(essential, StringComparison.OrdinalIgnoreCase)
                                                 ? "   (cannot be renamed; can still be aliased)" : "   (can be renamed)"));

                        try { byDefinition = project.GetFolder(definition) != null ? "yes" : "no"; }
                        catch (Exception folderFailed) { byDefinition = folderFailed.GetType().Name; }
                    }
                    catch (Exception ex) { Console.WriteLine("   definition       " + ex.GetType().Name); }

                    var byName = FolderByName(project, name);
                    Line("folder by id", byDefinition, null);
                    Line("folder by name", byName, "('" + name + "')");
                    if (shown != null && shown != name)
                    {
                        Line("folder as shown", FolderByName(project, shown), "('" + shown + "')");
                        renamedOrAliased.Add(name);
                    }
                    if (byDefinition == "yes") reachableByDefinition.Add(name);
                    if (byName == "yes") reachableByName.Add(name);
                    Console.WriteLine();
                }

                if (args.Contains("--all"))
                {
                    var all = schema.GetAllEntityDefinitions().Cast<object>().Select(d => Text(d, "Name")).ToList();
                    Console.WriteLine("the schema defines " + all.Count + " classes:");
                    foreach (var name in all.OrderBy(x => x, StringComparer.Ordinal)) Console.WriteLine("   " + name);
                    Console.WriteLine();
                }

                Report(classes, renamedOrAliased, reachableByName, reachableByDefinition);
                return 0;
            }
        }

        /// <summary>States what the run measured, so the output explains itself.</summary>
        private static void Report(string[] asked, List<string> changed, List<string> byName, List<string> byDefinition)
        {
            if (changed.Count == 0)
            {
                Console.WriteLine("Every class is shown under its base-schema name here, so both lookups");
                Console.WriteLine("work and this project cannot tell them apart. Alias or rename one and");
                Console.WriteLine("run this again.");
                return;
            }

            Console.WriteLine("Shown under another name: " + string.Join(", ", changed) + ".");
            var lostByName = changed.Where(c => !byName.Contains(c)).ToList();
            var keptByDefinition = changed.Where(byDefinition.Contains).ToList();

            if (lostByName.Count > 0)
            {
                Console.WriteLine("Looking those up by their base-schema name fails: "
                                  + string.Join(", ", lostByName) + ".");
                Console.WriteLine("GetFolder(string) matches what the project shows a class as, not the name");
                Console.WriteLine("in the base schema. Vitech's documentation states the opposite.");
            }
            if (keptByDefinition.Count == changed.Count)
            {
                Console.WriteLine("Looking them up by their definition works for all of them, so the");
                Console.WriteLine("tool can address classes by definition instead of by name.");
            }
            Console.WriteLine();
            Console.WriteLine(byDefinition.Count + " of " + asked.Length + " reachable by definition, "
                              + byName.Count + " of " + asked.Length + " reachable by name.");
        }

        /// <summary>
        /// One labelled line, the value starting at the same column as the block above
        /// it whatever the class is called.
        /// </summary>
        private static void Line(string label, string value, string note)
        {
            Console.WriteLine("   " + label + new string(' ', Math.Max(1, 17 - label.Length))
                              + value + (note == null ? "" : new string(' ', Math.Max(1, 7 - value.Length)) + note));
        }

        private static Guid? DefinitionId(string className)
        {
            var field = typeof(EntityDefinitionConstants).GetField(className);
            if (field == null || field.FieldType != typeof(Guid)) return null;
            return (Guid)field.GetValue(null);
        }

        private static string FolderByName(IProject project, string name)
        {
            try { return project.GetFolder(name) != null ? "yes" : "no"; }
            catch (Exception ex) { return ex.GetType().Name; }
        }

        /// <summary>
        /// A property by reflection, null when the type has not got it. Which base
        /// interface of IEntityDefinition declares Name, Alias and the essential flag
        /// is not documented, and this must not fail to compile over it.
        /// </summary>
        private static string Text(object o, string property)
        {
            if (o == null) return null;
            var found = o.GetType().GetProperty(property);
            if (found == null) return null;
            try { return Convert.ToString(found.GetValue(o, null)); }
            catch (Exception) { return null; }
        }

        private static string Option(string[] args, string name, string fallback)
        {
            var at = Array.IndexOf(args, name);
            return at >= 0 && at + 1 < args.Length ? args[at + 1] : fallback;
        }

        private static IEnumerable<string> Options(string[] args, string name)
        {
            for (var i = 0; i < args.Length - 1; i++)
                if (args[i] == name) yield return args[i + 1];
        }
    }
}
