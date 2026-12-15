using System;
using System.Collections.Generic;
using System.Linq;
using Vitech.Genesys.Client;
using Vitech.Genesys.Common;

namespace Pentateuch.Genesys.Vendor
{
    /// <summary>
    /// Builds a behaviour structure through the Client API, reads it back, then removes
    /// everything it made. This is the capability A-1 does not yet cover and that every
    /// translation depends on.
    ///
    ///   --write-structure --project NAME [--user U --password P] [--keep]
    ///
    /// Creates four Function entities named "Pentateuch wsp ..." and deletes them again
    /// unless --keep is given. Use a scratch project.
    /// </summary>
    internal static class WriteStructureProbe
    {
        public static int Run(string[] args)
        {
            Func<string, string, string> option = (name, fallback) =>
            {
                var at = Array.IndexOf(args, name);
                return at >= 0 && at + 1 < args.Length ? args[at + 1] : fallback;
            };
            var projectName = option("--project", "ScratchProject");
            var keep = args.Contains("--keep");
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var made = new List<IEntity>();

            using (var client = new ClientModel())
            {
                var configuration = client.GetKnownRepositories().LocalRepository;
                configuration.Login(new GenesysClientCredentials(
                    option("--user", "Administrator"), option("--password", "admin"),
                    AuthenticationType.GENESYS));

                var project = configuration.GetRepository().GetProject(projectName);
                if (project == null) { Console.Error.WriteLine("no project named '" + projectName + "'"); return 1; }

                var folder = project.GetFolder("Function");
                Func<string, IEntity> make = suffix =>
                {
                    var e = project.CreateEntity(folder, "Pentateuch wsp " + suffix + " " + stamp);
                    made.Add(e);
                    return e;
                };

                try
                {
                    Console.WriteLine("1. create the owning Function and three others to place in it");
                    var root = make("ROOT");
                    var one = make("one");
                    var two = make("two");
                    var inner = make("inner");

                    Console.WriteLine("2. get its structure");
                    var structure = root.GetStructure();
                    if (structure == null)
                    {
                        Console.Error.WriteLine("   a newly created Function has no structure object. "
                                                + "Writing a structure needs a different starting point.");
                        return 1;
                    }
                    Console.WriteLine("   structure obtained, IsEmpty = " + structure.IsEmpty);

                    var main = structure.MainBranch;
                    if (main == null) { Console.Error.WriteLine("   MainBranch was null."); return 1; }

                    Console.WriteLine("3. add two functions in sequence to the main branch");
                    main.AddFunction(one);
                    main.AddFunction(two);

                    Console.WriteLine("4. add a loop, then find the branch it owns and put a function inside it");
                    var loop = main.AddLoop();
                    // ISingleBranchConstruct exposes its branch through a generic interface the
                    // reflection dump did not expand, so locate it by ownership instead.
                    var loopBranch = structure.GetItems<IStructureItem>()
                        .OfType<IStructureBranch>()
                        .FirstOrDefault(b => ReferenceEquals(b.Owner, loop));
                    if (loopBranch == null)
                    {
                        Console.WriteLine("   no branch found under the loop; nesting not attempted");
                    }
                    else
                    {
                        loopBranch.AddFunction(inner);
                        Console.WriteLine("   nested one function inside the loop's branch");
                    }

                    Console.WriteLine();
                    Console.WriteLine("5. read it back");
                    structure.RefreshAll();
                    var reader = new StructureProbe.StructureReader();
                    foreach (IStructureItem item in structure.GetItems<IStructureItem>())
                        item.Accept(reader);

                    Console.WriteLine();
                    var functions = reader.Counts.ContainsKey("Function") ? reader.Counts["Function"] : 0;
                    var loops = reader.Counts.ContainsKey("Loop") ? reader.Counts["Loop"] : 0;
                    var expected = loopBranch == null ? 2 : 3;
                    var ok = functions == expected && loops == 1;
                    Console.WriteLine(ok
                        ? "A-1 extends to writing behaviour structure: " + functions + " functions and "
                          + loops + " loop read back as written."
                        : "Read back " + functions + " functions and " + loops + " loop; expected "
                          + expected + " and 1.");
                    return ok ? 0 : 1;
                }
                finally
                {
                    if (keep)
                    {
                        Console.WriteLine();
                        Console.WriteLine("--keep given, leaving " + made.Count + " entities in '" + projectName + "'.");
                    }
                    else
                    {
                        Console.WriteLine();
                        Console.Write("cleaning up " + made.Count + " entities... ");
                        var failed = 0;
                        for (var i = made.Count - 1; i >= 0; i--)
                        {
                            try { made[i].Delete(); }
                            catch (Exception ex) { failed++; Console.Write("[" + ex.GetType().Name + "] "); }
                        }
                        Console.WriteLine(failed == 0 ? "done." : failed + " could not be deleted; remove them by hand.");
                    }
                }
            }
        }
    }
}
