using System.Collections.Generic;

namespace Pentateuch.Absyn.Behaviour;

/// <summary>
/// The behaviour constructs that carry sequencing in a GENESYS behaviour diagram C-11. 
/// The set is closed: translations must produce and consume these
/// and nothing of their own devising. Branches, which are how these hold their
/// children.
/// </summary>
public enum ConstructKind
{
    Function,
    Select,
    Parallel,
    Loop,
    LoopExit,
    Iterate,
    Replicate,
    Exit
}

/// <summary>
/// Component of the Composite pattern. A behaviour is a tree of constructs and
/// branches alternating, so a construct holds branches, a branch holds constructs.
/// </summary>
public abstract class StructureItem
{
    private static readonly IReadOnlyList<Branch> NoBranches = new Branch[0];

    public abstract ConstructKind Kind { get; }

    /// <summary>Where in the code this construct came from, when it came from code.</summary>
    public SourceRef? Source { get; set; }

    /// <summary>
    /// The branches this construct holds, in order. Empty when it holds none.
    /// </summary>
    public virtual IReadOnlyList<Branch> Branches => NoBranches;

    public abstract T Accept<T>(IStructureItemVisitor<T> visitor);
}

/// <summary>
/// An action node: a reference to a function, which may itself be decomposed.
/// It holds the function's id rather than the function, so one definition can be
/// referenced from many places and is translated once CA-5.
///
/// A Function may own exit branches, one per named way out. That is
/// how Vitech's own sample models a decision, in place of a Select.
/// </summary>
public class FunctionItem : StructureItem
{
    public FunctionItem(string functionId) => FunctionId = functionId;

    public string FunctionId { get; }

    /// <summary>
    /// True when the function referred to is already being decomposed further up
    /// the tree: a recursive or mutually recursive call, kept as this one item
    /// rather than expanded forever CA-5.
    /// </summary>
    public bool IsRecursiveReference { get; set; }

    /// <summary>Empty for an ordinary action; one per outcome where this is a decision.</summary>
    public List<ExitBranch> Exits { get; } = new();

    public override IReadOnlyList<Branch> Branches => Exits;

    public override ConstructKind Kind => ConstructKind.Function;

    public override T Accept<T>(IStructureItemVisitor<T> visitor) => visitor.VisitFunction(this);
}

/// <summary>A decision: exactly one alternative is taken.</summary>
public class SelectItem : StructureItem
{
    public SelectItem(string? condition) => Condition = condition;

    /// <summary>
    /// What is being decided, such as the condition of an if or the value a
    /// switch is on. Which value each alternative handles is on that
    /// branch's annotation. GENESYS has nowhere to keep this,
    /// only the per-branch labels, so it does not survive a round trip.
    /// </summary>
    public string? Condition { get; set; }

    public List<SelectionBranch> Alternatives { get; } = new();

    public override IReadOnlyList<Branch> Branches => Alternatives;

    public override ConstructKind Kind => ConstructKind.Select;

    public override T Accept<T>(IStructureItemVisitor<T> visitor) => visitor.VisitSelect(this);
}

/// <summary>
/// Paths that run at the same time. A state machine has no way to be in two states
/// at once, which is why the activity to state direction is lossy wherever this
/// appears C-12 and why AS-3 requires it to be reported.
/// </summary>
public class ParallelItem : StructureItem
{
    public List<KillStatusBranch> Lanes { get; } = new();

    public override IReadOnlyList<Branch> Branches => Lanes;

    public override ConstructKind Kind => ConstructKind.Parallel;

    public override T Accept<T>(IStructureItemVisitor<T> visitor) => visitor.VisitParallel(this);
}

/// <summary>
/// Repeats its body until a LoopExitItem inside it is reached. The
/// loop itself carries no condition, because that is how GENESYS models it:
/// leaving is a separate construct rather than a test on the loop.
/// </summary>
public class LoopItem : StructureItem
{
    public LoopItem(string? annotation) => Annotation = annotation;

    /// <summary>A reader's summary, for legibility
    /// NFR-8 rather than for meaning.</summary>
    public string? Annotation { get; set; }

    public StructureBranch Body { get; set; } = new();

    public override IReadOnlyList<Branch> Branches => new[] { Body };

    public override ConstructKind Kind => ConstructKind.Loop;

    public override T Accept<T>(IStructureItemVisitor<T> visitor) => visitor.VisitLoop(this);
}

/// <summary>
/// Leaves the innermost enclosing and only the innermost.
/// A path in the source that escapes two nested loops at once therefore has no
/// expression here, which is the case CA-8 requires be reported.
/// </summary>
public class LoopExitItem : StructureItem
{
    public override ConstructKind Kind => ConstructKind.LoopExit;

    public override T Accept<T>(IStructureItemVisitor<T> visitor) => visitor.VisitLoopExit(this);
}

/// <summary>
/// Repeats its body once per member of a domain set. GENESYS refuses to create one
/// without a DomainSet entity to run over, so the domain is not optional.
/// </summary>
public class IterateItem : StructureItem
{
    public IterateItem(string? domain) => Domain = domain;

    /// <summary>What is iterated over, such as <c>order in orders</c>.</summary>
    public string? Domain { get; set; }

    public StructureBranch Body { get; set; } = new();

    public override IReadOnlyList<Branch> Branches => new[] { Body };

    public override ConstructKind Kind => ConstructKind.Iterate;

    public override T Accept<T>(IStructureItemVisitor<T> visitor) => visitor.VisitIterate(this);
}

/// <summary>Runs one copy of its body per member of a domain set, all at the same time.</summary>
public class ReplicateItem : StructureItem
{
    public ReplicateItem(string? domain) => Domain = domain;

    public string? Domain { get; set; }

    public KillStatusBranch Body { get; set; } = new();

    /// <summary>Optional second branch, for work that coordinates the copies.</summary>
    public KillStatusBranch? Coordination { get; set; }

    public override IReadOnlyList<Branch> Branches =>
        Coordination is null ? new Branch[] { Body } : new Branch[] { Body, Coordination };

    public override ConstructKind Kind => ConstructKind.Replicate;

    public override T Accept<T>(IStructureItemVisitor<T> visitor) => visitor.VisitReplicate(this);
}

/// <summary>Ends the enclosing function through one of its named exits.</summary>
public class ExitItem : StructureItem
{
    public ExitItem(string? name) => Name = name;

    public string? Name { get; set; }

    public override ConstructKind Kind => ConstructKind.Exit;

    public override T Accept<T>(IStructureItemVisitor<T> visitor) => visitor.VisitExit(this);
}
