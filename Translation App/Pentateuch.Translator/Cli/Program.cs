using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Pentateuch.Absyn;
using Pentateuch.Absyn.Behaviour;
using Pentateuch.Absyn.Changes;
using Pentateuch.Absyn.State;
using Pentateuch.Absyn.Structuring;
using Pentateuch.Absyn.Transforms;
using Pentateuch.Translator.Changes;
using Pentateuch.Translator.Extraction;
using Pentateuch.Translator.Generation;
using Pentateuch.Translator.Hosting;
using Pentateuch.Translator.Logging;

namespace Pentateuch.Translator.Cli
{
    /// <summary>
    /// The terminal application. One translation per invocation, each shows what it
    /// proposes and writes nothing until the user accepts (CM-3).
    /// </summary>
    public static class Program
    {
        public const int Ok = 0;
        public const int ReportedErrors = 1;
        public const int UsageError = 2;
        public const int Declined = 3;
        public const int Failed = 4;

        private const string Usage = @"GENESYS Translation Tool

  pentateuch code-to-activity   --solution <.sln|.csproj|.vbproj> --entry <Type.Method>
                                (or --all-methods in place of --entry: every method, each its own function)
                                [--state-diagram]  also a state diagram of the entry method
                                [--depth <n>] [--exit-policy tail-only|anywhere]
                                or, for code with no project around it, in place of --solution:
                                --source <file.cs|file.vb> [--source <another file>]...
                                [--condition <name>=<value>]...
  pentateuch activity-to-code   --function <name> --language cs|vb --repository <folder>
                                [--folder <subfolder>] [--namespace <name>]
  pentateuch state-to-activity  --machine <name> [--show-unreached]
  pentateuch activity-to-state  --function <name>

 GENESYS connection (all translations that read or write the model):
  --host <path to Pentateuch.Genesys.exe>   --project <GENESYS project>
  --host-pipe <name>                        in place of --host: a host already listening on a named
                                            pipe, as the Pentateuch panel inside GENESYS does
  --user <name> --password <password>       --fake   use the in-memory repository, no licence needed
                                            (with --fake, --project is not needed)
  --fake-store <file>                       as --fake, with the project kept in <file> between
                                            runs, so that one translation can read what another wrote
  --create-project                          make the project if the repository has none of that name
                                            (asks first, unless --yes is given)

 Common:
  --yes        accept the proposed changes without asking
  --log <dir>  where the translation log is written (default: ./logs)

 Without --host, code-to-activity prints what it would create and writes nothing.
 Exit codes: 0 done, 1 something could not be translated (see the report),
             2 bad arguments, 3 changes declined, 4 failed.";

        public static int Main(string[] args)
        {
            // Started by the panel inside GENESYS, which reads this output as UTF-8
            // whatever the console's code page.
            if (args.Length > 0 && args[0] == "--roslyn-demo") return RoslynSchemaDemo.Run();
            if (args.Contains("--host-pipe")) Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            return Run(args, Console.In, Console.Out);
        }

        /// <summary>
        /// The whole program, with its console passed in so that it can be driven by
        /// tests.
        /// </summary>
        public static int Run(string[] args, TextReader input, TextWriter output)
        {
            if (args.Length == 0 || args[0] == "--help" || args[0] == "-h")
            {
                output.WriteLine(Usage);
                return args.Length == 0 ? UsageError : Ok;
            }
            Arguments a;
            try
            {
                a = new Arguments(args.Skip(1));
            }
            catch (ArgumentException ex)
            {
                output.WriteLine(ex.Message);
                return UsageError;
            }
            var log = new TranslationLog(args[0]);
            foreach (var pair in a.All) log.Input(pair.Key, pair.Key == "password" ? "(given)" : pair.Value);
            try
            {
                switch (args[0])
                {
                    case "code-to-activity": return CodeToActivity(a, input, output, log);
                    case "activity-to-code": return ActivityToCode(a, input, output, log);
                    case "state-to-activity": return StateToActivityCommand(a, input, output, log);
                    case "activity-to-state": return ActivityToStateCommand(a, input, output, log);
                    default:
                        output.WriteLine("Unknown translation '" + args[0] + "'.");
                        output.WriteLine(Usage);
                        return UsageError;
                }
            }
            catch (ArgumentException ex)
            {
                output.WriteLine(ex.Message);
                return UsageError;
            }
            catch (DeclinedException)
            {
                log.Note("the project was not created: declined");
                return Declined;
            }
            catch (GenesysHostException ex)
            {
                // the GENESYS side failed or went away; GENESYS itself is a separate process (NFR-2)
                output.WriteLine("GENESYS side: " + ex.Message);
                if (ex.Message.Contains("has no project named") && !a.Has("create-project"))
                    output.WriteLine("Make the project in GENESYS first, or add --create-project to have it made.");
                log.Note("failed: " + ex.Message);
                return Failed;
            }
            catch (Exception ex)
            {
                output.WriteLine("The translation failed and nothing was written: " + ex.Message);
                log.Note("failed: " + ex);
                return Failed;
            }
            finally
            {
                try
                {
                    var path = log.Save(a.Get("log") ?? "logs", DateTime.Now);
                    output.WriteLine("Log: " + path);
                }
                catch (IOException ex)
                {
                    output.WriteLine("The log could not be written: " + ex.Message);
                }
            }
        }

        // -- the four translations ---------------------------------------------------

        private static int CodeToActivity(Arguments a, TextReader input, TextWriter output, TranslationLog log)
        {
            var all = a.Has("all-methods");
            if (all && a.Get("entry") != null) throw new ArgumentException("Give --entry or --all-methods, not both.");
            var options = new CodeToActivityOptions
            {
                AllMethods = all,
                EntryPoint = all ? null : a.Require("entry"),
                Depth = a.Number("depth", 1),
                ExitPolicy = a.Get("exit-policy") == "anywhere" ? ExitPolicy.Anywhere : ExitPolicy.TailOnly
            };
            foreach (var condition in a.Many("condition"))
            {
                var at = condition.IndexOf('=');
                if (at <= 0) throw new ArgumentException("--condition expects name=value, got '" + condition + "'");
                options.InitialConditions.Add(new KeyValuePair<string, string>(condition.Substring(0, at), condition.Substring(at + 1)));
            }
            log.Setting("depth", options.Depth.ToString());
            log.Setting("exit policy", options.ExitPolicy.ToString());

            // a solution or project, or source files that have none around them
            var files = a.Many("source").ToList();
            if (files.Count > 0 && a.Get("solution") != null)
                throw new ArgumentException("Give --solution or --source, not both.");
            if (files.Count == 0 && a.Get("solution") == null)
                throw new ArgumentException("--solution is required, or --source for a .cs or .vb file on its own.");
            ISourceLoader loader = files.Count > 0 ? new SourceFileLoader(files) : new MsBuildSolutionLoader(a.Require("solution"));
            var source = loader.Load();
            var result = new CodeToActivityTranslator(source).Translate(options);
            ShowReport(result.Diagnostics, output, log);
            if (result.Model == null) return ReportedErrors;
            output.WriteLine();
            output.WriteLine(BehaviourPrinter.Print(result.Model));
            output.WriteLine();

            // --state-diagram: the entry method's activity as a state diagram too, proposed and
            // written with the activity in one review. GENESYS keeps States and Transitions apart
            // from a function's structure, so this is data of its own, not another view.
            StateMachineModel machine = null;
            var stateErrors = false;
            if (a.Has("state-diagram"))
            {
                var root = result.Model.Root;
                if (root == null)
                    output.WriteLine("No state diagram: with --all-methods there is no one method to draw it for.");
                else if (root.Decomposition == null)
                    output.WriteLine("No state diagram: '" + root.Name + "' could not be translated (see the report).");
                else
                {
                    var states = ActivityToState.Translate(result.Model, result.Model.RootId);
                    if (states.Diagnostics.Count > 0) ShowReport(states.Diagnostics, output, log);
                    stateErrors = states.Diagnostics.HasErrors();
                    machine = states.Machine;
                    if (machine == null) output.WriteLine("No state diagram was made for '" + root.Name + "' (see the report).");
                }
                output.WriteLine();
            }

            using (var host = Connect(a, input, output))
            {
                var title = machine != null ? "Create activity and state diagrams for " + result.Model.Root.Name
                    : all ? "Create activity diagrams for every method" : null;
                var changes = ModelPlanner.Plan(result.Model, host, title);
                if (machine != null) changes.Changes.AddRange(ModelPlanner.Plan(machine, host).Changes);
                var written = ReviewAndWrite(changes, host, null, a, input, output, log);
                return written != Ok ? written : result.Diagnostics.HasErrors() || stateErrors ? ReportedErrors : Ok;
            }
        }

        private static int ActivityToCode(Arguments a, TextReader input, TextWriter output, TranslationLog log)
        {
            var language = a.Require("language");
            if (language != "cs" && language != "vb") throw new ArgumentException("--language is cs or vb");
            var repository = a.Require("repository");
            using (var host = Connect(a, input, output))
            {
                if (host == null) throw new ArgumentException("activity-to-code reads the model: give --host");
                var model = host.ReadBehaviour(a.Require("function"));
                var generator = new ActivityCodeGenerator(model,
                    language == "cs" ? TargetLanguage.CSharp : TargetLanguage.VisualBasic,
                    a.Get("namespace"), a.Get("folder") ?? "Generated");
                var result = generator.Generate();
                ShowReport(result.Diagnostics, output, log);
                var changes = MarkOverwrites(result.Changes, repository);
                var written = ReviewAndWrite(changes, null, new FileChangeExecutor(repository), a, input, output, log);
                return written != Ok ? written : result.Diagnostics.HasErrors() ? ReportedErrors : Ok;
            }
        }

        private static int StateToActivityCommand(Arguments a, TextReader input, TextWriter output, TranslationLog log)
        {
            using (var host = Connect(a, input, output))
            {
                if (host == null) throw new ArgumentException("state-to-activity reads the model: give --host");
                var machine = host.ReadStateMachine(a.Require("machine"));
                var result = StateToActivity.Translate(machine, new StateToActivityOptions { IncludeUnreached = a.Has("show-unreached") });
                ShowReport(result.Diagnostics, output, log);
                if (result.Model == null) return ReportedErrors;
                output.WriteLine();
                output.WriteLine(BehaviourPrinter.Print(result.Model));
                output.WriteLine();
                return ReviewAndWrite(ModelPlanner.Plan(result.Model, host), host, null, a, input, output, log);
            }
        }

        private static int ActivityToStateCommand(Arguments a, TextReader input, TextWriter output, TranslationLog log)
        {
            using (var host = Connect(a, input, output))
            {
                if (host == null) throw new ArgumentException("activity-to-state reads the model: give --host");
                var model = host.ReadBehaviour(a.Require("function"));
                var result = ActivityToState.Translate(model, model.RootId);
                ShowReport(result.Diagnostics, output, log);
                if (result.Machine == null) return ReportedErrors;
                return ReviewAndWrite(ModelPlanner.Plan(result.Machine, host), host, null, a, input, output, log);
            }
        }

        // -- shared steps ------------------------------------------------------------------

        /// <summary>
        /// Reads the answer to a yes or no question, anything but y or yes is no.
        /// Windows PowerShell puts a byte order mark in front of what it pipes to a
        /// program, so an answer of 'y' sent that way arrived as a different string and
        /// was read as no.
        /// </summary>
        private static bool AnsweredYes(TextReader input)
        {
            const char ByteOrderMark = (char)0xFEFF;
            const char ZeroWidthSpace = (char)0x200B;
            var answer = (input.ReadLine() ?? "").Trim().Trim(ByteOrderMark, ZeroWidthSpace).Trim();
            return answer.Equals("y", StringComparison.OrdinalIgnoreCase) || answer.Equals("yes", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Thrown when the user answers no to creating the project: nothing was made.
        /// </summary>
        private sealed class DeclinedException : Exception { }

        private static GenesysHostClient Connect(Arguments a, TextReader input, TextWriter output)
        {
            var hostPath = a.Get("host");
            var pipe = a.Get("host-pipe");
            if (hostPath == null && pipe == null) return null;
            if (hostPath != null && pipe != null) throw new ArgumentException("Give --host or --host-pipe, not both.");
            // The host is a new process for every translation, so a purely in-memory
            // project is empty each time. --fake-store keeps it in a file instead.
            // Over --host-pipe the host is already running (inside GENESYS, or the
            // add-in's stand-in) and decides for itself what it serves.
            var store = a.Get("fake-store");
            var fake = pipe == null && (a.Has("fake") || store != null);
            var host = pipe != null
                ? GenesysHostClient.ConnectPipe(pipe)
                : GenesysHostClient.Start(hostPath,
                    !fake ? "" : store == null ? "--fake" : "--fake --store \"" + Path.GetFullPath(store) + "\"");
            try
            {
                host.Connect(a.Get("user") ?? "", a.Get("password") ?? "");
                // The in-memory repository holds one nameless model, so --fake has no
                // project to choose between and does not need --project. A real
                // repository does, and saying so early beats failing after the work.
                var project = fake ? (a.Get("project") ?? "fake") : a.Require("project");
                if (a.Has("create-project") && !host.ProjectExists(project))
                {
                    // Making a project is a change to the repository like any other, so it is asked
                    // about like any other (CM-3), before anything else is done there.
                    var create = a.Has("yes");
                    if (!create)
                    {
                        output.Write("The GENESYS project '" + project + "' does not exist. Create it? [y/N] ");
                        create = AnsweredYes(input);
                    }
                    if (!create)
                    {
                        output.WriteLine("Nothing was created.");
                        throw new DeclinedException();
                    }
                    host.CreateProject(project);
                    output.WriteLine("Created the GENESYS project '" + project + "'.");
                }
                host.OpenProject(project);
                var missing = new Absyn.Schema.SchemaMap(host.ReadSchema()).Missing();
                if (missing.Count > 0)
                    output.WriteLine("Note: the project schema lacks " + string.Join(", ", missing)
                        + ". Translations that need them will fail when applied.");
                return host;
            }
            catch
            {
                host.Dispose();
                throw;
            }
        }

        private static void ShowReport(List<Diagnostic> diagnostics, TextWriter output, TranslationLog log)
        {
            log.Report(diagnostics);
            if (diagnostics.Count == 0) return;
            output.WriteLine("Report (" + diagnostics.Count(d => d.Severity == Severity.Error) + " not translated, "
                + diagnostics.Count(d => d.Severity == Severity.Warning) + " warnings):");
            foreach (var d in diagnostics.OrderByDescending(d => d.Severity))
                output.WriteLine("  " + d);
        }

        private static ChangeSet MarkOverwrites(ChangeSet changes, string repository)
        {
            var marked = new ChangeSet(changes.Title);
            foreach (var change in changes.Changes)
            {
                var write = change as WriteFile;
                marked.Changes.Add(write == null ? change
                    : new WriteFile(write.RelativePath, write.Content, File.Exists(Path.Combine(repository, write.RelativePath))));
            }
            return marked;
        }

        /// <summary>
        /// Present, ask, write (CM-3.1, CM-3.2). Either executor may be absent, with
        /// neither, the set is shown and nothing can be written.
        /// </summary>
        public static int ReviewAndWrite(ChangeSet changes, IChangeExecutor model, IChangeExecutor repository,
            Arguments a, TextReader input, TextWriter output, TranslationLog log)
        {
            output.WriteLine(changes.Describe());
            log.Proposed(changes);
            if (changes.IsEmpty) return Ok;
            var needsModel = changes.On(ChangeSide.Model).Any();
            var needsRepository = changes.On(ChangeSide.Repository).Any();
            if ((needsModel && model == null) || (needsRepository && repository == null))
            {
                output.WriteLine("Nothing was written: no " + (needsModel && model == null ? "GENESYS connection (--host)" : "repository")
                    + " was given, so this was a preview.");
                log.Note("preview only");
                return Ok;
            }

            var accepted = a.Has("yes");
            if (!accepted)
            {
                output.Write("Apply these changes? [y/N] ");
                accepted = AnsweredYes(input);
            }
            log.Decision(accepted);
            if (!accepted)
            {
                output.WriteLine("Nothing was written.");
                return Declined;
            }

            foreach (var side in new[] { ChangeSide.Model, ChangeSide.Repository })
            {
                var executor = side == ChangeSide.Model ? model : repository;
                if (executor == null || !changes.On(side).Any()) continue;
                var result = executor.Apply(changes);
                log.Outcome(side, result);
                if (result.Applied) continue;
                output.WriteLine("Writing failed: " + result.Error);
                output.WriteLine(result.RolledBack
                    ? "Everything written so far was undone."
                    : "Undoing did not complete. Inspect the " + (side == ChangeSide.Model ? "GENESYS project." : "repository."));
                return Failed;
            }
            output.WriteLine("Done: " + changes.Changes.Count + " change(s) written.");
            return Ok;
        }
    }

    /// <summary>--name value pairs and bare --flags.</summary>
    public sealed class Arguments
    {
        private static readonly HashSet<string> Flags = new HashSet<string> { "yes", "fake", "show-unreached", "create-project", "all-methods", "state-diagram" };
        private readonly List<KeyValuePair<string, string>> values = new List<KeyValuePair<string, string>>();

        public Arguments(IEnumerable<string> args)
        {
            var list = args.ToList();
            for (var i = 0; i < list.Count; i++)
            {
                if (!list[i].StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException("Unexpected argument '" + list[i] + "'.");
                var name = list[i].Substring(2);
                if (Flags.Contains(name))
                {
                    values.Add(new KeyValuePair<string, string>(name, "true"));
                    continue;
                }
                if (i + 1 >= list.Count) throw new ArgumentException("--" + name + " needs a value.");
                values.Add(new KeyValuePair<string, string>(name, list[++i]));
            }
        }

        public IEnumerable<KeyValuePair<string, string>> All { get { return values; } }

        public bool Has(string name) { return values.Any(v => v.Key == name); }

        public string Get(string name)
        {
            return values.Where(v => v.Key == name).Select(v => v.Value).LastOrDefault();
        }

        public IEnumerable<string> Many(string name) { return values.Where(v => v.Key == name).Select(v => v.Value); }

        public string Require(string name)
        {
            var value = Get(name);
            if (value == null) throw new ArgumentException("--" + name + " is required.");
            return value;
        }

        public int Number(string name, int fallback)
        {
            var value = Get(name);
            if (value == null) return fallback;
            int number;
            if (!int.TryParse(value, out number) || number < 0)
                throw new ArgumentException("--" + name + " expects a whole number, got '" + value + "'.");
            return number;
        }
    }
}
