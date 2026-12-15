using System;
using System.Collections.Generic;
using System.Linq;
using Pentateuch.Absyn.Behaviour;
using Pentateuch.Absyn.Changes;
using Pentateuch.Absyn.Schema;

namespace Pentateuch.Genesys
{
    /// <summary>
    /// Applies the model side of a change set, all or nothing (NFR-3). The Client
    /// API offers no transaction (its guide describes none), so atomicity is by
    /// compensation: before each change the executor records how to undo it, and on
    /// any failure it runs those records backwards. If an undo step itself fails
    /// the result says so, the tool cannot promise more than the API allows. Names
    /// in the commands are the tool's own, they are resolved against the project
    /// schema here, at the moment of use (CM-2.2).
    /// </summary>
    public sealed class ModelChangeExecutor : IChangeExecutor, IChangeVisitor<bool>
    {
        private readonly IGenesysRepository repository;
        private readonly SchemaMap schema;
        private readonly Dictionary<string, string> created = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> classOf = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<Action> undo = new List<Action>();

        public ModelChangeExecutor(IGenesysRepository repository, SchemaMap schema)
        {
            this.repository = repository;
            this.schema = schema;
        }

        public ApplyResult Apply(ChangeSet changes)
        {
            created.Clear();
            classOf.Clear();
            undo.Clear();
            var done = 0;
            try
            {
                foreach (var change in changes.On(ChangeSide.Model))
                {
                    change.Accept(this);
                    done++;
                }
            }
            catch (Exception ex)
            {
                var rolledBack = true;
                for (var i = undo.Count - 1; i >= 0; i--)
                {
                    try { undo[i](); }
                    catch (Exception) { rolledBack = false; }
                }
                return new ApplyResult(false, 0, ex.Message, rolledBack);
            }
            var result = new ApplyResult(true, done, null, false);
            foreach (var pair in created) result.CreatedIds[pair.Key] = pair.Value;
            return result;
        }

        private string Resolve(EntityRef reference)
        {
            if (!reference.IsNew) return reference.Value;
            string id;
            if (!created.TryGetValue(reference.Value, out id))
                throw new RepositoryException("the change set refers to '" + reference.Value + "' before creating it");
            return id;
        }

        /// <summary>
        /// The canonical class of an entity, needed to resolve its attribute names.
        /// </summary>
        private string ConceptClassOf(EntityRef reference, string id)
        {
            string concept;
            if (reference.IsNew && classOf.TryGetValue(reference.Value, out concept)) return concept;
            var actual = repository.GetEntity(id).ClassName;
            foreach (var candidate in SchemaConcepts.Classes)
                if (schema.FindClass(candidate) != null
                    && string.Equals(schema.ClassName(candidate), actual, StringComparison.OrdinalIgnoreCase))
                    return candidate;
            return actual;
        }

        public bool Visit(CreateEntity change)
        {
            var id = repository.CreateEntity(schema.ClassName(change.ConceptClass), change.Name);
            created[change.Key] = id;
            classOf[change.Key] = change.ConceptClass;
            undo.Add(() => repository.DeleteEntity(id));
            return true;
        }

        public bool Visit(SetAttribute change)
        {
            var id = Resolve(change.Entity);
            var concept = ConceptClassOf(change.Entity, id);
            var value = change.Value;
            string attribute;
            if (!schema.HasAttribute(concept, change.Attribute) && DescriptionSections.CanHold(change.Attribute)
                && schema.HasAttribute(concept, SchemaConcepts.Description))
            {
                // The base schema of GENESYS has no attribute for a state's entry or exit behaviour
                // or for a transition's trigger. Rather than fail, or drop what was asked for, it is
                // kept in the description under its own heading, where the reader looks for it.
                attribute = schema.AttributeName(concept, SchemaConcepts.Description);
                var description = repository.GetAttribute(id, attribute);
                repository.SetAttribute(id, attribute, DescriptionSections.Set(description, change.Attribute, value));
                if (!change.Entity.IsNew) undo.Add(() => repository.SetAttribute(id, attribute, description));
                return true;
            }
            attribute = schema.AttributeName(concept, change.Attribute);
            var before = repository.GetAttribute(id, attribute);
            repository.SetAttribute(id, attribute, value);
            if (!change.Entity.IsNew) undo.Add(() => repository.SetAttribute(id, attribute, before));
            return true;
        }

        public bool Visit(DeleteEntity change)
        {
            // Deleting cannot be undone faithfully (the entity's relationships go with it),
            // so it is refused rather than made part of a set that claims to be atomic.
            throw new RepositoryException("deleting entities is not supported inside a change set: it cannot be undone");
        }

        public bool Visit(CreateRelationship change)
        {
            var relation = schema.RelationName(change.Relation);
            var source = Resolve(change.Source);
            var target = Resolve(change.Target);
            // On a second run the relationship is there already, and GENESYS refuses to define
            // one twice ("The relationship is already defined", which undid a whole second run).
            // What the change asks for already holds, so there is nothing to do or to undo.
            if (repository.GetTargets(source, relation).Any(t => t.Id == target)) return true;
            repository.CreateRelationship(relation, source, target);
            // A relationship to an entity this set created goes when that entity is deleted
            // on undo, so only one between two entities that already existed needs its own undo.
            if (!change.Source.IsNew && !change.Target.IsNew)
                undo.Add(() => repository.DeleteRelationship(relation, source, target));
            return true;
        }

        public bool Visit(DeleteRelationship change)
        {
            var relation = schema.RelationName(change.Relation);
            var source = Resolve(change.Source);
            var target = Resolve(change.Target);
            var existed = repository.GetTargets(source, relation).Any(t => t.Id == target);
            repository.DeleteRelationship(relation, source, target);
            if (existed) undo.Add(() => repository.CreateRelationship(relation, source, target));
            return true;
        }

        public bool Visit(SetStructure change)
        {
            var id = Resolve(change.Function);
            // A function this set created had no structure before and is deleted on undo,
            // structure and all, so only one that already existed needs its old structure
            // read and put back. This also keeps a first run, and its undo, to the calls
            // that are known to work against a real repository.
            var before = change.Function.IsNew ? null : repository.GetStructure(id);
            repository.SetStructure(id, new ReferenceResolver(this).Copy(change.Structure));
            if (!change.Function.IsNew) undo.Add(() => repository.SetStructure(id, before));
            return true;
        }

        public bool Visit(WriteFile change) { return false; }
        public bool Visit(DeleteFile change) { return false; }

        /// <summary>
        /// Replaces the entity references in function nodes by the ids the model has
        /// given.
        /// </summary>
        private sealed class ReferenceResolver : IStructureItemVisitor<StructureItem>
        {
            private readonly ModelChangeExecutor owner;

            public ReferenceResolver(ModelChangeExecutor owner) { this.owner = owner; }

            public Branch Copy(Branch branch)
            {
                if (branch == null) return null;
                var items = branch.Items.Select(i => i.Accept(this)).ToArray();
                var selection = branch as SelectionBranch;
                if (selection != null) return new SelectionBranch(branch.Annotation, items);
                var lane = branch as KillStatusBranch;
                if (lane != null) return new KillStatusBranch(branch.Annotation, items);
                var exit = branch as ExitBranch;
                if (exit != null) return new ExitBranch(exit.ExitName, items);
                return new StructureBranch(branch.Annotation, items);
            }

            private SelectionBranch CopyAlternative(SelectionBranch branch) { return (SelectionBranch)Copy(branch); }
            private KillStatusBranch CopyLane(KillStatusBranch branch) { return (KillStatusBranch)Copy(branch); }
            private StructureBranch CopyBody(StructureBranch branch) { return (StructureBranch)Copy(branch); }

            // Copy keeps each branch's kind; the visitor yields a StructureItem and a
            // branch is not one, so a branch is never copied through these.
            public StructureItem VisitStructureBranch(StructureBranch branch) { return null; }
            public StructureItem VisitSelectionBranch(SelectionBranch branch) { return null; }
            public StructureItem VisitKillStatusBranch(KillStatusBranch branch) { return null; }
            public StructureItem VisitExitBranch(ExitBranch branch) { return null; }

            public StructureItem VisitFunction(FunctionItem item)
            {
                return new FunctionItem(owner.Resolve(EntityRef.Parse(item.FunctionId)))
                {
                    IsRecursiveReference = item.IsRecursiveReference
                };
            }

            public StructureItem VisitSelect(SelectItem item)
            {
                var copy = new SelectItem(item.Condition);
                copy.Alternatives.AddRange(item.Alternatives.Select(CopyAlternative));
                return copy;
            }

            public StructureItem VisitParallel(ParallelItem item)
            {
                var copy = new ParallelItem();
                copy.Lanes.AddRange(item.Lanes.Select(CopyLane));
                return copy;
            }

            public StructureItem VisitLoop(LoopItem item) { return new LoopItem(item.Annotation) { Body = CopyBody(item.Body) }; }
            public StructureItem VisitLoopExit(LoopExitItem item) { return new LoopExitItem(); }
            public StructureItem VisitIterate(IterateItem item) { return new IterateItem(item.Domain) { Body = CopyBody(item.Body) }; }

            public StructureItem VisitReplicate(ReplicateItem item)
            {
                return new ReplicateItem(item.Domain) { Body = CopyLane(item.Body), Coordination = CopyLane(item.Coordination) };
            }

            public StructureItem VisitExit(ExitItem item) { return new ExitItem(item.Name); }
        }
    }
}
