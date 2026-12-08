using Pentateuch.Absyn.Behaviour;
using Xunit;

namespace Pentateuch.Absyn.Tests;

public class StructurePrinterTests
{
    /// <summary>
    /// Indentation is the whole output, so it is asserted exactly. The first run
    /// against SAMPLE: Fast Food printed a Parallel and the paths it owns at the
    /// same level, which read as though the tree were wrong when only the
    /// rendering was.
    /// </summary>
    [Fact]
    public void A_constructs_branches_are_printed_inside_it()
    {
        var decision = new FunctionItem("Eat In?");
        decision.Exits.Add(new ExitBranch("Yes", new FunctionItem("Seat Customer")));
        decision.Exits.Add(new ExitBranch("No"));

        var loop = new LoopItem("until closing")
        {
            Body = new StructureBranch(null, new LoopExitItem())
        };

        var printed = StructurePrinter.Print(new StructureBranch(null, decision, loop));

        Assert.Equal(
            "Structure branch\n"
            + "   Function: Eat In?\n"
            + "      Exit branch: Yes\n"
            + "         Function: Seat Customer\n"
            + "      Exit branch: No\n"
            + "   Loop: until closing\n"
            + "      Structure branch\n"
            + "         Loop Exit\n",
            printed);
    }

    [Fact]
    public void A_parallel_prints_its_paths_beneath_it_and_not_beside_it()
    {
        var parallel = new ParallelItem();
        parallel.Lanes.Add(new KillStatusBranch("kitchen", new FunctionItem("Cook")));
        parallel.Lanes.Add(new KillStatusBranch("counter", new FunctionItem("Serve")));

        Assert.Equal(
            "Structure branch\n"
            + "   Parallel\n"
            + "      KillStatus branch: kitchen\n"
            + "         Function: Cook\n"
            + "      KillStatus branch: counter\n"
            + "         Function: Serve\n",
            StructurePrinter.Print(new StructureBranch(null, parallel)));
    }

    [Fact]
    public void A_recursive_reference_is_marked_where_it_is_printed()
    {
        var recursive = new FunctionItem("Shop.DepthOf") { IsRecursiveReference = true };

        Assert.Equal(
            "Structure branch\n   Function: Shop.DepthOf (recursive)\n",
            StructurePrinter.Print(new StructureBranch(null, recursive)));
    }
}
