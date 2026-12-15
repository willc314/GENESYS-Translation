#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pentateuch.Absyn.State
{
    public sealed class StateNode
    {
        public StateNode(string id, string name)
        {
            Id = id;
            Name = name;
        }

        public string Id { get; }
        public string Name { get; set; }
        /// <summary>Behaviour performed on entering the state (SA-1.1).</summary>
        public string EntryBehaviour { get; set; }
        /// <summary>Behaviour performed on leaving the state (SA-1.1).</summary>
        public string ExitBehaviour { get; set; }
        public bool IsInitial { get; set; }
        public bool IsFinal { get; set; }
        public string Description { get; set; }
    }

    /// <summary>
    /// A transition. In GENESYS this is an entity of its own, not an attribute of a
    /// state: a State reaches the transitions entering it through "entered by", and
    /// the trigger and guard live on the Transition entity.
    /// </summary>
    public sealed class TransitionEdge
    {
        public TransitionEdge(string id, string sourceStateId, string targetStateId)
        {
            Id = id;
            SourceStateId = sourceStateId;
            TargetStateId = targetStateId;
        }

        public string Id { get; }
        public string Name { get; set; }
        public string SourceStateId { get; }
        public string TargetStateId { get; }
        public string Trigger { get; set; }
        public string Guard { get; set; }
        public string Effect { get; set; }
    }

    public sealed class StateMachineModel
    {
        public StateMachineModel(string name)
        {
            Name = name;
            States = new List<StateNode>();
            Transitions = new List<TransitionEdge>();
        }

        public string Name { get; set; }
        public List<StateNode> States { get; }
        public List<TransitionEdge> Transitions { get; }

        public StateNode FindState(string id)
        {
            return States.FirstOrDefault(s => s.Id == id);
        }

        public IEnumerable<TransitionEdge> Leaving(string stateId)
        {
            return Transitions.Where(t => t.SourceStateId == stateId);
        }

        public IEnumerable<TransitionEdge> Entering(string stateId)
        {
            return Transitions.Where(t => t.TargetStateId == stateId);
        }
    }
}
