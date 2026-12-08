using System;
using System.Collections.Generic;
using System.Linq;
using Pentateuch.Absyn.Behaviour;
using Xunit;

namespace Pentateuch.Absyn.Tests;

public class StructureTests
{
    /// <summary>
    /// Records what a walk reached, so a test can assert over it.
    /// </summary>
    private sealed class Recorder : StructureWalker
    {
        public readonly List<ConstructKind> Constructs = new();
        public readonly List<BranchKind> Branches = new();

        protected override void EnterBranch(Branch branch) => Branches.Add(branch.Kind);

        protected override void OnFunction(FunctionItem item) => Constructs.Add(item.Kind);
        protected override void OnSelect(SelectItem item) => Constructs.Add(item.Kind);
        protected override void OnParallel(ParallelItem item) => Constructs.Add(item.Kind);
        protected override void OnLoop(LoopItem item) => Constructs.Add(item.Kind);
        protected override void OnLoopExit(LoopExitItem item) => Constructs.Add(item.Kind);
        protected override void OnIterate(IterateItem item) => Constructs.Add(item.Kind);
        protected override void OnReplicate(ReplicateItem item) => Constructs.Add(item.Kind);
        protected override void OnExit(ExitItem item) => Constructs.Add(item.Kind);
    }

    /// <summary>A tree holding all eight constructs and all four branch kinds.</summary>
    private static StructureBranch EveryKind()
    {
        var decision = new FunctionItem("decide");
        decision.Exits.Add(new ExitBranch("yes", new FunctionItem("a")));

        var select = new SelectItem("x");
        select.Alternatives.Add(new SelectionBranch("1", new ExitItem("done")));

        var parallel = new ParallelItem();
        parallel.Lanes.Add(new KillStatusBranch(null,
            new LoopItem("while x") { Body = new StructureBranch(null, new LoopExitItem()) }));

        var iterate = new IterateItem("i in xs")
        {
            Body = new StructureBranch(null,
                new ReplicateItem("r in rs") { Body = new KillStatusBranch() })
        };

        return new StructureBranch(null, decision, select, parallel, iterate);
    }

    [Fact]
    public void ConstructKind_is_exactly_the_C11_set()
    {
        // C-11 names eight constructs and calls the set closed. A ninth arriving
        // here should be a conversation, not a quiet addition.
        var expected = new[] { "Function", "Select", "Parallel", "Loop", "LoopExit", "Iterate", "Replicate", "Exit" };
        Assert.Equal(expected.OrderBy(n => n), Enum.GetNames(typeof(ConstructKind)).OrderBy(n => n));
    }

    [Fact]
    public void A_walk_reaches_every_construct_and_every_branch_kind()
    {
        var recorder = new Recorder();
        recorder.Walk(EveryKind());

        Assert.Equal(
            Enum.GetValues(typeof(ConstructKind)).Cast<ConstructKind>().OrderBy(k => k),
            recorder.Constructs.Distinct().OrderBy(k => k));

        Assert.Equal(
            Enum.GetValues(typeof(BranchKind)).Cast<BranchKind>().OrderBy(k => k),
            recorder.Branches.Distinct().OrderBy(k => k));
    }

    [Theory]
    [InlineData(typeof(LoopExitItem))]
    [InlineData(typeof(ExitItem))]
    public void Leaf_constructs_hold_no_branches(Type leaf)
    {
        var item = leaf == typeof(ExitItem)
            ? new ExitItem("done")
            : (StructureItem)new LoopExitItem();
        Assert.Empty(item.Branches);
    }

    [Fact]
    public void Each_construct_holds_the_branch_kind_GENESYS_uses()
    {
        // Observed by reading a real structure: Loop and Iterate own a plain
        // StructureBranch, Select owns SelectionBranches, Parallel and Replicate
        // own KillStatusBranches, and a decision Function owns ExitBranches.
        Assert.Equal(BranchKind.Structure, new LoopItem(null).Branches.Single().Kind);
        Assert.Equal(BranchKind.Structure, new IterateItem(null).Branches.Single().Kind);
        Assert.Equal(BranchKind.KillStatus, new ReplicateItem(null).Branches.Single().Kind);

        var select = new SelectItem("x");
        select.Alternatives.Add(new SelectionBranch("1"));
        Assert.Equal(BranchKind.Selection, select.Branches.Single().Kind);

        var parallel = new ParallelItem();
        parallel.Lanes.Add(new KillStatusBranch());
        Assert.Equal(BranchKind.KillStatus, parallel.Branches.Single().Kind);

        var function = new FunctionItem("decide");
        function.Exits.Add(new ExitBranch("yes"));
        Assert.Equal(BranchKind.Exit, function.Branches.Single().Kind);
    }

    [Fact]
    public void An_ordinary_function_holds_no_branches_until_it_is_given_exits()
    {
        Assert.Empty(new FunctionItem("plain").Branches);
    }

    [Fact]
    public void A_Replicate_shows_its_coordination_branch_only_when_set()
    {
        var replicate = new ReplicateItem("r in rs");
        Assert.Single(replicate.Branches);

        replicate.Coordination = new KillStatusBranch();
        Assert.Equal(2, replicate.Branches.Count);
    }

    [Fact]
    public void A_recursive_reference_is_one_item_and_the_walk_terminates()
    {
        // CA-5. The tree holds a function by id, not by reference, so a function
        // that calls itself is one node carrying a flag rather than an infinite
        // structure. If this ever hangs, that indirection has been lost.
        var recursive = new FunctionItem("Shop.Inventory.DepthOf") { IsRecursiveReference = true };
        var recorder = new Recorder();

        recorder.Walk(new StructureBranch(null, recursive));

        Assert.Equal(new[] { ConstructKind.Function }, recorder.Constructs);
    }

    [Fact]
    public void An_exit_branch_remembers_which_exit_it_leaves_through()
    {
        Assert.Equal("not found", new ExitBranch("not found").ExitName);
    }
}
