using System.Collections.Generic;
using System.Linq;
using Pentateuch.Absyn;
using Pentateuch.Absyn.Behaviour;
using Pentateuch.Absyn.Serialization;
using Xunit;

namespace Pentateuch.Absyn.Tests;

public class SerializationTests
{
    /// <summary>
    /// A structure shaped like Operate FF Restaurant, built through the assembler
    /// so the round trip is tested against something real rather than a toy.
    /// </summary>
    private static StructureBranch FastFood()
    {
        var items = new List<FlatStructureItem>();
        void Add(string id, string? owner, StructureItemKind kind, string? name = null, string? annotation = null)
            => items.Add(new FlatStructureItem(id, owner, kind) { Name = name, Annotation = annotation });

        Add("root", null, StructureItemKind.StructureBranch);
        Add("par", "root", StructureItemKind.Parallel);

        Add("kitchen", "par", StructureItemKind.KillStatusBranch, annotation: "kitchen");
        Add("loop", "kitchen", StructureItemKind.Loop, annotation: "until closing");
        Add("loopBody", "loop", StructureItemKind.StructureBranch);
        Add("check", "loopBody", StructureItemKind.Function, name: "Check Burger Supply");
        Add("cook", "check", StructureItemKind.ExitBranch, name: "Cook");
        Add("cooking", "cook", StructureItemKind.Function, name: "Cook Burgers");
        Add("noCook", "check", StructureItemKind.ExitBranch, name: "No Cook");

        Add("eating", "par", StructureItemKind.KillStatusBranch, annotation: "eating");
        Add("iterate", "eating", StructureItemKind.Iterate, name: "# Customers");
        Add("iterateBody", "iterate", StructureItemKind.StructureBranch);
        Add("eat", "iterateBody", StructureItemKind.Function, name: "Eat");

        var assembled = StructureAssembler.Assemble(items, "Operate FF Restaurant");
        Assert.Empty(assembled.Diagnostics);
        return assembled.Root!;
    }

    [Fact]
    public void Json_round_trips_text_numbers_nesting_and_escapes()
    {
        var original = new Dictionary<string, object?>
        {
            ["text"] = "a \"quoted\" line\nwith a tab\tand a backslash \\",
            ["number"] = 34,
            ["yes"] = true,
            ["nothing"] = null,
            ["list"] = new List<object?> { 1.5, "two", new Dictionary<string, object?> { ["deep"] = true } }
        };

        var back = (Dictionary<string, object?>)Json.Read(Json.Write(original))!;

        Assert.Equal("a \"quoted\" line\nwith a tab\tand a backslash \\", back["text"]);
        Assert.Equal(34d, back["number"]);
        Assert.Equal(true, back["yes"]);
        Assert.Null(back["nothing"]);
        Assert.Equal(3, ((List<object?>)back["list"]!).Count);
    }

    [Theory]
    [InlineData("{\"a\": }")]
    [InlineData("[1, 2")]
    [InlineData("{\"a\" 1}")]
    [InlineData("tru")]
    public void Malformed_json_is_refused_rather_than_guessed_at(string text)
    {
        Assert.Throws<JsonException>(() => Json.Read(text));
    }

    [Fact]
    public void A_model_survives_the_crossing()
    {
        var model = new BehaviourModel { RootId = "root" };
        var function = model.Add(new FunctionDefinition("root", "Operate FF Restaurant")
        {
            Origin = FunctionOrigin.Method,
            Status = DecompositionStatus.Decomposed,
            Description = "the whole restaurant",
            Source = new SourceRef { File = "Shop/FF.cs", Line = 12, Symbol = "M:Shop.FF.Operate" },
            Decomposition = FastFood()
        });
        function.Exits.Add("return done");
        function.Inputs.Add(new Parameter("orders", "int"));
        function.Statements.Add("var n = 0");
        model.InitialConditions.Add(new InitialCondition("hungry", "true"));

        var back = ModelJson.ReadModel(ModelJson.WriteModel(model));
        var returned = back.Root!;

        Assert.Equal("root", back.RootId);
        Assert.Equal("Operate FF Restaurant", returned.Name);
        Assert.Equal("the whole restaurant", returned.Description);
        Assert.Equal(FunctionOrigin.Method, returned.Origin);
        Assert.Equal(DecompositionStatus.Decomposed, returned.Status);
        Assert.Equal("Shop/FF.cs:12", returned.Source!.ToString());
        Assert.Equal("M:Shop.FF.Operate", returned.Source!.Symbol);
        Assert.Equal("return done", returned.Exits.Single());
        Assert.Equal("orders", returned.Inputs.Single().Name);
        Assert.Equal("var n = 0", returned.Statements.Single());
        Assert.Equal("hungry", back.InitialConditions.Single().Name);

        // The strongest check available: the whole tree renders identically either side.
        Assert.Equal(StructurePrinter.Print(function.Decomposition),
                     StructurePrinter.Print(returned.Decomposition));
    }

    [Fact]
    public void A_decision_keeps_its_exit_branches_across_the_wire()
    {
        var decision = new FunctionItem("Eat In?");
        decision.Exits.Add(new ExitBranch("Yes", new FunctionItem("Eat")));
        decision.Exits.Add(new ExitBranch("No"));
        var model = new BehaviourModel { RootId = "f" };
        model.Add(new FunctionDefinition("f") { Decomposition = new StructureBranch(null, decision) });

        var back = ModelJson.ReadModel(ModelJson.WriteModel(model));
        var question = Assert.IsType<FunctionItem>(back.Root!.Decomposition!.Items.Single());

        Assert.Equal(new[] { "Yes", "No" }, question.Exits.Select(e => e.ExitName));
        Assert.Equal("Eat", ((FunctionItem)question.Exits[0].Items.Single()).FunctionId);
    }

    [Fact]
    public void A_recursive_reference_survives()
    {
        var model = new BehaviourModel { RootId = "f" };
        model.Add(new FunctionDefinition("f")
        {
            Decomposition = new StructureBranch(null,
                new FunctionItem("Shop.DepthOf") { IsRecursiveReference = true })
        });

        var back = ModelJson.ReadModel(ModelJson.WriteModel(model));

        Assert.True(((FunctionItem)back.Root!.Decomposition!.Items.Single()).IsRecursiveReference);
    }

    [Fact]
    public void Diagnostics_cross_with_their_severity_and_construct_intact()
    {
        var sent = new[]
        {
            new Diagnostic(DiagnosticCodes.MultiLevelExit, Severity.Error, "Shop.FindFirst",
                "'return item' leaves 2 nested loops in one step")
            {
                Construct = "return item",
                Source = new SourceRef { File = "Shop/Inventory.cs", Line = 34 }
            },
            new Diagnostic(DiagnosticCodes.UnusedSymbol, Severity.Warning, "Shop", "never called")
        };

        var back = ModelJson.ReadDiagnostics(ModelJson.WriteDiagnostics(sent));

        Assert.Equal(2, back.Count);
        Assert.Equal(sent[0].ToString(), back[0].ToString());
        Assert.Equal("return item", back[0].Construct);
        Assert.True(back.HasErrors());
    }
}
