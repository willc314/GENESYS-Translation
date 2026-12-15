#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pentateuch.Absyn.Structuring
{
    /// <summary>Where an Exit construct may appear in the output.</summary>
    public enum ExitPolicy
    {
        /// <summary>
        /// An Exit ends a path of the method and never sits inside a Loop. A return
        /// inside a single loop is expressed by moving what follows the loop onto the
        /// loop's exit branch. A return that would have to leave two loops at once is
        /// reported (V-7).
        /// </summary>
        TailOnly,

        /// <summary>
        /// An Exit may sit inside loops, so a return anywhere reduces. Only valid if
        /// GENESYS accepts an Exit construct inside a Loop.
        /// </summary>
        Anywhere
    }

    public sealed class StructureResult
    {
        internal StructureResult(string method, List<Diagnostic> diagnostics, List<StructNode> tree, FlowGraph graph)
        {
            Method = method;
            Diagnostics = diagnostics;
            Tree = tree;
            Graph = graph;
        }

        public string Method { get; }
        public IReadOnlyList<Diagnostic> Diagnostics { get; }
        /// <summary>
        /// The reduction, one anchor per basic block. Null when the method did not
        /// reduce.
        /// </summary>
        public List<StructNode> Tree { get; }
        /// <summary>The cleaned graph the tree stands for.</summary>
        public FlowGraph Graph { get; }
        public bool Ok { get { return Tree != null; } }
    }

    /// <summary>
    /// Reduces the control flow graph of one method to nested behaviour constructs,
    /// or says why it cannot (CA-2.4, CA-8, risk R-5). It never guesses. Every tree
    /// is checked against the graph, edge for edge, before it is returned
    /// (StructureValidator), so a defect in the reduction shows up as a report and
    /// not as a wrong diagram. Steps: clean the graph, reject cycles with more than
    /// one entry, find loops and choose, for each, the block it continues at and
    /// the blocks that sit on its ways out, find the join of every decision by
    /// dominance, build the tree placing each block exactly once, validate, apply
    /// presentation passes.
    /// </summary>
    public sealed class Structurer
    {
        private const string Root = "<method>";
        private const string SinkEnd = "<end>";
        private const string SinkBreak = "<break>";
        private const string SinkExit = "<exit-construct>";
        private const string SinkNever = "<never>";

        private readonly FlowGraph source;
        private readonly ExitPolicy policy;
        private readonly bool flattenGuards;
        private readonly string method;
        private readonly List<Diagnostic> diagnostics = new List<Diagnostic>();

        private FlowGraph g;
        private List<string> rpo;
        private Dictionary<string, int> rpoIndex;
        private DominatorTree dom;
        private DominatorTree pdom;
        private List<FlowEdge> backEdges;
        private readonly Dictionary<string, LoopInfo> loops = new Dictionary<string, LoopInfo>(StringComparer.Ordinal);
        private readonly List<LoopInfo> loopList = new List<LoopInfo>();
        private HashSet<string> dead;
        private HashSet<string> exitBlocks;
        private readonly Dictionary<string, Region> regions = new Dictionary<string, Region>(StringComparer.Ordinal);
        private readonly List<Region> regionOrder = new List<Region>();
        private readonly Dictionary<string, string> owner = new Dictionary<string, string>(StringComparer.Ordinal);
        private HashSet<string> emitted;

        private sealed class LoopInfo
        {
            public string Header;
            public HashSet<string> Body;
            public List<string> Latches;
            public List<FlowEdge> ExitEdges;
            public List<string> ExitTargets;
            public string Parent;
            public string Follow;
            public HashSet<string> Region = new HashSet<string>();
            public string RegionParent;
            public string Primary;
            public bool IsIterate;
        }

        private sealed class Region
        {
            public string Key;
            public string Stop;
            public string Follow;
            public List<string> Children = new List<string>();
            public Dictionary<string, string> Join = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        private sealed class Failure : Exception
        {
            public Failure(Diagnostic diagnostic) { Diagnostic = diagnostic; }
            public Diagnostic Diagnostic { get; }
        }

        public Structurer(FlowGraph graph, ExitPolicy policy = ExitPolicy.TailOnly, bool flattenGuards = true)
        {
            source = graph ?? throw new ArgumentNullException(nameof(graph));
            this.policy = policy;
            this.flattenGuards = flattenGuards;
            method = graph.Name;
        }

        public static StructureResult Structure(FlowGraph graph, ExitPolicy policy = ExitPolicy.TailOnly,
            bool flattenGuards = true)
        {
            return new Structurer(graph, policy, flattenGuards).Run();
        }

        public StructureResult Run()
        {
            List<string> dropped;
            try
            {
                g = source.Normalised(out dropped);
            }
            catch (FlowGraphException ex)
            {
                Error(DiagnosticCodes.MalformedGraph, ex.Message, "", null);
                return Result(null);
            }
            if (dropped.Count > 0)
            {
                Note(DiagnosticCodes.NoteUnreachable, "unreachable code was left out: "
                    + string.Join(", ", dropped.Select(b => source.Block(b).Display())), "", null, dropped);
            }
            rpo = GraphAlgorithms.ReversePostorder(g.Entry, g.Successors);
            rpoIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < rpo.Count; i++) rpoIndex[rpo[i]] = i;
            dom = new DominatorTree(g.Entry, g.Successors);

            if (!CheckReducible()) return Result(null);
            FindLoops();
            PostDominators();
            ChooseFollows();
            if (diagnostics.HasErrors()) return Result(null);

            List<StructNode> tree;
            try
            {
                BuildRegions();
                emitted = new HashSet<string>();
                tree = BuildSequence(regions[Root], g.Entry, FlowGraph.Exit, true, null);
            }
            catch (Failure failure)
            {
                diagnostics.Add(failure.Diagnostic);
                return Result(null);
            }

            var allowExitInLoop = policy == ExitPolicy.Anywhere;
            var problem = StructureValidator.Validate(tree, g, allowExitInLoop);
            if (problem == null && flattenGuards)
            {
                Presentation.Flatten(tree, g);
                problem = StructureValidator.Validate(tree, g, allowExitInLoop);
            }
            if (problem != null)
            {
                Error(DiagnosticCodes.Internal, "the reduction did not reproduce the control flow graph and was "
                    + "discarded (" + problem + ")", "", null);
                return Result(null);
            }
            return Result(tree);
        }

        // -- bookkeeping -------------------------------------------------------

        private StructureResult Result(List<StructNode> tree)
        {
            var ok = tree != null && !diagnostics.HasErrors();
            return new StructureResult(method, diagnostics, ok ? tree : null, g);
        }

        private Diagnostic Make(string code, Severity severity, string message, string construct, int? line,
            IEnumerable<string> blocks = null)
        {
            var d = new Diagnostic(code, severity, method, message) { Construct = construct ?? "" };
            if (line.HasValue) d.Source = new SourceRef { Line = line };
            if (blocks != null) d.Related.AddRange(blocks);
            return d;
        }

        private void Error(string code, string message, string construct, int? line, IEnumerable<string> blocks = null)
        {
            diagnostics.Add(Make(code, Severity.Error, message, construct, line, blocks));
        }

        private void Note(string code, string message, string construct, int? line, IEnumerable<string> blocks = null)
        {
            diagnostics.Add(Make(code, Severity.Info, message, construct, line, blocks));
        }

        private string NameOf(string node)
        {
            if (node == FlowGraph.Exit) return "the end of the method";
            var b = g.Block(node);
            return "'" + b.Display() + "'" + (b.Line.HasValue ? " (line " + b.Line.Value + ")" : "");
        }

        /// <summary>
        /// Source-level description of a set of edges, preferring jump statements.
        /// </summary>
        private string DescribeEdges(IEnumerable<FlowEdge> input, out int? line)
        {
            var edges = input.Select(JumpBehind).ToList();
            var jumps = edges.Where(e => e.Origin.IsJump).ToList();
            var chosen = jumps.Count > 0 ? jumps : edges;
            var parts = new List<string>();
            foreach (var e in chosen)
            {
                var text = e.Origin.IsJump
                    ? e.Origin.Describe()
                    : "the path from " + NameOf(e.Source) + " to " + NameOf(e.Target);
                if (!parts.Contains(text)) parts.Add(text);
            }
            line = chosen.Where(e => e.Origin.Line.HasValue).Select(e => e.Origin.Line).FirstOrDefault();
            return string.Join("; ", parts);
        }

        /// <summary>
        /// If the edge only leads to a block whose single way on is a jump statement,
        /// name that jump.
        /// </summary>
        private FlowEdge JumpBehind(FlowEdge e)
        {
            var seen = new HashSet<string>();
            while (!e.Origin.IsJump && e.Target != FlowGraph.Exit && seen.Add(e.Target))
            {
                var outs = g.OutEdges(e.Target);
                if (outs.Count != 1 || g.InEdges(e.Target).Count != 1) break;
                if (!outs[0].Origin.IsJump && g.Block(e.Target).Statements.Count > 0) break;
                e = outs[0];
            }
            return e;
        }

        // -- reducibility ----------------------------------------------------------

        private bool CheckReducible()
        {
            backEdges = g.Edges.Where(e => e.Target != FlowGraph.Exit && dom.Dominates(e.Target, e.Source)).ToList();
            var back = new HashSet<string>(backEdges.Select(e => e.Source + "\n" + e.Target));
            var bad = GraphAlgorithms.RetreatingEdges(g.Entry, g.Successors)
                .Where(p => !back.Contains(p.Key + "\n" + p.Value)).ToList();
            if (bad.Count == 0) return true;

            // With the well-formed back edges removed, the cycles that remain are
            // exactly the ones with more than one entry.
            Func<string, List<string>> forward = n => g.Successors(n).Where(s => !back.Contains(n + "\n" + s)).ToList();
            foreach (var component in GraphAlgorithms.StronglyConnected(rpo, forward))
            {
                if (component.Count < 2) continue;
                var members = new HashSet<string>(component);
                var entering = g.Edges.Where(e => members.Contains(e.Target) && !members.Contains(e.Source)).ToList();
                var entries = entering.Select(e => e.Target).Distinct().OrderBy(n => rpoIndex[n]).ToList();
                var natural = entries.Count > 0 ? entries[0] : null;
                // blame the jump statements that enter it, else the entries after the first
                var culprits = entering.Where(e => JumpBehind(e).Origin.IsJump).ToList();
                if (culprits.Count == 0) culprits = entering.Where(e => e.Target != natural).ToList();
                if (culprits.Count == 0) culprits = entering;
                int? line;
                var construct = DescribeEdges(culprits, out line);
                Error(DiagnosticCodes.MultiEntryLoop,
                    "a loop is entered at more than one point (" + string.Join(", ", entries.Select(NameOf))
                    + "); a Loop construct has a single entry. Responsible: " + construct,
                    construct, line, component.OrderBy(n => rpoIndex[n]));
            }
            if (!diagnostics.HasErrors())
                Error(DiagnosticCodes.MultiEntryLoop, "the control flow contains a cycle with more than one entry", "", null);
            return false;
        }

        // -- loops -------------------------------------------------------------------

        private void FindLoops()
        {
            var latches = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var e in backEdges)
            {
                if (!latches.ContainsKey(e.Target)) latches[e.Target] = new List<string>();
                if (!latches[e.Target].Contains(e.Source)) latches[e.Target].Add(e.Source);
            }
            foreach (var h in latches.Keys.OrderBy(n => rpoIndex[n]))
            {
                var body = new HashSet<string> { h };
                var work = new Stack<string>();
                foreach (var l in latches[h])
                    if (l != h && body.Add(l)) work.Push(l);
                while (work.Count > 0)
                {
                    var n = work.Pop();
                    foreach (var e in g.InEdges(n))
                        if (body.Add(e.Source)) work.Push(e.Source);
                }
                var exits = new List<FlowEdge>();
                foreach (var n in rpo)
                {
                    if (!body.Contains(n)) continue;
                    foreach (var e in g.OutEdges(n))
                        if (!body.Contains(e.Target)) exits.Add(e);
                }
                var targets = exits.OrderBy(e => rpoIndex[e.Target]).Select(e => e.Target).Distinct().ToList();
                var loop = new LoopInfo
                {
                    Header = h,
                    Body = body,
                    Latches = latches[h],
                    ExitEdges = exits,
                    ExitTargets = targets
                };
                loops[h] = loop;
                loopList.Add(loop);
            }
            var bySize = loopList.OrderBy(l => l.Body.Count).ThenBy(l => rpoIndex[l.Header]).ToList();
            foreach (var loop in bySize)
            {
                foreach (var outer in bySize)
                {
                    if (outer != loop && outer.Body.Contains(loop.Header) && outer.Body.Count > loop.Body.Count)
                    {
                        loop.Parent = outer.Header;
                        break;
                    }
                }
            }
        }

        private int NaturalDepth(LoopInfo loop)
        {
            var depth = 0;
            while (loop.Parent != null)
            {
                loop = loops[loop.Parent];
                depth++;
            }
            return depth;
        }

        /// <summary>
        /// Post-dominator tree of the whole method. A loop nothing leaves has no path
        /// to the exit, it gets a pretend edge so every block has a post-dominator.
        /// </summary>
        private void PostDominators()
        {
            var pseudo = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            Dictionary<string, List<string>> preds;
            while (true)
            {
                preds = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (var n in g.Nodes()) preds[n] = new List<string>();
                foreach (var b in g.Blocks)
                {
                    var succ = g.Successors(b.Id);
                    List<string> extra;
                    if (pseudo.TryGetValue(b.Id, out extra)) succ.AddRange(extra);
                    foreach (var s in succ)
                        if (!preds[s].Contains(b.Id)) preds[s].Add(b.Id);
                }
                var current = preds;
                var reaching = new HashSet<string>(GraphAlgorithms.Reach(FlowGraph.Exit, n => current[n]));
                var stuck = rpo.Where(n => !reaching.Contains(n)).ToList();
                if (pseudo.Count == 0) dead = new HashSet<string>(stuck);   // the method never ends from here
                if (stuck.Count == 0) break;
                var headers = stuck.Where(n => loops.ContainsKey(n)).ToList();
                var pick = headers.Count > 0 ? headers[0] : stuck[0];
                if (!pseudo.ContainsKey(pick)) pseudo[pick] = new List<string>();
                pseudo[pick].Add(FlowGraph.Exit);
            }
            var final = preds;
            pdom = new DominatorTree(FlowGraph.Exit, n => final[n]);
            if (policy == ExitPolicy.Anywhere)
            {
                // A return is drawn as an Exit wherever it stands, so for placing
                // loops it is as final as a loop nothing leaves.
                var plain = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (var n in g.Nodes()) plain[n] = new List<string>();
                foreach (var e in g.Edges)
                    if (g.Block(e.Source).Kind != BlockKind.Return && !plain[e.Target].Contains(e.Source))
                        plain[e.Target].Add(e.Source);
                var ends = new HashSet<string>(GraphAlgorithms.Reach(FlowGraph.Exit, n => plain[n]));
                dead = new HashSet<string>(rpo.Where(n => !ends.Contains(n)));
            }
        }

        /// <summary>
        /// Exit targets that can be where the loop continues, and whether all are dead
        /// ends. A way out that can neither end the method nor come back to an
        /// enclosing loop never continues anywhere, so it does not have to meet the
        /// other ways out: it stays inside the innermost loop it leaves. If every way
        /// out is like that, the ones leaving from the loop's own level are the
        /// candidates.
        /// </summary>
        private List<string> FollowCandidates(LoopInfo loop, out bool deadOnly)
        {
            var ancestors = new List<LoopInfo>();
            var walk = loop;
            while (walk.Parent != null)
            {
                walk = loops[walk.Parent];
                ancestors.Add(walk);
            }
            var live = loop.ExitTargets
                .Where(t => !(dead.Contains(t) && ancestors.All(a => !a.Body.Contains(t)))).ToList();
            deadOnly = false;
            if (live.Count > 0 || loop.ExitTargets.Count == 0) return live;
            var inner = new HashSet<string>();
            foreach (var other in loopList)
                if (other.Parent == loop.Header) inner.UnionWith(other.Body);
            var own = new List<string>();
            foreach (var e in loop.ExitEdges)
                if (!inner.Contains(e.Source) && !own.Contains(e.Target)) own.Add(e.Target);
            deadOnly = true;
            return own.OrderBy(n => rpoIndex[n]).ToList();
        }

        /// <summary>
        /// The block the loop continues at in the source, as far as it can be known.
        /// </summary>
        private string PrimaryFollow(LoopInfo loop, List<string> targets)
        {
            string hint;
            if (g.FollowHints.TryGetValue(loop.Header, out hint) && !loop.Body.Contains(hint)) return hint;
            if (targets.Count == 1) return targets[0];
            var fromHeader = loop.ExitEdges.Where(e => e.Source == loop.Header && targets.Contains(e.Target))
                .Select(e => e.Target).Distinct().ToList();
            if (fromHeader.Count == 1) return fromHeader[0];
            if (loop.Latches.Count == 1)
            {
                var fromLatch = loop.ExitEdges.Where(e => e.Source == loop.Latches[0] && targets.Contains(e.Target))
                    .Select(e => e.Target).Distinct().ToList();
                if (fromLatch.Count == 1) return fromLatch[0];
            }
            return null;
        }

        private List<string> RegionSuccessors(string node)
        {
            return g.Successors(node).Where(s => s != FlowGraph.Exit).ToList();
        }

        private bool IsReturnBlock(string node)
        {
            return node != FlowGraph.Exit && g.Block(node).Kind == BlockKind.Return;
        }

        private void ChooseFollows()
        {
            var order = loopList.OrderBy(NaturalDepth).ThenBy(l => rpoIndex[l.Header]).ToList();
            foreach (var loop in order)
            {
                bool deadOnly;
                var targets = FollowCandidates(loop, out deadOnly);
                loop.Primary = PrimaryFollow(loop, targets);
                if (targets.Count == 0)
                {
                    loop.Follow = null;
                }
                else if (deadOnly)
                {
                    // No way out continues anywhere. Trust the source's own idea of what
                    // follows the loop; otherwise a loop left only by returns has nothing after it.
                    string hint;
                    g.FollowHints.TryGetValue(loop.Header, out hint);
                    var onlyReturns = targets.All(IsReturnBlock);
                    if (hint != null && targets.Contains(hint)) loop.Follow = hint;
                    else if (onlyReturns && policy == ExitPolicy.Anywhere) loop.Follow = null;
                    else loop.Follow = loop.Primary ?? targets[0];
                }
                else if (policy == ExitPolicy.TailOnly)
                {
                    // Where every way out of the loop comes back together.
                    loop.Follow = pdom.NearestCommonAncestor(targets);
                }
                else
                {
                    var follow = loop.Primary;
                    if (follow == null)
                    {
                        var plain = targets.Where(t => t != FlowGraph.Exit && !IsReturnBlock(t)).ToList();
                        var meet = plain.Count > 0 ? pdom.NearestCommonAncestor(plain) : null;
                        follow = meet != null && meet != FlowGraph.Exit ? meet : (plain.Count > 0 ? plain[0] : null);
                    }
                    loop.Follow = follow;
                }
                var stop = loop.Follow != null ? new HashSet<string> { loop.Follow } : null;
                loop.Region = new HashSet<string>(GraphAlgorithms.Reach(loop.Header, RegionSuccessors, stop));
            }

            // Regions nest; the nesting can differ from the natural loop nesting when
            // code after a loop has been taken onto its exit branch.
            var bySize = order.OrderBy(l => l.Region.Count).ThenBy(l => rpoIndex[l.Header]).ToList();
            for (var i = 0; i < bySize.Count; i++)
            {
                for (var j = i + 1; j < bySize.Count; j++)
                {
                    if (bySize[j].Region.Contains(bySize[i].Header))
                    {
                        bySize[i].RegionParent = bySize[j].Header;
                        break;
                    }
                }
            }

            // A loop's exit paths must stay inside the loop around it ...
            foreach (var loop in order)
                if (loop.Parent != null && !Contained(loop, loops[loop.Parent]))
                    ReportMultiLevel(loop, loops[loop.Parent]);
            if (diagnostics.HasErrors()) return;
            // ... and inside any loop whose exit branch it has been taken onto.
            foreach (var loop in order)
                if (loop.RegionParent != null && loop.RegionParent != loop.Parent
                    && !Contained(loop, loops[loop.RegionParent]))
                    ReportMultiLevel(loop, loops[loop.RegionParent]);
            if (diagnostics.HasErrors()) return;

            foreach (var loop in order)
            {
                var early = EarlyExits(loop);
                if (early.Count == 0) continue;
                int? line;
                var construct = DescribeEdges(early, out line);
                Note(DiagnosticCodes.NoteRestructured,
                    construct + " leaves the loop at " + NameOf(loop.Header) + " early, so what follows the loop "
                    + "is shown on the loop's exit branch", construct, line, new[] { loop.Header });
            }

            // Blocks that end in an Exit construct.
            var inLoop = new HashSet<string>();
            foreach (var loop in order) inLoop.UnionWith(loop.Region);
            exitBlocks = new HashSet<string>();
            foreach (var b in g.Blocks)
                if (b.Kind == BlockKind.Return && (!inLoop.Contains(b.Id) || policy == ExitPolicy.Anywhere))
                    exitBlocks.Add(b.Id);

            foreach (var loop in order)
            {
                var block = g.Block(loop.Header);
                var outs = g.OutEdges(loop.Header);
                if (block.Kind != BlockKind.Iterate || block.Statements.Count > 0 || loop.Follow == null)
                    continue;
                var othersReachFollow = loop.Region.Any(
                    n => g.OutEdges(n).Any(e => e.Target == loop.Follow && e.Source != loop.Header));
                loop.IsIterate = outs[1].Target == loop.Follow && loop.Body.Contains(outs[0].Target)
                    && !othersReachFollow;
            }
        }

        /// <summary>
        /// Edges that leave the loop for somewhere other than where the source
        /// continues. Non-empty only when the loop's follow was moved past that point
        /// to take them in.
        /// </summary>
        private List<FlowEdge> EarlyExits(LoopInfo loop)
        {
            if (policy != ExitPolicy.TailOnly || loop.Primary == null || loop.Follow == null
                || loop.Follow == loop.Primary)
                return new List<FlowEdge>();
            var early = loop.ExitEdges
                .Where(e => e.Target != loop.Primary && !pdom.Dominates(loop.Primary, e.Target)).ToList();
            return early.Count > 0 ? early : loop.ExitEdges.ToList();
        }

        private static bool Contained(LoopInfo loop, LoopInfo outer)
        {
            return !loop.Region.Contains(outer.Header) && loop.Region.IsSubsetOf(outer.Region)
                && (loop.Follow == null || loop.Follow == outer.Follow || outer.Region.Contains(loop.Follow));
        }

        private void ReportMultiLevel(LoopInfo loop, LoopInfo outer)
        {
            var p = loop.Primary;
            var escaping = p != null
                ? loop.ExitEdges.Where(e => e.Target != p && !pdom.Dominates(p, e.Target)).ToList()
                : loop.ExitEdges.Where(e => !outer.Body.Contains(e.Target)).ToList();
            if (escaping.Count == 0) escaping = loop.ExitEdges;
            foreach (var e in escaping)
            {
                var levels = 1;
                var walk = loop;
                while (walk.Parent != null)
                {
                    walk = loops[walk.Parent];
                    if (walk.Body.Contains(e.Target)) break;
                    levels++;
                }
                int? line;
                var construct = DescribeEdges(new[] { e }, out line);
                var count = levels > 1 ? levels + " nested loops" : "a loop and the code around it";
                Error(DiagnosticCodes.MultiLevelExit,
                    construct + " leaves " + count + " in one step (the loop at " + NameOf(loop.Header)
                    + " inside the loop at " + NameOf(outer.Header) + "); a Loop Exit leaves only the "
                    + "innermost loop, so this cannot be drawn with nested constructs",
                    construct, line, new[] { JumpBehind(e).Source, loop.Header, outer.Header });
            }
        }

        // -- regions and joins -------------------------------------------------------

        private void BuildRegions()
        {
            regions[Root] = new Region { Key = Root, Stop = FlowGraph.Exit, Follow = null };
            regionOrder.Add(regions[Root]);
            foreach (var loop in loopList)
            {
                regions[loop.Header] = new Region { Key = loop.Header, Stop = loop.Header, Follow = loop.Follow };
                regionOrder.Add(regions[loop.Header]);
            }

            // owner = the smallest region holding the block
            var sized = loopList.OrderBy(l => l.Region.Count).ThenBy(l => rpoIndex[l.Header]).ToList();
            foreach (var n in rpo)
            {
                if (n == FlowGraph.Exit) continue;
                var holder = sized.FirstOrDefault(l => l.Region.Contains(n));
                owner[n] = holder != null ? holder.Header : Root;
            }
            foreach (var loop in sized)
                regions[loop.RegionParent ?? Root].Children.Add(loop.Header);

            // a loop's region is entered only at its header
            foreach (var loop in sized)
            {
                foreach (var e in g.Edges)
                {
                    if (!loop.Region.Contains(e.Target) || e.Target == loop.Header || loop.Region.Contains(e.Source))
                        continue;
                    int? line;
                    string construct;
                    var early = EarlyExits(loop);
                    if (early.Count > 0 && !loop.Body.Contains(e.Target))
                    {
                        // the block is on the loop's exit branch only because of an early return
                        construct = DescribeEdges(early, out line);
                        throw new Failure(Make(DiagnosticCodes.ReturnInLoop, Severity.Error,
                            construct + " leaves the loop at " + NameOf(loop.Header) + " early. Without an Exit "
                            + "construct inside the Loop, that can only be drawn by moving what follows the loop "
                            + "onto its exit branch, and " + NameOf(e.Target) + " cannot move there because it is "
                            + "also reached from " + NameOf(e.Source),
                            construct, line, new[] { loop.Header, e.Target, e.Source }));
                    }
                    if (!loop.Body.Contains(e.Target))
                    {
                        // the block sits on a way out of the loop: name the jump that leads there
                        var current = loop;
                        Func<string, List<string>> inside =
                            n => g.Successors(n).Where(x => current.Region.Contains(x)).ToList();
                        var jumps = loop.ExitEdges.Where(x => x.Target != current.Follow
                            && GraphAlgorithms.Reach(x.Target, inside).Contains(e.Target)
                            && JumpBehind(x).Origin.IsJump).ToList();
                        if (jumps.Count > 0)
                        {
                            construct = DescribeEdges(jumps, out line);
                            throw new Failure(Make(DiagnosticCodes.UnstructuredMerge, Severity.Error,
                                construct + " leaves the loop at " + NameOf(loop.Header) + " for " + NameOf(e.Target)
                                + ", which is also reached from " + NameOf(e.Source) + "; a block reached both from "
                                + "inside a loop and from outside it can be neither part of the loop nor the point "
                                + "where the loop continues",
                                construct, line, new[] { loop.Header, e.Target, e.Source }));
                        }
                    }
                    construct = DescribeEdges(new[] { e }, out line);
                    throw new Failure(Make(DiagnosticCodes.UnstructuredMerge, Severity.Error,
                        construct + " enters the loop at " + NameOf(loop.Header) + " part-way through (at "
                        + NameOf(e.Target) + "); nested constructs are entered only at the top",
                        construct, line, new[] { e.Source, e.Target, loop.Header }));
                }
            }

            foreach (var region in regionOrder)
                ComputeJoins(region);
        }

        /// <summary>
        /// Successors of a node inside a region, with ways out mapped to sinks.
        /// </summary>
        private List<string> LocalTargets(Region region, string node)
        {
            if (region.Children.Contains(node))
            {
                var follow = loops[node].Follow;
                if (follow == null) return new List<string> { SinkNever };
                return new List<string> { Classify(region, node, follow, null) };
            }
            if (exitBlocks.Contains(node)) return new List<string> { SinkExit };
            return g.OutEdges(node).Select(e => Classify(region, node, e.Target, e)).ToList();
        }

        private string Classify(Region region, string source, string target, FlowEdge edge)
        {
            if (region.Follow != null && target == region.Follow) return SinkBreak;
            if (target == region.Stop) return SinkEnd;
            if (target != FlowGraph.Exit)
            {
                string holder;
                if (region.Children.Contains(target) || (owner.TryGetValue(target, out holder) && holder == region.Key))
                    return target;
            }
            // control goes somewhere this region cannot express
            var edges = edge != null ? new List<FlowEdge> { edge } : loops[source].ExitEdges;
            int? line;
            var construct = DescribeEdges(edges, out line);
            var where = region.Key != Root ? NameOf(region.Key) : "the method";
            throw new Failure(Make(DiagnosticCodes.MultiLevelExit, Severity.Error,
                construct + " jumps from inside the loop at " + where + " to " + NameOf(target) + ", which is "
                + "neither the next iteration nor the loop's exit; nested constructs cannot draw that",
                construct, line, new[] { source, target }));
        }

        private static bool IsSink(string node)
        {
            return node == SinkEnd || node == SinkBreak || node == SinkExit || node == SinkNever;
        }

        /// <summary>
        /// For each decision of the region, the block where its branches meet again.
        /// Inside a region, with nested loops folded to single nodes and the back edges
        /// left out, the graph has no cycles. The join of a decision is the block that
        /// the decision immediately dominates and that is entered from more than one
        /// place: everything else it immediately dominates is the first block of one of
        /// its branches. A branch that leaves early (Loop Exit, Exit, a loop nothing
        /// leaves) never arrives at the join, so it does not disturb where the others
        /// meet.
        /// </summary>
        private void ComputeJoins(Region region)
        {
            var nodes = rpo.Where(n => n != FlowGraph.Exit && (owner[n] == region.Key || region.Children.Contains(n)))
                .ToList();
            var succ = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var n in nodes)
            {
                var targets = new List<string>();
                foreach (var t in LocalTargets(region, n))
                    if (!IsSink(t) && !targets.Contains(t)) targets.Add(t);
                succ[n] = targets;
            }
            var entry = region.Key != Root ? region.Key : g.Entry;
            var tree = new DominatorTree(entry, n => succ[n]);
            var preds = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var n in nodes) preds[n] = new List<string>();
            foreach (var n in nodes)
                foreach (var t in succ[n]) preds[t].Add(n);
            region.Join.Clear();
            foreach (var w in nodes)
            {
                var top = tree.ImmediateDominator(w);
                if (top != null && preds[w].Any(p => p != top))
                    region.Join[top] = w;       // nodes come in reverse postorder: the last one wins
            }
        }

        // -- build -----------------------------------------------------------------------

        /// <summary>
        /// The constructs from node up to, not including, stop: the join of the Select
        /// being built, the loop header at the end of a loop body, or the end of the
        /// method.
        /// </summary>
        private List<StructNode> BuildSequence(Region region, string node, string stop, bool first, FlowEdge via)
        {
            var items = new List<StructNode>();
            while (true)
            {
                if (!first)
                {
                    if (node == stop) return items;
                    if (region.Follow != null && node == region.Follow)
                    {
                        items.Add(new BreakNode());
                        return items;
                    }
                    if (node == region.Stop) throw new Failure(SkipFailure(region, stop, via));
                }
                first = false;
                if (region.Children.Contains(node) && !emitted.Contains(node))
                {
                    var loop = loops[node];
                    items.Add(BuildLoop(loop));
                    if (loop.Follow == null) return items;
                    node = loop.Follow;
                    via = null;
                    continue;
                }
                if (emitted.Contains(node)) throw new Failure(MergeFailure(node));
                if (node == FlowGraph.Exit || owner[node] != region.Key)
                    throw new Failure(Make(DiagnosticCodes.Internal, Severity.Error,
                        "block " + node + " met outside its region", "", null));
                emitted.Add(node);
                var block = g.Block(node);
                var outs = g.OutEdges(node);
                if (exitBlocks.Contains(node))
                {
                    items.Add(new ActionNode(node));
                    items.Add(new ExitNode(node));
                    return items;
                }
                if (block.Kind == BlockKind.Branch || block.Kind == BlockKind.Iterate)
                {
                    string join;
                    region.Join.TryGetValue(node, out join);
                    var localStop = join ?? stop;
                    var select = new SelectNode(node);
                    foreach (var e in outs)
                        select.Branches.Add(new SelectBranch(e.Label, BuildSequence(region, e.Target, localStop, false, e)));
                    items.Add(select);
                    if (join == null) return items;
                    node = join;
                    via = null;
                    continue;
                }
                items.Add(new ActionNode(node));
                via = outs[0];
                node = outs[0].Target;
            }
        }

        private StructNode BuildLoop(LoopInfo loop)
        {
            var region = regions[loop.Header];
            if (loop.IsIterate)
            {
                var outs = g.OutEdges(loop.Header);
                emitted.Add(loop.Header);
                var body = BuildSequence(region, outs[0].Target, loop.Header, false, outs[0]);
                return new IterateNode(loop.Header, outs[0].Label, outs[1].Label, body);
            }
            return new LoopNode(loop.Header, BuildSequence(region, loop.Header, loop.Header, true, null));
        }

        /// <summary>
        /// A path ends the iteration (or the method) from inside a decision that has
        /// not closed.
        /// </summary>
        private Diagnostic SkipFailure(Region region, string stop, FlowEdge via)
        {
            var culprits = new List<FlowEdge>();
            if (via != null)
            {
                culprits.Add(via);
                if (!JumpBehind(via).Origin.IsJump)
                {
                    // the path got here by falling through; the jump that put it on this path is
                    // the one into the block it fell through from (a 'continue' to a for-loop's update)
                    var jumps = g.InEdges(via.Source).Where(e => e.Origin.IsJump).ToList();
                    if (jumps.Count > 0) culprits = jumps;
                }
            }
            int? line = null;
            var construct = culprits.Count > 0 ? DescribeEdges(culprits, out line) : "a jump";
            var what = region.Key != Root
                ? "starts the next iteration of the loop at " + NameOf(region.Key)
                : "goes to the end of the method";
            var related = new List<string>();
            if (via != null) related.Add(via.Source);
            related.Add(stop);
            return Make(DiagnosticCodes.JumpPastJoin, Severity.Error,
                construct + " " + what + " from inside a decision whose branches meet again at " + NameOf(stop)
                + "; the behaviour constructs have nothing that skips the rest of a sequence, so this cannot be "
                + "drawn without duplicating " + NameOf(stop), construct, line, related);
        }

        /// <summary>A block would have to be drawn twice: explain which jump causes it.</summary>
        private Diagnostic MergeFailure(string node)
        {
            var preds = g.InEdges(node).ToList();
            var jumps = preds.Where(e => e.Origin.IsJump).ToList();
            if (jumps.Count == 0)
            {
                var top = dom.ImmediateDominator(node);
                if (top != null)
                    jumps = g.Edges.Where(e => e.Origin.IsJump && dom.Dominates(top, e.Source)
                        && !dom.Dominates(node, e.Source)).ToList();
            }
            var chosen = jumps.Count > 0 ? jumps : preds;
            int? line;
            var construct = DescribeEdges(chosen, out line);
            var related = new List<string> { node };
            related.AddRange(chosen.Select(e => e.Source));
            return Make(DiagnosticCodes.UnstructuredMerge, Severity.Error,
                NameOf(node) + " is reached along paths that no nested construct can bring together without "
                + "drawing it twice. Responsible: " + construct, construct, line, related);
        }
    }
}
