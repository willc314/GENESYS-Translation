using System;
using System.Collections.Generic;
using System.Linq;
using Pentateuch.Absyn;
using Pentateuch.Absyn.Behaviour;
using Pentateuch.Absyn.Changes;

namespace Pentateuch.Translator.Generation
{
    public enum TargetLanguage
    {
        CSharp,
        VisualBasic
    }

    public sealed class GenerationResult
    {
        public GenerationResult(ChangeSet changes, List<Diagnostic> diagnostics)
        {
            Changes = changes;
            Diagnostics = diagnostics;
        }

        /// <summary>The files to write, as a change set to be reviewed (CM-3).</summary>
        public ChangeSet Changes { get; }
        public List<Diagnostic> Diagnostics { get; }
    }

    /// <summary>
    /// Activity diagram to code (AC-*).
    ///
    /// AC-2.1  every activity node becomes a class
    /// AC-2.2  each class carries a prototype, Execute, whose signature comes
    ///         from the function's inputs and outputs
    /// AC-3    Select, Loop, Iterate, Parallel and Replicate become the matching
    ///         constructs of the target language
    /// AC-4    the output compiles with the prototype bodies empty
    ///
    /// A visitor over the construct set walks each decomposition, the emitter
    /// (Strategy) writes it in C# or Visual Basic.
    /// </summary>
    public sealed class ActivityCodeGenerator
    {
        private readonly BehaviourModel model;
        private readonly TargetLanguage language;
        private readonly string namespaceName;
        private readonly string outputFolder;
        private readonly Dictionary<string, string> classNames = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<Diagnostic> diagnostics = new List<Diagnostic>();

        public ActivityCodeGenerator(BehaviourModel model, TargetLanguage language, string namespaceName = null,
            string outputFolder = "Generated")
        {
            this.model = model ?? throw new ArgumentNullException(nameof(model));
            this.language = language;
            this.outputFolder = outputFolder ?? "";
            var probe = NewEmitter();
            this.namespaceName = namespaceName
                ?? "Generated." + probe.Identifier(model.Root != null ? model.Root.Name : "Model").Trim('@', '[', ']');
        }

        public ICodeEmitter NewEmitter()
        {
            return language == TargetLanguage.CSharp ? (ICodeEmitter)new CSharpEmitter() : new VisualBasicEmitter();
        }

        public GenerationResult Generate()
        {
            var probe = NewEmitter();
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in model.Functions)
            {
                var wanted = probe.Identifier(f.Name);
                var unique = wanted;
                for (var n = 2; !taken.Add(unique); n++) unique = wanted + n;
                classNames[f.Id] = unique;
            }

            var set = new ChangeSet("Generate " + probe.LanguageName + " for "
                + (model.Root != null ? model.Root.Name : "the model"));
            foreach (var f in model.Functions)
            {
                var emitter = NewEmitter();
                emitter.BeginFile(namespaceName);
                WriteClass(f, emitter);
                emitter.EndFile();
                var path = (outputFolder.Length > 0 ? outputFolder.TrimEnd('/', '\\') + "/" : "")
                    + classNames[f.Id].Trim('@', '[', ']') + emitter.FileExtension;
                set.Changes.Add(new WriteFile(path, emitter.Text, false));
            }
            return new GenerationResult(set, diagnostics);
        }

        private void WriteClass(FunctionDefinition f, ICodeEmitter emitter)
        {
            var summary = new List<string> { f.Name };
            if (f.Statements.Count > 0) summary.AddRange(f.Statements);
            else if (!string.IsNullOrEmpty(f.Description) && f.Description != f.Name) summary.Add(f.Description);
            if (f.Status == DecompositionStatus.BeyondDepth) summary.Add("Not decomposed: beyond the chosen call depth.");
            if (f.Status == DecompositionStatus.NotReducible) summary.Add("Not decomposed: see the translation report.");
            emitter.BeginClass(classNames[f.Id], summary);
            emitter.BeginExecute(f.Inputs, f.Outputs, true);
            var writer = new BodyWriter(this, f, emitter);
            if (f.Decomposition != null) writer.Write(f.Decomposition);
            emitter.EndExecute(f.Outputs, f.Decomposition == null || !EndsInExit(f.Decomposition));
            writer.WritePrototypes();
            emitter.EndClass();
        }

        /// <summary>True when the last construct of a sequence leaves the function, so nothing may follow it.</summary>
        private static bool EndsInExit(Branch branch)
        {
            return branch.Items.Count > 0 && branch.Items[branch.Items.Count - 1] is ExitItem;
        }

        /// <summary>Writes the body of one Execute method. One visit method per construct of C-11.</summary>
        private sealed class BodyWriter : IStructureItemVisitor<bool>
        {
            private readonly ActivityCodeGenerator owner;
            private readonly FunctionDefinition function;
            private readonly ICodeEmitter emitter;
            private readonly Stack<LoopKind> loops = new Stack<LoopKind>();
            private readonly List<Action> prototypes = new List<Action>();
            private int selects;
            private int domains;

            public BodyWriter(ActivityCodeGenerator owner, FunctionDefinition function, ICodeEmitter emitter)
            {
                this.owner = owner;
                this.function = function;
                this.emitter = emitter;
            }

            public void Write(Branch branch)
            {
                foreach (var item in branch.Items) item.Accept(this);
            }

            // The constructs write their own branches. A branch reached through the
            // visitor is written as the sequence it holds.
            public bool VisitStructureBranch(StructureBranch branch) { Write(branch); return true; }
            public bool VisitSelectionBranch(SelectionBranch branch) { Write(branch); return true; }
            public bool VisitKillStatusBranch(KillStatusBranch branch) { Write(branch); return true; }
            public bool VisitExitBranch(ExitBranch branch) { Write(branch); return true; }

            public void WritePrototypes()
            {
                foreach (var write in prototypes) write();
            }

            public bool VisitFunction(FunctionItem item)
            {
                var target = owner.model.Find(item.FunctionId);
                if (target == null)
                {
                    owner.diagnostics.Add(new Diagnostic(DiagnosticCodes.GenerationGap, Severity.Error, function.Name,
                        "node '" + item.FunctionId + "' refers to a function that is not in the model; no call was generated"));
                    emitter.Comment("missing function: " + item.FunctionId);
                    return true;
                }
                if (item.IsRecursiveReference) emitter.Comment("recursive call");
                emitter.Call(owner.classNames[target.Id], target.Inputs, target.Outputs);
                return true;
            }

            public bool VisitSelect(SelectItem item)
            {
                selects++;
                var method = "Select" + selects;
                var variable = "choice" + selects;
                var guards = item.Alternatives.Select(b => b.Annotation ?? "").ToList();
                // GENESYS keeps what each alternative is taken on but has no place for what the Select
                // as a whole decides, so a diagram read out of a real project comes without it. The
                // decision is then described by its alternatives rather than left blank.
                var condition = item.Condition;
                if (string.IsNullOrWhiteSpace(condition))
                {
                    var named = guards.Where(g => !string.IsNullOrWhiteSpace(g)).ToList();
                    condition = named.Count > 0 ? string.Join(", or ", named) : "not named in the model";
                }
                prototypes.Add(() => emitter.SelectPrototype(method, condition, guards));
                emitter.DeclareChoice(variable, method);
                for (var i = 0; i < item.Alternatives.Count; i++)
                {
                    emitter.BeginBranch(variable, i, i == 0, i == item.Alternatives.Count - 1, guards[i]);
                    Write(item.Alternatives[i]);
                }
                if (item.Alternatives.Count > 0) emitter.EndBranches();
                return true;
            }

            public bool VisitLoop(LoopItem item)
            {
                emitter.BeginLoop(item.Annotation ?? "repeat");
                loops.Push(LoopKind.Loop);
                Write(item.Body);
                loops.Pop();
                emitter.EndLoop();
                return true;
            }

            public bool VisitLoopExit(LoopExitItem item)
            {
                if (loops.Count == 0)
                {
                    owner.diagnostics.Add(new Diagnostic(DiagnosticCodes.GenerationGap, Severity.Error, function.Name,
                        "a Loop Exit stands outside any Loop; nothing was generated for it"));
                    emitter.Comment("Loop Exit outside a loop");
                    return true;
                }
                emitter.LoopExit(loops.Peek());
                return true;
            }

            public bool VisitIterate(IterateItem item)
            {
                domains++;
                var method = "Domain" + domains;
                var domain = item.Domain;
                prototypes.Add(() => emitter.DomainPrototype(method, domain));
                emitter.BeginIterate("member" + domains, method, domain);
                loops.Push(LoopKind.Iterate);
                Write(item.Body);
                loops.Pop();
                emitter.EndIterate();
                return true;
            }

            public bool VisitParallel(ParallelItem item)
            {
                emitter.BeginParallel();
                var outer = loops.ToArray();
                loops.Clear();                 // a lane is its own method body: it cannot leave an enclosing loop
                for (var i = 0; i < item.Lanes.Count; i++)
                {
                    emitter.BeginLane();
                    Write(item.Lanes[i]);
                    emitter.EndLane(i == item.Lanes.Count - 1);
                }
                foreach (var kind in outer.Reverse()) loops.Push(kind);
                emitter.EndParallel();
                return true;
            }

            public bool VisitReplicate(ReplicateItem item)
            {
                domains++;
                var method = "Domain" + domains;
                var domain = item.Domain;
                prototypes.Add(() => emitter.DomainPrototype(method, domain));
                emitter.BeginReplicate("member" + domains, method, domain);
                var outer = loops.ToArray();
                loops.Clear();
                Write(item.Body);
                foreach (var kind in outer.Reverse()) loops.Push(kind);
                emitter.EndReplicate();
                if (item.Coordination != null)
                {
                    emitter.Comment("coordination");
                    Write(item.Coordination);
                }
                return true;
            }

            public bool VisitExit(ExitItem item)
            {
                emitter.Exit(item.Name, function.Outputs);
                return true;
            }
        }
    }
}
