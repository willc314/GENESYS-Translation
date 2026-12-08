using System.Collections.Generic;
using System.Linq;

namespace Pentateuch.Absyn;

public enum Severity
{
    /// <summary>
    /// The shape was changed and the meaning kept. NFR-8 permits restructuring for
    /// legibility, so the tool needs a way to say "I drew this differently from how
    /// you wrote it" without that reading as a failure.
    /// </summary>
    Info,

    /// <summary>
    /// It was translated, but something in the source has no expression in the
    /// diagram. A catch handler is the usual case: the diagram shows the path on
    /// which no exception is thrown.
    /// </summary>
    Warning,

    /// <summary>
    /// It could not be translated. It appears in the report and not in the diagram.
    /// </summary>
    Error
}

/// <summary>
/// Something the tool has to tell the user: what it could not translate (CM-4,
/// CA-8, AS-3), or what it changed about the shape of the output.
///
/// This is not error handling. The tool's claim, which risk R-5 is about, is that
/// it either produces a correct structure or says why it cannot, and never quietly
/// produces a wrong one. A diagnostic is the second half of that sentence.
/// </summary>
public class Diagnostic
{
    public Diagnostic(string code, Severity severity, string subject, string message)
    {
        Code = code;
        Severity = severity;
        Subject = subject;
        Message = message;
    }

    /// <summary>Stable identifier, for example <c>CA8-MULTI-LEVEL-EXIT</c>.</summary>
    public string Code { get; }

    public Severity Severity { get; }

    /// <summary>The method or model element this is about.</summary>
    public string Subject { get; }

    public string Message { get; }

    /// <summary>
    /// The construct responsible, named in the terms of the source rather than of
    /// the algorithm: the user's return statement, not a graph node. This is NFR-8
    /// applied to messages rather than to diagrams, and it is the difference
    /// between a report an engineer can act on and one they have to decode.
    /// </summary>
    public string? Construct { get; set; }

    public SourceRef? Source { get; set; }

    /// <summary>Ids of blocks or entities involved, for a reader who wants to dig.</summary>
    public List<string> Related { get; } = new();

    public override string ToString()
    {
        var where = Source?.Line is null ? "" : $" (line {Source.Line})";
        return $"{Severity.ToString().ToLowerInvariant()} {Code} in {Subject}{where}: {Message}";
    }
}

public static class DiagnosticExtensions
{
    public static bool HasErrors(this IEnumerable<Diagnostic> diagnostics) =>
        diagnostics.Any(d => d.Severity == Severity.Error);
}

/// <summary>
/// The codes used across the translations, in one place so that the report a user
/// reads, the log NFR-7 requires and the tests all name the same thing. If each
/// site invented its own wording the three would drift apart and the tests would
/// stop meaning anything.
/// </summary>
public static class DiagnosticCodes
{
    // CA-8: control flow that does not reduce to nested constructs. Seven codes
    // rather than one, because "could not structure this method" is not actionable
    // and "this return leaves two nested loops in one step" is.
    public const string MultiEntryLoop = "CA8-MULTI-ENTRY-LOOP";
    public const string MultiLevelExit = "CA8-MULTI-LEVEL-EXIT";
    public const string UnstructuredMerge = "CA8-UNSTRUCTURED-MERGE";
    public const string JumpPastJoin = "CA8-JUMP-PAST-JOIN";
    public const string ReturnInLoop = "CA8-RETURN-IN-LOOP";
    public const string MalformedGraph = "CA8-MALFORMED-GRAPH";
    public const string Internal = "CA8-INTERNAL";

    // The shape changed, the meaning did not. Reported at Info.
    public const string NoteRestructured = "CA-NOTE-RESTRUCTURED";
    public const string NoteUnreachable = "CA-NOTE-UNREACHABLE";

    // CM-4.1, CA-6 and the limits of extraction.
    public const string UnresolvedSymbol = "CM4-UNRESOLVED-SYMBOL";
    public const string NotRepresented = "CA-NOT-REPRESENTED";
    public const string UnusedSymbol = "CA6-UNUSED";
    public const string EntryPointNotFound = "CA3-ENTRY-NOT-FOUND";

    // CM-4.2, AS-3, SA-3: the model-side directions.
    public const string NoStateEquivalent = "AS3-NO-STATE-EQUIVALENT";
    public const string UnmappedElement = "CM4-UNMAPPED-ELEMENT";
    public const string UnreachedState = "SA3-UNREACHED-STATE";

    // AC: the code-producing direction.
    public const string GenerationGap = "AC-NOT-GENERATED";
}
