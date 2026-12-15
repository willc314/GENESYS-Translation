using System;
using System.Collections.Generic;
using System.Linq;
using Pentateuch.Absyn.Behaviour;
using Pentateuch.Absyn.Changes;
using Pentateuch.Absyn.Schema;
using Pentateuch.Absyn.State;

namespace Pentateuch.Genesys
{
    /// <summary>
    /// Reads activity diagrams (AS-1) and state machines (SA-1) out of a project
    /// into the shared abstract syntax, addressing everything through the schema
    /// map.
    /// </summary>
    public sealed class ModelReader
    {
        private readonly IGenesysRepository repository;
        private readonly SchemaMap schema;

        public ModelReader(IGenesysRepository repository, SchemaMap schema)
        {
            this.repository = repository;
            this.schema = schema;
        }

        /// <summary>
        /// The named function and, through its structure, every function below it
        /// (AS-1.1 to AS-1.4). Function ids in the result are entity ids.
        /// </summary>
        public BehaviourModel ReadBehaviour(string functionName)
        {
            var functionClass = schema.ClassName(SchemaConcepts.Function);
            var root = repository.FindEntity(functionClass, functionName);
            if (root == null)
                throw new RepositoryException("the project has no " + functionClass + " named '" + functionName + "'");
            var model = new BehaviourModel { RootId = root.Id };
            var description = schema.AttributeName(SchemaConcepts.Function, SchemaConcepts.Description);
            var exitsBy = schema.RelationName(SchemaConcepts.ExitsBy);
            var queue = new Queue<EntityInfo>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                var entity = queue.Dequeue();
                if (model.Contains(entity.Id)) continue;
                var definition = model.Add(new FunctionDefinition(entity.Id, entity.Name)
                {
                    Description = repository.GetAttribute(entity.Id, description),
                    Origin = FunctionOrigin.Method
                });
                // an Exit entity carries its function's name in front; inside the model an exit is its own text
                definition.Exits.AddRange(repository.GetTargets(entity.Id, exitsBy)
                    .Select(e => ExitNaming.LocalName(entity.Name, e.Name)));
                definition.Decomposition = (StructureBranch)repository.GetStructure(entity.Id);
                definition.Status = definition.Decomposition != null ? DecompositionStatus.Decomposed : DecompositionStatus.Leaf;
                if (definition.Decomposition == null) definition.Origin = FunctionOrigin.Action;
                if (definition.Decomposition == null) continue;
                var children = new Children();
                children.Walk(definition.Decomposition);
                foreach (var id in children.Ids)
                    if (!model.Contains(id)) queue.Enqueue(repository.GetEntity(id));
            }
            return model;
        }

        private sealed class Children : StructureWalker
        {
            public readonly List<string> Ids = new List<string>();

            protected override void OnFunction(FunctionItem item)
            {
                if (!Ids.Contains(item.FunctionId)) Ids.Add(item.FunctionId);
            }
        }

        /// <summary>
        /// The states of the project and the transitions between them (SA-1.1 to
        /// SA-1.3). A transition is an entity: the state it leaves reaches it through
        /// "exited by", the state it enters through "entered by", and it carries the
        /// trigger and the guard itself. The state the machine starts in. See Text for
        /// where the texts come from when the schema has no attribute for them.
        /// </summary>
        public StateMachineModel ReadStateMachine(string initialStateName)
        {
            var stateClass = schema.ClassName(SchemaConcepts.State);
            var states = repository.GetEntities(stateClass);
            if (!states.Any(s => s.Name == initialStateName))
                throw new RepositoryException("the project has no " + stateClass + " named '" + initialStateName + "'");

            var machine = new StateMachineModel("State machine starting at " + initialStateName);
            var enteredBy = schema.RelationName(SchemaConcepts.EnteredBy);
            var exitedBy = schema.RelationName(SchemaConcepts.ExitedBy);

            var source = new Dictionary<string, string>(StringComparer.Ordinal);
            var target = new Dictionary<string, string>(StringComparer.Ordinal);
            var transitions = new List<EntityInfo>();
            foreach (var s in states)
            {
                machine.States.Add(new StateNode(s.Id, s.Name)
                {
                    EntryBehaviour = Text(s.Id, SchemaConcepts.State, SchemaConcepts.EntryBehaviour),
                    ExitBehaviour = Text(s.Id, SchemaConcepts.State, SchemaConcepts.ExitBehaviour),
                    IsInitial = s.Name == initialStateName
                });
                foreach (var t in repository.GetTargets(s.Id, exitedBy))
                {
                    source[t.Id] = s.Id;
                    if (!transitions.Any(x => x.Id == t.Id)) transitions.Add(t);
                }
                foreach (var t in repository.GetTargets(s.Id, enteredBy))
                {
                    target[t.Id] = s.Id;
                    if (!transitions.Any(x => x.Id == t.Id)) transitions.Add(t);
                }
            }
            foreach (var t in transitions)
            {
                string from, to;
                if (!source.TryGetValue(t.Id, out from) || !target.TryGetValue(t.Id, out to)) continue;   // dangling at one end
                machine.Transitions.Add(new TransitionEdge(t.Id, from, to)
                {
                    Name = t.Name,
                    Trigger = Text(t.Id, SchemaConcepts.Transition, SchemaConcepts.Trigger),
                    Guard = Text(t.Id, SchemaConcepts.Transition, SchemaConcepts.Guard)
                });
            }
            foreach (var s in machine.States)
                s.IsFinal = !machine.Leaving(s.Id).Any() && !s.IsInitial;
            return machine;
        }

        /// <summary>
        /// A text of a state or transition: from its own attribute where the project's
        /// schema has one, otherwise from the section of the description the executor
        /// keeps it in (DescriptionSections). Null when there is neither, or nothing
        /// was set.
        /// </summary>
        private string Text(string entityId, string classConcept, string attributeConcept)
        {
            string value;
            if (schema.HasAttribute(classConcept, attributeConcept))
                value = repository.GetAttribute(entityId, schema.AttributeName(classConcept, attributeConcept));
            else if (schema.HasAttribute(classConcept, SchemaConcepts.Description))
                value = DescriptionSections.Get(repository.GetAttribute(entityId, schema.AttributeName(classConcept, SchemaConcepts.Description)), attributeConcept);
            else
                value = null;
            return string.IsNullOrEmpty(value) ? null : value;
        }
    }
}
