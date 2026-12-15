#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Pentateuch.Absyn.Behaviour;
using Pentateuch.Absyn.State;

namespace Pentateuch.Absyn.Transforms
{
    public sealed class ActivityToStateResult
    {
        public ActivityToStateResult(StateMachineModel machine, List<Diagnostic> diagnostics)
        {
            Machine = machine;
            Diagnostics = diagnostics;
        }

        /// <summary>Null when the activity has no state machine equivalent (AS-3).</summary>
        public StateMachineModel Machine { get; }
        public List<Diagnostic> Diagnostics { get; }
    }

    /// <summary>
    /// Activity diagram to state diagram (AS-*).
    ///
    /// AS-2.1  a state for each action node, named from that node
    /// AS-2.2  a transition entity for each control flow edge
    /// AS-2.3  the guard of a decision carried on each transition leaving it
    /// AS-2.4  a loop becomes a transition returning to an earlier state
    /// AS-3    Parallel and Replicate have no state machine equivalent (C-12):
    ///         the construct and its node are reported and no machine is produced
    ///
    /// The translation walks the construct tree carrying "pending" transitions:
    /// the states control can be coming from, each with the guards met on the way.
    /// Reaching an action node turns every pending transition into a real one.
    /// </summary>
    public sealed class ActivityToState : IStructureItemVisitor<List<ActivityToState.Pending>>
    {
        /// <summary>A transition that has left a state and not yet arrived anywhere.</summary>
        public sealed class Pending
        {
            public Pending(string source, List<string> guards)
            {
                Source = source;
                Guards = guards;
            }

            public string Source { get; }
            public List<string> Guards { get; }

            public Pending With(string guard)
            {
                var guards = new List<string>(Guards);
                if (!string.IsNullOrEmpty(guard)) guards.Add(guard);
                return new Pending(Source, guards);
            }
        }

        private sealed class Stop : Exception { }

        private readonly BehaviourModel model;
        private readonly FunctionDefinition function;
        private readonly StateMachineModel machine;
        private readonly List<Diagnostic> diagnostics = new List<Diagnostic>();
        private readonly Dictionary<StructureItem, string> stateOf = new Dictionary<StructureItem, string>();
        private readonly HashSet<string> transitionKeys = new HashSet<string>();
        private readonly Stack<List<Pending>> loopExits = new Stack<List<Pending>>();
        private List<Pending> incoming;
        private int stateCount;

        private ActivityToState(BehaviourModel model, FunctionDefinition function)
        {
            this.model = model;
            this.function = function;
            machine = new StateMachineModel(function.Name);
        }

        public static ActivityToStateResult Translate(BehaviourModel model, string functionId)
        {
            var function = model.Find(functionId);
            if (function == null) throw new ArgumentException("no function '" + functionId + "' in the model");
            var translator = new ActivityToState(model, function);
            if (function.Decomposition == null)
            {
                translator.diagnostics.Add(new Diagnostic(DiagnosticCodes.UnmappedElement, Severity.Error,
                    function.Name, "the function has no activity diagram to translate"));
                return new ActivityToStateResult(null, translator.diagnostics);
            }
            try
            {
                var start = translator.AddState("Start", null);
                start.IsInitial = true;
                var open = translator.Flow(function.Decomposition,
                    new List<Pending> { new Pending(start.Id, new List<string>()) });
                if (open.Count > 0)
                {
                    var end = translator.AddState("End", null);
                    end.IsFinal = true;
                    foreach (var p in open) translator.AddTransition(p, end.Id);
                }
            }
            catch (Stop)
            {
                return new ActivityToStateResult(null, translator.diagnostics);
            }
            return new ActivityToStateResult(translator.machine, translator.diagnostics);
        }

        private StateNode AddState(string name, string behaviour)
        {
            stateCount++;
            var state = new StateNode(function.Id + "/state" + stateCount, name) { EntryBehaviour = behaviour };
            machine.States.Add(state);
            return state;
        }

        private void AddTransition(Pending pending, string target)
        {
            var guard = pending.Guards.Count == 0 ? null
                : pending.Guards.Count == 1 ? pending.Guards[0]
                : string.Join(" and ", pending.Guards.Select(g => "(" + g + ")"));
            var key = pending.Source + "\n" + target + "\n" + guard;
            if (!transitionKeys.Add(key)) return;
            var source = machine.FindState(pending.Source);
            var destination = machine.FindState(target);
            machine.Transitions.Add(new TransitionEdge(
                function.Id + "/transition" + (machine.Transitions.Count + 1), pending.Source, target)
            {
                Name = source.Name + " to " + destination.Name,
                Guard = guard
            });
        }

        /// <summary>Runs the pending transitions through a branch and returns the ones that come out the far end.</summary>
        private List<Pending> Flow(Branch branch, List<Pending> pending)
        {
            foreach (var item in branch.Items)
            {
                incoming = pending;
                pending = item.Accept(this);
            }
            return pending;
        }

        // A branch reached through the visitor passes the pending transitions through its items.
        public List<Pending> VisitStructureBranch(StructureBranch branch) { return Flow(branch, incoming); }
        public List<Pending> VisitSelectionBranch(SelectionBranch branch) { return Flow(branch, incoming); }
        public List<Pending> VisitKillStatusBranch(KillStatusBranch branch) { return Flow(branch, incoming); }
        public List<Pending> VisitExitBranch(ExitBranch branch) { return Flow(branch, incoming); }

        private static List<Pending> Merge(List<Pending> a, IEnumerable<Pending> b)
        {
            var result = new List<Pending>(a);
            foreach (var p in b)
            {
                var key = p.Source + "\n" + string.Join("\n", p.Guards);
                if (!result.Any(q => q.Source + "\n" + string.Join("\n", q.Guards) == key)) result.Add(p);
            }
            return result;
        }

        public List<Pending> VisitFunction(FunctionItem item)
        {
            string stateId;
            if (!stateOf.TryGetValue(item, out stateId))
            {
                var definition = model.Find(item.FunctionId);
                var name = definition != null ? definition.Name : item.FunctionId;
                var behaviour = definition != null ? definition.Description : null;
                stateId = AddState(name, behaviour).Id;
                stateOf[item] = stateId;
            }
            foreach (var p in incoming) AddTransition(p, stateId);
            return new List<Pending> { new Pending(stateId, new List<string>()) };
        }

        public List<Pending> VisitSelect(SelectItem item)
        {
            var arriving = incoming;
            var result = new List<Pending>();
            foreach (var branch in item.Alternatives)
            {
                var guarded = arriving.Select(p => p.With(branch.Annotation)).ToList();
                result = Merge(result, Flow(branch, guarded));
            }
            return result;
        }

        public List<Pending> VisitLoop(LoopItem item)
        {
            var arriving = incoming;
            loopExits.Push(new List<Pending>());
            var around = Flow(item.Body, arriving);
            // AS-2.4: whatever reaches the end of the body goes back to the start of it.
            // The second pass adds those returning transitions; states already exist.
            Flow(item.Body, around);
            return loopExits.Pop();
        }

        public List<Pending> VisitLoopExit(LoopExitItem item)
        {
            if (loopExits.Count == 0)
            {
                diagnostics.Add(new Diagnostic(DiagnosticCodes.UnmappedElement, Severity.Error, function.Name,
                    "a Loop Exit stands outside any Loop"));
                throw new Stop();
            }
            var merged = Merge(loopExits.Pop(), incoming);
            loopExits.Push(merged);
            return new List<Pending>();
        }

        public List<Pending> VisitIterate(IterateItem item)
        {
            var arriving = incoming;
            var each = "next of " + item.Domain;
            var done = "no more of " + item.Domain;
            var around = Flow(item.Body, arriving.Select(p => p.With(each)).ToList());
            Flow(item.Body, around.Select(p => p.With(each)).ToList());
            return Merge(arriving.Select(p => p.With(done)).ToList(), around.Select(p => p.With(done)));
        }

        public List<Pending> VisitExit(ExitItem item)
        {
            var final = machine.States.FirstOrDefault(s => s.IsFinal && s.Name == "Exit: " + item.Name);
            if (final == null)
            {
                final = AddState("Exit: " + item.Name, null);
                final.IsFinal = true;
            }
            foreach (var p in incoming) AddTransition(p, final.Id);
            return new List<Pending>();
        }

        public List<Pending> VisitParallel(ParallelItem item)
        {
            return NoEquivalent(item, "Parallel");
        }

        public List<Pending> VisitReplicate(ReplicateItem item)
        {
            return NoEquivalent(item, "Replicate");
        }

        private List<Pending> NoEquivalent(StructureItem item, string construct)
        {
            var firstFunction = FirstFunction(item);
            var node = firstFunction != null ? (model.Find(firstFunction.FunctionId)?.Name ?? firstFunction.FunctionId) : "(no node)";
            var d = new Diagnostic(DiagnosticCodes.NoStateEquivalent, Severity.Error, function.Name,
                "the " + construct + " construct beginning at node '" + node + "' has no state machine equivalent: "
                + "a state machine is in one state at a time and cannot express branches that run together. "
                + "No state machine was produced.")
            {
                Construct = construct,
                Source = item.Source
            };
            if (firstFunction != null) d.Related.Add(firstFunction.FunctionId);
            diagnostics.Add(d);
            throw new Stop();
        }

        private static FunctionItem FirstFunction(StructureItem item)
        {
            var function = item as FunctionItem;
            if (function != null) return function;
            foreach (var branch in item.Branches)
                foreach (var child in branch.Items)
                {
                    var found = FirstFunction(child);
                    if (found != null) return found;
                }
            return null;
        }
    }
}
