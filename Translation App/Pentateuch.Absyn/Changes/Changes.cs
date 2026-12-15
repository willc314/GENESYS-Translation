#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Pentateuch.Absyn.Behaviour;

namespace Pentateuch.Absyn.Changes
{
    /// <summary>Which side a change falls on (CM-3.1).</summary>
    public enum ChangeSide
    {
        Model,
        Repository
    }

    /// <summary>
    /// One proposed change, as a Command: it is built, shown to the user, held, and
    /// only executed once the whole set has been accepted (CM-3.2). Commands are
    /// plain data so a set can cross from one process to the other, the executor
    /// for each side lives on that side and dispatches through IChangeVisitor.
    /// </summary>
    public interface IChange
    {
        ChangeSide Side { get; }
        /// <summary>One line for the review screen.</summary>
        string Describe();
        T Accept<T>(IChangeVisitor<T> visitor);
    }

    public interface IChangeVisitor<out T>
    {
        T Visit(CreateEntity change);
        T Visit(SetAttribute change);
        T Visit(DeleteEntity change);
        T Visit(CreateRelationship change);
        T Visit(DeleteRelationship change);
        T Visit(SetStructure change);
        T Visit(WriteFile change);
        T Visit(DeleteFile change);
    }

    /// <summary>
    /// Names an entity: one that exists (by the id the model gave it) or one that
    /// an earlier command of the same set creates (by the key that command chose).
    /// </summary>
    public sealed class EntityRef
    {
        private EntityRef(string value, bool isNew)
        {
            Value = value;
            IsNew = isNew;
        }

        public string Value { get; }
        public bool IsNew { get; }

        public static EntityRef Existing(string id) { return new EntityRef(id, false); }
        public static EntityRef New(string key) { return new EntityRef(key, true); }

        public override string ToString() { return IsNew ? "new:" + Value : Value; }

        public static EntityRef Parse(string text)
        {
            return text.StartsWith("new:", StringComparison.Ordinal) ? New(text.Substring(4)) : Existing(text);
        }
    }

    public sealed class CreateEntity : IChange
    {
        public CreateEntity(string key, string conceptClass, string name)
        {
            Key = key;
            ConceptClass = conceptClass;
            Name = name;
        }

        /// <summary>Key later commands use to refer to the new entity.</summary>
        public string Key { get; }
        /// <summary>
        /// Canonical class, see SchemaConcepts. Resolved against the project schema
        /// when applied (CM-2.2).
        /// </summary>
        public string ConceptClass { get; }
        public string Name { get; }

        public ChangeSide Side { get { return ChangeSide.Model; } }
        public string Describe() { return "create " + ConceptClass + " '" + Name + "'"; }
        public T Accept<T>(IChangeVisitor<T> visitor) { return visitor.Visit(this); }
    }

    public sealed class SetAttribute : IChange
    {
        public SetAttribute(EntityRef entity, string attribute, string value, string entityLabel = null)
        {
            Entity = entity;
            Attribute = attribute;
            Value = value;
            EntityLabel = entityLabel;
        }

        public EntityRef Entity { get; }
        public string Attribute { get; }
        public string Value { get; }
        public string EntityLabel { get; }

        public ChangeSide Side { get { return ChangeSide.Model; } }

        public string Describe()
        {
            var shown = Value == null ? "(empty)" : Value.Length > 60 ? Value.Substring(0, 57) + "..." : Value;
            return "set " + Attribute + " of '" + (EntityLabel ?? Entity.ToString()) + "' to \"" + shown.Replace("\r", "").Replace("\n", " / ") + "\"";
        }

        public T Accept<T>(IChangeVisitor<T> visitor) { return visitor.Visit(this); }
    }

    public sealed class DeleteEntity : IChange
    {
        public DeleteEntity(EntityRef entity, string entityLabel = null)
        {
            Entity = entity;
            EntityLabel = entityLabel;
        }

        public EntityRef Entity { get; }
        public string EntityLabel { get; }

        public ChangeSide Side { get { return ChangeSide.Model; } }
        public string Describe() { return "delete '" + (EntityLabel ?? Entity.ToString()) + "'"; }
        public T Accept<T>(IChangeVisitor<T> visitor) { return visitor.Visit(this); }
    }

    public sealed class CreateRelationship : IChange
    {
        public CreateRelationship(string relation, EntityRef source, EntityRef target, string label = null)
        {
            Relation = relation;
            Source = source;
            Target = target;
            Label = label;
        }

        /// <summary>Canonical relation, see SchemaConcepts.</summary>
        public string Relation { get; }
        public EntityRef Source { get; }
        public EntityRef Target { get; }
        public string Label { get; }

        public ChangeSide Side { get { return ChangeSide.Model; } }
        public string Describe() { return "relate " + (Label ?? Source + " " + Relation + " " + Target); }
        public T Accept<T>(IChangeVisitor<T> visitor) { return visitor.Visit(this); }
    }

    public sealed class DeleteRelationship : IChange
    {
        public DeleteRelationship(string relation, EntityRef source, EntityRef target, string label = null)
        {
            Relation = relation;
            Source = source;
            Target = target;
            Label = label;
        }

        public string Relation { get; }
        public EntityRef Source { get; }
        public EntityRef Target { get; }
        public string Label { get; }

        public ChangeSide Side { get { return ChangeSide.Model; } }
        public string Describe() { return "unrelate " + (Label ?? Source + " " + Relation + " " + Target); }
        public T Accept<T>(IChangeVisitor<T> visitor) { return visitor.Visit(this); }
    }

    /// <summary>
    /// Gives a function its decomposition: the constructs that sequence its
    /// children. Function nodes inside Structure carry entity references as text
    /// (ToString) in their FunctionId.
    /// </summary>
    public sealed class SetStructure : IChange
    {
        public SetStructure(EntityRef function, Branch structure, string functionLabel = null)
        {
            Function = function;
            Structure = structure;
            FunctionLabel = functionLabel;
        }

        public EntityRef Function { get; }
        public Branch Structure { get; }
        public string FunctionLabel { get; }

        public ChangeSide Side { get { return ChangeSide.Model; } }

        public string Describe()
        {
            var counter = new ConstructCounter();
            counter.Walk(Structure);
            return "set the behaviour of '" + (FunctionLabel ?? Function.ToString()) + "' (" + counter.Summary() + ")";
        }

        public T Accept<T>(IChangeVisitor<T> visitor) { return visitor.Visit(this); }
    }

    public sealed class WriteFile : IChange
    {
        public WriteFile(string relativePath, string content, bool overwrites)
        {
            RelativePath = relativePath;
            Content = content;
            Overwrites = overwrites;
        }

        /// <summary>Path relative to the root of the source repository.</summary>
        public string RelativePath { get; }
        public string Content { get; }
        public bool Overwrites { get; }

        public ChangeSide Side { get { return ChangeSide.Repository; } }

        public string Describe()
        {
            var lines = Content.Split('\n').Length;
            return (Overwrites ? "overwrite " : "create ") + RelativePath + " (" + lines + " lines)";
        }

        public T Accept<T>(IChangeVisitor<T> visitor) { return visitor.Visit(this); }
    }

    public sealed class DeleteFile : IChange
    {
        public DeleteFile(string relativePath)
        {
            RelativePath = relativePath;
        }

        public string RelativePath { get; }

        public ChangeSide Side { get { return ChangeSide.Repository; } }
        public string Describe() { return "delete " + RelativePath; }
        public T Accept<T>(IChangeVisitor<T> visitor) { return visitor.Visit(this); }
    }

    /// <summary>Counts constructs by kind, for one-line summaries.</summary>
    public sealed class ConstructCounter : StructureWalker
    {
        private readonly SortedDictionary<ConstructKind, int> counts = new SortedDictionary<ConstructKind, int>();

        public int Count(ConstructKind kind)
        {
            int n;
            return counts.TryGetValue(kind, out n) ? n : 0;
        }

        private void Bump(ConstructKind kind)
        {
            counts[kind] = Count(kind) + 1;
        }

        protected override void OnFunction(FunctionItem item) { Bump(ConstructKind.Function); }
        protected override void OnSelect(SelectItem item) { Bump(ConstructKind.Select); }
        protected override void OnParallel(ParallelItem item) { Bump(ConstructKind.Parallel); }
        protected override void OnLoop(LoopItem item) { Bump(ConstructKind.Loop); }
        protected override void OnLoopExit(LoopExitItem item) { Bump(ConstructKind.LoopExit); }
        protected override void OnIterate(IterateItem item) { Bump(ConstructKind.Iterate); }
        protected override void OnReplicate(ReplicateItem item) { Bump(ConstructKind.Replicate); }
        protected override void OnExit(ExitItem item) { Bump(ConstructKind.Exit); }

        public string Summary()
        {
            return counts.Count == 0 ? "empty" : string.Join(", ", counts.Select(p => p.Value + " " + p.Key));
        }
    }

    /// <summary>
    /// Everything one translation proposes to change, in the order it must be
    /// applied. Nothing in it has happened yet.
    /// </summary>
    public sealed class ChangeSet
    {
        public ChangeSet(string title)
        {
            Title = title;
            Changes = new List<IChange>();
        }

        public string Title { get; }
        public List<IChange> Changes { get; }

        public bool IsEmpty { get { return Changes.Count == 0; } }

        public IEnumerable<IChange> On(ChangeSide side)
        {
            return Changes.Where(c => c.Side == side);
        }

        /// <summary>What the user is shown before deciding (CM-3.1).</summary>
        public string Describe()
        {
            var lines = new List<string> { Title };
            foreach (var side in new[] { ChangeSide.Model, ChangeSide.Repository })
            {
                var changes = On(side).ToList();
                if (changes.Count == 0) continue;
                lines.Add((side == ChangeSide.Model ? "In the GENESYS project" : "In the source repository")
                    + " (" + changes.Count + (changes.Count == 1 ? " change):" : " changes):"));
                lines.AddRange(changes.Select(c => "  " + c.Describe()));
            }
            if (IsEmpty) lines.Add("  nothing to change");
            return string.Join("\n", lines);
        }
    }

    /// <summary>Outcome of applying a change set.</summary>
    public sealed class ApplyResult
    {
        public ApplyResult(bool applied, int count, string error, bool rolledBack)
        {
            Applied = applied;
            Count = count;
            Error = error;
            RolledBack = rolledBack;
        }

        /// <summary>True when every change was made.</summary>
        public bool Applied { get; }
        public int Count { get; }
        public string Error { get; }
        /// <summary>
        /// After a failure: true when everything done so far was undone (NFR-3).
        /// </summary>
        public bool RolledBack { get; }
        /// <summary>
        /// For created entities: the key chosen in the set, and the id the model gave.
        /// </summary>
        public Dictionary<string, string> CreatedIds { get; } = new Dictionary<string, string>();
    }

    /// <summary>Applies a set all or nothing.</summary>
    public interface IChangeExecutor
    {
        ApplyResult Apply(ChangeSet changes);
    }
}
