using System;
using System.Linq;
using Pentateuch.Absyn;
using Pentateuch.Absyn.Behaviour;
using Xunit;

namespace Pentateuch.Absyn.Tests;

public class ModelTests
{
    [Fact]
    public void A_function_name_defaults_to_its_id()
    {
        Assert.Equal("M:Shop.Cart.Total", new FunctionDefinition("M:Shop.Cart.Total").Name);
    }

    [Fact]
    public void A_name_can_change_without_disturbing_the_id()
    {
        // CA-7 derives a readable name from the code. Id is what a later run
        // matches on, so renaming for legibility must not touch it.
        var function = new FunctionDefinition("M:Shop.Cart.Total", "Total the cart");
        function.Name = "Work out the total";

        Assert.Equal("M:Shop.Cart.Total", function.Id);
        Assert.Equal("Work out the total", function.Name);
    }

    [Fact]
    public void A_duplicate_function_id_is_refused()
    {
        var model = new BehaviourModel();
        model.Add(new FunctionDefinition("one"));

        Assert.Throws<ArgumentException>(() => model.Add(new FunctionDefinition("one")));
    }

    [Fact]
    public void Functions_keep_the_order_they_were_added()
    {
        // NFR-4: the same inputs produce the same output, ordering included.
        var model = new BehaviourModel();
        foreach (var id in new[] { "c", "a", "b" }) model.Add(new FunctionDefinition(id));

        Assert.Equal(new[] { "c", "a", "b" }, model.Functions.Select(f => f.Id));
    }

    [Fact]
    public void Root_is_the_function_its_id_names()
    {
        var model = new BehaviourModel();
        model.Add(new FunctionDefinition("other"));
        var wanted = model.Add(new FunctionDefinition("entry"));
        model.RootId = "entry";

        Assert.Same(wanted, model.Root);
    }

    [Fact]
    public void A_model_with_no_root_has_none()
    {
        Assert.Null(new BehaviourModel().Root);
    }

    [Fact]
    public void A_function_not_in_the_model_is_not_found()
    {
        var model = new BehaviourModel();
        Assert.Null(model.Find("missing"));
        Assert.False(model.Contains("missing"));
    }

    [Fact]
    public void A_source_reference_reads_as_file_and_line()
    {
        Assert.Equal("Shop/Inventory.cs:34",
            new SourceRef { File = "Shop/Inventory.cs", Line = 34 }.ToString());
    }

    [Fact]
    public void A_source_reference_without_a_line_is_just_where()
    {
        Assert.Equal("Shop/Inventory.cs", new SourceRef { File = "Shop/Inventory.cs" }.ToString());
    }

    [Fact]
    public void A_diagnostic_names_its_severity_code_subject_and_line()
    {
        var diagnostic = new Diagnostic(
            DiagnosticCodes.MultiLevelExit, Severity.Error, "Shop.Inventory.FindFirst",
            "'return item' leaves 2 nested loops in one step")
        {
            Source = new SourceRef { File = "Shop/Inventory.cs", Line = 34 }
        };

        Assert.Equal(
            "error CA8-MULTI-LEVEL-EXIT in Shop.Inventory.FindFirst (line 34): "
            + "'return item' leaves 2 nested loops in one step",
            diagnostic.ToString());
    }

    [Fact]
    public void Errors_are_distinguished_from_notes_and_warnings()
    {
        var notAnError = new[]
        {
            new Diagnostic(DiagnosticCodes.NoteRestructured, Severity.Info, "a", "shape changed"),
            new Diagnostic(DiagnosticCodes.NotRepresented, Severity.Warning, "b", "catch not drawn")
        };

        Assert.False(notAnError.HasErrors());
        Assert.True(notAnError.Append(
            new Diagnostic(DiagnosticCodes.Internal, Severity.Error, "c", "gave up")).HasErrors());
    }
}
