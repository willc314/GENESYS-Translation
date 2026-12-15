using System;
using System.Collections.Generic;
using System.Linq;
using Pentateuch.Absyn.Behaviour;
using Pentateuch.Absyn.Schema;

namespace Pentateuch.Genesys.Vendor
{
    /// <summary>
    /// Makes a project through the adapter, uses it, and removes it again. It is the
    /// live check for creating a project: the calls behind it were found in the vendor's
    /// assembly and compile, and nothing of ours has run them against a repository.
    ///
    ///   --verify-project [--user U --password P] [--keep]
    ///
    /// The project is named "Pentateuch vsp project" and the time, so it cannot be one
    /// of yours, and it is the only project this touches. --keep leaves it in place.
    /// </summary>
    internal static class ProjectProbe
    {
        public static int Run(string[] args)
        {
            Func<string, string, string> option = (key, fallback) =>
            {
                var at = Array.IndexOf(args, key);
                return at >= 0 && at + 1 < args.Length ? args[at + 1] : fallback;
            };
            var keep = args.Contains("--keep");
            var name = "Pentateuch vsp project " + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var passed = 0;
            var failed = new List<string>();
            var created = false;

            void Report(string title, bool ok, string detail)
            {
                Console.WriteLine((ok ? "PASS  " : "FAIL  ") + title);
                if (ok) passed++;
                else failed.Add(title);
                if (!string.IsNullOrEmpty(detail))
                    foreach (var line in detail.Split('\n')) Console.WriteLine("        " + line.TrimEnd());
            }

            string Describe(Exception ex)
            {
                var text = ex.GetType().Name + ": " + ex.Message;
                for (var inner = ex.InnerException; inner != null; inner = inner.InnerException)
                    text += "\n  caused by " + inner.GetType().Name + ": " + inner.Message;
                return text;
            }

            // Each step on its own, so that one that fails says which it was and the rest still run.
            bool Step(string title, Func<bool> body, Func<string> detail = null)
            {
                try
                {
                    var ok = body();
                    Report(title, ok, detail != null ? detail() : null);
                    return ok;
                }
                catch (Exception ex)
                {
                    Report(title, false, Describe(ex));
                    return false;
                }
            }

            using (var repository = new VitechGenesysRepository())
            {
                repository.Connect(option("--user", "Administrator"), option("--password", "admin"));
                Console.WriteLine("connected");
                Console.WriteLine("the project this makes: '" + name + "'");
                Console.WriteLine();

                try
                {
                    Step("a project that does not exist is reported as not existing", () => !repository.ProjectExists(name));
                    created = Step("the project is created", () => { repository.CreateProject(name); return true; });
                    Step("it is then reported as existing", () => repository.ProjectExists(name));
                    Step("creating it a second time is refused", () =>
                    {
                        try { repository.CreateProject(name); return false; }
                        catch (RepositoryException) { return true; }
                    });

                    var opened = Step("it can be opened", () => { repository.OpenProject(name); return true; });
                    if (opened)
                    {
                        List<string> missing = null;
                        Step("its schema has every class and relation the translations need",
                            () => { missing = new SchemaMap(repository.ReadSchema()).Missing(); return missing.Count == 0; },
                            () => missing == null || missing.Count == 0 ? null : "lacks: " + string.Join(", ", missing)
                                  + "\nthe repository's default schema is not one the tool can translate into");

                        var states = new List<string>();
                        Step("what a new project already holds is read (not a pass or fail matter: States, of which the tool reads all)",
                            () => { states = repository.GetEntities(SchemaConcepts.State).Select(e => e.Name).ToList(); return true; },
                            () => states.Count == 0 ? "no State" : states.Count + " State: " + string.Join(", ", states));

                        Step("a translation's worth of work is accepted in it: two functions, a description, a structure, read back", () =>
                        {
                            var root = repository.CreateEntity(SchemaConcepts.Function, "Pentateuch vsp root");
                            var child = repository.CreateEntity(SchemaConcepts.Function, "Pentateuch vsp child");
                            repository.SetAttribute(root, SchemaConcepts.Description, "written by the project check");
                            repository.SetStructure(root, new StructureBranch(null, new StructureItem[]
                            {
                                new LoopItem("once") { Body = new StructureBranch(null, new StructureItem[] { new FunctionItem(child), new LoopExitItem() }) }
                            }));
                            var back = repository.GetStructure(root);
                            return back != null && back.Items.Count == 1 && back.Items[0] is LoopItem
                                   && repository.GetAttribute(root, SchemaConcepts.Description) == "written by the project check";
                        });
                    }
                }
                finally
                {
                    Console.WriteLine();
                    if (!created)
                    {
                        Console.WriteLine("no project was created, so there is nothing to remove.");
                    }
                    else if (keep)
                    {
                        Console.WriteLine("--keep given, leaving the project '" + name + "' in the repository.");
                    }
                    else
                    {
                        Step("the project is removed again", () => { repository.DeleteProject(name); return !repository.ProjectExists(name); },
                            () => repository.ProjectExists(name) ? "it is still there: remove '" + name + "' by hand in GENESYS" : null);
                    }
                }
            }

            Console.WriteLine();
            Console.WriteLine(passed + " passed, " + failed.Count + " failed.");
            foreach (var title in failed) Console.WriteLine("  failed: " + title);
            return failed.Count == 0 ? 0 : 1;
        }
    }
}
