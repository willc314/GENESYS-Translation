#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pentateuch.Absyn.Structuring
{
    public enum BlockKind
    {
        /// <summary>One unconditional successor.</summary>
        Plain,
        /// <summary>Two or more guarded successors.</summary>
        Branch,
        /// <summary>
        /// Header of a counted or for-each loop. First successor: the body. Second:
        /// after the loop.
        /// </summary>
        Iterate,
        /// <summary>Leaves the method (return, throw). Single successor: the exit.</summary>
        Return
    }

    /// <summary>What kind of source construct an edge stands for.</summary>
    public enum EdgeKind
    {
        Fallthrough,
        Branch,
        LoopBack,
        Break,
        Continue,
        Return,
        Throw,
        Goto
    }

    /// <summary>
    /// Where an edge came from in the source. Jump statements are what CA-8 reports
    /// name.
    /// </summary>
    public sealed class EdgeOrigin
    {
        public static readonly EdgeOrigin None = new EdgeOrigin(EdgeKind.Fallthrough, "", null);

        public EdgeOrigin(EdgeKind kind, string text, int? line)
        {
            Kind = kind;
            Text = text ?? "";
            Line = line;
        }

        public EdgeKind Kind { get; }
        public string Text { get; }
        public int? Line { get; }

        public bool IsJump
        {
            get
            {
                return Kind == EdgeKind.Break || Kind == EdgeKind.Continue || Kind == EdgeKind.Return
                    || Kind == EdgeKind.Throw || Kind == EdgeKind.Goto;
            }
        }

        public string Describe()
        {
            var what = Text.Length > 0 ? Text : KindName(Kind);
            return Line.HasValue ? "'" + what + "' at line " + Line.Value : "'" + what + "'";
        }

        public static string KindName(EdgeKind kind)
        {
            switch (kind)
            {
                case EdgeKind.Fallthrough: return "fallthrough";
                case EdgeKind.Branch: return "branch";
                case EdgeKind.LoopBack: return "loop-back";
                case EdgeKind.Break: return "break";
                case EdgeKind.Continue: return "continue";
                case EdgeKind.Return: return "return";
                case EdgeKind.Throw: return "throw";
                default: return "goto";
            }
        }
    }

    public sealed class FlowEdge
    {
        public FlowEdge(string source, string target, string label, EdgeOrigin origin)
        {
            Source = source;
            Target = target;
            Label = label;
            Origin = origin ?? EdgeOrigin.None;
        }

        public string Source { get; }
        public string Target { get; }
        /// <summary>Guard text shown on the branch, null on unconditional edges.</summary>
        public string Label { get; }
        public EdgeOrigin Origin { get; }
    }

    /// <summary>
    /// A run of statements with one way in at the top and one terminator at the
    /// bottom.
    /// </summary>
    public sealed class FlowBlock
    {
        public FlowBlock(string id)
        {
            Id = id;
            Statements = new List<string>();
            Calls = new List<string>();
        }

        public string Id { get; }
        public List<string> Statements { get; }
        public BlockKind Kind { get; set; }
        /// <summary>Decision text (Branch) or domain text (Iterate).</summary>
        public string Condition { get; set; }
        /// <summary>Return blocks: the name of the exit, e.g. return total.</summary>
        public string ExitName { get; set; }
        public int? Line { get; set; }
        /// <summary>Node name derived from the code (CA-7).</summary>
        public string Name { get; set; }
        /// <summary>Ids of the methods called from this block.</summary>
        public List<string> Calls { get; }

        public string Display()
        {
            if (!string.IsNullOrEmpty(Name)) return Name;
            if (Statements.Count == 1) return Statements[0];
            if (Statements.Count > 1) return Statements[0] + " (+" + (Statements.Count - 1) + ")";
            return Condition ?? Id;
        }

        public FlowBlock Copy()
        {
            var copy = new FlowBlock(Id)
            {
                Kind = Kind,
                Condition = Condition,
                ExitName = ExitName,
                Line = Line,
                Name = Name
            };
            copy.Statements.AddRange(Statements);
            copy.Calls.AddRange(Calls);
            return copy;
        }
    }

    public sealed class FlowGraphException : Exception
    {
        public FlowGraphException(string message) : base(message) { }
    }

    /// <summary>
    /// Statement-level control flow graph of one method. Conditions stay whole (a
    /// &amp,&amp, b is one decision), because the output is read by engineers and
    /// has to look like the source (NFR-8).
    /// </summary>
    public sealed class FlowGraph
    {
        /// <summary>Id of the pseudo-block every path ends at.</summary>
        public const string Exit = "<exit>";

        private readonly List<FlowBlock> blocks = new List<FlowBlock>();
        private readonly Dictionary<string, FlowBlock> byId = new Dictionary<string, FlowBlock>(StringComparer.Ordinal);
        private readonly List<FlowEdge> edges = new List<FlowEdge>();
        private Dictionary<string, List<FlowEdge>> outIndex;
        private Dictionary<string, List<FlowEdge>> inIndex;

        public FlowGraph(string name)
        {
            Name = name;
            FollowHints = new Dictionary<string, string>(StringComparer.Ordinal);
            HintOrder = new List<string>();
        }

        /// <summary>Name of the method, as used in reports.</summary>
        public string Name { get; }
        public string Entry { get; set; }
        public IReadOnlyList<FlowBlock> Blocks { get { return blocks; } }
        public IReadOnlyList<FlowEdge> Edges { get { return edges; } }

        /// <summary>
        /// Front-end knowledge: loop header to the block that follows the loop in the
        /// source.
        /// </summary>
        public Dictionary<string, string> FollowHints { get; }
        private List<string> HintOrder { get; }

        public FlowBlock AddBlock(FlowBlock block)
        {
            if (block.Id == Exit || byId.ContainsKey(block.Id))
                throw new FlowGraphException("duplicate or reserved block id '" + block.Id + "'");
            blocks.Add(block);
            byId.Add(block.Id, block);
            if (Entry == null) Entry = block.Id;
            outIndex = null;
            inIndex = null;
            return block;
        }

        public FlowEdge AddEdge(string source, string target, string label = null, EdgeOrigin origin = null)
        {
            var edge = new FlowEdge(source, target, label, origin);
            edges.Add(edge);
            outIndex = null;
            inIndex = null;
            return edge;
        }

        public void SetFollowHint(string header, string follow)
        {
            if (!FollowHints.ContainsKey(header)) HintOrder.Add(header);
            FollowHints[header] = follow;
        }

        public bool HasBlock(string id) { return byId.ContainsKey(id); }

        public FlowBlock Block(string id) { return byId[id]; }

        private void Index()
        {
            outIndex = new Dictionary<string, List<FlowEdge>>(StringComparer.Ordinal);
            inIndex = new Dictionary<string, List<FlowEdge>>(StringComparer.Ordinal);
            foreach (var b in blocks)
            {
                outIndex[b.Id] = new List<FlowEdge>();
                inIndex[b.Id] = new List<FlowEdge>();
            }
            outIndex[Exit] = new List<FlowEdge>();
            inIndex[Exit] = new List<FlowEdge>();
            foreach (var e in edges)
            {
                if (!outIndex.ContainsKey(e.Source) || !inIndex.ContainsKey(e.Target))
                    throw new FlowGraphException("edge " + e.Source + "->" + e.Target + " names an unknown block");
                outIndex[e.Source].Add(e);
                inIndex[e.Target].Add(e);
            }
        }

        public IReadOnlyList<FlowEdge> OutEdges(string node)
        {
            if (outIndex == null) Index();
            return outIndex[node];
        }

        public IReadOnlyList<FlowEdge> InEdges(string node)
        {
            if (inIndex == null) Index();
            return inIndex[node];
        }

        /// <summary>Distinct successors, in edge order.</summary>
        public List<string> Successors(string node)
        {
            var result = new List<string>();
            if (node == Exit) return result;
            foreach (var e in OutEdges(node))
                if (!result.Contains(e.Target)) result.Add(e.Target);
            return result;
        }

        /// <summary>Block ids in order, then the exit.</summary>
        public List<string> Nodes()
        {
            var result = blocks.Select(b => b.Id).ToList();
            result.Add(Exit);
            return result;
        }

        /// <summary>Throws when the graph is not a well-formed method body.</summary>
        public void Check()
        {
            if (Entry == null || !byId.ContainsKey(Entry))
                throw new FlowGraphException("no entry block");
            foreach (var b in blocks)
            {
                var outs = OutEdges(b.Id);
                if (b.Kind == BlockKind.Plain && outs.Count != 1)
                    throw new FlowGraphException("plain block " + b.Id + " must have exactly one successor, has " + outs.Count);
                if (b.Kind == BlockKind.Return && (outs.Count != 1 || outs[0].Target != Exit))
                    throw new FlowGraphException("return block " + b.Id + " must have one edge to EXIT");
                if (b.Kind == BlockKind.Branch && outs.Count < 2)
                    throw new FlowGraphException("branch block " + b.Id + " needs at least two successors");
                if (b.Kind == BlockKind.Iterate && outs.Count != 2)
                    throw new FlowGraphException("iterate block " + b.Id + " needs exactly an 'each' and a 'done' successor");
                if (b.Kind == BlockKind.Branch || b.Kind == BlockKind.Iterate)
                {
                    var labels = new HashSet<string>();
                    foreach (var e in outs)
                        if (!labels.Add(e.Label ?? "\0"))
                            throw new FlowGraphException("branch block " + b.Id + " has duplicate edge labels");
                }
            }
        }

        public List<string> Reachable()
        {
            var seen = new HashSet<string> { Entry };
            var order = new List<string>();
            var stack = new Stack<string>();
            stack.Push(Entry);
            while (stack.Count > 0)
            {
                var n = stack.Pop();
                order.Add(n);
                if (n == Exit) continue;
                foreach (var s in Successors(n))
                    if (seen.Add(s)) stack.Push(s);
            }
            return order;
        }

        /// <summary>
        /// A cleaned copy, and the ids of blocks dropped as unreachable. Three
        /// behaviour-preserving clean-ups, repeated until nothing changes: unreachable
        /// blocks go, empty pass-through blocks are short-circuited, keeping the jump
        /// origin of the edge that passed through them, branches of one decision that
        /// lead to the same block become one branch.
        /// </summary>
        public FlowGraph Normalised(out List<string> dropped)
        {
            Check();
            var live = new HashSet<string>(Reachable());
            dropped = blocks.Where(b => !live.Contains(b.Id)).Select(b => b.Id).ToList();
            var g = this;
            for (var i = 0; i < blocks.Count + 2; i++)
            {
                bool changed;
                g = g.NormaliseOnce(out changed);
                if (!changed) break;
            }
            g.Check();
            return g;
        }

        private FlowGraph NormaliseOnce(out bool changed)
        {
            var live = new HashSet<string>(Reachable());
            live.Remove(Exit);
            changed = live.Count != blocks.Count;

            // Not forwarded: the entry (a method keeps at least one block), and loop
            // headers (folding one into the next block could merge two loops that are
            // nested in the source into a single cycle with a shared header).
            var headers = new HashSet<string>(
                GraphAlgorithms.RetreatingEdges(Entry, Successors).Select(e => e.Value));
            var forward = new Dictionary<string, FlowEdge>(StringComparer.Ordinal);
            foreach (var b in blocks)
            {
                if (!live.Contains(b.Id) || b.Kind != BlockKind.Plain || b.Statements.Count > 0
                    || b.Id == Entry || headers.Contains(b.Id))
                    continue;
                var e = OutEdges(b.Id)[0];
                if (e.Target != b.Id) forward[b.Id] = e;
            }

            Func<FlowEdge, FlowEdge> resolve = edge =>
            {
                var seen = new HashSet<string>();
                var e = edge;
                while (forward.ContainsKey(e.Target) && !seen.Contains(e.Target))
                {
                    seen.Add(e.Target);
                    var next = forward[e.Target];
                    var origin = e.Origin.IsJump ? e.Origin : next.Origin.IsJump ? next.Origin : e.Origin;
                    e = new FlowEdge(e.Source, next.Target, e.Label, origin);
                }
                if (forward.ContainsKey(e.Target))      // a cycle made only of empty blocks: keep one
                    forward.Remove(e.Target);
                return e;
            };

            var resolved = new List<FlowEdge>();
            foreach (var e in edges)
                if (live.Contains(e.Source)) resolved.Add(resolve(e));

            Func<string, string> settle = start =>
            {
                var seen = new HashSet<string>();
                var n = start;
                while (forward.ContainsKey(n) && !seen.Contains(n))
                {
                    seen.Add(n);
                    n = forward[n].Target;
                }
                return n;
            };

            var g = new FlowGraph(Name);
            var keep = blocks.Where(b => live.Contains(b.Id) && !forward.ContainsKey(b.Id)).ToList();
            changed = changed || keep.Count != blocks.Count;
            foreach (var b in keep) g.AddBlock(b.Copy());
            g.Entry = settle(Entry);
            var bySource = new Dictionary<string, List<FlowEdge>>(StringComparer.Ordinal);
            foreach (var b in keep) bySource[b.Id] = new List<FlowEdge>();
            foreach (var e in resolved)
                if (bySource.ContainsKey(e.Source)) bySource[e.Source].Add(e);
            foreach (var b in keep)
            {
                var block = g.Block(b.Id);
                var outs = bySource[b.Id];
                var sameTarget = outs.Select(e => e.Target).Distinct().Count() == 1;
                if (block.Kind == BlockKind.Branch || (block.Kind == BlockKind.Iterate && sameTarget))
                {
                    var merged = new List<FlowEdge>();
                    foreach (var e in outs)
                    {
                        var index = merged.FindIndex(m => m.Target == e.Target);
                        if (index < 0)
                        {
                            merged.Add(e);
                        }
                        else
                        {
                            var m = merged[index];
                            merged[index] = new FlowEdge(m.Source, m.Target, m.Label + " or " + e.Label, m.Origin);
                            changed = true;
                        }
                    }
                    outs = merged;
                    if (outs.Count == 1)
                    {
                        block.Kind = BlockKind.Plain;
                        block.Condition = null;
                        outs = new List<FlowEdge> { new FlowEdge(b.Id, outs[0].Target, null, outs[0].Origin) };
                    }
                }
                foreach (var e in outs) g.AddEdge(e.Source, e.Target, e.Label, e.Origin);
            }
            foreach (var header in HintOrder)
            {
                // a hint whose header was folded away is dropped, not moved
                var follow = settle(FollowHints[header]);
                if (g.HasBlock(header) && (g.HasBlock(follow) || follow == Exit))
                    g.SetFollowHint(header, follow);
            }
            return g;
        }
    }
}
