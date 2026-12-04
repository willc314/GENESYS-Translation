using System.Collections.Generic;

namespace Pentateuch.Absyn.Behaviour;

/// <summary>
/// The kinds of branch a GENESYS structure uses. Branches are how constructs hold
/// their children, so a structure alternates construct, branch, construct, and the
/// root of a structure is a branch rather than a construct.
/// </summary>
public enum BranchKind
{
    /// <summary>The plain branch: the root of a structure, and the body of a Loop or Iterate.</summary>
    Structure,
    /// <summary>One alternative of a Select.</summary>
    Selection,
    /// <summary>One path of a Parallel, and a Replicate's body and coordination branch.</summary>
    KillStatus,
    /// <summary>One named way out of a Function.</summary>
    Exit
}

/// <summary>
/// An ordered run of constructs held by something: a construct above it, or the
/// structure itself when this is the root.
/// </summary>
public abstract class Branch
{
    protected Branch() { }

    protected Branch(string? annotation, IEnumerable<StructureItem> items)
    {
        Annotation = annotation;
        Items = new List<StructureItem>(items);
    }

    public abstract BranchKind Kind { get; }

    /// <summary>
    /// What this branch is labelled with. On a Selection branch it is the condition
    /// under which the alternative is taken. GENESYS supplies one of its own on a
    /// Replicate's coordination branch even when nothing set it.
    /// </summary>
    public string? Annotation { get; set; }

    public List<StructureItem> Items { get; } = new();

    public abstract T Accept<T>(IStructureItemVisitor<T> visitor);
}

/// <summary>The root of a structure, and the body of a Loop or an Iterate.</summary>
public class StructureBranch : Branch
{
    public StructureBranch() { }

    public StructureBranch(string? annotation, params StructureItem[] items)
        : base(annotation, items) { }

    public override BranchKind Kind => BranchKind.Structure;

    public override T Accept<T>(IStructureItemVisitor<T> visitor) => visitor.VisitStructureBranch(this);
}

/// <summary>One alternative of a Select, labelled with what it is taken on.</summary>
public class SelectionBranch : Branch
{
    public SelectionBranch() { }

    public SelectionBranch(string? annotation, params StructureItem[] items)
        : base(annotation, items) { }

    public override BranchKind Kind => BranchKind.Selection;

    public override T Accept<T>(IStructureItemVisitor<T> visitor) => visitor.VisitSelectionBranch(this);
}

/// <summary>
/// One path of a Parallel, or a Replicate's body or coordination branch. What the
/// name refers to is not documented by Vitech and has not been established here. 
/// It is modelled because GENESYS returns it, not because its meaning is known.
/// </summary>
public class KillStatusBranch : Branch
{
    public KillStatusBranch() { }

    public KillStatusBranch(string? annotation, params StructureItem[] items)
        : base(annotation, items) { }

    public override BranchKind Kind => BranchKind.KillStatus;

    public override T Accept<T>(IStructureItemVisitor<T> visitor) => visitor.VisitKillStatusBranch(this);
}

/// <summary>
/// One named way out of a Function. Vitech's own sample models a decision as a
/// function owning an ExitBranch per outcome rather than as a Select.
/// </summary>
public class ExitBranch : Branch
{
    public ExitBranch() { }

    public ExitBranch(string? exitName, params StructureItem[] items)
        : base(exitName, items) => ExitName = exitName;

    /// <summary>The Exit this branch leaves through.</summary>
    public string? ExitName { get; set; }

    public override BranchKind Kind => BranchKind.Exit;

    public override T Accept<T>(IStructureItemVisitor<T> visitor) => visitor.VisitExitBranch(this);
}
