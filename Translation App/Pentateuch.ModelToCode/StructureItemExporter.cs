#if GENESYS
using System;
using System.IO;
using Vitech.Genesys.Client;

namespace Pentateuch.ModelToCode
{
    /// <summary>
    /// Prints each structure item of a GENESYS function, indented by nesting depth.
    /// Implements the vendor's IStructureItemVisitor so every concrete item is
    /// handled polymorphically. Taken from Vitech's StructureTraversalSample.
    /// </summary>
    public class StructureItemExporter : IStructureItemVisitor
    {
        private readonly TextWriter output;

        public StructureItemExporter(TextWriter output)
        {
            this.output = output;
        }

        /// <summary>
        /// The whole structure of a function as text, a heading and then one line per
        /// item: what the sample prints to the console. Null when the entity has no
        /// structure (only ProcessingUnits, such as functions, have one).
        /// </summary>
        public static string Describe(IEntity entity)
        {
            var structure = entity.GetStructure();
            if (structure == null) return null;
            var text = new StringWriter();
            text.WriteLine(string.Format("Structure output for entity \"{0}\"", entity.Name));
            text.WriteLine("Structure items:");
            var exporter = new StructureItemExporter(text);
            foreach (IStructureItem item in structure.GetItems<IStructureItem>())
                item.Accept(exporter);
            return text.ToString();
        }

        public void VisitExit(IExitConstruct construct)
        {
            Line(construct, "EXIT: " + construct.GetExit().Name);
        }

        public void VisitExitBranch(IExitBranch branch)
        {
            Line(branch, "EXIT BRANCH: " + branch.GetExit().Name);
        }

        public void VisitFunction(IFunctionConstruct construct)
        {
            Line(construct, "FUNCTION: " + construct.GetFunction().Name);
        }

        public void VisitIterate(IIterateConstruct construct)
        {
            Line(construct, string.Format("ITERATE: Domain Set = {0}", construct.GetDomainSet().Name));
        }

        public void VisitKillStatusBranch(IKillStatusBranch branch)
        {
            Line(branch, string.Format("{0} BRANCH: ", branch.Owner));
        }

        public void VisitLoop(ILoopConstruct construct)
        {
            Line(construct, "LOOP");
        }

        public void VisitLoopExit(ILoopExitConstruct construct)
        {
            Line(construct, "LOOP EXIT");
        }

        public void VisitParallel(IParallelConstruct construct)
        {
            Line(construct, string.Format("PARALLEL: Number of branches = {0}", construct.Branches.Count));
        }

        public void VisitReplicate(IReplicateConstruct construct)
        {
            Line(construct, string.Format("REPLICATE: Domain Set = {0}", construct.GetDomainSet().Name));
        }

        public void VisitSelect(ISelectConstruct construct)
        {
            Line(construct, string.Format("SELECT: Number of branches = {0}", construct.Branches.Count));
        }

        public void VisitSelectionBranch(ISelectionBranch branch)
        {
            Line(branch, string.Format("{0} BRANCH: ", branch.Owner));
        }

        public void VisitStructureBranch(IStructureBranch branch)
        {
            Line(branch, string.Format("{0} BRANCH: ", branch.Owner == null ? "MAIN" : branch.Owner.ToString()));
        }

        /// <summary>Writes one line, indented three spaces per owner of the item.</summary>
        private void Line(IStructureItem item, string text)
        {
            output.WriteLine(new string(' ', 3 * NumberOfOwners(item)) + text);
        }

        private static int NumberOfOwners(IStructureItem item)
        {
            return item.Owner == null ? 0 : NumberOfOwners(item.Owner) + 1;
        }
    }
}
#endif
