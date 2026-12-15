using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Pentateuch.Absyn;
using Pentateuch.Absyn.Behaviour;
using Pentateuch.Absyn.Structuring;
using Diagnostic = Pentateuch.Absyn.Diagnostic;

namespace Pentateuch.Translator.Extraction
{
    public sealed class CodeToActivityOptions
    {
        /// <summary>
        /// Where translation starts (CA-3.1): Namespace.Type.Method, or a documentation
        /// comment id (M:Namespace.Type.Method(System.Int32)) to pick an overload.
        /// </summary>
        public string EntryPoint { get; set; }

        /// <summary>
        /// Translate every method in the source instead of starting from one: each
        /// becomes a function of its own, and a call between them is a reference to
        /// that function. EntryPoint is not used.
        /// </summary>
        public bool AllMethods { get; set; }

        /// <summary>
        /// How many calls away from the entry point methods are still decomposed
        /// (CA-3.2). 0 = the entry only.
        /// </summary>
        public int Depth { get; set; } = 1;

        public ExitPolicy ExitPolicy { get; set; } = ExitPolicy.TailOnly;

        /// <summary>
        /// Initial variable conditions (CA-3.1), recorded on the model as given.
        /// </summary>
        public List<KeyValuePair<string, string>> InitialConditions { get; } = new List<KeyValuePair<string, string>>();

        /// <summary>
        /// CA-6: also look for variables, methods and classes nothing refers to.
        /// </summary>
        public bool ReportUnused { get; set; } = true;
    }

    public sealed class CodeToActivityResult
    {
        public CodeToActivityResult(BehaviourModel model, List<Diagnostic> diagnostics)
        {
            Model = model;
            Diagnostics = diagnostics;
        }

        /// <summary>Null when the entry point was not found.</summary>
        public BehaviourModel Model { get; }
        public List<Diagnostic> Diagnostics { get; }
    }

    /// <summary>
    /// Code to activity diagram (CA-*). From an entry point, follows calls to the
    /// chosen depth, each method reached becomes one function, decomposed into
    /// behaviour constructs when its control flow reduces and reported when it does
    /// not (CA-8). A method is translated once however often it is called, so a
    /// recursive call is a reference back to a function that already exists (CA-5).
    /// </summary>
    public sealed class CodeToActivityTranslator
    {
        private readonly LoadedSource source;

        public CodeToActivityTranslator(LoadedSource source)
        {
            this.source = source ?? throw new ArgumentNullException(nameof(source));
        }

        public CodeToActivityResult Translate(CodeToActivityOptions options)
        {
            var diagnostics = new List<Diagnostic>(source.Diagnostics);
            var seeds = options.AllMethods ? AllSourceMethods(diagnostics) : new List<IMethodSymbol>();
            var entry = options.AllMethods ? null : FindEntry(options.EntryPoint, diagnostics);
            if (entry != null) seeds.Add(entry);
            if (seeds.Count == 0) return new CodeToActivityResult(null, NamedFromTheProjectFolder(null, diagnostics));

            // with every method there is no one function the others hang from
            var model = new BehaviourModel { RootId = entry != null ? IdOf(entry) : null };
            model.InitialConditions.AddRange(options.InitialConditions.Select(c => new InitialCondition(c.Key, c.Value)));

            // breadth first, so a method's depth is its shortest call distance from the
            // entry point and the result does not depend on the order of calls
            var depth = new Dictionary<string, int>(StringComparer.Ordinal);
            var symbols = new Dictionary<string, IMethodSymbol>(StringComparer.Ordinal);
            var queue = new Queue<IMethodSymbol>();
            foreach (var seed in seeds)
            {
                if (depth.ContainsKey(IdOf(seed))) continue;
                depth[IdOf(seed)] = 0;
                symbols[IdOf(seed)] = seed;
                queue.Enqueue(seed);
            }
            var calls = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var pending = new List<KeyValuePair<FunctionDefinition, StructureResult>>();
            var flows = new Dictionary<string, MethodFlow>(StringComparer.Ordinal);

            while (queue.Count > 0)
            {
                var method = queue.Dequeue();
                var id = IdOf(method);
                var definition = model.Add(Describe(method));
                calls[id] = new List<string>();
                if (depth[id] > options.Depth)
                {
                    definition.Status = DecompositionStatus.BeyondDepth;
                    continue;
                }
                var body = BodyOf(method);
                if (body == null)
                {
                    definition.Status = DecompositionStatus.External;
                    definition.Origin = FunctionOrigin.External;
                    continue;
                }

                var flow = OperationFlowGraphBuilder.Build(NodeNamer.ForMethod(method), body, HasSource);
                flows[id] = flow;
                diagnostics.AddRange(flow.Diagnostics);
                foreach (var target in flow.CallTargets.Values)
                {
                    var targetId = IdOf(target);
                    if (!calls[id].Contains(targetId)) calls[id].Add(targetId);
                    if (depth.ContainsKey(targetId)) continue;
                    depth[targetId] = depth[id] + 1;
                    symbols[targetId] = target;
                    queue.Enqueue(target);
                }

                var result = Structurer.Structure(flow.Graph, options.ExitPolicy);
                foreach (var d in result.Diagnostics)
                {
                    if (d.Source == null) d.Source = new SourceRef();
                    d.Source.File = definition.Source != null ? definition.Source.File : null;
                    d.Source.Symbol = id;
                    diagnostics.Add(d);
                }
                if (!result.Ok)
                {
                    // kept as a function with no decomposition; the report says why (CA-8)
                    definition.Status = DecompositionStatus.NotReducible;
                    continue;
                }
                definition.Status = DecompositionStatus.Decomposed;
                pending.Add(new KeyValuePair<FunctionDefinition, StructureResult>(definition, result));
            }

            foreach (var pair in pending)
            {
                var definition = pair.Key;
                var flow = flows[definition.Id];
                var lowered = Lowering.Lower(pair.Value, definition.Id,
                    definition.Source != null ? definition.Source.File : null,
                    block =>
                    {
                        IMethodSymbol target;
                        return flow.CallTargets.TryGetValue(block.Id, out target) ? IdOf(target) : null;
                    });
                definition.Decomposition = lowered.Root;
                definition.Exits.AddRange(lowered.Exits);
                foreach (var action in lowered.Actions) model.Add(action);
            }

            MarkRecursion(model, calls);
            // every method is translated anyway, so none is reported as unused
            if (options.ReportUnused && entry != null) diagnostics.AddRange(new UnusedSymbolFinder(source.Compilations).Find(entry));
            return new CodeToActivityResult(model, NamedFromTheProjectFolder(model, diagnostics));
        }

        /// <summary>
        /// Every place in the result that says which file something came from, renamed
        /// from the path on this machine to the path from the project's folder
        /// (DisplayPath). Done here, once, over the finished result, so that no place
        /// that records a file can be missed or added later without it.
        /// </summary>
        private List<Diagnostic> NamedFromTheProjectFolder(BehaviourModel model, List<Diagnostic> diagnostics)
        {
            foreach (var d in diagnostics)
                if (d.Source != null) d.Source.File = source.DisplayPath(d.Source.File);
            if (model == null) return diagnostics;
            var items = new SourceFiles(source);
            foreach (var f in model.Functions)
            {
                if (f.Source != null) f.Source.File = source.DisplayPath(f.Source.File);
                if (f.Decomposition != null) items.Walk(f.Decomposition);
            }
            return diagnostics;
        }

        private sealed class SourceFiles : StructureWalker
        {
            private readonly LoadedSource source;

            public SourceFiles(LoadedSource source) { this.source = source; }

            private void Rename(StructureItem item)
            {
                if (item.Source != null) item.Source.File = source.DisplayPath(item.Source.File);
            }

            protected override void OnFunction(FunctionItem item) { Rename(item); }
            protected override void OnSelect(SelectItem item) { Rename(item); }
            protected override void OnParallel(ParallelItem item) { Rename(item); }
            protected override void OnLoop(LoopItem item) { Rename(item); }
            protected override void OnLoopExit(LoopExitItem item) { Rename(item); }
            protected override void OnIterate(IterateItem item) { Rename(item); }
            protected override void OnReplicate(ReplicateItem item) { Rename(item); }
            protected override void OnExit(ExitItem item) { Rename(item); }
        }

        // -- symbols ----------------------------------------------------------------

        private static string IdOf(IMethodSymbol method)
        {
            return method.OriginalDefinition.GetDocumentationCommentId() ?? method.ToDisplayString();
        }

        private static bool HasSource(IMethodSymbol method)
        {
            return method.DeclaringSyntaxReferences.Length > 0
                && (method.MethodKind == MethodKind.Ordinary || method.MethodKind == MethodKind.Constructor
                    || method.MethodKind == MethodKind.LocalFunction || method.MethodKind == MethodKind.ExplicitInterfaceImplementation
                    || method.MethodKind == MethodKind.ReducedExtension)
                && !method.IsAbstract;
        }

        private IEnumerable<IMethodSymbol> SourceMethods()
        {
            foreach (var compilation in source.Compilations)
                foreach (var type in AllTypes(compilation.Assembly.GlobalNamespace))
                    foreach (var method in type.GetMembers().OfType<IMethodSymbol>())
                        if (!method.IsImplicitlyDeclared) yield return method;
        }

        internal static IEnumerable<INamedTypeSymbol> AllTypes(INamespaceSymbol space)
        {
            foreach (var type in space.GetTypeMembers())
            {
                yield return type;
                foreach (var nested in Nested(type)) yield return nested;
            }
            foreach (var child in space.GetNamespaceMembers())
                foreach (var type in AllTypes(child)) yield return type;
        }

        private static IEnumerable<INamedTypeSymbol> Nested(INamedTypeSymbol type)
        {
            foreach (var nested in type.GetTypeMembers())
            {
                yield return nested;
                foreach (var deeper in Nested(nested)) yield return deeper;
            }
        }

        /// <summary>Every ordinary method written in the source, in a fixed order.</summary>
        private List<IMethodSymbol> AllSourceMethods(List<Diagnostic> diagnostics)
        {
            var methods = SourceMethods().Where(m => m.MethodKind == MethodKind.Ordinary && !m.IsAbstract && !m.IsExtern)
                .GroupBy(IdOf, StringComparer.Ordinal).Select(g => g.First())
                .OrderBy(IdOf, StringComparer.Ordinal).ToList();
            if (methods.Count == 0)
                diagnostics.Add(new Diagnostic(DiagnosticCodes.EntryPointNotFound, Severity.Error, "(all methods)",
                    "the source has no methods to translate"));
            return methods;
        }

        private IMethodSymbol FindEntry(string entryPoint, List<Diagnostic> diagnostics)
        {
            if (string.IsNullOrWhiteSpace(entryPoint))
            {
                diagnostics.Add(new Diagnostic(DiagnosticCodes.EntryPointNotFound, Severity.Error, "(none)",
                    "no entry point was given; name the method translation should start from"));
                return null;
            }
            var wanted = entryPoint.Trim();
            var candidates = SourceMethods().Where(m => m.MethodKind == MethodKind.Ordinary || m.MethodKind == MethodKind.Constructor)
                .Where(m => IdOf(m) == wanted
                    || m.ContainingType.ToDisplayString() + "." + m.Name == wanted
                    || m.ContainingType.Name + "." + m.Name == wanted)
                .OrderBy(IdOf, StringComparer.Ordinal).ToList();
            if (candidates.Count == 1) return candidates[0];
            diagnostics.Add(new Diagnostic(DiagnosticCodes.EntryPointNotFound, Severity.Error, wanted,
                candidates.Count == 0
                    ? "no method named '" + wanted + "' was found in the solution"
                    : "'" + wanted + "' names " + candidates.Count + " methods; give one of: "
                      + string.Join("  ", candidates.Select(IdOf))));
            return null;
        }

        /// <summary>The bound body of a method, or null when it has none in source.</summary>
        private IOperation BodyOf(IMethodSymbol method)
        {
            foreach (var reference in method.DeclaringSyntaxReferences)
            {
                var node = reference.GetSyntax();
                var compilation = source.Compilations.FirstOrDefault(c => c.ContainsSyntaxTree(node.SyntaxTree));
                if (compilation == null) continue;
                var semantic = compilation.GetSemanticModel(node.SyntaxTree);
                // C#: the declaration itself. Visual Basic: the declaration is the header line of a block.
                foreach (var candidate in new[] { node, node.Parent })
                {
                    if (candidate == null) continue;
                    var operation = semantic.GetOperation(candidate);
                    var body = operation as IMethodBodyBaseOperation;
                    if (body != null && (body.BlockBody != null || body.ExpressionBody != null)) return body;
                    if (operation is IBlockOperation) return operation;
                }
            }
            return null;
        }

        private static FunctionDefinition Describe(IMethodSymbol method)
        {
            var definition = new FunctionDefinition(IdOf(method), NodeNamer.ForMethod(method))
            {
                Origin = FunctionOrigin.Method,
                Status = DecompositionStatus.Leaf,
                Description = method.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)
            };
            var location = method.Locations.FirstOrDefault(l => l.IsInSource);
            definition.Source = new SourceRef
            {
                File = location != null ? location.SourceTree.FilePath : null,
                Line = location != null ? (int?)(location.GetLineSpan().StartLinePosition.Line + 1) : null,
                Symbol = definition.Id
            };
            var format = SymbolDisplayFormat.MinimallyQualifiedFormat;
            foreach (var p in method.Parameters)
            {
                var parameter = new Parameter(p.Name, p.Type.ToDisplayString(format));
                if (p.RefKind == RefKind.Out) definition.Outputs.Add(parameter);
                else definition.Inputs.Add(parameter);
                if (p.RefKind == RefKind.Ref) definition.Outputs.Add(parameter);
            }
            if (!method.ReturnsVoid && method.MethodKind != MethodKind.Constructor)
                definition.Outputs.Insert(0, new Parameter("result", method.ReturnType.ToDisplayString(format)));
            return definition;
        }

        /// <summary>
        /// A call that closes a cycle among the decomposed methods is a recursive
        /// reference (CA-5).
        /// </summary>
        private static void MarkRecursion(BehaviourModel model, Dictionary<string, List<string>> calls)
        {
            var decomposed = model.Functions.Where(f => f.Decomposition != null).Select(f => f.Id).ToList();
            var inScope = new HashSet<string>(decomposed);
            Func<string, List<string>> successors = id => calls.ContainsKey(id)
                ? calls[id].Where(inScope.Contains).ToList() : new List<string>();
            var component = new Dictionary<string, int>(StringComparer.Ordinal);
            var size = new Dictionary<int, int>();
            var index = 0;
            foreach (var group in GraphAlgorithms.StronglyConnected(decomposed, successors))
            {
                foreach (var id in group) component[id] = index;
                size[index++] = group.Count;
            }
            foreach (var id in decomposed)
            {
                var caller = id;
                new RecursionMarker(target => component.ContainsKey(target) && component[target] == component[caller]
                    && (size[component[caller]] > 1 || target == caller)).Walk(model.Find(id).Decomposition);
            }
        }

        private sealed class RecursionMarker : StructureWalker
        {
            private readonly Func<string, bool> isRecursive;

            public RecursionMarker(Func<string, bool> isRecursive) { this.isRecursive = isRecursive; }

            protected override void OnFunction(FunctionItem item)
            {
                item.IsRecursiveReference = isRecursive(item.FunctionId);
            }
        }
    }

    /// <summary>
    /// CA-6: variables, methods and classes of the solution that nothing in the
    /// solution refers to. "Nothing" means no reference anywhere in the loaded
    /// projects, not merely none on the paths from the entry point.
    /// </summary>
    public sealed class UnusedSymbolFinder
    {
        private readonly IReadOnlyList<Compilation> compilations;

        public UnusedSymbolFinder(IReadOnlyList<Compilation> compilations)
        {
            this.compilations = compilations;
        }

        public List<Diagnostic> Find(IMethodSymbol entry)
        {
            var used = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            var declaredLocals = new List<ILocalSymbol>();
            var methods = new List<IMethodSymbol>();
            var types = new List<INamedTypeSymbol>();

            foreach (var compilation in compilations)
            {
                foreach (var type in CodeToActivityTranslator.AllTypes(compilation.Assembly.GlobalNamespace))
                {
                    if (type.IsImplicitlyDeclared) continue;
                    types.Add(type);
                    UseType(type.BaseType, used);
                    foreach (var i in type.Interfaces) UseType(i, used);
                    foreach (var member in type.GetMembers())
                    {
                        var field = member as IFieldSymbol;
                        var property = member as IPropertySymbol;
                        var method = member as IMethodSymbol;
                        if (field != null) UseType(field.Type, used);
                        if (property != null) UseType(property.Type, used);
                        if (method == null || method.IsImplicitlyDeclared) continue;
                        UseType(method.ReturnType, used);
                        foreach (var p in method.Parameters) UseType(p.Type, used);
                        if (method.MethodKind == MethodKind.Ordinary) methods.Add(method);
                    }
                }
                foreach (var tree in compilation.SyntaxTrees)
                {
                    var semantic = compilation.GetSemanticModel(tree);
                    foreach (var node in tree.GetRoot().DescendantNodes())
                    {
                        var operation = semantic.GetOperation(node);
                        if (operation == null) continue;
                        switch (operation)
                        {
                            case IVariableDeclaratorOperation declarator:
                                declaredLocals.Add(declarator.Symbol);
                                UseType(declarator.Symbol.Type, used);
                                break;
                            case ILocalReferenceOperation local when !local.IsDeclaration:
                                used.Add(local.Local);
                                break;
                            case IInvocationOperation invocation:
                                used.Add(invocation.TargetMethod.OriginalDefinition);
                                UseType(invocation.TargetMethod.ContainingType, used);
                                break;
                            case IMethodReferenceOperation reference:
                                used.Add(reference.Method.OriginalDefinition);
                                break;
                            case IObjectCreationOperation creation:
                                UseType(creation.Type, used);
                                break;
                            case IMemberReferenceOperation member:
                                UseType(member.Member.ContainingType, used);
                                break;
                            case ITypeOfOperation typeOf:
                                UseType(typeOf.TypeOperand, used);
                                break;
                            case IConversionOperation conversion:
                                UseType(conversion.Type, used);
                                break;
                        }
                    }
                }
            }

            var report = new List<Diagnostic>();
            foreach (var local in declaredLocals.Where(l => !used.Contains(l))
                .OrderBy(l => Where(l).ToString(), StringComparer.Ordinal).ThenBy(l => l.Name, StringComparer.Ordinal))
                report.Add(Unused("variable", local.Name, local.ContainingSymbol.ToDisplayString(), Where(local)));
            foreach (var method in methods.Where(m => !used.Contains(m) && !IsEntryLike(m, entry))
                .OrderBy(m => m.ToDisplayString(), StringComparer.Ordinal))
                report.Add(Unused("method", method.ToDisplayString(), method.ContainingType.ToDisplayString(), Where(method)));
            foreach (var type in types.Where(t => !used.Contains(t) && !SymbolEqualityComparer.Default.Equals(t, entry.ContainingType)
                    && t.TypeKind == TypeKind.Class && !t.IsStatic)
                .OrderBy(t => t.ToDisplayString(), StringComparer.Ordinal))
                report.Add(Unused("class", type.ToDisplayString(), type.ContainingNamespace.ToDisplayString(), Where(type)));
            return report;
        }

        private static void UseType(ITypeSymbol type, HashSet<ISymbol> used)
        {
            if (type == null) return;
            var array = type as IArrayTypeSymbol;
            if (array != null) { UseType(array.ElementType, used); return; }
            var named = type as INamedTypeSymbol;
            if (named == null) return;
            if (!used.Add(named.OriginalDefinition)) return;
            foreach (var argument in named.TypeArguments) UseType(argument, used);
            UseType(named.ContainingType, used);
        }

        private static bool IsEntryLike(IMethodSymbol method, IMethodSymbol entry)
        {
            return SymbolEqualityComparer.Default.Equals(method, entry) || method.IsOverride || method.IsAbstract
                || method.IsVirtual || method.Name == "Main" || method.ExplicitInterfaceImplementations.Length > 0
                || ImplementsInterface(method);
        }

        private static bool ImplementsInterface(IMethodSymbol method)
        {
            var type = method.ContainingType;
            if (type == null) return false;
            foreach (var i in type.AllInterfaces)
                foreach (var member in i.GetMembers().OfType<IMethodSymbol>())
                    if (SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(member), method))
                        return true;
            return false;
        }

        private static SourceRef Where(ISymbol symbol)
        {
            var location = symbol.Locations.FirstOrDefault(l => l.IsInSource);
            return new SourceRef
            {
                File = location != null ? location.SourceTree.FilePath : null,
                Line = location != null ? (int?)(location.GetLineSpan().StartLinePosition.Line + 1) : null
            };
        }

        private static Diagnostic Unused(string kind, string name, string container, SourceRef where)
        {
            return new Diagnostic(DiagnosticCodes.UnusedSymbol, Severity.Warning, container,
                kind + " '" + name + "' is not used anywhere in the solution")
            {
                Construct = kind + " " + name,
                Source = where
            };
        }
    }
}
