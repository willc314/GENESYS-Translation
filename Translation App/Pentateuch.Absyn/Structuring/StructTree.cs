#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pentateuch.Absyn.Structuring
{
    /// <summary>
    /// The reduction of a control flow graph, with one anchor per basic block. This
    /// is the form the validator checks, Lowering turns it into the construct set
    /// of C-11.
    /// </summary>
    public abstract class StructNode
    {
    }

    /// <summary>A block with a single way on.</summary>
    public sealed class ActionNode : StructNode
    {
        public ActionNode(string block) { Block = block; }
        public string Block { get; }
    }

    public sealed class SelectBranch
    {
        public SelectBranch(string label, List<StructNode> items)
        {
            Label = label;
            Items = items;
        }

        public string Label { get; }
        public List<StructNode> Items { get; set; }
    }

    /// <summary>A block that ends in a decision, with one branch per way on.</summary>
    public sealed class SelectNode : StructNode
    {
        public SelectNode(string block)
        {
            Block = block;
            Branches = new List<SelectBranch>();
        }

        public string Block { get; }
        public List<SelectBranch> Branches { get; }
    }

    public sealed class LoopNode : StructNode
    {
        public LoopNode(string header, List<StructNode> body)
        {
            Header = header;
            Body = body;
        }

        public string Header { get; }
        public List<StructNode> Body { get; }
    }

    public sealed class IterateNode : StructNode
    {
        public IterateNode(string header, string eachLabel, string doneLabel, List<StructNode> body)
        {
            Header = header;
            EachLabel = eachLabel;
            DoneLabel = doneLabel;
            Body = body;
        }

        public string Header { get; }
        public string EachLabel { get; }
        public string DoneLabel { get; }
        public List<StructNode> Body { get; }
    }

    /// <summary>Loop Exit.</summary>
    public sealed class BreakNode : StructNode
    {
    }

    /// <summary>Exit, after the return block it belongs to.</summary>
    public sealed class ExitNode : StructNode
    {
        public ExitNode(string block) { Block = block; }
        public string Block { get; }
    }

    /// <summary>
    /// The check that stands between the reducer and the output. It works out the
    /// control flow a tree stands for, without reference to how the tree was built,
    /// and compares it with the graph edge for edge.
    /// </summary>
    public static class StructureValidator
    {
        private sealed class Invalid : Exception
        {
            public Invalid(string message) : base(message) { }
        }

        public struct DerivedEdge
        {
            public string Source;
            public string Target;
            public string Label;
        }

        private sealed class Walker
        {
            public readonly List<DerivedEdge> Edges = new List<DerivedEdge>();
            public readonly List<string> Blocks = new List<string>();
            public bool AllowExitInLoop;

            /// <summary>The block control arrives at when it reaches seq[i].</summary>
            public string First(List<StructNode> seq, int i, string next, string breakTarget, bool inLoop)
            {
                if (i >= seq.Count) return next;
                var item = seq[i];
                var action = item as ActionNode;
                if (action != null) return action.Block;
                var select = item as SelectNode;
                if (select != null) return select.Block;
                var loop = item as LoopNode;
                if (loop != null) return loop.Header;
                var iterate = item as IterateNode;
                if (iterate != null) return iterate.Header;
                if (item is BreakNode)
                {
                    if (!inLoop) throw new Invalid("Loop Exit outside a Loop");
                    return breakTarget;
                }
                if (item is ExitNode) return FlowGraph.Exit;
                throw new Invalid("unknown item");
            }

            public void Walk(List<StructNode> seq, string next, string breakTarget, bool inLoop, int depth)
            {
                for (var i = 0; i < seq.Count; i++)
                {
                    var item = seq[i];
                    var nx = First(seq, i + 1, next, breakTarget, inLoop);
                    var action = item as ActionNode;
                    var select = item as SelectNode;
                    var loop = item as LoopNode;
                    var iterate = item as IterateNode;
                    if (action != null)
                    {
                        Blocks.Add(action.Block);
                        Edges.Add(new DerivedEdge { Source = action.Block, Target = nx, Label = null });
                    }
                    else if (select != null)
                    {
                        Blocks.Add(select.Block);
                        foreach (var branch in select.Branches)
                        {
                            Edges.Add(new DerivedEdge
                            {
                                Source = select.Block,
                                Target = First(branch.Items, 0, nx, breakTarget, inLoop),
                                Label = branch.Label
                            });
                            Walk(branch.Items, nx, breakTarget, inLoop, depth);
                        }
                    }
                    else if (loop != null)
                    {
                        if (loop.Body.Count == 0 || First(loop.Body, 0, null, null, false) != loop.Header)
                            throw new Invalid("loop body does not start at its header");
                        Walk(loop.Body, loop.Header, nx, true, depth + 1);
                    }
                    else if (iterate != null)
                    {
                        Blocks.Add(iterate.Header);
                        Edges.Add(new DerivedEdge
                        {
                            Source = iterate.Header,
                            Target = First(iterate.Body, 0, iterate.Header, null, false),
                            Label = iterate.EachLabel
                        });
                        Edges.Add(new DerivedEdge { Source = iterate.Header, Target = nx, Label = iterate.DoneLabel });
                        Walk(iterate.Body, iterate.Header, null, false, depth + 1);
                    }
                    else if (item is BreakNode || item is ExitNode)
                    {
                        if (i != seq.Count - 1) throw new Invalid("construct after a Loop Exit or Exit");
                        if (item is ExitNode && depth > 0 && !AllowExitInLoop) throw new Invalid("Exit inside a Loop");
                    }
                    else
                    {
                        throw new Invalid("unknown item");
                    }
                }
            }
        }

        /// <summary>The control flow tree stands for.</summary>
        public static List<DerivedEdge> DeriveEdges(List<StructNode> tree, bool allowExitInLoop,
            out List<string> blocks, out string entry)
        {
            var walker = new Walker { AllowExitInLoop = allowExitInLoop };
            entry = walker.First(tree, 0, FlowGraph.Exit, null, false);
            walker.Walk(tree, FlowGraph.Exit, null, false, 0);
            blocks = walker.Blocks;
            return walker.Edges;
        }

        /// <summary>
        /// Null when the tree stands for exactly the control flow of the graph,
        /// otherwise why not.
        /// </summary>
        public static string Validate(List<StructNode> tree, FlowGraph g, bool allowExitInLoop)
        {
            List<DerivedEdge> edges;
            List<string> blocks;
            string entry;
            try
            {
                edges = DeriveEdges(tree, allowExitInLoop, out blocks, out entry);
            }
            catch (Invalid ex)
            {
                return ex.Message;
            }
            if (entry != g.Entry) return "entry is " + entry + ", expected " + g.Entry;
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var b in blocks)
            {
                int n;
                counts.TryGetValue(b, out n);
                counts[b] = n + 1;
            }
            var twice = counts.Where(p => p.Value > 1).Select(p => p.Key).ToList();
            if (twice.Count > 0) return "blocks placed more than once: " + string.Join(", ", twice);
            var missing = g.Blocks.Where(b => !counts.ContainsKey(b.Id)).Select(b => b.Id).ToList();
            if (missing.Count > 0) return "blocks not placed: " + string.Join(", ", missing);

            Func<string, string, string, string> key = (source, target, label) =>
            {
                var kind = g.Block(source).Kind;
                var shown = kind == BlockKind.Branch || kind == BlockKind.Iterate ? label : null;
                return source + "\n" + target + "\n" + (shown ?? "\0");
            };
            var want = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var e in g.Edges)
            {
                var k = key(e.Source, e.Target, e.Label);
                int n;
                want.TryGetValue(k, out n);
                want[k] = n + 1;
            }
            foreach (var e in edges)
            {
                var k = key(e.Source, e.Target, e.Label);
                int n;
                if (!want.TryGetValue(k, out n) || n == 0)
                    return "edges differ: the tree has " + e.Source + " -> " + e.Target + " [" + e.Label + "], the graph does not";
                want[k] = n - 1;
            }
            var left = want.Where(p => p.Value > 0).Select(p => p.Key.Replace("\n", " ").Replace("\0", "")).ToList();
            if (left.Count > 0) return "edges differ: the tree lacks " + string.Join("; ", left);
            return null;
        }
    }

    /// <summary>
    /// Passes that change how a tree reads without changing the control flow it
    /// stands for.
    /// </summary>
    public static class Presentation
    {
        private static bool OwnBreak(List<StructNode> seq)
        {
            foreach (var item in seq)
            {
                if (item is BreakNode) return true;
                var select = item as SelectNode;
                if (select != null && select.Branches.Any(b => OwnBreak(b.Items))) return true;
            }
            return false;
        }

        /// <summary>True when control never runs off the end of the sequence.</summary>
        public static bool Terminated(List<StructNode> seq)
        {
            if (seq.Count == 0) return false;
            var last = seq[seq.Count - 1];
            if (last is BreakNode || last is ExitNode) return true;
            var select = last as SelectNode;
            if (select != null) return select.Branches.All(b => Terminated(b.Items));
            var loop = last as LoopNode;
            if (loop != null) return !OwnBreak(loop.Body);
            return false;
        }

        private static bool SimpleExit(List<StructNode> seq)
        {
            return Terminated(seq) && seq.All(i => i is ActionNode || i is BreakNode || i is ExitNode);
        }

        /// <summary>Leaves at once: nothing but the Loop Exit or Exit itself.</summary>
        private static bool Bare(List<StructNode> seq, FlowGraph g)
        {
            return Terminated(seq) && seq.All(i =>
            {
                if (i is BreakNode || i is ExitNode) return true;
                var action = i as ActionNode;
                return action != null && g.Block(action.Block).Statements.Count == 0;
            });
        }

        /// <summary>
        /// Turns nested else-branches into guard style, in place: Select{c: [leave],
        /// else: [rest]} becomes Select{c: [leave], else: []}, rest. The two stand for
        /// the same control flow, and the second keeps a method with ten guard clauses
        /// from being nested ten deep (NFR-8).
        /// </summary>
        public static void Flatten(List<StructNode> seq, FlowGraph g)
        {
            foreach (var item in seq)
            {
                var select = item as SelectNode;
                var loop = item as LoopNode;
                var iterate = item as IterateNode;
                if (select != null)
                    foreach (var b in select.Branches) Flatten(b.Items, g);
                else if (loop != null) Flatten(loop.Body, g);
                else if (iterate != null) Flatten(iterate.Body, g);
            }
            for (var i = 0; i < seq.Count; i++)
            {
                var select = seq[i] as SelectNode;
                if (select == null || select.Branches.Count < 2) continue;
                var open = new List<int>();
                for (var k = 0; k < select.Branches.Count; k++)
                    if (!Terminated(select.Branches[k].Items)) open.Add(k);
                var hoist = -1;
                if (open.Count == 1)
                {
                    hoist = open[0];
                }
                else if (open.Count == 0 && i == seq.Count - 1)
                {
                    // every branch leaves: the one branch that does more than leave is the main line
                    var rest = new List<int>();
                    for (var k = 0; k < select.Branches.Count; k++)
                        if (!Bare(select.Branches[k].Items, g)) rest.Add(k);
                    if (rest.Count != 1)
                    {
                        rest.Clear();
                        for (var k = 0; k < select.Branches.Count; k++)
                            if (!SimpleExit(select.Branches[k].Items)) rest.Add(k);
                    }
                    if (rest.Count == 1) hoist = rest[0];
                }
                if (hoist >= 0 && select.Branches[hoist].Items.Count > 0)
                {
                    var moved = select.Branches[hoist].Items;
                    select.Branches[hoist].Items = new List<StructNode>();
                    seq.InsertRange(i + 1, moved);
                }
            }
        }
    }
}
