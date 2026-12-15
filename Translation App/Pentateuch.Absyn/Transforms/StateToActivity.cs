#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Pentateuch.Absyn.Behaviour;
using Pentateuch.Absyn.State;
using Pentateuch.Absyn.Structuring;

namespace Pentateuch.Absyn.Transforms
{
    public sealed class StateToActivityOptions
    {
        /// <summary>SA-3: also show states and transitions the traversal did not reach.</summary>
        public bool IncludeUnreached { get; set; }

        public ExitPolicy ExitPolicy { get; set; }
    }

    public sealed class StateToActivityResult
    {
        public StateToActivityResult(BehaviourModel model, List<Diagnostic> diagnostics)
        {
            Model = model;
            Diagnostics = diagnostics;
        }

        /// <summary>Null when the state machine does not reduce to nested constructs.</summary>
        public BehaviourModel Model { get; }
        public List<Diagnostic> Diagnostics { get; }
    }

    /// <summary>
    /// State diagram to activity diagram (SA-*).
    ///
    /// A state machine is a graph: states joined by transitions. A GENESYS activity
    /// diagram is not a graph, it is nested constructs (C-11). So this direction
    /// needs the same reduction as code extraction: the machine becomes a control
    /// flow graph (a block per state behaviour, SA-2.1, a decision per state with
    /// guarded transitions, SA-2.2, an edge per transition, SA-2.3) and the
    /// Structurer reduces it. A machine whose transitions do not nest
    /// is reported in the same terms as a method whose control flow does not (CM-4.2).
    /// </summary>
    public static class StateToActivity
    {
        public static StateToActivityResult Translate(StateMachineModel machine, StateToActivityOptions options = null)
        {
            options = options ?? new StateToActivityOptions();
            var diagnostics = new List<Diagnostic>();
            var initial = machine.States.Where(s => s.IsInitial).ToList();
            if (initial.Count != 1)
            {
                diagnostics.Add(new Diagnostic(DiagnosticCodes.UnmappedElement, Severity.Error, machine.Name,
                    initial.Count == 0
                        ? "the state machine has no initial state, so there is nowhere for the activity to start"
                        : "the state machine has " + initial.Count + " initial states; an activity has one start"));
                return new StateToActivityResult(null, diagnostics);
            }

            var graph = ToFlowGraph(machine, initial[0], diagnostics);
            var result = Structurer.Structure(graph, options.ExitPolicy);
            diagnostics.AddRange(result.Diagnostics.Where(d => d.Code != DiagnosticCodes.NoteUnreachable));

            var reachable = new HashSet<string>(graph.Reachable());
            var unreached = machine.States.Where(s => !reachable.Contains(s.Id)).ToList();

            if (!result.Ok) return new StateToActivityResult(null, diagnostics);

            var rootId = "SM:" + machine.Name;
            var model = new BehaviourModel { RootId = rootId };
            var root = model.Add(new FunctionDefinition(rootId, machine.Name)
            {
                Origin = FunctionOrigin.Method,
                Status = DecompositionStatus.Decomposed,
                Description = "Behaviour of state machine " + machine.Name
            });
            var lowered = Lowering.Lower(result, rootId);
            root.Decomposition = lowered.Root;
            root.Exits.AddRange(lowered.Exits);
            foreach (var action in lowered.Actions) model.Add(action);

            foreach (var state in unreached)
            {
                if (options.IncludeUnreached)
                {
                    // SA-3: shown, but outside the flow, because no transition leads to it.
                    var extra = model.Add(new FunctionDefinition(rootId + "#unreached:" + state.Id, state.Name)
                    {
                        Origin = FunctionOrigin.Action,
                        Status = DecompositionStatus.Leaf,
                        Description = state.EntryBehaviour
                    });
                    diagnostics.Add(new Diagnostic(DiagnosticCodes.UnreachedState, Severity.Info, machine.Name,
                        "state '" + state.Name + "' is not reached from the initial state; it was created as a "
                        + "function outside the flow") { Construct = state.Name, Related = { extra.Id } });
                }
                else
                {
                    diagnostics.Add(new Diagnostic(DiagnosticCodes.UnreachedState, Severity.Warning, machine.Name,
                        "state '" + state.Name + "' is not reached from the initial state and was left out")
                    { Construct = state.Name });
                }
            }
            return new StateToActivityResult(model, diagnostics);
        }

        /// <summary>One block per state, one edge per transition.</summary>
        public static FlowGraph ToFlowGraph(StateMachineModel machine, StateNode initial, List<Diagnostic> diagnostics)
        {
            var graph = new FlowGraph(machine.Name);
            var ordered = new List<StateNode> { initial };
            ordered.AddRange(machine.States.Where(s => s != initial));
            foreach (var state in ordered)
            {
                var block = new FlowBlock(state.Id) { Name = state.Name };
                if (!string.IsNullOrEmpty(state.EntryBehaviour)) block.Statements.Add(state.EntryBehaviour);
                if (!string.IsNullOrEmpty(state.ExitBehaviour)) block.Statements.Add(state.ExitBehaviour);
                if (block.Statements.Count == 0) block.Statements.Add(state.Name);
                graph.AddBlock(block);
            }
            graph.Entry = initial.Id;
            foreach (var state in ordered)
            {
                var block = graph.Block(state.Id);
                var leaving = machine.Leaving(state.Id).ToList();
                var known = leaving.Where(t => machine.FindState(t.TargetStateId) != null).ToList();
                foreach (var t in leaving.Except(known))
                    diagnostics.Add(new Diagnostic(DiagnosticCodes.UnmappedElement, Severity.Warning, machine.Name,
                        "transition '" + (t.Name ?? t.Id) + "' enters a state that is not part of the machine and was left out")
                    { Construct = t.Name ?? t.Id });

                if (known.Count == 0)
                {
                    block.Kind = BlockKind.Return;
                    block.ExitName = state.IsFinal ? state.Name : state.Name + " (no way on)";
                    graph.AddEdge(state.Id, FlowGraph.Exit);
                }
                else if (known.Count == 1 && string.IsNullOrEmpty(known[0].Guard) && string.IsNullOrEmpty(known[0].Trigger))
                {
                    graph.AddEdge(state.Id, known[0].TargetStateId);
                }
                else
                {
                    block.Kind = BlockKind.Branch;
                    block.Condition = "leaving " + state.Name;
                    var used = new HashSet<string>();
                    foreach (var t in known)
                    {
                        var label = Label(t);
                        var unique = label;
                        for (var n = 2; !used.Add(unique); n++) unique = label + " (" + n + ")";
                        graph.AddEdge(state.Id, t.TargetStateId, unique);
                    }
                    if (known.Count == 1)
                    {
                        // a single guarded transition: the state is left only when the guard holds
                        graph.AddEdge(state.Id, state.Id, "otherwise stay in " + state.Name,
                            new EdgeOrigin(EdgeKind.LoopBack, "", null));
                    }
                }
            }
            return graph;
        }

        private static string Label(TransitionEdge t)
        {
            var hasTrigger = !string.IsNullOrEmpty(t.Trigger);
            var hasGuard = !string.IsNullOrEmpty(t.Guard);
            if (hasTrigger && hasGuard) return "on " + t.Trigger + " when " + t.Guard;
            if (hasTrigger) return "on " + t.Trigger;
            if (hasGuard) return t.Guard;
            return t.Name ?? "to " + t.TargetStateId;
        }
    }
}
