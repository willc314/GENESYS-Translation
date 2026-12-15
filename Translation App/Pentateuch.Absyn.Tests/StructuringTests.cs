using System.Collections.Generic;
using System.Linq;
using Pentateuch.Absyn;
using Pentateuch.Absyn.Behaviour;
using Pentateuch.Absyn.Serialization;
using Pentateuch.Absyn.Structuring;
using Xunit;

namespace Pentateuch.Absyn.Tests;

/// <summary>
/// The path from a control flow graph to the behaviour vocabulary. These cover
/// the reduction and the lowering that follows it, which is what the code to
/// activity direction rests on. None of them needs GENESYS or a compiler.
/// </summary>
public class StructuringTests
{
    /// <summary>
    /// A conditional with both arms joining at a return. Returned separately from
    /// the tests so each one starts from the same known graph.
    /// </summary>
    private static FlowGraph Conditional()
    {
        var graph = new FlowGraph("Conditional");
        graph.AddBlock(new FlowBlock("head") { Kind = BlockKind.Branch, Condition = "x > 0" });
        var taken = new FlowBlock("taken");
        taken.Statements.Add("Take()");
        graph.AddBlock(taken);
        graph.AddBlock(new FlowBlock("end") { Kind = BlockKind.Return, ExitName = "done" });
        graph.Entry = "head";
        graph.AddEdge("head", "taken", "yes");
        graph.AddEdge("head", "end", "no");
        graph.AddEdge("taken", "end");
        graph.AddEdge("end", FlowGraph.Exit);
        return graph;
    }

    private static FlowGraph StraightLine()
    {
        var graph = new FlowGraph("StraightLine");
        var first = new FlowBlock("first");
        first.Statements.Add("Work()");
        graph.AddBlock(first);
        graph.AddBlock(new FlowBlock("end") { Kind = BlockKind.Return });
        graph.Entry = "first";
        graph.AddEdge("first", "end");
        graph.AddEdge("end", FlowGraph.Exit);
        return graph;
    }

    private static FlowGraph While()
    {
        var graph = new FlowGraph("While");
        graph.AddBlock(new FlowBlock("head") { Kind = BlockKind.Branch, Condition = "more" });
        var body = new FlowBlock("body");
        body.Statements.Add("Step()");
        graph.AddBlock(body);
        graph.AddBlock(new FlowBlock("end") { Kind = BlockKind.Return });
        graph.Entry = "head";
        graph.AddEdge("head", "body", "true");
        graph.AddEdge("head", "end", "false");
        graph.AddEdge("body", "head", null, new EdgeOrigin(EdgeKind.LoopBack, null, null));
        graph.AddEdge("end", FlowGraph.Exit);
        return graph;
    }

    [Fact]
    public void AStraightLineMethodReduces()
    {
        var result = Structurer.Structure(StraightLine());

        Assert.True(result.Ok);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void TheRootOfALoweredMethodIsAStructureBranch()
    {
        var lowered = Lowering.Lower(Structurer.Structure(StraightLine()), "F-1");

        Assert.Equal(BranchKind.Structure, lowered.Root.Kind);
    }

    [Fact]
    public void AConditionalBecomesASelect()
    {
        var lowered = Lowering.Lower(Structurer.Structure(Conditional()), "F-1");

        var select = lowered.Root.Items.OfType<SelectItem>().Single();
        Assert.Equal(2, select.Alternatives.Count);
    }

    [Fact]
    public void EveryAlternativeOfASelectIsASelectionBranch()
    {
        var lowered = Lowering.Lower(Structurer.Structure(Conditional()), "F-1");

        var select = lowered.Root.Items.OfType<SelectItem>().Single();
        Assert.All(select.Alternatives, alternative => Assert.Equal(BranchKind.Selection, alternative.Kind));
    }

    [Fact]
    public void AnEdgeLabelBecomesTheAnnotationOfItsAlternative()
    {
        var lowered = Lowering.Lower(Structurer.Structure(Conditional()), "F-1");

        var select = lowered.Root.Items.OfType<SelectItem>().Single();
        Assert.Equal(new[] { "yes", "no" }, select.Alternatives.Select(a => a.Annotation).ToArray());
    }

    [Fact]
    public void TheConditionOfABranchIsCarriedOntoTheSelect()
    {
        var lowered = Lowering.Lower(Structurer.Structure(Conditional()), "F-1");

        var select = lowered.Root.Items.OfType<SelectItem>().Single();
        Assert.Equal("x > 0", select.Condition);
    }

    [Fact]
    public void ALoopBodyIsAStructureBranch()
    {
        var lowered = Lowering.Lower(Structurer.Structure(While()), "F-1");

        var loop = lowered.Root.Items.OfType<LoopItem>().Single();
        Assert.Equal(BranchKind.Structure, loop.Body.Kind);
    }

    [Fact]
    public void AReturnBecomesAnExitConstruct()
    {
        var lowered = Lowering.Lower(Structurer.Structure(Conditional()), "F-1");

        Assert.Single(lowered.Root.Items.OfType<ExitItem>());
    }

    [Fact]
    public void TheNameOfEveryExitUsedIsRecorded()
    {
        var lowered = Lowering.Lower(Structurer.Structure(Conditional()), "F-1");

        Assert.Equal(new[] { "done" }, lowered.Exits.ToArray());
    }

    [Fact]
    public void EachBlockCarryingStatementsYieldsOneActionFunction()
    {
        var lowered = Lowering.Lower(Structurer.Structure(Conditional()), "F-1");

        var action = Assert.Single(lowered.Actions);
        Assert.Equal(DecompositionStatus.Leaf, action.Status);
        Assert.Contains("Take()", action.Statements);
    }

    [Fact]
    public void AGraphThatCannotReduceIsReportedRatherThanTranslated()
    {
        var graph = StraightLine();
        // a return that reaches nothing is not a well formed end to a method
        var malformed = new FlowGraph(graph.Name);
        malformed.AddBlock(new FlowBlock("only") { Kind = BlockKind.Return });
        malformed.Entry = "only";

        var result = Structurer.Structure(malformed);

        Assert.False(result.Ok);
        Assert.NotEmpty(result.Diagnostics);
    }

    [Fact]
    public void AReductionFailureIsReportedUnderTheCodeForUnstructurableFlow()
    {
        var malformed = new FlowGraph("Malformed");
        malformed.AddBlock(new FlowBlock("only") { Kind = BlockKind.Return });
        malformed.Entry = "only";

        var result = Structurer.Structure(malformed);

        Assert.All(result.Diagnostics, diagnostic => Assert.StartsWith("CA8-", diagnostic.Code));
    }

    [Fact]
    public void ALoweredTreeSurvivesBeingWrittenAndReadBack()
    {
        var lowered = Lowering.Lower(Structurer.Structure(Conditional()), "F-1", "Conditional.cs");
        var model = new BehaviourModel { RootId = "F-1" };
        model.Add(new FunctionDefinition("F-1", "Conditional")
        {
            Decomposition = lowered.Root,
            Status = DecompositionStatus.Decomposed
        });
        foreach (var action in lowered.Actions) model.Add(action);

        var written = ModelJson.WriteModel(model);
        var again = ModelJson.WriteModel(ModelJson.ReadModel(written));

        Assert.Equal(written, again);
    }

    [Fact]
    public void ALoweredTreePrintsItsBranchesAsLinesOfTheirOwn()
    {
        var lowered = Lowering.Lower(Structurer.Structure(Conditional()), "F-1");

        var printed = StructurePrinter.Print(lowered.Root);

        Assert.Contains("Structure branch", printed);
        Assert.Contains("Selection branch: yes", printed);
    }

    [Fact]
    public void JsonReadTakesTheMembersOfAnObjectByName()
    {
        var map = JsonRead.Map(Json.Read("{\"name\":\"Take Order\",\"id\":7,\"ok\":true}"));

        Assert.Equal("Take Order", JsonRead.Text(map, "name"));
        Assert.Equal(7, JsonRead.Int(map, "id"));
        Assert.True(JsonRead.Flag(map, "ok"));
        Assert.False(JsonRead.Flag(map, "absent"));
    }
}
