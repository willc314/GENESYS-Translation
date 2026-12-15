using System.IO;
using System.Linq;
using Pentateuch.Absyn.Behaviour;
using Pentateuch.Absyn.Changes;
using Pentateuch.Absyn.Serialization;
using Pentateuch.Absyn.Transport;
using Xunit;

namespace Pentateuch.Absyn.Tests;

/// <summary>
/// What crosses between the translator and the GENESYS host. These hold the two
/// things a compiler cannot check: that a structure arrives with its branch kinds
/// intact, and that a message is one line, since the two programs read each
/// other a line at a time.
/// </summary>
public class WireJsonTests
{
    /// <summary>
    /// A structure with one of each owner of a branch, so every branch kind that a
    /// written structure can hold is in it.
    /// </summary>
    private static StructureBranch EveryBranchKind()
    {
        var select = new SelectItem("stock");
        select.Alternatives.Add(new SelectionBranch("in stock", new FunctionItem("F-2")));
        select.Alternatives.Add(new SelectionBranch("sold out", new ExitItem("none left")));
        var parallel = new ParallelItem();
        parallel.Lanes.Add(new KillStatusBranch("counter", new FunctionItem("F-3")));
        parallel.Lanes.Add(new KillStatusBranch(null, new FunctionItem("F-4")));
        var loop = new LoopItem("until served") { Body = new StructureBranch(null, select, new LoopExitItem()) };
        var replicate = new ReplicateItem("worker in pool")
        {
            Body = new KillStatusBranch(null, new FunctionItem("F-5")),
            Coordination = new KillStatusBranch(null, new FunctionItem("F-6"))
        };
        return new StructureBranch(null, new FunctionItem("F-1"), loop, parallel, replicate);
    }

    [Fact]
    public void AStructureCrossesWithItsBranchKinds()
    {
        var sent = EveryBranchKind();

        var received = WireJson.ReadBranch(Json.Read(Json.Write(WireJson.Write(sent), false)));

        Assert.Equal(StructurePrinter.Print(sent), StructurePrinter.Print(received));
        var lanes = received.Items.OfType<ParallelItem>().Single().Lanes;
        Assert.Equal("counter", lanes[0].Annotation);
    }

    [Fact]
    public void NoStructureCrossesAsNone()
    {
        Assert.Null(WireJson.Write((Branch?)null));
        Assert.Null(WireJson.ReadBranch(null));
    }

    [Fact]
    public void OnlyAStructureBranchStartsAStructure()
    {
        Assert.Throws<JsonException>(() => WireJson.Write(new SelectionBranch("yes")));
    }

    [Fact]
    public void ABehaviourModelCrossesWhole()
    {
        var model = new BehaviourModel { RootId = "F-1" };
        model.InitialConditions.Add(new InitialCondition("stock", "3"));
        var root = model.Add(new FunctionDefinition("F-1", "Serve") { Decomposition = EveryBranchKind() });
        root.Exits.Add("none left");

        var received = WireJson.ReadBehaviour(Json.Read(Json.Write(WireJson.Write(model), false)));

        Assert.Equal(ModelJson.WriteModel(model), ModelJson.WriteModel(received));
    }

    [Fact]
    public void AChangeSetCrossesWithEveryChangeInOrder()
    {
        var function = EntityRef.New("f1");
        var set = new ChangeSet("Create activity diagram for Serve");
        set.Changes.Add(new CreateEntity("f1", "Function", "Serve"));
        set.Changes.Add(new SetAttribute(function, "description", "Serve() / Source: Shop.cs:4", "Serve"));
        set.Changes.Add(new CreateRelationship("decomposed by", function, EntityRef.Existing("E-7"), "'Serve' decomposed by 'Pour'"));
        set.Changes.Add(new SetStructure(function, EveryBranchKind(), "Serve"));
        set.Changes.Add(new DeleteRelationship("decomposed by", function, EntityRef.Existing("E-8")));
        set.Changes.Add(new DeleteEntity(EntityRef.Existing("E-8"), "Old"));
        set.Changes.Add(new WriteFile("Generated/Serve.cs", "class Serve { }\n", true));
        set.Changes.Add(new DeleteFile("Generated/Old.cs"));

        var received = WireJson.ReadChangeSet(Json.Read(Json.Write(WireJson.Write(set), false)));

        Assert.Equal(set.Describe(), received.Describe());
        var structure = received.Changes.OfType<SetStructure>().Single();
        Assert.True(structure.Function.IsNew);
        Assert.Equal(StructurePrinter.Print(EveryBranchKind()), StructurePrinter.Print(structure.Structure));
    }

    [Fact]
    public void ARequestIsOneLineAndReadsBack()
    {
        var request = new Request(4, Commands.ApplyChanges);
        request.Arguments["changes"] = WireJson.Write(new ChangeSet("nothing"));
        request.Arguments["project"] = "SAMPLE: Fast Food";
        var sent = new StringWriter();

        LineProtocol.Write(sent, request);

        Assert.Single(sent.ToString().TrimEnd('\r', '\n').Split('\n'));
        var received = LineProtocol.ReadRequest(new StringReader(sent.ToString()));
        Assert.Equal(4, received.Id);
        Assert.Equal(Commands.ApplyChanges, received.Command);
        Assert.Equal("SAMPLE: Fast Food", received.Argument("project"));
    }

    [Fact]
    public void AResponseCarryingAModelIsOneLineAndReadsBack()
    {
        var model = new BehaviourModel { RootId = "F-1" };
        model.Add(new FunctionDefinition("F-1", "Serve") { Decomposition = EveryBranchKind() });
        var sent = new StringWriter();

        LineProtocol.Write(sent, Response.Success(9, WireJson.Write(model)));

        Assert.Single(sent.ToString().TrimEnd('\r', '\n').Split('\n'));
        var received = LineProtocol.ReadResponse(new StringReader(sent.ToString()));
        Assert.True(received.Ok);
        Assert.Equal(9, received.Id);
        Assert.Equal(ModelJson.WriteModel(model), ModelJson.WriteModel(WireJson.ReadBehaviour(received.Result)));
    }
}
