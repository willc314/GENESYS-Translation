#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Pentateuch.Absyn.Behaviour;
using Pentateuch.Absyn.Schema;
using Pentateuch.Absyn.State;

namespace Pentateuch.Absyn.Changes
{
    /// <summary>
    /// What the planner needs to know about the project as it stands, so that a
    /// second run updates what the first one made instead of making it again.
    /// </summary>
    public interface IModelIndex
    {
        /// <summary>Id of the entity of that class with that name, or null.</summary>
        string FindEntity(string conceptClass, string name);
    }

    public sealed class EmptyModelIndex : IModelIndex
    {
        public string FindEntity(string conceptClass, string name) { return null; }
    }

    /// <summary>
    /// How an exit of a function is named as an entity. Inside the abstract syntax
    /// an exit is known by its own text ('return g') and belongs to one function.
    /// In GENESYS it is an entity of class Exit, and names there are unique across
    /// the whole class, so the entity carries its function's name in front:
    /// 'Structurer.Reduce: return g'. The name is a function of the two texts and
    /// nothing else, so the same input always gives the same name (NFR-4).
    /// </summary>
    public static class ExitNaming
    {
        private const string Separator = ": ";

        /// <summary>The name of the Function entity, as it is in the project.</summary>
        public static string EntityName(string functionName, string exit)
        {
            return functionName + Separator + exit;
        }

        /// <summary>
        /// The exit's own text, given the entity's name. A name that does not start
        /// with the function's is returned as it is: an exit a modeller made by hand
        /// ('Yes', 'No') is not named this way.
        /// </summary>
        public static string LocalName(string functionName, string entityName)
        {
            var prefix = functionName + Separator;
            return entityName != null && entityName.Length > prefix.Length && entityName.StartsWith(prefix, StringComparison.Ordinal)
                ? entityName.Substring(prefix.Length)
                : entityName;
        }
    }

    /// <summary>
    /// How what an Iterate or Replicate runs over is named as a DomainSet entity:
    /// by the rule for exits, and for the same reason. A domain set a modeller made
    /// by hand ('# Customers') is not named this way and keeps its name when read.
    /// </summary>
    public static class DomainSetNaming
    {
        public static string EntityName(string functionName, string domain)
        {
            return ExitNaming.EntityName(functionName, domain);
        }

        public static string LocalName(string functionName, string entityName)
        {
            return ExitNaming.LocalName(functionName, entityName);
        }
    }

    /// <summary>
    /// Turns a translation result into the entities and relationships to create
    /// (CM-5: entities and relationships only, no layout). Order matters and is
    /// fixed: an entity is created before anything refers to it, and for state
    /// machines every state before any transition (AS-2.1 before AS-2.2), because a
    /// transition is an entity attached at both ends.
    /// </summary>
    public static class ModelPlanner
    {
        public static ChangeSet Plan(BehaviourModel model, IModelIndex index = null, string title = null)
        {
            index = index ?? new EmptyModelIndex();
            var set = new ChangeSet(title ?? "Create activity diagram for " + (model.Root != null ? model.Root.Name : "(none)"));
            var refs = new Dictionary<string, EntityRef>(StringComparer.Ordinal);
            var entityNames = new Dictionary<string, string>(StringComparer.Ordinal);
            var names = new HashSet<string>(StringComparer.Ordinal);
            var creations = new Creations(set);

            // 1. every function exists
            foreach (var f in model.Functions)
            {
                var name = UniqueName(f.Name, names);
                entityNames[f.Id] = name;
                var existing = index.FindEntity(SchemaConcepts.Function, name);
                refs[f.Id] = existing != null
                    ? EntityRef.Existing(existing)
                    : creations.Create(f.Id, SchemaConcepts.Function, name);
                var description = Describe(f);
                if (!string.IsNullOrEmpty(description))
                    set.Changes.Add(new SetAttribute(refs[f.Id], SchemaConcepts.Description, description, name));
            }

            // 2. exits, decomposition relationships and structure
            //
            // Every function gets Exit entities of its own. GENESYS keeps names unique
            // within a class and an exit is named after the text of a return statement,
            // so the bare text cannot be the entity name: two functions that both end
            // in 'return g' would ask for the same name. Nor should they share one
            // entity: that the text is the same is an accident of how two authors named
            // a variable, not one way of leaving that the two functions have in common.
            // The entity is therefore named after its function, see ExitNaming.
            foreach (var f in model.Functions)
            {
                foreach (var exit in f.Exits)
                {
                    var exitName = ExitNaming.EntityName(entityNames[f.Id], exit);
                    var existing = index.FindEntity(SchemaConcepts.Exit, exitName);
                    var exitRef = existing != null
                        ? EntityRef.Existing(existing)
                        : creations.Create(f.Id + "/exit:" + exit, SchemaConcepts.Exit, exitName);
                    creations.Relate(SchemaConcepts.ExitsBy, refs[f.Id], exitRef,
                        "'" + f.Name + "' exits by '" + exitName + "'");
                }
                if (f.Decomposition == null) continue;
                var children = new ChildCollector();
                children.Walk(f.Decomposition);
                // GENESYS will not add an Iterate or a Replicate without a DomainSet entity to
                // run over, so each thing this function iterates over becomes one, proposed here
                // where it is reviewed and undone with the rest. Named after the function, for
                // the reason its exits are: 'item in items' in two functions is two things.
                foreach (var domain in children.Domains)
                {
                    var domainName = DomainSetNaming.EntityName(entityNames[f.Id], domain);
                    if (index.FindEntity(SchemaConcepts.DomainSet, domainName) == null)
                        creations.Create(f.Id + "/domain:" + domain, SchemaConcepts.DomainSet, domainName);
                }
                foreach (var child in children.Ids)
                {
                    EntityRef target;
                    if (!refs.TryGetValue(child, out target)) continue;
                    var definition = model.Find(child);
                    creations.Relate(SchemaConcepts.DecomposedBy, refs[f.Id], target,
                        "'" + f.Name + "' decomposed by '" + (definition != null ? definition.Name : child) + "'");
                }
                set.Changes.Add(new SetStructure(refs[f.Id], Rewrite(f.Decomposition, refs), f.Name));
            }
            return set;
        }

        public static ChangeSet Plan(StateMachineModel machine, IModelIndex index = null, string title = null)
        {
            index = index ?? new EmptyModelIndex();
            var set = new ChangeSet(title ?? "Create state diagram for " + machine.Name);
            var refs = new Dictionary<string, EntityRef>(StringComparer.Ordinal);
            var names = new HashSet<string>(StringComparer.Ordinal);
            var creations = new Creations(set);

            // AS-2.1: states first
            foreach (var s in machine.States)
            {
                var name = UniqueName(s.Name, names);
                var existing = index.FindEntity(SchemaConcepts.State, name);
                refs[s.Id] = existing != null
                    ? EntityRef.Existing(existing)
                    : creations.Create(s.Id, SchemaConcepts.State, name);
                if (!string.IsNullOrEmpty(s.EntryBehaviour))
                    set.Changes.Add(new SetAttribute(refs[s.Id], SchemaConcepts.EntryBehaviour, s.EntryBehaviour, name));
                if (!string.IsNullOrEmpty(s.ExitBehaviour))
                    set.Changes.Add(new SetAttribute(refs[s.Id], SchemaConcepts.ExitBehaviour, s.ExitBehaviour, name));
            }

            // AS-2.2, AS-2.3: then a transition entity per edge, attached at both ends
            var transitionNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in machine.Transitions)
            {
                EntityRef source, target;
                if (!refs.TryGetValue(t.SourceStateId, out source) || !refs.TryGetValue(t.TargetStateId, out target))
                    continue;
                var name = UniqueName(t.Name ?? t.Id, transitionNames);
                // A transition already in the project under this name is the one an earlier run made
                // for the same edge: it is found, like a state, not made again. Without this a second
                // run of the same translation was refused ("a Transition named ... already exists").
                var known = index.FindEntity(SchemaConcepts.Transition, name);
                var reference = known != null ? EntityRef.Existing(known) : creations.Create(t.Id, SchemaConcepts.Transition, name);
                if (!string.IsNullOrEmpty(t.Trigger))
                    set.Changes.Add(new SetAttribute(reference, SchemaConcepts.Trigger, t.Trigger, name));
                if (!string.IsNullOrEmpty(t.Guard))
                    set.Changes.Add(new SetAttribute(reference, SchemaConcepts.Guard, t.Guard, name));
                creations.Relate(SchemaConcepts.ExitedBy, source, reference,
                    "'" + machine.FindState(t.SourceStateId).Name + "' exited by '" + name + "'");
                creations.Relate(SchemaConcepts.EnteredBy, target, reference,
                    "'" + machine.FindState(t.TargetStateId).Name + "' entered by '" + name + "'");
            }
            return set;
        }

        /// <summary>
        /// The one place a plan proposes a new entity or a relationship. GENESYS
        /// refuses a second entity of the same class and name, and a second
        /// relationship of the same kind between the same two entities, and one refusal
        /// undoes the whole set, so a plan must never ask for either twice. Whatever
        /// the callers get wrong, a repeated entity is answered with the reference to
        /// the one already proposed, a repeated relationship is left out, and nothing
        /// is added a second time.
        /// </summary>
        private sealed class Creations
        {
            private readonly ChangeSet set;
            private readonly Dictionary<string, EntityRef> proposed = new Dictionary<string, EntityRef>(StringComparer.Ordinal);
            private readonly HashSet<string> related = new HashSet<string>(StringComparer.Ordinal);

            public Creations(ChangeSet set) { this.set = set; }

            public EntityRef Create(string key, string conceptClass, string name)
            {
                var identity = conceptClass + "\n" + name;
                EntityRef earlier;
                if (proposed.TryGetValue(identity, out earlier)) return earlier;
                var reference = EntityRef.New(key);
                set.Changes.Add(new CreateEntity(key, conceptClass, name));
                proposed[identity] = reference;
                return reference;
            }

            public void Relate(string relation, EntityRef source, EntityRef target, string label)
            {
                if (!related.Add(relation + "\n" + source + "\n" + target)) return;
                set.Changes.Add(new CreateRelationship(relation, source, target, label));
            }
        }

        /// <summary>
        /// GENESYS entity names are unique within a class, a repeated name gets a
        /// counter.
        /// </summary>
        private static string UniqueName(string wanted, HashSet<string> taken)
        {
            var name = string.IsNullOrEmpty(wanted) ? "(unnamed)" : wanted;
            var unique = name;
            for (var n = 2; !taken.Add(unique); n++) unique = name + " (" + n + ")";
            return unique;
        }

        private static string Describe(FunctionDefinition f)
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(f.Description)) parts.Add(f.Description);
            if (f.Source != null && (f.Source.File != null || f.Source.Symbol != null))
                parts.Add("Source: " + f.Source);
            if (f.Status == DecompositionStatus.BeyondDepth) parts.Add("Not decomposed: beyond the chosen call depth.");
            if (f.Status == DecompositionStatus.NotReducible) parts.Add("Not decomposed: control flow does not reduce to nested constructs (see the translation report).");
            if (f.Status == DecompositionStatus.External) parts.Add("Not decomposed: no source available.");
            return string.Join(Environment.NewLine, parts);
        }

        private sealed class ChildCollector : StructureWalker
        {
            public readonly List<string> Ids = new List<string>();
            /// <summary>
            /// What the Iterates and Replicates run over, each once, in order of
            /// appearance.
            /// </summary>
            public readonly List<string> Domains = new List<string>();

            protected override void OnFunction(FunctionItem item)
            {
                if (!Ids.Contains(item.FunctionId)) Ids.Add(item.FunctionId);
            }

            protected override void OnIterate(IterateItem item) { Domain(item.Domain); }
            protected override void OnReplicate(ReplicateItem item) { Domain(item.Domain); }

            private void Domain(string domain)
            {
                if (!string.IsNullOrEmpty(domain) && !Domains.Contains(domain)) Domains.Add(domain);
            }
        }

        /// <summary>
        /// A copy of the structure whose function nodes carry entity references.
        /// </summary>
        private static Branch Rewrite(Branch branch, Dictionary<string, EntityRef> refs)
        {
            return new Rewriter(refs).Copy(branch);
        }

        private sealed class Rewriter : IStructureItemVisitor<StructureItem>
        {
            private readonly Dictionary<string, EntityRef> refs;

            public Rewriter(Dictionary<string, EntityRef> refs) { this.refs = refs; }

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

            // Branches are copied by Copy, which keeps each one's kind. The visitor
            // returns a StructureItem and a branch is not one, so these are never
            // the route a branch is copied by.
            public StructureItem VisitStructureBranch(StructureBranch branch) { return null; }
            public StructureItem VisitSelectionBranch(SelectionBranch branch) { return null; }
            public StructureItem VisitKillStatusBranch(KillStatusBranch branch) { return null; }
            public StructureItem VisitExitBranch(ExitBranch branch) { return null; }

            public StructureItem VisitFunction(FunctionItem item)
            {
                EntityRef target;
                var id = refs.TryGetValue(item.FunctionId, out target) ? target.ToString() : item.FunctionId;
                return new FunctionItem(id) { IsRecursiveReference = item.IsRecursiveReference, Source = item.Source };
            }

            public StructureItem VisitSelect(SelectItem item)
            {
                var copy = new SelectItem(item.Condition) { Source = item.Source };
                copy.Alternatives.AddRange(item.Alternatives.Select(CopyAlternative));
                return copy;
            }

            public StructureItem VisitParallel(ParallelItem item)
            {
                var copy = new ParallelItem { Source = item.Source };
                copy.Lanes.AddRange(item.Lanes.Select(CopyLane));
                return copy;
            }

            public StructureItem VisitLoop(LoopItem item)
            {
                return new LoopItem(item.Annotation) { Body = CopyBody(item.Body), Source = item.Source };
            }

            public StructureItem VisitLoopExit(LoopExitItem item) { return new LoopExitItem { Source = item.Source }; }

            public StructureItem VisitIterate(IterateItem item)
            {
                return new IterateItem(item.Domain) { Body = CopyBody(item.Body), Source = item.Source };
            }

            public StructureItem VisitReplicate(ReplicateItem item)
            {
                return new ReplicateItem(item.Domain)
                {
                    Body = CopyLane(item.Body),
                    Coordination = CopyLane(item.Coordination),
                    Source = item.Source
                };
            }

            public StructureItem VisitExit(ExitItem item) { return new ExitItem(item.Name) { Source = item.Source }; }
        }
    }
}
