using System;
using System.Collections.Generic;
using System.Linq;
using Vitech.Genesys.Client;
using Vitech.Genesys.Common;

namespace Pentateuch.Genesys.Vendor
{
    /// <summary>
    /// Reads a function's behaviour structure through the Client API and reports what
    /// it found. This is the capability the probe in Program.cs deliberately does not
    /// cover, and the one every translation depends on.
    ///
    ///   --structure --project NAME [--entity NAME] [--user U --password P]
    ///
    /// Read only. Nothing is created, changed or deleted.
    /// </summary>
    internal static class StructureProbe
    {
        public static int Run(string[] args)
        {
            Func<string, string, string> option = (name, fallback) =>
            {
                var at = Array.IndexOf(args, name);
                return at >= 0 && at + 1 < args.Length ? args[at + 1] : fallback;
            };

            var projectName = option("--project", "SAMPLE: Fast Food");
            var entityName = option("--entity", "Operate FF Restaurant");

            using (var client = new ClientModel())
            {
                var configuration = client.GetKnownRepositories().LocalRepository;
                configuration.Login(new GenesysClientCredentials(
                    option("--user", "Administrator"),
                    option("--password", "admin"),
                    AuthenticationType.GENESYS));

                var project = configuration.GetRepository().GetProject(projectName);
                if (project == null)
                {
                    Console.Error.WriteLine("no project named '" + projectName + "'");
                    return 1;
                }

                var entity = project.GetEntity(entityName, EntityDefinitionConstants.Function);
                if (entity == null)
                {
                    Console.Error.WriteLine("no Function named '" + entityName + "' in '" + projectName + "'");
                    return 1;
                }

                var structure = entity.GetStructure();
                if (structure == null)
                {
                    Console.Error.WriteLine("'" + entity.Name + "' has no structure. Only ProcessingUnits have structures.");
                    return 1;
                }

                Console.WriteLine("structure of \"" + entity.Name + "\" in \"" + projectName + "\"");
                Console.WriteLine();

                var reader = new StructureReader();
                foreach (IStructureItem item in structure.GetItems<IStructureItem>())
                    item.Accept(reader);

                Console.WriteLine();
                Console.WriteLine("counts by construct:");
                foreach (var pair in reader.Counts.OrderByDescending(p => p.Value).ThenBy(p => p.Key))
                    Console.WriteLine("  " + pair.Key.PadRight(18) + pair.Value);
                Console.WriteLine();
                Console.WriteLine("total items: " + reader.Total + ", deepest nesting: " + reader.MaxDepth);

                var unmodelled = reader.Counts.Keys.Where(k => k.EndsWith("Branch")).ToList();
                if (unmodelled.Count > 0)
                    Console.WriteLine("branch kinds present that Pentateuch.Absyn does not model: "
                                      + string.Join(", ", unmodelled));
                return 0;
            }
        }

        /// <summary>
        /// Records the tree as it prints it. The vendor's own sample implements this
        /// same interface, which is why Visitor is the pattern here rather than a choice.
        /// </summary>
        internal sealed class StructureReader : IStructureItemVisitor
        {
            public readonly Dictionary<string, int> Counts = new Dictionary<string, int>();
            public int Total;
            public int MaxDepth;

            private void Note(IStructureItem item, string kind, string detail)
            {
                var depth = Depth(item);
                if (depth > MaxDepth) MaxDepth = depth;
                Total++;
                int n;
                Counts[kind] = Counts.TryGetValue(kind, out n) ? n + 1 : 1;
                Console.WriteLine(new string(' ', depth * 3) + kind + (detail == null ? "" : ": " + detail));
            }

            private static int Depth(IStructureItem item)
            {
                return item.Owner == null ? 0 : Depth(item.Owner) + 1;
            }

            private static string NameOf(object o)
            {
                return o == null ? "(none)" : o.ToString();
            }

            public void VisitFunction(IFunctionConstruct c) { Note(c, "Function", c.GetFunction() == null ? null : c.GetFunction().Name); }
            public void VisitLoop(ILoopConstruct c) { Note(c, "Loop", null); }
            public void VisitLoopExit(ILoopExitConstruct c) { Note(c, "LoopExit", null); }
            public void VisitIterate(IIterateConstruct c) { Note(c, "Iterate", c.GetDomainSet() == null ? null : c.GetDomainSet().Name); }
            public void VisitSelect(ISelectConstruct c) { Note(c, "Select", c.Branches.Count + " branches"); }
            public void VisitParallel(IParallelConstruct c) { Note(c, "Parallel", c.Branches.Count + " branches"); }
            public void VisitReplicate(IReplicateConstruct c) { Note(c, "Replicate", c.GetDomainSet() == null ? null : c.GetDomainSet().Name); }
            public void VisitExit(IExitConstruct c) { Note(c, "Exit", c.GetExit() == null ? null : c.GetExit().Name); }

            public void VisitExitBranch(IExitBranch b) { Note(b, "ExitBranch", b.GetExit() == null ? null : b.GetExit().Name); }
            public void VisitKillStatusBranch(IKillStatusBranch b) { Note(b, "KillStatusBranch", NameOf(b.Owner)); }
            public void VisitSelectionBranch(ISelectionBranch b) { Note(b, "SelectionBranch", NameOf(b.Owner)); }
            public void VisitStructureBranch(IStructureBranch b) { Note(b, "StructureBranch", b.Owner == null ? "MAIN" : b.Owner.ToString()); }
        }
    }
}
