#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using Pentateuch.Absyn.Behaviour;

namespace Pentateuch.Absyn.Transforms
{
    /// <summary>
    /// Indented outline of a behaviour. Used when a change set is shown for review
    /// (CM-3.1), in logs (NFR-7) and as the expected output of tests. A visitor,
    /// so a new construct cannot be added without deciding how it prints.
    /// </summary>
    public sealed class BehaviourPrinter : IStructureItemVisitor<bool>
    {
        private readonly BehaviourModel model;
        private readonly StringBuilder text = new StringBuilder();
        private int depth;

        public BehaviourPrinter(BehaviourModel model = null)
        {
            this.model = model;
        }

        public static string Print(Branch root, BehaviourModel model = null)
        {
            var printer = new BehaviourPrinter(model);
            printer.Items(root);
            return printer.text.ToString().TrimEnd('\n');
        }

        /// <summary>Every decomposed function of the model, the root first.</summary>
        public static string Print(BehaviourModel model)
        {
            var sb = new StringBuilder();
            foreach (var f in model.Functions)
            {
                if (f.Origin == FunctionOrigin.Action) continue;
                sb.Append(f.Name).Append(" [").Append(StatusText(f.Status)).Append("]\n");
                if (f.Decomposition == null) continue;
                foreach (var line in Print(f.Decomposition, model).Split('\n'))
                    sb.Append("  ").Append(line).Append('\n');
            }
            return sb.ToString().TrimEnd('\n');
        }

        private static string StatusText(DecompositionStatus status)
        {
            switch (status)
            {
                case DecompositionStatus.Decomposed: return "decomposed";
                case DecompositionStatus.BeyondDepth: return "beyond the chosen depth";
                case DecompositionStatus.NotReducible: return "not reducible, see report";
                case DecompositionStatus.External: return "no source";
                default: return "leaf";
            }
        }

        private void Emit(string line)
        {
            text.Append(' ', depth * 2).Append(line).Append('\n');
        }

        private void Items(Branch branch)
        {
            foreach (var item in branch.Items) item.Accept(this);
        }

        private void Nested(Branch branch)
        {
            depth++;
            if (branch.Items.Count == 0) Emit("(nothing)");
            Items(branch);
            depth--;
        }

        // The constructs print their own branches, with the headings that suit each. A
        // branch reached through the visitor prints its items where it stands.
        public bool VisitStructureBranch(StructureBranch branch) { Items(branch); return true; }
        public bool VisitSelectionBranch(SelectionBranch branch) { Items(branch); return true; }
        public bool VisitKillStatusBranch(KillStatusBranch branch) { Items(branch); return true; }
        public bool VisitExitBranch(ExitBranch branch) { Items(branch); return true; }

        public bool VisitFunction(FunctionItem item)
        {
            var definition = model != null ? model.Find(item.FunctionId) : null;
            var name = definition != null ? definition.Name : item.FunctionId;
            var suffix = "";
            if (definition != null && definition.Origin != FunctionOrigin.Action
                && (definition.Status != DecompositionStatus.Leaf || item.IsRecursiveReference))
                suffix = "  -> " + StatusText(definition.Status) + (item.IsRecursiveReference ? " (recursive)" : "");
            Emit("Function: " + name + suffix);
            return true;
        }

        public bool VisitSelect(SelectItem item)
        {
            Emit("Select: " + item.Condition);
            depth++;
            foreach (var branch in item.Alternatives)
            {
                Emit("[" + branch.Annotation + "]");
                Nested(branch);
            }
            depth--;
            return true;
        }

        public bool VisitParallel(ParallelItem item)
        {
            Emit("Parallel");
            depth++;
            foreach (var branch in item.Lanes)
            {
                Emit("branch");
                Nested(branch);
            }
            depth--;
            return true;
        }

        public bool VisitLoop(LoopItem item)
        {
            Emit("Loop: " + item.Annotation);
            Nested(item.Body);
            return true;
        }

        public bool VisitLoopExit(LoopExitItem item)
        {
            Emit("Loop Exit");
            return true;
        }

        public bool VisitIterate(IterateItem item)
        {
            Emit("Iterate: " + item.Domain);
            Nested(item.Body);
            return true;
        }

        public bool VisitReplicate(ReplicateItem item)
        {
            Emit("Replicate: " + item.Domain);
            Nested(item.Body);
            return true;
        }

        public bool VisitExit(ExitItem item)
        {
            Emit("Exit: " + item.Name);
            return true;
        }
    }
}
