using System.Collections.Generic;
using System.Linq;
using Pentateuch.Absyn;
using Pentateuch.Absyn.Behaviour;
using Xunit;

namespace Pentateuch.Absyn.Tests;

/// <summary>
/// The assembler turns the flat, owner-linked form a GENESYS traversal reports
/// into a tree. The shapes here are taken from a real structure read out of
/// Vitech's SAMPLE: Fast Food, not invented.
/// </summary>
public class StructureAssemblerTests
{
    private readonly List<FlatStructureItem> items = new();

    private FlatStructureItem Add(string id, string? owner, StructureItemKind kind,
                                  string? name = null, string? annotation = null)
    {
        var item = new FlatStructureItem(id, owner, kind) { Name = name, Annotation = annotation };
        items.Add(item);
        return item;
    }

    private AssembledStructure Assemble() => StructureAssembler.Assemble(items, "test");

    [Fact]
    public void The_root_is_a_plain_branch_holding_its_constructs_in_order()
    {
        Add("root", null, StructureItemKind.StructureBranch);
        Add("a", "root", StructureItemKind.Function, name: "Take Order");
        Add("b", "root", StructureItemKind.Function, name: "Cook Food");

        var result = Assemble();

        Assert.Empty(result.Diagnostics);
        Assert.NotNull(result.Root);
        Assert.Equal(new[] { "Take Order", "Cook Food" },
            result.Root!.Items.Cast<FunctionItem>().Select(f => f.FunctionId));
    }

    [Fact]
    public void A_Function_owning_ExitBranches_stays_a_Function_with_exits()
    {
        // This is how Fast Food models a conditional: 'Eat In?' owns ExitBranch
        // 'Yes' and ExitBranch 'No'. The reader must not flatten it into a Select,
        // because the code generator reads the model to produce source and should
        // see the shape that is actually in the project.
        Add("root", null, StructureItemKind.StructureBranch);
        Add("q", "root", StructureItemKind.Function, name: "Eat In?");
        Add("yes", "q", StructureItemKind.ExitBranch, name: "Yes");
        Add("no", "q", StructureItemKind.ExitBranch, name: "No");
        Add("sit", "yes", StructureItemKind.Function, name: "Seat Customer");

        var result = Assemble();

        Assert.Empty(result.Diagnostics);
        var question = Assert.IsType<FunctionItem>(result.Root!.Items.Single());
        Assert.Equal("Eat In?", question.FunctionId);
        Assert.Equal(new[] { "Yes", "No" }, question.Exits.Select(e => e.ExitName));
        Assert.Equal("Seat Customer",
            ((FunctionItem)question.Exits[0].Items.Single()).FunctionId);
    }

    [Fact]
    public void Constructs_reach_their_children_only_through_branches()
    {
        Add("root", null, StructureItemKind.StructureBranch);
        Add("loop", "root", StructureItemKind.Loop, annotation: "while hungry");
        Add("body", "loop", StructureItemKind.StructureBranch);
        Add("eat", "body", StructureItemKind.Function, name: "Eat");

        var result = Assemble();

        var loop = Assert.IsType<LoopItem>(result.Root!.Items.Single());
        Assert.Equal(BranchKind.Structure, loop.Body.Kind);
        Assert.Equal("Eat", ((FunctionItem)loop.Body.Items.Single()).FunctionId);
    }

    [Fact]
    public void A_Select_keeps_its_alternatives_in_order_with_their_labels()
    {
        Add("root", null, StructureItemKind.StructureBranch);
        Add("s", "root", StructureItemKind.Select, annotation: "size");
        Add("one", "s", StructureItemKind.SelectionBranch, annotation: "small");
        Add("two", "s", StructureItemKind.SelectionBranch, annotation: "large");

        var select = Assert.IsType<SelectItem>(Assemble().Root!.Items.Single());

        Assert.Equal("size", select.Condition);
        Assert.Equal(new[] { "small", "large" }, select.Alternatives.Select(a => a.Annotation));
    }

    [Fact]
    public void A_Parallel_holds_its_paths_as_kill_status_branches()
    {
        Add("root", null, StructureItemKind.StructureBranch);
        Add("p", "root", StructureItemKind.Parallel);
        Add("l1", "p", StructureItemKind.KillStatusBranch);
        Add("l2", "p", StructureItemKind.KillStatusBranch);

        var parallel = Assert.IsType<ParallelItem>(Assemble().Root!.Items.Single());

        Assert.Equal(2, parallel.Lanes.Count);
        Assert.All(parallel.Lanes, lane => Assert.Equal(BranchKind.KillStatus, lane.Kind));
    }

    [Fact]
    public void A_Replicate_takes_its_first_branch_as_the_body_and_its_second_as_coordination()
    {
        Add("root", null, StructureItemKind.StructureBranch);
        Add("r", "root", StructureItemKind.Replicate, name: "each till");
        Add("body", "r", StructureItemKind.KillStatusBranch);
        Add("coord", "r", StructureItemKind.KillStatusBranch, annotation: "With coordination");

        var replicate = Assert.IsType<ReplicateItem>(Assemble().Root!.Items.Single());

        Assert.Equal("each till", replicate.Domain);
        Assert.NotNull(replicate.Coordination);
        Assert.Equal("With coordination", replicate.Coordination!.Annotation);
    }

    [Fact]
    public void An_Iterate_remembers_the_domain_set_it_runs_over()
    {
        Add("root", null, StructureItemKind.StructureBranch);
        Add("i", "root", StructureItemKind.Iterate, name: "order in orders");
        Add("body", "i", StructureItemKind.StructureBranch);

        Assert.Equal("order in orders",
            Assert.IsType<IterateItem>(Assemble().Root!.Items.Single()).Domain);
    }

    [Fact]
    public void Nesting_is_preserved_to_any_depth()
    {
        Add("root", null, StructureItemKind.StructureBranch);
        Add("p", "root", StructureItemKind.Parallel);
        Add("lane", "p", StructureItemKind.KillStatusBranch);
        Add("loop", "lane", StructureItemKind.Loop, annotation: "while x");
        Add("body", "loop", StructureItemKind.StructureBranch);
        Add("exit", "body", StructureItemKind.LoopExit);

        var parallel = Assert.IsType<ParallelItem>(Assemble().Root!.Items.Single());
        var loop = Assert.IsType<LoopItem>(parallel.Lanes.Single().Items.Single());

        Assert.IsType<LoopExitItem>(loop.Body.Items.Single());
    }

    [Fact]
    public void The_Fast_Food_shape_assembles_to_the_counts_that_were_read_from_it()
    {
        // Operate FF Restaurant, as --structure reported it: 12 Function,
        // 4 Iterate, 2 Parallel, 1 Loop, and 4 ExitBranches under 2 Functions.
        Add("root", null, StructureItemKind.StructureBranch);
        for (var n = 0; n < 2; n++)
        {
            var q = "q" + n;
            Add(q, "root", StructureItemKind.Function, name: "decision " + n);
            Add(q + "yes", q, StructureItemKind.ExitBranch, name: "Yes");
            Add(q + "no", q, StructureItemKind.ExitBranch, name: "No");
        }
        for (var n = 0; n < 10; n++) Add("f" + n, "root", StructureItemKind.Function, name: "step " + n);
        for (var n = 0; n < 4; n++)
        {
            Add("it" + n, "root", StructureItemKind.Iterate, name: "set " + n);
            Add("itb" + n, "it" + n, StructureItemKind.StructureBranch);
        }
        for (var n = 0; n < 2; n++)
        {
            Add("par" + n, "root", StructureItemKind.Parallel);
            Add("lane" + n, "par" + n, StructureItemKind.KillStatusBranch);
        }
        Add("loop", "root", StructureItemKind.Loop, annotation: "until closing");
        Add("loopb", "loop", StructureItemKind.StructureBranch);

        var result = Assemble();
        Assert.Empty(result.Diagnostics);

        var counted = new Counter();
        counted.Walk(result.Root);

        Assert.Equal(12, counted.Of(ConstructKind.Function));
        Assert.Equal(4, counted.Of(ConstructKind.Iterate));
        Assert.Equal(2, counted.Of(ConstructKind.Parallel));
        Assert.Equal(1, counted.Of(ConstructKind.Loop));
        Assert.Equal(4, counted.ExitBranches);
    }

    [Fact]
    public void An_item_whose_owner_is_missing_is_reported_rather_than_dropped()
    {
        Add("root", null, StructureItemKind.StructureBranch);
        Add("orphan", "nowhere", StructureItemKind.Function, name: "Lost");

        var result = Assemble();

        Assert.Empty(result.Root!.Items);
        var reported = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.UnmappedElement, reported.Code);
        Assert.Contains("nowhere", reported.Message);
    }

    [Fact]
    public void A_structure_with_no_root_is_an_error_and_no_tree()
    {
        Add("a", "b", StructureItemKind.Function, name: "a");

        var result = Assemble();

        Assert.Null(result.Root);
        Assert.True(result.Diagnostics.HasErrors());
    }

    [Fact]
    public void A_construct_owning_the_wrong_branch_kind_is_reported()
    {
        Add("root", null, StructureItemKind.StructureBranch);
        Add("s", "root", StructureItemKind.Select, annotation: "size");
        Add("wrong", "s", StructureItemKind.KillStatusBranch);

        var result = Assemble();

        var reported = Assert.Single(result.Diagnostics);
        Assert.Contains("SelectionBranch", reported.Message);
        Assert.Contains("KillStatusBranch", reported.Message);
    }

    [Fact]
    public void A_leaf_construct_reporting_a_branch_is_reported()
    {
        Add("root", null, StructureItemKind.StructureBranch);
        Add("x", "root", StructureItemKind.LoopExit);
        Add("odd", "x", StructureItemKind.StructureBranch);

        Assert.Single(Assemble().Diagnostics);
    }

    private sealed class Counter : StructureWalker
    {
        private readonly Dictionary<ConstructKind, int> counts = new();
        public int ExitBranches;

        public int Of(ConstructKind kind) => counts.TryGetValue(kind, out var n) ? n : 0;

        private void Note(StructureItem item) =>
            counts[item.Kind] = Of(item.Kind) + 1;

        protected override void EnterBranch(Branch branch)
        {
            if (branch.Kind == BranchKind.Exit) ExitBranches++;
        }

        protected override void OnFunction(FunctionItem item) => Note(item);
        protected override void OnSelect(SelectItem item) => Note(item);
        protected override void OnParallel(ParallelItem item) => Note(item);
        protected override void OnLoop(LoopItem item) => Note(item);
        protected override void OnLoopExit(LoopExitItem item) => Note(item);
        protected override void OnIterate(IterateItem item) => Note(item);
        protected override void OnReplicate(ReplicateItem item) => Note(item);
        protected override void OnExit(ExitItem item) => Note(item);
    }
}
