using System;
using System.Linq;
using Pentateuch.Genesys.Fake;

namespace Pentateuch.Genesys
{
    /// <summary>
    /// The GENESYS side as a program of its own. The translator starts it and
    /// speaks to it over standard input and output, it is not meant to be run by
    /// hand.
    ///
    ///   Pentateuch.Genesys.exe                      serve requests against the local GENESYS repository
    ///   Pentateuch.Genesys.exe --fake               serve them against an empty in-memory project (no licence)
    ///   Pentateuch.Genesys.exe --fake --store FILE  the same, with the project kept in FILE between runs
    ///   Pentateuch.Genesys.exe --probe              prove create, update and delete on a real project (risk R-1)
    ///   Pentateuch.Genesys.exe --verify-structure   write every construct through the adapter, read it back, clean up
    ///   Pentateuch.Genesys.exe --verify-project     make a project through the adapter, use it, remove it again
    ///   Pentateuch.Genesys.exe --structure          read a function's behaviour structure (read only)
    ///   Pentateuch.Genesys.exe --api                print the structure API's real signatures (no connection)
    ///   Pentateuch.Genesys.exe --write-structure    build a structure, read it back, clean up
    ///   Pentateuch.Genesys.exe --sample [PROJECT [FUNCTION]]
    ///                                               Vitech's structure traversal sample beside the same structure as
    ///                                               Pentateuch.Absyn, the run behind Section 9.5 of the design document
    /// </summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            try
            {
                if (args.Contains("--sample"))
                {
#if GENESYS
                    SampleStructureDemo.Run(args.Where(a => a != "--sample").ToArray());
                    return 0;
#else
                    throw new RepositoryException("--sample needs a build with GenesysInstallDir set.");
#endif
                }
                if (args.Contains("--verify-project"))
                {
#if GENESYS
                    return Vendor.ProjectProbe.Run(args);
#else
                    throw new RepositoryException("--verify-project needs a build with GenesysInstallDir set.");
#endif
                }
                if (args.Contains("--verify-structure"))
                {
#if GENESYS
                    return Vendor.StructureAdapterProbe.Run(args);
#else
                    throw new RepositoryException("--verify-structure needs a build with GenesysInstallDir set.");
#endif
                }
                if (args.Contains("--write-structure"))
                {
#if GENESYS
                    return Vendor.WriteStructureProbe.Run(args);
#else
                    throw new RepositoryException("--write-structure needs a build with GenesysInstallDir set.");
#endif
                }
                if (args.Contains("--api"))
                {
#if GENESYS
                    return Vendor.ApiDump.Run(args);
#else
                    throw new RepositoryException("--api needs a build with GenesysInstallDir set.");
#endif
                }
                if (args.Contains("--structure"))
                {
#if GENESYS
                    return Vendor.StructureProbe.Run(args);
#else
                    throw new RepositoryException("--structure needs a build with GenesysInstallDir set.");
#endif
                }
                if (args.Contains("--probe")) return Probe(args);
                using (var repository = Open(args))
                {
                    new HostLoop(repository).Run(Console.In, Console.Out);
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Pentateuch.Genesys: " + ex.Message);
                for (var inner = ex.InnerException; inner != null; inner = inner.InnerException)
                    Console.Error.WriteLine("  caused by " + inner.GetType().Name + ": " + inner.Message);
                return 1;
            }
        }

        private static IGenesysRepository Open(string[] args)
        {
            if (args.Contains("--fake"))
            {
                var at = Array.IndexOf(args, "--store");
                if (at < 0) return new InMemoryGenesysRepository();
                if (at + 1 >= args.Length) throw new RepositoryException("--store needs a file name.");
                return InMemoryGenesysRepository.OpenFile(args[at + 1]);
            }
#if GENESYS
            return new Vendor.VitechGenesysRepository();
#else
            throw new RepositoryException("this build has no GENESYS Client API in it. Build with GenesysInstallDir "
                + "pointing at a GENESYS installation, or run with --fake.");
#endif
        }

        /// <summary>
        /// The first thing to run on a licensed machine: one entity created, updated,
        /// related and deleted through the Client API. Assumption A-1 stands or falls
        /// here. --probe --project NAME [--user U --password P] [--class Function]
        /// </summary>
        private static int Probe(string[] args)
        {
            Func<string, string, string> option = (name, fallback) =>
            {
                var at = Array.IndexOf(args, name);
                return at >= 0 && at + 1 < args.Length ? args[at + 1] : fallback;
            };
            var className = option("--class", "Function");
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            using (var repository = Open(args))
            {
                Console.WriteLine("1. connect");
                repository.Connect(option("--user", ""), option("--password", ""));
                Console.WriteLine("2. open project");
                repository.OpenProject(option("--project", ""));
                Console.WriteLine("3. create two " + className + " entities");
                var a = repository.CreateEntity(className, "Pentateuch probe A " + stamp);
                var b = repository.CreateEntity(className, "Pentateuch probe B " + stamp);
                Console.WriteLine("   created " + a + " and " + b);
                Console.WriteLine("4. update an attribute and read it back");
                repository.SetAttribute(a, "description", "written by the probe");
                var read = repository.GetAttribute(a, "description");
                Console.WriteLine("   description = " + read);
                Console.WriteLine("5. relate them (decomposed by) and read the relationship back");
                repository.CreateRelationship("decomposed by", a, b);
                Console.WriteLine("   targets: " + string.Join(", ", repository.GetTargets(a, "decomposed by").Select(t => t.Name)));
                Console.WriteLine("6. delete both");
                repository.DeleteEntity(b);
                repository.DeleteEntity(a);
                var ok = read == "written by the probe";
                Console.WriteLine(ok ? "A-1 holds for entities and relationships on this project."
                                     : "The attribute did not read back as written.");
                Console.WriteLine("Not covered by this probe: writing a function's structure (its behaviour constructs).");
                return ok ? 0 : 1;
            }
        }
    }
}
