using System.Collections.Generic;
using System.Text;

namespace Pentateuch.Absyn.Behaviour;

/// <summary>
/// Renders a behaviour tree as indented text. Its first use is to put what the
/// tool built beside what GENESYS reported, so the two can be compared by eye.
/// </summary>
public class StructurePrinter : StructureWalker
{
    private readonly StringBuilder text = new();
    private int depth;

    public static string Print(Branch? root)
    {
        var printer = new StructurePrinter();
        printer.Walk(root);
        return printer.text.ToString();
    }

    private void Line(string line) => text.Append(new string(' ', depth * 3)).Append(line).Append('\n');

    private static string With(string? detail) => string.IsNullOrEmpty(detail) ? "" : ": " + detail;

    protected override void EnterBranch(Branch branch)
    {
        Line(branch.Kind + " branch" + With(branch is ExitBranch exit ? exit.ExitName : branch.Annotation));
        depth++;
    }

    protected override void LeaveBranch(Branch branch) => depth--;

    // A construct's branches belong inside it. Without this they print as its
    // siblings, which reads as though a Parallel and its paths were side by side.
    protected override void EnterConstruct(StructureItem item) => depth++;

    protected override void LeaveConstruct(StructureItem item) => depth--;

    protected override void OnFunction(FunctionItem item) =>
        Line("Function" + With(item.FunctionId) + (item.IsRecursiveReference ? " (recursive)" : ""));

    protected override void OnSelect(SelectItem item) => Line("Select" + With(item.Condition));
    protected override void OnParallel(ParallelItem item) => Line("Parallel");
    protected override void OnLoop(LoopItem item) => Line("Loop" + With(item.Annotation));
    protected override void OnLoopExit(LoopExitItem item) => Line("Loop Exit");
    protected override void OnIterate(IterateItem item) => Line("Iterate" + With(item.Domain));
    protected override void OnReplicate(ReplicateItem item) => Line("Replicate" + With(item.Domain));
    protected override void OnExit(ExitItem item) => Line("Exit" + With(item.Name));
}
