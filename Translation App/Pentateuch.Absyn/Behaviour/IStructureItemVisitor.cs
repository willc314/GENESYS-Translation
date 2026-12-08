namespace Pentateuch.Absyn.Behaviour;

/// <summary>
/// An operation over a behaviour tree. Twelve methods, eight for the constructs of
/// C-11 and four for the branch kinds that hold them, with no default case,
/// so adding a case or forgetting one is a compile error in every translation
/// instead of silently failing.
/// </summary>
public interface IStructureItemVisitor<out T>
{
    // the constructs
    T VisitFunction(FunctionItem item);
    T VisitSelect(SelectItem item);
    T VisitParallel(ParallelItem item);
    T VisitLoop(LoopItem item);
    T VisitLoopExit(LoopExitItem item);
    T VisitIterate(IterateItem item);
    T VisitReplicate(ReplicateItem item);
    T VisitExit(ExitItem item);

    // the branches they hold
    T VisitStructureBranch(StructureBranch branch);
    T VisitSelectionBranch(SelectionBranch branch);
    T VisitKillStatusBranch(KillStatusBranch branch);
    T VisitExitBranch(ExitBranch branch);
}

/// <summary>
/// Depth-first walk over a whole tree, constructs and branches alike, visiting
/// each once.
/// </summary>
public abstract class StructureWalker : IStructureItemVisitor<bool>
{
    public void Walk(Branch? branch) => branch?.Accept(this);

    protected virtual void OnFunction(FunctionItem item) { }
    protected virtual void OnSelect(SelectItem item) { }
    protected virtual void OnParallel(ParallelItem item) { }
    protected virtual void OnLoop(LoopItem item) { }
    protected virtual void OnLoopExit(LoopExitItem item) { }
    protected virtual void OnIterate(IterateItem item) { }
    protected virtual void OnReplicate(ReplicateItem item) { }
    protected virtual void OnExit(ExitItem item) { }

    /// <summary>Called for every branch, whatever its kind, before its contents.</summary>
    protected virtual void EnterBranch(Branch branch) { }
    protected virtual void LeaveBranch(Branch branch) { }

    protected virtual void OnStructureBranch(StructureBranch branch) { }
    protected virtual void OnSelectionBranch(SelectionBranch branch) { }
    protected virtual void OnKillStatusBranch(KillStatusBranch branch) { }
    protected virtual void OnExitBranch(ExitBranch branch) { }

    /// <summary>
    /// Called around the branches a construct holds, the counterpart of
    /// EnterBranch and LeaveBranch. Without these a walker cannot tell that a
    /// branch sits inside the construct that owns it, only that it came after.
    /// </summary>
    protected virtual void EnterConstruct(StructureItem item) { }
    protected virtual void LeaveConstruct(StructureItem item) { }

    /// <summary>Walk the branches a construct holds.</summary>
    private bool Descend(StructureItem item)
    {
        EnterConstruct(item);
        foreach (var branch in item.Branches) branch.Accept(this);
        LeaveConstruct(item);
        return true;
    }

    /// <summary>Walk the constructs a branch holds.</summary>
    private bool Contents(Branch branch)
    {
        EnterBranch(branch);
        foreach (var item in branch.Items) item.Accept(this);
        LeaveBranch(branch);
        return true;
    }

    public bool VisitFunction(FunctionItem item) { OnFunction(item); return Descend(item); }
    public bool VisitSelect(SelectItem item) { OnSelect(item); return Descend(item); }
    public bool VisitParallel(ParallelItem item) { OnParallel(item); return Descend(item); }
    public bool VisitLoop(LoopItem item) { OnLoop(item); return Descend(item); }
    public bool VisitLoopExit(LoopExitItem item) { OnLoopExit(item); return true; }
    public bool VisitIterate(IterateItem item) { OnIterate(item); return Descend(item); }
    public bool VisitReplicate(ReplicateItem item) { OnReplicate(item); return Descend(item); }
    public bool VisitExit(ExitItem item) { OnExit(item); return true; }

    public bool VisitStructureBranch(StructureBranch branch) { OnStructureBranch(branch); return Contents(branch); }
    public bool VisitSelectionBranch(SelectionBranch branch) { OnSelectionBranch(branch); return Contents(branch); }
    public bool VisitKillStatusBranch(KillStatusBranch branch) { OnKillStatusBranch(branch); return Contents(branch); }
    public bool VisitExitBranch(ExitBranch branch) { OnExitBranch(branch); return Contents(branch); }
}
