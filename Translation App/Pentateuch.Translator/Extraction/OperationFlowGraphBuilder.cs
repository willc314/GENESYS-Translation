using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Pentateuch.Absyn;
using Pentateuch.Absyn.Structuring;
using Diagnostic = Pentateuch.Absyn.Diagnostic;

namespace Pentateuch.Translator.Extraction
{
    /// <summary>The control flow graph of one method, with what was learned on the way.</summary>
    public sealed class MethodFlow
    {
        public MethodFlow(FlowGraph graph)
        {
            Graph = graph;
            Diagnostics = new List<Diagnostic>();
            CallTargets = new Dictionary<string, IMethodSymbol>(StringComparer.Ordinal);
        }

        public FlowGraph Graph { get; }
        public List<Diagnostic> Diagnostics { get; }
        /// <summary>
        /// For a block that is a single call to a method with source: that method.
        /// </summary>
        public Dictionary<string, IMethodSymbol> CallTargets { get; }
    }

    /// <summary>
    /// Builds the statement-level control flow graph of a method body (CA-1.3) from
    /// Roslyn's operation tree. The operation tree is the bound form of the code
    /// and is the same for C# and Visual Basic, so one builder serves both
    /// languages, and a call is already matched to the method it invokes (CA-1.2).
    /// Roslyn's own ControlFlowGraph is deliberately not used: it is lowered for
    /// data flow analysis (a &amp,&amp, b becomes two branches, foreach becomes
    /// enumerator calls inside a try/finally region), and a diagram drawn from it
    /// would not read like the source (NFR-8).
    /// </summary>
    public sealed class OperationFlowGraphBuilder
    {
        private readonly FlowGraph graph;
        private readonly MethodFlow flow;
        private readonly string methodName;
        private readonly Func<IMethodSymbol, bool> hasSource;
        private readonly Dictionary<ILabelSymbol, string> labels =
            new Dictionary<ILabelSymbol, string>(SymbolEqualityComparer.Default);
        private readonly HashSet<string> sealedBlocks = new HashSet<string>(StringComparer.Ordinal);
        private int count;

        private OperationFlowGraphBuilder(string methodName, Func<IMethodSymbol, bool> hasSource)
        {
            this.methodName = methodName;
            this.hasSource = hasSource ?? (m => m.DeclaringSyntaxReferences.Length > 0);
            graph = new FlowGraph(methodName);
            flow = new MethodFlow(graph);
        }

        /// <summary>
        /// Name used in reports. The method body: a method body operation or a block.
        /// Whether a called method can be translated itself.
        /// </summary>
        public static MethodFlow Build(string methodName, IOperation body, Func<IMethodSymbol, bool> hasSource = null)
        {
            var builder = new OperationFlowGraphBuilder(methodName, hasSource);
            var entry = builder.NewBlock(null);
            var end = builder.Statement(BodyOf(body), entry);
            if (end != null) builder.graph.AddEdge(end, FlowGraph.Exit);
            return builder.flow;
        }

        private static IOperation BodyOf(IOperation body)
        {
            var method = body as IMethodBodyBaseOperation;
            if (method != null) return (IOperation)method.BlockBody ?? method.ExpressionBody;
            return body;
        }

        // -- helpers ----------------------------------------------------------------

        private static readonly Regex Whitespace = new Regex(@"\s+", RegexOptions.Compiled);

        public static string TextOf(SyntaxNode node)
        {
            if (node == null) return "";
            var text = Whitespace.Replace(node.ToString(), " ").Trim();
            return text.TrimEnd(';').Trim();
        }

        public static int? LineOf(SyntaxNode node)
        {
            if (node == null) return null;
            return node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        }

        private string NewBlock(int? line)
        {
            count++;
            var id = "B" + count;
            graph.AddBlock(new FlowBlock(id) { Line = line });
            return id;
        }

        private string Open(string current, int? line)
        {
            return current ?? NewBlock(line);
        }

        /// <summary>A block of its own, entered from current.</summary>
        private string Fresh(string current, int? line)
        {
            var id = NewBlock(line);
            if (current != null) graph.AddEdge(current, id);
            return id;
        }

        private void MakeBranch(string blockId, string condition, int? line)
        {
            var block = graph.Block(blockId);
            block.Kind = BlockKind.Branch;
            block.Condition = condition;
            if (block.Line == null || block.Statements.Count == 0) block.Line = line;
        }

        private static string Negate(string condition)
        {
            return "not (" + condition + ")";
        }

        private string LabelBlock(ILabelSymbol label)
        {
            string id;
            if (!labels.TryGetValue(label, out id))
            {
                id = NewBlock(null);
                labels[label] = id;
            }
            return id;
        }

        private void Note(string code, Severity severity, string message, SyntaxNode at)
        {
            flow.Diagnostics.Add(new Diagnostic(code, severity, methodName, message)
            {
                Construct = Shorten(TextOf(at), 80),
                Source = new SourceRef { File = at?.SyntaxTree?.FilePath, Line = LineOf(at) }
            });
        }

        public static string Shorten(string text, int length)
        {
            return text.Length <= length ? text : text.Substring(0, length - 3) + "...";
        }

        /// <summary>
        /// Methods invoked by an operation, outermost last, lambdas and local functions
        /// excluded.
        /// </summary>
        private static List<IMethodSymbol> CallsIn(IOperation operation)
        {
            var found = new List<IMethodSymbol>();
            Collect(operation, found);
            return found;
        }

        private static void Collect(IOperation operation, List<IMethodSymbol> found)
        {
            if (operation == null || operation is IAnonymousFunctionOperation || operation is ILocalFunctionOperation) return;
            foreach (var child in operation.ChildOperations) Collect(child, found);
            var invocation = operation as IInvocationOperation;
            if (invocation != null) found.Add(invocation.TargetMethod.OriginalDefinition);
        }

        private static bool ConstantTrue(IOperation condition)
        {
            return condition != null && condition.ConstantValue.HasValue && condition.ConstantValue.Value is bool
                && (bool)condition.ConstantValue.Value;
        }

        // -- statements -------------------------------------------------------------

        private string Statements(IEnumerable<IOperation> operations, string current)
        {
            foreach (var operation in operations) current = Statement(operation, current);
            return current;
        }

        /// <summary>
        /// Adds one statement, returns the block control is in afterwards, or null when
        /// it cannot continue.
        /// </summary>
        private string Statement(IOperation operation, string current)
        {
            if (operation == null) return current;
            var line = LineOf(operation.Syntax);
            if (operation.IsImplicit)
            {
                // What the compiler adds around the code that was written. Visual Basic puts a
                // declaration of the function's return variable first and a label and a return
                // at "End Function"; those are the end of the method, not statements of it.
                var implicitReturn = operation as IReturnOperation;
                if (implicitReturn != null && (implicitReturn.ReturnedValue == null || implicitReturn.ReturnedValue.IsImplicit))
                {
                    if (current != null) graph.AddEdge(current, FlowGraph.Exit);
                    return null;
                }
                if (!(operation is IReturnOperation) && !(operation is ILabeledOperation) && !(operation is IBlockOperation))
                    return current;
            }
            switch (operation)
            {
                case IBlockOperation block:
                    return Statements(block.Operations, current);

                case IEmptyOperation _:
                    return current;

                case ILocalFunctionOperation local:
                    Note(DiagnosticCodes.NotRepresented, Severity.Info,
                        "local function '" + local.Symbol.Name + "' is not drawn as part of this method", operation.Syntax);
                    return current;

                case IConditionalOperation conditional when IsStatement(conditional):
                    return If(conditional, current, line);

                case IWhileLoopOperation loop:
                    return loop.ConditionIsTop ? While(loop, current, line) : DoWhile(loop, current, line);

                case IForLoopOperation loop:
                    return For(loop, current, line);

                case IForEachLoopOperation loop:
                {
                    var variable = loop.Locals.Length > 0
                        ? string.Join(", ", loop.Locals.Select(l => l.Name))
                        : TextOf(loop.LoopControlVariable.Syntax);
                    return Iterate(loop, variable + " in " + TextOf(loop.Collection.Syntax), current, line);
                }

                case IForToLoopOperation loop:
                    return Iterate(loop, ForToDomain(loop), current, line);

                case ISwitchOperation choice:
                    return Switch(choice, current, line);

                case ILabeledOperation labeled:
                {
                    var target = LabelBlock(labeled.Label);
                    if (graph.Block(target).Line == null) graph.Block(target).Line = line;
                    if (current != null) graph.AddEdge(current, target);
                    return Statement(labeled.Operation, target);
                }

                case IBranchOperation branch:
                {
                    if (current != null)
                    {
                        var kind = branch.BranchKind == BranchKind.Break ? EdgeKind.Break
                            : branch.BranchKind == BranchKind.Continue ? EdgeKind.Continue : EdgeKind.Goto;
                        graph.AddEdge(current, LabelBlock(branch.Target), null,
                            new EdgeOrigin(kind, TextOf(operation.Syntax), line));
                    }
                    return null;
                }

                case IReturnOperation ret when ret.Kind == OperationKind.YieldReturn:
                    return Simple(operation, current, line);

                case IReturnOperation ret:
                {
                    // "return Compute(x);" is a call and then a return: the call gets its node
                    if (ret.ReturnedValue != null && CallsIn(ret.ReturnedValue).Count(hasSource) == 1)
                        current = Simple(ret.ReturnedValue, current, line);
                    var text = ret.IsImplicit ? "return " + TextOf(ret.ReturnedValue.Syntax) : TextOf(operation.Syntax);
                    return Leave(current, text, EdgeKind.Return, line);
                }

                case IThrowOperation _:
                    return Leave(current, TextOf(operation.Syntax), EdgeKind.Throw, line);

                case IExpressionStatementOperation statement when statement.Operation is IThrowOperation:
                    return Leave(current, TextOf(operation.Syntax), EdgeKind.Throw, line);

                case IEndOperation _:
                    return Leave(current, TextOf(operation.Syntax), EdgeKind.Throw, line);

                case ITryOperation attempt:
                {
                    foreach (var handler in attempt.Catches)
                        Note(DiagnosticCodes.NotRepresented, Severity.Warning,
                            "the catch handler is not drawn: the diagram shows the path on which no exception is caught",
                            handler.Syntax);
                    current = Statement(attempt.Body, current);
                    if (attempt.Finally != null && current != null) current = Statement(attempt.Finally, current);
                    return current;
                }

                case IUsingOperation use:
                {
                    current = Simple(use.Resources, current, line);
                    return Statement(use.Body, current);
                }

                case ILockOperation locked:
                    return Statement(locked.Body, current);

                case IInvalidOperation _:
                    Note(DiagnosticCodes.UnresolvedSymbol, Severity.Error,
                        "this statement could not be bound; a symbol in it is not resolved, so the diagram would be incomplete",
                        operation.Syntax);
                    return Simple(operation, current, line);

                default:
                    return Simple(operation, current, line);
            }
        }

        /// <summary>
        /// A conditional is a statement when nothing consumes its value (if, not ?:).
        /// </summary>
        private static bool IsStatement(IConditionalOperation conditional)
        {
            return conditional.Type == null && !(conditional.Parent is IExpressionStatementOperation);
        }

        private string Simple(IOperation operation, string current, int? line)
        {
            current = Open(current, line);
            var block = graph.Block(current);
            foreach (var invalid in operation.DescendantsAndSelf().OfType<IInvalidOperation>().Take(1))
                if (!(operation is IInvalidOperation))
                    Note(DiagnosticCodes.UnresolvedSymbol, Severity.Error,
                        "part of this statement could not be bound; a symbol in it is not resolved", invalid.Syntax);

            var calls = CallsIn(operation);
            var followed = calls.Where(hasSource).ToList();
            var isCall = followed.Count == 1;
            if ((isCall && block.Statements.Count > 0) || sealedBlocks.Contains(current) || block.Kind != BlockKind.Plain)
            {
                current = Fresh(current, line);
                block = graph.Block(current);
            }
            block.Statements.Add(TextOf(operation.Syntax));
            if (block.Line == null) block.Line = line;
            foreach (var call in followed)
            {
                var id = call.GetDocumentationCommentId();
                if (id != null && !block.Calls.Contains(id)) block.Calls.Add(id);
            }
            if (isCall)
            {
                // a call to a method that can be translated is a node of its own (CA-3.2)
                flow.CallTargets[current] = followed[0];
                block.Name = NodeNamer.ForCall(followed[0]);
                sealedBlocks.Add(current);
            }
            else if (followed.Count > 1)
            {
                Note(DiagnosticCodes.NotRepresented, Severity.Info,
                    "this statement calls " + followed.Count + " methods of the solution; it is drawn as one action "
                    + "and the calls are not followed", operation.Syntax);
                sealedBlocks.Add(current);
            }
            return current;
        }

        private string Leave(string current, string text, EdgeKind kind, int? line)
        {
            current = Open(current, line);
            var block = graph.Block(current);
            if (block.Kind != BlockKind.Plain || sealedBlocks.Contains(current))
            {
                current = Fresh(current, line);
                block = graph.Block(current);
            }
            block.Kind = BlockKind.Return;
            block.ExitName = text;
            if (block.Line == null) block.Line = line;
            graph.AddEdge(current, FlowGraph.Exit, null, new EdgeOrigin(kind, text, line));
            return null;
        }

        private string DecisionBlock(string current, int? line)
        {
            var c = Open(current, line);
            if (graph.Block(c).Kind != BlockKind.Plain) c = Fresh(c, line);
            return c;
        }

        private string If(IConditionalOperation conditional, string current, int? line)
        {
            var condition = TextOf(conditional.Condition.Syntax);
            var c = DecisionBlock(current, line);
            MakeBranch(c, condition, line);
            var then = NewBlock(null);
            graph.AddEdge(c, then, condition, new EdgeOrigin(EdgeKind.Branch, "if (" + condition + ")", line));
            var thenEnd = Statement(conditional.WhenTrue, then);
            string elseEnd = null;
            string join;
            if (conditional.WhenFalse != null)
            {
                var otherwise = NewBlock(null);
                graph.AddEdge(c, otherwise, Negate(condition), new EdgeOrigin(EdgeKind.Branch, "else", line));
                elseEnd = Statement(conditional.WhenFalse, otherwise);
                join = NewBlock(null);
            }
            else
            {
                join = NewBlock(null);
                graph.AddEdge(c, join, Negate(condition), new EdgeOrigin(EdgeKind.Branch, "else", line));
            }
            if (thenEnd != null) graph.AddEdge(thenEnd, join);
            if (elseEnd != null) graph.AddEdge(elseEnd, join);
            return join;
        }

        private void BindLoopLabels(ILoopOperation loop, string exit, string next)
        {
            labels[loop.ExitLabel] = exit;
            labels[loop.ContinueLabel] = next;
        }

        private string While(IWhileLoopOperation loop, string current, int? line)
        {
            var header = Fresh(current, line);
            var exit = NewBlock(null);
            string body;
            if (loop.Condition != null && !(ConstantTrue(loop.Condition) && !loop.ConditionIsUntil))
            {
                var condition = TextOf(loop.Condition.Syntax);
                var stay = loop.ConditionIsUntil ? Negate(condition) : condition;
                var leave = loop.ConditionIsUntil ? condition : Negate(condition);
                MakeBranch(header, condition, line);
                body = NewBlock(null);
                graph.AddEdge(header, body, stay, new EdgeOrigin(EdgeKind.Branch, "while (" + stay + ")", line));
                graph.AddEdge(header, exit, leave, new EdgeOrigin(EdgeKind.Branch, "loop ends", line));
            }
            else
            {
                body = header;
            }
            BindLoopLabels(loop, exit, header);
            var end = Statement(loop.Body, body);
            if (end != null) graph.AddEdge(end, header, null, new EdgeOrigin(EdgeKind.LoopBack, "", line));
            graph.SetFollowHint(header, exit);
            return exit;
        }

        private string DoWhile(IWhileLoopOperation loop, string current, int? line)
        {
            var body = Fresh(current, line);
            var test = NewBlock(line);
            var exit = NewBlock(null);
            BindLoopLabels(loop, exit, test);
            var end = Statement(loop.Body, body);
            if (end != null) graph.AddEdge(end, test);
            if (loop.Condition != null && !(ConstantTrue(loop.Condition) && !loop.ConditionIsUntil))
            {
                var condition = TextOf(loop.Condition.Syntax);
                var stay = loop.ConditionIsUntil ? Negate(condition) : condition;
                var leave = loop.ConditionIsUntil ? condition : Negate(condition);
                MakeBranch(test, condition, line);
                graph.AddEdge(test, body, stay, new EdgeOrigin(EdgeKind.LoopBack, "while (" + stay + ")", line));
                graph.AddEdge(test, exit, leave, new EdgeOrigin(EdgeKind.Branch, "loop ends", line));
            }
            else
            {
                graph.AddEdge(test, body, null, new EdgeOrigin(EdgeKind.LoopBack, "", line));
            }
            graph.SetFollowHint(body, exit);
            return exit;
        }

        private string For(IForLoopOperation loop, string current, int? line)
        {
            foreach (var before in loop.Before) current = Simple(before, current, line);
            var header = Fresh(current, line);
            var exit = NewBlock(null);
            var update = NewBlock(line);
            string body;
            if (loop.Condition != null && !ConstantTrue(loop.Condition))
            {
                var condition = TextOf(loop.Condition.Syntax);
                MakeBranch(header, condition, line);
                body = NewBlock(null);
                graph.AddEdge(header, body, condition, new EdgeOrigin(EdgeKind.Branch, "for (" + condition + ")", line));
                graph.AddEdge(header, exit, Negate(condition), new EdgeOrigin(EdgeKind.Branch, "loop ends", line));
            }
            else
            {
                body = Fresh(header, line);
            }
            foreach (var bottom in loop.AtLoopBottom) graph.Block(update).Statements.Add(TextOf(bottom.Syntax));
            BindLoopLabels(loop, exit, update);
            var end = Statement(loop.Body, body);
            if (end != null) graph.AddEdge(end, update);
            graph.AddEdge(update, header, null, new EdgeOrigin(EdgeKind.LoopBack, "", line));
            graph.SetFollowHint(header, exit);
            return exit;
        }

        private static string ForToDomain(IForToLoopOperation loop)
        {
            var text = TextOf(loop.LoopControlVariable.Syntax) + " = " + TextOf(loop.InitialValue.Syntax)
                + " To " + TextOf(loop.LimitValue.Syntax);
            if (loop.StepValue != null && !loop.StepValue.IsImplicit) text += " Step " + TextOf(loop.StepValue.Syntax);
            return text;
        }

        /// <summary>
        /// For-each and counted loops: one header block that stands for the whole
        /// iteration protocol.
        /// </summary>
        private string Iterate(ILoopOperation loop, string domain, string current, int? line)
        {
            var header = Fresh(current, line);
            var block = graph.Block(header);
            block.Kind = BlockKind.Iterate;
            block.Condition = domain;
            var body = NewBlock(null);
            var exit = NewBlock(null);
            graph.AddEdge(header, body, "next item", new EdgeOrigin(EdgeKind.Branch, "for each " + domain, line));
            graph.AddEdge(header, exit, "no more items", new EdgeOrigin(EdgeKind.Branch, "loop ends", line));
            BindLoopLabels(loop, exit, header);
            var end = Statement(loop.Body, body);
            if (end != null) graph.AddEdge(end, header, null, new EdgeOrigin(EdgeKind.LoopBack, "", line));
            graph.SetFollowHint(header, exit);
            return exit;
        }

        private string Switch(ISwitchOperation choice, string current, int? line)
        {
            var value = TextOf(choice.Value.Syntax);
            var c = DecisionBlock(current, line);
            var exit = NewBlock(null);
            labels[choice.ExitLabel] = exit;

            var sections = new List<KeyValuePair<string, ISwitchCaseOperation>>();
            var hasDefault = false;
            var texts = new List<string>();
            foreach (var section in choice.Cases)
            {
                var entry = NewBlock(null);
                sections.Add(new KeyValuePair<string, ISwitchCaseOperation>(entry, section));
                var named = new List<string>();
                var allValues = true;
                var isDefault = false;
                foreach (var clause in section.Clauses)
                {
                    if (clause.Label != null) labels[clause.Label] = entry;       // target of 'goto case'
                    if (clause.CaseKind == CaseKind.Default) { isDefault = true; continue; }
                    var text = ClauseText(clause);
                    if (clause.CaseKind == CaseKind.Relational)
                    {
                        // Visual Basic "Case Is < 0": the comparison reads better without the "Is"
                        allValues = false;
                        if (text.StartsWith("Is ", StringComparison.OrdinalIgnoreCase)) text = text.Substring(3);
                    }
                    else if (clause.CaseKind == CaseKind.Range)
                    {
                        allValues = false;
                        text = "in " + text;
                    }
                    named.Add(text);
                }
                hasDefault |= isDefault;
                texts.Add(named.Count == 0 ? "otherwise"
                    : (allValues ? value + " is " + string.Join(", ", named)
                                 : value + " " + string.Join(" or ", named.Select((t, i) => i == 0 || !allValues ? t : t)))
                      + (isDefault ? " or otherwise" : ""));
            }

            if (sections.Count + (hasDefault ? 0 : 1) < 2)
            {
                // a switch with a single way through is not a decision
                foreach (var section in sections) graph.AddEdge(c, section.Key);
                if (sections.Count == 0) graph.AddEdge(c, exit);
            }
            else
            {
                MakeBranch(c, value, line);
                for (var i = 0; i < sections.Count; i++)
                    graph.AddEdge(c, sections[i].Key, Unique(c, texts[i]),
                        new EdgeOrigin(EdgeKind.Branch, "case " + texts[i], LineOf(sections[i].Value.Syntax)));
                if (!hasDefault)
                    graph.AddEdge(c, exit, Unique(c, "otherwise"), new EdgeOrigin(EdgeKind.Branch, "no case matches", line));
            }
            foreach (var section in sections)
            {
                var end = Statements(section.Value.Body, section.Key);
                if (end != null) graph.AddEdge(end, exit);      // Visual Basic: a case ends without 'break'
            }
            return exit;
        }

        private string Unique(string block, string label)
        {
            var taken = new HashSet<string>(graph.OutEdges(block).Select(e => e.Label));
            var unique = label;
            for (var n = 2; taken.Contains(unique); n++) unique = label + " (" + n + ")";
            return unique;
        }

        private static string ClauseText(ICaseClauseOperation clause)
        {
            var text = TextOf(clause.Syntax);
            if (text.StartsWith("case ", StringComparison.OrdinalIgnoreCase)) text = text.Substring(5);
            return text.TrimEnd(':').Trim();
        }
    }

    /// <summary>Names for nodes, taken from identifiers in the code (CA-7, V-15).</summary>
    public static class NodeNamer
    {
        /// <summary>A call node is named after the method it calls.</summary>
        public static string ForCall(IMethodSymbol method)
        {
            return ForMethod(method);
        }

        /// <summary>
        /// Type.Method, with the parameter types when the name alone is overloaded.
        /// </summary>
        public static string ForMethod(IMethodSymbol method)
        {
            var type = method.ContainingType != null ? method.ContainingType.Name + "." : "";
            var name = method.MethodKind == MethodKind.Constructor ? "new" : method.Name;
            var overloaded = method.ContainingType != null
                && method.ContainingType.GetMembers(method.Name).OfType<IMethodSymbol>().Count() > 1;
            if (!overloaded) return type + name;
            return type + name + "(" + string.Join(", ", method.Parameters.Select(
                p => p.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat))) + ")";
        }
    }
}
