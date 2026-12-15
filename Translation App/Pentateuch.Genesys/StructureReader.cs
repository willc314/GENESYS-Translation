#nullable enable
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Pentateuch.Absyn.Behaviour;
using Vitech.Genesys.Client;

namespace Pentateuch.Genesys;

/// <summary>
/// Reads a GENESYS structure into the flat form StructureAssembler
/// turns into a tree.
///
/// It does nothing but extract. GENESYS reports a structure as a flat list with
/// the nesting held in each item's Owner, so this records exactly that and leaves
/// the tree building to a class with no vendor types in it, which can therefore be
/// tested without a licence.
///
/// NOT YET RUN AGAINST GENESYS. Everything here is written against the traversal
/// interface as StructureItemExporter already uses it, so the calls are the ones
/// the vendor's own sample makes, but no run has confirmed it.
/// </summary>
internal class StructureReader : IStructureItemVisitor
{
    private readonly List<FlatStructureItem> items = new();
    private readonly Dictionary<object, string> ids = new(ReferenceComparer.Instance);

    public IReadOnlyList<FlatStructureItem> Items => items;

    /// <summary>
    /// An id per item, made up here rather than read from the vendor, because
    /// nothing in the traversal API is documented as a stable identifier and
    /// references are stable for the length of one traversal.
    /// </summary>
    private string IdOf(object item)
    {
        if (!ids.TryGetValue(item, out var id))
        {
            id = "i" + ids.Count;
            ids.Add(item, id);
        }
        return id;
    }

    private FlatStructureItem Record(IStructureItem item, StructureItemKind kind,
                                     string? name = null, string? annotation = null)
    {
        var recorded = new FlatStructureItem(IdOf(item), item.Owner == null ? null : IdOf(item.Owner), kind)
        {
            Name = name,
            Annotation = annotation
        };
        items.Add(recorded);
        return recorded;
    }

    // Constructs. Each names the entity it points at, where it has one: GENESYS
    // constructs reference entities rather than containing them.
    public void VisitFunction(IFunctionConstruct c) =>
        Record(c, StructureItemKind.Function, c.GetFunction()?.Name);

    public void VisitSelect(ISelectConstruct c) => Record(c, StructureItemKind.Select);

    public void VisitParallel(IParallelConstruct c) => Record(c, StructureItemKind.Parallel);

    public void VisitLoop(ILoopConstruct c) =>
        Record(c, StructureItemKind.Loop, annotation: c.Annotation);

    public void VisitLoopExit(ILoopExitConstruct c) => Record(c, StructureItemKind.LoopExit);

    public void VisitIterate(IIterateConstruct c) =>
        Record(c, StructureItemKind.Iterate, c.GetDomainSet()?.Name);

    public void VisitReplicate(IReplicateConstruct c) =>
        Record(c, StructureItemKind.Replicate, c.GetDomainSet()?.Name);

    public void VisitExit(IExitConstruct c) =>
        Record(c, StructureItemKind.Exit, c.GetExit()?.Name);

    // Branches. These are how constructs hold their children, and they are close
    // to half the items in a real structure.
    public void VisitStructureBranch(IStructureBranch b) =>
        Record(b, StructureItemKind.StructureBranch, annotation: b.Annotation);

    public void VisitSelectionBranch(ISelectionBranch b) =>
        Record(b, StructureItemKind.SelectionBranch, annotation: b.Annotation);

    public void VisitKillStatusBranch(IKillStatusBranch b) =>
        Record(b, StructureItemKind.KillStatusBranch, annotation: b.Annotation);

    public void VisitExitBranch(IExitBranch b) =>
        Record(b, StructureItemKind.ExitBranch, b.GetExit()?.Name, b.Annotation);

    /// <summary>
    /// Identity by reference. net48 has no built-in reference comparer, and the
    /// vendor's items must not be compared by value: two distinct branches with
    /// the same label are two branches.
    /// </summary>
    private sealed class ReferenceComparer : IEqualityComparer<object>
    {
        public static readonly ReferenceComparer Instance = new ReferenceComparer();
        public new bool Equals(object? a, object? b) => ReferenceEquals(a, b);
        public int GetHashCode(object o) => RuntimeHelpers.GetHashCode(o);
    }
}
