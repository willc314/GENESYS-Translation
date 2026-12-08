using System.Collections.Generic;
using System.Linq;

namespace Pentateuch.Absyn.Behaviour;

/// <summary>Every kind of item a GENESYS structure traversal reports: the eight constructs and the four branches.</summary>
public enum StructureItemKind
{
    Function, Select, Parallel, Loop, LoopExit, Iterate, Replicate, Exit,
    StructureBranch, SelectionBranch, KillStatusBranch, ExitBranch
}

/// <summary>
/// One item as a structure traversal reports it, before it is a tree.
///
/// GENESYS hands back a flat list and puts the nesting in each item's owner, so
/// this is the form the adapter can produce without knowing how a tree is built,
/// and StructureAssembler is where the tree is built without
/// knowing anything about the vendor API.
/// </summary>
public class FlatStructureItem
{
    public FlatStructureItem(string id, string? ownerId, StructureItemKind kind)
    {
        Id = id;
        OwnerId = ownerId;
        Kind = kind;
    }

    public string Id { get; }

    /// <summary>Null for the root, which GENESYS reports as a branch owning nothing.</summary>
    public string? OwnerId { get; }

    public StructureItemKind Kind { get; }

    /// <summary>The entity this item names: a Function, an Exit, or a DomainSet.</summary>
    public string? Name { get; set; }

    /// <summary>A branch's label, or a Loop's reader summary.</summary>
    public string? Annotation { get; set; }

    public SourceRef? Source { get; set; }
}

/// <summary>What StructureAssembler produced, and what it could not.</summary>
public class AssembledStructure
{
    public AssembledStructure(StructureBranch? root, List<Diagnostic> diagnostics)
    {
        Root = root;
        Diagnostics = diagnostics;
    }

    /// <summary>Null when no single root branch could be identified.</summary>
    public StructureBranch? Root { get; }

    public List<Diagnostic> Diagnostics { get; }
}

/// <summary>
/// Turns the flat, owner-linked form a GENESYS structure traversal produces into
/// the nested tree this vocabulary uses.
///
/// Three rules observed from a real structure govern it. The root is a branch and
/// not a construct. Constructs hold children only through branches, so the tree
/// alternates construct, branch, construct. And which branch kind a construct owns
/// is fixed: Loop and Iterate own a StructureBranch, Select owns SelectionBranches,
/// Parallel and Replicate own KillStatusBranches, and a Function owns an ExitBranch
/// per named way out.
///
/// Anything that does not fit is reported rather than guessed at, in keeping with
/// CM-4: what cannot be mapped is named, not dropped in silence.
/// </summary>
public static class StructureAssembler
{
    public static AssembledStructure Assemble(IEnumerable<FlatStructureItem> items, string subject = "(structure)")
    {
        var all = items.ToList();
        var diagnostics = new List<Diagnostic>();

        var byId = new Dictionary<string, FlatStructureItem>();
        foreach (var item in all)
        {
            if (byId.ContainsKey(item.Id))
            {
                diagnostics.Add(Unmapped(subject, item, "two items share the id '" + item.Id + "'"));
                continue;
            }
            byId.Add(item.Id, item);
        }

        // Children in the order they were reported, which is the order they run in.
        var children = new Dictionary<string, List<FlatStructureItem>>();
        foreach (var item in all)
        {
            if (item.OwnerId is null) continue;
            if (!byId.ContainsKey(item.OwnerId))
            {
                diagnostics.Add(Unmapped(subject, item, "its owner '" + item.OwnerId + "' is not in the structure"));
                continue;
            }
            if (!children.TryGetValue(item.OwnerId, out var list))
                children[item.OwnerId] = list = new List<FlatStructureItem>();
            list.Add(item);
        }

        var roots = all.Where(i => i.OwnerId is null).ToList();
        if (roots.Count == 0)
        {
            diagnostics.Add(new Diagnostic(DiagnosticCodes.UnmappedElement, Severity.Error, subject,
                "the structure has no root: every item reports an owner"));
            return new AssembledStructure(null, diagnostics);
        }
        foreach (var extra in roots.Skip(1))
            diagnostics.Add(Unmapped(subject, extra, "a structure has one root and this is a second"));

        var first = roots[0];
        if (first.Kind != StructureItemKind.StructureBranch)
        {
            diagnostics.Add(Unmapped(subject, first,
                "the root of a structure is a plain branch, and this is a " + first.Kind));
            return new AssembledStructure(null, diagnostics);
        }

        var builder = new Builder(children, diagnostics, subject);
        return new AssembledStructure((StructureBranch)builder.Branch(first), diagnostics);
    }

    private static Diagnostic Unmapped(string subject, FlatStructureItem item, string message) =>
        new Diagnostic(DiagnosticCodes.UnmappedElement, Severity.Warning, subject, message)
        {
            Construct = item.Name ?? item.Annotation ?? item.Kind.ToString(),
            Source = item.Source
        };

    private sealed class Builder
    {
        private readonly Dictionary<string, List<FlatStructureItem>> children;
        private readonly List<Diagnostic> diagnostics;
        private readonly string subject;

        public Builder(Dictionary<string, List<FlatStructureItem>> children, List<Diagnostic> diagnostics, string subject)
        {
            this.children = children;
            this.diagnostics = diagnostics;
            this.subject = subject;
        }

        private List<FlatStructureItem> Of(FlatStructureItem item) =>
            children.TryGetValue(item.Id, out var list) ? list : new List<FlatStructureItem>();

        public Branch Branch(FlatStructureItem item)
        {
            Branch branch = item.Kind switch
            {
                StructureItemKind.SelectionBranch => new SelectionBranch(),
                StructureItemKind.KillStatusBranch => new KillStatusBranch(),
                StructureItemKind.ExitBranch => new ExitBranch { ExitName = item.Name },
                _ => new StructureBranch()
            };
            branch.Annotation = item.Annotation ?? item.Name;

            foreach (var child in Of(item))
            {
                if (IsBranch(child.Kind))
                {
                    diagnostics.Add(Unmapped(subject, child, "a branch holds constructs, and this is a " + child.Kind));
                    continue;
                }
                branch.Items.Add(Construct(child));
            }
            return branch;
        }

        public StructureItem Construct(FlatStructureItem item)
        {
            var branches = Of(item);
            foreach (var wrong in branches.Where(b => !IsBranch(b.Kind)))
                diagnostics.Add(Unmapped(subject, wrong,
                    "a construct holds children only through branches, and a " + item.Kind
                    + " reports a " + wrong.Kind + " directly"));
            var owned = branches.Where(b => IsBranch(b.Kind)).ToList();

            switch (item.Kind)
            {
                case StructureItemKind.Function:
                    var function = new FunctionItem(item.Name ?? item.Id) { Source = item.Source };
                    foreach (var exit in Expect(item, owned, StructureItemKind.ExitBranch))
                        function.Exits.Add((ExitBranch)Branch(exit));
                    return function;

                case StructureItemKind.Select:
                    var select = new SelectItem(item.Annotation) { Source = item.Source };
                    foreach (var alternative in Expect(item, owned, StructureItemKind.SelectionBranch))
                        select.Alternatives.Add((SelectionBranch)Branch(alternative));
                    return select;

                case StructureItemKind.Parallel:
                    var parallel = new ParallelItem { Source = item.Source };
                    foreach (var lane in Expect(item, owned, StructureItemKind.KillStatusBranch))
                        parallel.Lanes.Add((KillStatusBranch)Branch(lane));
                    return parallel;

                case StructureItemKind.Loop:
                    return new LoopItem(item.Annotation)
                    {
                        Body = (StructureBranch)Only(item, owned, StructureItemKind.StructureBranch),
                        Source = item.Source
                    };

                case StructureItemKind.Iterate:
                    return new IterateItem(item.Name ?? item.Annotation)
                    {
                        Body = (StructureBranch)Only(item, owned, StructureItemKind.StructureBranch),
                        Source = item.Source
                    };

                case StructureItemKind.Replicate:
                    var parts = Expect(item, owned, StructureItemKind.KillStatusBranch).ToList();
                    var replicate = new ReplicateItem(item.Name ?? item.Annotation) { Source = item.Source };
                    if (parts.Count > 0) replicate.Body = (KillStatusBranch)Branch(parts[0]);
                    if (parts.Count > 1) replicate.Coordination = (KillStatusBranch)Branch(parts[1]);
                    foreach (var extra in parts.Skip(2))
                        diagnostics.Add(Unmapped(subject, extra, "a Replicate has a body and a coordination branch, and this is a third"));
                    return replicate;

                case StructureItemKind.LoopExit:
                    Reject(item, owned);
                    return new LoopExitItem { Source = item.Source };

                default:
                    Reject(item, owned);
                    return new ExitItem(item.Name ?? item.Annotation) { Source = item.Source };
            }
        }

        /// <summary>The branches of the kind this construct owns. Anything else is reported.</summary>
        private IEnumerable<FlatStructureItem> Expect(
            FlatStructureItem owner, List<FlatStructureItem> owned, StructureItemKind kind)
        {
            foreach (var branch in owned)
            {
                if (branch.Kind == kind) yield return branch;
                else diagnostics.Add(Unmapped(subject, branch,
                    "a " + owner.Kind + " owns " + kind + "es, and this is a " + branch.Kind));
            }
        }

        private Branch Only(FlatStructureItem owner, List<FlatStructureItem> owned, StructureItemKind kind)
        {
            var wanted = Expect(owner, owned, kind).ToList();
            if (wanted.Count == 0)
            {
                diagnostics.Add(Unmapped(subject, owner, "a " + owner.Kind + " owns one " + kind + " and reports none"));
                return new StructureBranch();
            }
            foreach (var extra in wanted.Skip(1))
                diagnostics.Add(Unmapped(subject, extra, "a " + owner.Kind + " owns one " + kind + " and this is a second"));
            return Branch(wanted[0]);
        }

        private void Reject(FlatStructureItem item, List<FlatStructureItem> owned)
        {
            foreach (var branch in owned)
                diagnostics.Add(Unmapped(subject, branch, "a " + item.Kind + " holds nothing, and this is a " + branch.Kind));
        }

        private static bool IsBranch(StructureItemKind kind) =>
            kind == StructureItemKind.StructureBranch || kind == StructureItemKind.SelectionBranch
            || kind == StructureItemKind.KillStatusBranch || kind == StructureItemKind.ExitBranch;
    }
}
