using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Pentateuch.Absyn.Behaviour;

namespace Pentateuch.Absyn.Serialization;

/// <summary>
/// A behaviour model to and from JSON, so it can cross from the .NET Framework
/// program that talks to GENESYS to the .NET program that works with code.
///
/// Writing goes through the visitor rather than a switch, so a construct added to
/// C-11 and not handled here is a compile error rather than a node that quietly
/// vanishes on the way across.
/// </summary>
public static class ModelJson
{
    public static string WriteModel(BehaviourModel model, bool indented = true) =>
        Json.Write(Model(model), indented);

    public static string WriteDiagnostics(IEnumerable<Diagnostic> diagnostics, bool indented = true) =>
        Json.Write(diagnostics.Select(Diagnostic).Cast<object?>().ToList(), indented);

    public static BehaviourModel ReadModel(string text)
    {
        var map = Require(Json.Read(text), "the document");
        var model = new BehaviourModel { RootId = Text(map, "rootId") };

        foreach (var entry in Items(map, "initialConditions"))
        {
            var condition = Require(entry, "an initial condition");
            model.InitialConditions.Add(new InitialCondition(
                Text(condition, "name") ?? "", Text(condition, "value") ?? ""));
        }

        foreach (var entry in Items(map, "functions"))
            model.Add(Function(Require(entry, "a function")));

        return model;
    }

    public static List<Diagnostic> ReadDiagnostics(string text)
    {
        var list = new List<Diagnostic>();
        if (Json.Read(text) is not List<object?> entries) return list;
        foreach (var entry in entries)
        {
            var map = Require(entry, "a diagnostic");
            var severity = Enum.TryParse<Severity>(Text(map, "severity"), out var parsed) ? parsed : Severity.Info;
            var diagnostic = new Diagnostic(
                Text(map, "code") ?? "", severity, Text(map, "subject") ?? "", Text(map, "message") ?? "")
            {
                Construct = Text(map, "construct"),
                Source = Source(Value(map, "source"))
            };
            foreach (var related in Items(map, "related"))
                diagnostic.Related.Add(Convert.ToString(related, CultureInfo.InvariantCulture) ?? "");
            list.Add(diagnostic);
        }
        return list;
    }

    // -- writing -----------------------------------------------------------------

    private static Dictionary<string, object?> Model(BehaviourModel model)
    {
        var map = New();
        Put(map, "rootId", model.RootId);
        if (model.InitialConditions.Count > 0)
            map["initialConditions"] = model.InitialConditions
                .Select(c => (object?)Pair("name", c.Name, "value", c.Value)).ToList();
        map["functions"] = model.Functions.Select(f => (object?)Function(f)).ToList();
        return map;
    }

    private static Dictionary<string, object?> Function(FunctionDefinition f)
    {
        var map = New();
        map["id"] = f.Id;
        map["name"] = f.Name;
        Put(map, "description", f.Description);
        map["origin"] = f.Origin.ToString();
        map["status"] = f.Status.ToString();
        if (f.Statements.Count > 0) map["statements"] = f.Statements.Cast<object?>().ToList();
        if (f.Inputs.Count > 0) map["inputs"] = f.Inputs.Select(Parameter).ToList();
        if (f.Outputs.Count > 0) map["outputs"] = f.Outputs.Select(Parameter).ToList();
        if (f.Exits.Count > 0) map["exits"] = f.Exits.Cast<object?>().ToList();
        Put(map, "source", Source(f.Source));
        if (f.Decomposition != null) map["decomposition"] = Writer.Of(f.Decomposition);
        return map;
    }

    private static object? Parameter(Parameter p) => Pair("name", p.Name, "type", p.Type);

    private static Dictionary<string, object?>? Source(SourceRef? source)
    {
        if (source is null) return null;
        var map = New();
        Put(map, "file", source.File);
        if (source.Line.HasValue) map["line"] = source.Line.Value;
        Put(map, "symbol", source.Symbol);
        return map.Count == 0 ? null : map;
    }

    private static Dictionary<string, object?> Diagnostic(Diagnostic d)
    {
        var map = New();
        map["code"] = d.Code;
        map["severity"] = d.Severity.ToString();
        map["subject"] = d.Subject;
        map["message"] = d.Message;
        Put(map, "construct", d.Construct);
        Put(map, "source", Source(d.Source));
        if (d.Related.Count > 0) map["related"] = d.Related.Cast<object?>().ToList();
        return map;
    }

    /// <summary>
    /// Turns a tree into JSON. It is the visitor so that the twelve cases are
    /// checked by the compiler rather than by a default branch that guesses.
    /// </summary>
    private sealed class Writer : IStructureItemVisitor<Dictionary<string, object?>>
    {
        private static readonly Writer Instance = new Writer();

        public static Dictionary<string, object?> Of(Branch branch) => branch.Accept(Instance);

        private static Dictionary<string, object?> Node(string kind, SourceRef? source)
        {
            var map = New();
            map["kind"] = kind;
            Put(map, "source", Source(source));
            return map;
        }

        private static Dictionary<string, object?> BranchNode(Branch branch, string kind)
        {
            var map = Node(kind, null);
            Put(map, "annotation", branch.Annotation);
            if (branch.Items.Count > 0)
                map["items"] = branch.Items.Select(i => (object?)i.Accept(Instance)).ToList();
            return map;
        }

        private static List<object?> Branches(IEnumerable<Branch> branches) =>
            branches.Select(b => (object?)b.Accept(Instance)).ToList();

        public Dictionary<string, object?> VisitFunction(FunctionItem item)
        {
            var map = Node("Function", item.Source);
            map["functionId"] = item.FunctionId;
            if (item.IsRecursiveReference) map["recursive"] = true;
            if (item.Exits.Count > 0) map["exits"] = Branches(item.Exits);
            return map;
        }

        public Dictionary<string, object?> VisitSelect(SelectItem item)
        {
            var map = Node("Select", item.Source);
            Put(map, "condition", item.Condition);
            if (item.Alternatives.Count > 0) map["alternatives"] = Branches(item.Alternatives);
            return map;
        }

        public Dictionary<string, object?> VisitParallel(ParallelItem item)
        {
            var map = Node("Parallel", item.Source);
            if (item.Lanes.Count > 0) map["lanes"] = Branches(item.Lanes);
            return map;
        }

        public Dictionary<string, object?> VisitLoop(LoopItem item)
        {
            var map = Node("Loop", item.Source);
            Put(map, "annotation", item.Annotation);
            map["body"] = Of(item.Body);
            return map;
        }

        public Dictionary<string, object?> VisitLoopExit(LoopExitItem item) => Node("LoopExit", item.Source);

        public Dictionary<string, object?> VisitIterate(IterateItem item)
        {
            var map = Node("Iterate", item.Source);
            Put(map, "domain", item.Domain);
            map["body"] = Of(item.Body);
            return map;
        }

        public Dictionary<string, object?> VisitReplicate(ReplicateItem item)
        {
            var map = Node("Replicate", item.Source);
            Put(map, "domain", item.Domain);
            map["body"] = Of(item.Body);
            if (item.Coordination != null) map["coordination"] = Of(item.Coordination);
            return map;
        }

        public Dictionary<string, object?> VisitExit(ExitItem item)
        {
            var map = Node("Exit", item.Source);
            Put(map, "name", item.Name);
            return map;
        }

        public Dictionary<string, object?> VisitStructureBranch(StructureBranch b) => BranchNode(b, "StructureBranch");
        public Dictionary<string, object?> VisitSelectionBranch(SelectionBranch b) => BranchNode(b, "SelectionBranch");
        public Dictionary<string, object?> VisitKillStatusBranch(KillStatusBranch b) => BranchNode(b, "KillStatusBranch");

        public Dictionary<string, object?> VisitExitBranch(ExitBranch b)
        {
            var map = BranchNode(b, "ExitBranch");
            Put(map, "exitName", b.ExitName);
            return map;
        }
    }

    // -- reading -----------------------------------------------------------------

    private static FunctionDefinition Function(Dictionary<string, object?> map)
    {
        var function = new FunctionDefinition(Text(map, "id") ?? "", Text(map, "name"))
        {
            Description = Text(map, "description"),
            Source = Source(Value(map, "source"))
        };
        if (Enum.TryParse<FunctionOrigin>(Text(map, "origin"), out var origin)) function.Origin = origin;
        if (Enum.TryParse<DecompositionStatus>(Text(map, "status"), out var status)) function.Status = status;

        foreach (var statement in Items(map, "statements"))
            function.Statements.Add(Convert.ToString(statement, CultureInfo.InvariantCulture) ?? "");
        foreach (var exit in Items(map, "exits"))
            function.Exits.Add(Convert.ToString(exit, CultureInfo.InvariantCulture) ?? "");
        foreach (var input in Items(map, "inputs")) function.Inputs.Add(Parameter(input));
        foreach (var output in Items(map, "outputs")) function.Outputs.Add(Parameter(output));

        if (Value(map, "decomposition") is Dictionary<string, object?> decomposition)
            function.Decomposition = (StructureBranch)Branch(decomposition);

        return function;
    }

    private static Parameter Parameter(object? entry)
    {
        var map = Require(entry, "a parameter");
        return new Parameter(Text(map, "name") ?? "", Text(map, "type") ?? "");
    }

    private static SourceRef? Source(object? entry)
    {
        if (entry is not Dictionary<string, object?> map) return null;
        return new SourceRef
        {
            File = Text(map, "file"),
            Line = Value(map, "line") is double line ? (int)line : null,
            Symbol = Text(map, "symbol")
        };
    }

    private static Branch Branch(Dictionary<string, object?> map)
    {
        var kind = Text(map, "kind");
        Branch branch = kind switch
        {
            "SelectionBranch" => new SelectionBranch(),
            "KillStatusBranch" => new KillStatusBranch(),
            "ExitBranch" => new ExitBranch { ExitName = Text(map, "exitName") },
            "StructureBranch" => new StructureBranch(),
            _ => throw new JsonException("'" + kind + "' is not a branch")
        };
        branch.Annotation = Text(map, "annotation");
        foreach (var item in Items(map, "items"))
            branch.Items.Add(Item(Require(item, "a construct")));
        return branch;
    }

    private static StructureItem Item(Dictionary<string, object?> map)
    {
        var kind = Text(map, "kind");
        var source = Source(Value(map, "source"));
        switch (kind)
        {
            case "Function":
                var function = new FunctionItem(Text(map, "functionId") ?? "")
                {
                    IsRecursiveReference = Value(map, "recursive") is true,
                    Source = source
                };
                foreach (var exit in Items(map, "exits"))
                    function.Exits.Add((ExitBranch)Branch(Require(exit, "an exit branch")));
                return function;

            case "Select":
                var select = new SelectItem(Text(map, "condition")) { Source = source };
                foreach (var alternative in Items(map, "alternatives"))
                    select.Alternatives.Add((SelectionBranch)Branch(Require(alternative, "an alternative")));
                return select;

            case "Parallel":
                var parallel = new ParallelItem { Source = source };
                foreach (var lane in Items(map, "lanes"))
                    parallel.Lanes.Add((KillStatusBranch)Branch(Require(lane, "a lane")));
                return parallel;

            case "Loop":
                return new LoopItem(Text(map, "annotation"))
                {
                    Body = (StructureBranch)Branch(Require(Value(map, "body"), "a loop body")),
                    Source = source
                };

            case "LoopExit":
                return new LoopExitItem { Source = source };

            case "Iterate":
                return new IterateItem(Text(map, "domain"))
                {
                    Body = (StructureBranch)Branch(Require(Value(map, "body"), "an iterate body")),
                    Source = source
                };

            case "Replicate":
                var replicate = new ReplicateItem(Text(map, "domain"))
                {
                    Body = (KillStatusBranch)Branch(Require(Value(map, "body"), "a replicate body")),
                    Source = source
                };
                if (Value(map, "coordination") is Dictionary<string, object?> coordination)
                    replicate.Coordination = (KillStatusBranch)Branch(coordination);
                return replicate;

            case "Exit":
                return new ExitItem(Text(map, "name")) { Source = source };

            default:
                throw new JsonException("'" + kind + "' is not a construct");
        }
    }

    // -- small helpers -----------------------------------------------------------

    private static Dictionary<string, object?> New() => new Dictionary<string, object?>(StringComparer.Ordinal);

    private static void Put(Dictionary<string, object?> map, string key, object? value)
    {
        if (value is string s && s.Length == 0) return;
        if (value != null) map[key] = value;
    }

    private static Dictionary<string, object?> Pair(string k1, object? v1, string k2, object? v2)
    {
        var map = New();
        map[k1] = v1;
        map[k2] = v2;
        return map;
    }

    private static Dictionary<string, object?> Require(object? value, string what) =>
        value as Dictionary<string, object?> ?? throw new JsonException(what + " was expected to be an object");

    private static object? Value(Dictionary<string, object?> map, string key) =>
        map.TryGetValue(key, out var value) ? value : null;

    private static string? Text(Dictionary<string, object?> map, string key) => Value(map, key) as string;

    private static IEnumerable<object?> Items(Dictionary<string, object?> map, string key) =>
        Value(map, key) as List<object?> ?? Enumerable.Empty<object?>();
}
