#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Pentateuch.Absyn.Behaviour;

namespace Pentateuch.Absyn.Structuring
{
    /// <summary>
    /// A method as behaviour constructs, with the action functions its nodes refer
    /// to.
    /// </summary>
    public sealed class LoweredMethod
    {
        public LoweredMethod(StructureBranch root, List<FunctionDefinition> actions, List<string> exits)
        {
            Root = root;
            Actions = actions;
            Exits = exits;
        }

        public StructureBranch Root { get; }
        /// <summary>One leaf function per basic block that carries statements (CA-2.1).</summary>
        public List<FunctionDefinition> Actions { get; }
        /// <summary>Names of the Exit constructs used, in order of appearance.</summary>
        public List<string> Exits { get; }
    }

    /// <summary>
    /// Turns the block-anchored reduction into Function / Select / Loop / ...
    /// constructs.
    /// </summary>
    public sealed class Lowering
    {
        private readonly FlowGraph g;
        private readonly string ownerId;
        private readonly string file;
        private readonly Func<FlowBlock, string> callTarget;
        private readonly List<FunctionDefinition> actions = new List<FunctionDefinition>();
        private readonly List<string> exits = new List<string>();

        private Lowering(FlowGraph g, string ownerId, string file, Func<FlowBlock, string> callTarget)
        {
            this.g = g;
            this.ownerId = ownerId;
            this.file = file;
            this.callTarget = callTarget;
        }

        /// <summary>
        /// A successful reduction. Id of the function being decomposed, action ids are
        /// derived from it. Source file, for provenance. For a block that is a call to
        /// a method the translation follows, the id of that method's function, null
        /// otherwise. The node then refers to that function instead of getting an
        /// action of its own.
        /// </summary>
        public static LoweredMethod Lower(StructureResult result, string ownerId, string file = null,
            Func<FlowBlock, string> callTarget = null)
        {
            if (result == null || !result.Ok) throw new ArgumentException("the method did not reduce", nameof(result));
            var lowering = new Lowering(result.Graph, ownerId, file, callTarget);
            var root = new StructureBranch(null, lowering.Sequence(result.Tree).ToArray());
            return new LoweredMethod(root, lowering.actions, lowering.exits);
        }

        private SourceRef SourceOf(FlowBlock block)
        {
            return new SourceRef { File = file, Line = block.Line, Symbol = ownerId };
        }

        private IEnumerable<StructureItem> Function(string blockId, bool drawnAsExit)
        {
            var b = g.Block(blockId);
            // a return that could not be drawn as an Exit construct is kept as a function
            var returns = b.Kind == BlockKind.Return && !drawnAsExit ? (b.ExitName ?? "return") : null;
            if (b.Statements.Count == 0 && returns == null) yield break;

            var target = callTarget != null ? callTarget(b) : null;
            if (target != null)
            {
                yield return new FunctionItem(target) { Source = SourceOf(b) };
                yield break;
            }
            var name = b.Statements.Count > 0 || !string.IsNullOrEmpty(b.Name) ? b.Display() : returns;
            var action = new FunctionDefinition(ownerId + "#" + b.Id, name)
            {
                Origin = FunctionOrigin.Action,
                Status = DecompositionStatus.Leaf,
                Source = SourceOf(b),
                Description = string.Join(Environment.NewLine, b.Statements)
            };
            action.Statements.AddRange(b.Statements);
            if (returns != null && b.Statements.Count == 0) action.Statements.Add(returns);
            actions.Add(action);
            yield return new FunctionItem(action.Id) { Source = action.Source };
        }

        private static bool Leaves(List<StructNode> seq)
        {
            return seq.Count > 0 && seq[seq.Count - 1] is BreakNode;
        }

        private string LoopAnnotation(LoopNode loop)
        {
            var header = g.Block(loop.Header);
            if (header.Kind == BlockKind.Iterate) return "for each " + header.Condition;
            var body = loop.Body;
            var firstSelect = body.Count > 0 ? body[0] as SelectNode : null;
            if (firstSelect != null && firstSelect.Block == loop.Header && header.Statements.Count == 0
                && firstSelect.Branches.Count == 2)
            {
                var b0 = firstSelect.Branches[0];
                var b1 = firstSelect.Branches[1];
                if (Leaves(b1.Items) && !Presentation.Terminated(b0.Items)) return "while " + b0.Label;
                if (Leaves(b0.Items) && !Presentation.Terminated(b1.Items)) return "while " + b1.Label;
            }
            var lastSelect = body.Count > 0 ? body[body.Count - 1] as SelectNode : null;
            if (lastSelect != null && lastSelect.Branches.Count == 2)
            {
                var b0 = lastSelect.Branches[0];
                var b1 = lastSelect.Branches[1];
                if (Leaves(b1.Items) && b0.Items.Count == 0) return "repeat while " + b0.Label;
                if (Leaves(b0.Items) && b1.Items.Count == 0) return "repeat while " + b1.Label;
            }
            return "repeat";
        }

        private List<StructureItem> Sequence(List<StructNode> items)
        {
            var result = new List<StructureItem>();
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var action = item as ActionNode;
                var select = item as SelectNode;
                var loop = item as LoopNode;
                var iterate = item as IterateNode;
                var exit = item as ExitNode;
                if (action != null)
                {
                    result.AddRange(Function(action.Block, i + 1 < items.Count && items[i + 1] is ExitNode));
                }
                else if (select != null)
                {
                    var b = g.Block(select.Block);
                    result.AddRange(Function(select.Block, false));
                    var node = new SelectItem(b.Condition ?? b.Id) { Source = SourceOf(b) };
                    foreach (var branch in select.Branches)
                        node.Alternatives.Add(new SelectionBranch(branch.Label, Sequence(branch.Items).ToArray()));
                    result.Add(node);
                }
                else if (loop != null)
                {
                    var b = g.Block(loop.Header);
                    result.Add(new LoopItem(LoopAnnotation(loop))
                    {
                        Body = new StructureBranch(null, Sequence(loop.Body).ToArray()),
                        Source = SourceOf(b)
                    });
                }
                else if (iterate != null)
                {
                    var b = g.Block(iterate.Header);
                    result.Add(new IterateItem(b.Condition ?? b.Id)
                    {
                        Body = new StructureBranch(null, Sequence(iterate.Body).ToArray()),
                        Source = SourceOf(b)
                    });
                }
                else if (item is BreakNode)
                {
                    result.Add(new LoopExitItem());
                }
                else if (exit != null)
                {
                    var b = g.Block(exit.Block);
                    var name = b.ExitName ?? "return";
                    if (!exits.Contains(name)) exits.Add(name);
                    result.Add(new ExitItem(name) { Source = SourceOf(b) });
                }
            }
            return result;
        }
    }
}
