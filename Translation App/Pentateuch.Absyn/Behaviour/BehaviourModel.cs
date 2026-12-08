using System;
using System.Collections.Generic;

namespace Pentateuch.Absyn.Behaviour;

/// <summary>What a function in the model stands for.</summary>
public enum FunctionOrigin
{
    /// <summary>A method of the code base, or a function read from the model.</summary>
    Method,
    /// <summary>A basic block of a method, a set of statements with no decision in it.</summary>
    Action,
    /// <summary>A method whose source is outside the solution.</summary>
    External
}

/// <summary>Why a function was or was not decomposed further.</summary>
public enum DecompositionStatus
{
    /// <summary>It has a decomposition.</summary>
    Decomposed,
    /// <summary>A leaf by nature: an action, or a function with no behaviour of its own.</summary>
    Leaf,
    /// <summary>Further from the entry point than the depth asked for (CA-3.2).</summary>
    BeyondDepth,
    /// <summary>Its control flow does not reduce to nested constructs. The diagnostics say which construct was responsible (CA-8).</summary>
    NotReducible,
    /// <summary>No source was available to decompose.</summary>
    External
}

/// <summary>An input or output of a function.</summary>
public class Parameter
{
    public Parameter(string name, string type)
    {
        Name = name;
        Type = type;
    }

    public string Name { get; }
    public string Type { get; }
}

/// <summary>A variable condition the user supplied before the translation ran (CA-3.1).</summary>
public class InitialCondition
{
    public InitialCondition(string name, string value)
    {
        Name = name;
        Value = value;
    }

    public string Name { get; }
    public string Value { get; }
}

/// <summary>A function of the model. In GENESYS terms an entity of the Function class, with its decomposition structure when it has one.</summary>
public class FunctionDefinition
{
    public FunctionDefinition(string id, string? name = null)
    {
        Id = id;
        Name = name ?? id;
    }

    /// <summary>
    /// Key that stays the same from one run to the next, so a later run can tell
    /// that this diagram node and that method are the same thing. For a method, the
    /// documentation comment id. For an action, that id plus the block. 
    /// Deliberately separate from the name, so renaming for legibility cannot unmatch it
    /// </summary>
    public string Id { get; }

    /// <summary>The name shown on the node, derived from the code (CA-7).</summary>
    public string Name { get; set; }

    public string? Description { get; set; }

    public FunctionOrigin Origin { get; set; }

    public DecompositionStatus Status { get; set; }

    /// <summary>The statements an action stands for, in source order.</summary>
    public List<string> Statements { get; } = new();

    public List<Parameter> Inputs { get; } = new();

    public List<Parameter> Outputs { get; } = new();

    /// <summary>
    /// The named ways out of this function. A method with several return statements
    /// has several. Distinct from the exit branches on a
    /// FunctionItem: those say where each outcome leads in one caller's
    /// structure, these say which outcomes the function has at all.
    ///
    /// 
    /// Note: these are names, not identities. Within one function a name is unique,
    /// so it serves. Across runs it does not, so change a return statement's text and
    /// nothing matches the old exit to the new one, where a function survives the
    /// same edit because its Id is separate from its Name. If sync has to follow an
    /// exit through a rename, this becomes a type with an id of its own.
    /// </summary>
    public List<string> Exits { get; } = new();

    /// <summary>
    /// Null for a leaf. A structure's root is a plain branch in GENESYS, which is
    /// why this is a StructureBranch and not any branch.
    /// </summary>
    public StructureBranch? Decomposition { get; set; }

    public SourceRef? Source { get; set; }
}

/// <summary>
/// What a translation hands over: a set of functions and the one it started from.
/// A flat set rather than one tree, mirroring GENESYS, where you have entities plus
/// decomposition relationships between them. That is also what lets one definition
/// be referenced from several places and translated once (CA-5).
///
/// The order functions were added in is part of the output (NFR-4), so this
/// keeps a list beside the index instead of relying on dictionary order.
/// </summary>
public class BehaviourModel
{
    private readonly List<FunctionDefinition> functions = new();
    private readonly Dictionary<string, FunctionDefinition> byId = new(StringComparer.Ordinal);

    /// <summary>Id of the function the translation started from (CA-3.1).</summary>
    public string? RootId { get; set; }

    /// <summary>Conditions the user supplied, recorded as given (CA-3.1).</summary>
    public List<InitialCondition> InitialConditions { get; } = new();

    public IReadOnlyList<FunctionDefinition> Functions => functions;

    public FunctionDefinition? Root => RootId is null ? null : Find(RootId);

    public FunctionDefinition Add(FunctionDefinition function)
    {
        if (byId.ContainsKey(function.Id))
            throw new ArgumentException($"A function with id '{function.Id}' is already in the model.");
        functions.Add(function);
        byId.Add(function.Id, function);
        return function;
    }

    public FunctionDefinition? Find(string id) => byId.TryGetValue(id, out var found) ? found : null;

    public bool Contains(string id) => byId.ContainsKey(id);
}
