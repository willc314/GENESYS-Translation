using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.CodeAnalysis.VisualBasic;
using Pentateuch.Absyn;
using Diagnostic = Pentateuch.Absyn.Diagnostic;

namespace Pentateuch.Translator.Extraction
{
    /// <summary>
    /// The code to analyse: one compilation per project, with what went wrong while
    /// loading.
    /// </summary>
    public sealed class LoadedSource
    {
        /// <summary>
        /// The folder that holds the solution or project file, when the code came from
        /// disk.
        /// </summary>
        public LoadedSource(IReadOnlyList<Compilation> compilations, List<Diagnostic> diagnostics, string folder = null)
        {
            Compilations = compilations;
            Diagnostics = diagnostics;
            Folder = folder;
        }

        public IReadOnlyList<Compilation> Compilations { get; }
        public List<Diagnostic> Diagnostics { get; }

        /// <summary>
        /// The folder that holds the solution or project file, null for code that was
        /// never on disk.
        /// </summary>
        public string Folder { get; }

        /// <summary>
        /// How a source file is named in what the tool writes: from the folder that
        /// holds the solution or project, that folder's own name included, with forward
        /// slashes. C:\work\Shop\Stock\Inventory.cs in a project at C:\work\Shop is
        /// Shop/Stock/Inventory.cs. The full path says where the code happened to be
        /// checked out on the machine that ran the translation. That is of no use to
        /// anyone reading the model, differs from one machine to the next for the same
        /// code (NFR-4), and ends up in the GENESYS project and in generated code for
        /// everyone to see. A file that is not under that folder is named relative to
        /// it all the same (Shop/../Shared/Units.cs), one on another drive keeps its
        /// full path.
        /// </summary>
        public string DisplayPath(string file)
        {
            if (string.IsNullOrEmpty(file) || string.IsNullOrEmpty(Folder) || !Path.IsPathRooted(file)) return file;
            var folder = Path.GetFullPath(Folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var relative = Path.GetRelativePath(folder, file);
            if (Path.IsPathRooted(relative)) return file;
            var name = Path.GetFileName(folder);
            return (string.IsNullOrEmpty(name) ? relative : name + "/" + relative).Replace('\\', '/');
        }
    }

    public interface ISourceLoader
    {
        LoadedSource Load();
    }

    /// <summary>
    /// Opens a solution or project file through MSBuild and resolves its project
    /// references (CA-1.1). Anything MSBuild could not load is reported rather than
    /// dropped, so a partial model is never presented as complete (CM-4.1, V-17).
    /// </summary>
    public sealed class MsBuildSolutionLoader : ISourceLoader
    {
        private static bool locatorRegistered;
        private readonly string path;

        public MsBuildSolutionLoader(string solutionOrProjectPath)
        {
            path = Path.GetFullPath(solutionOrProjectPath);
        }

        public LoadedSource Load()
        {
            return LoadAsync().GetAwaiter().GetResult();
        }

        private async Task<LoadedSource> LoadAsync()
        {
            if (!locatorRegistered)
            {
                // must run before any MSBuild type is touched
                Microsoft.Build.Locator.MSBuildLocator.RegisterDefaults();
                locatorRegistered = true;
            }
            return await OpenAsync().ConfigureAwait(false);
        }

        private async Task<LoadedSource> OpenAsync()
        {
            var diagnostics = new List<Diagnostic>();
            using (var workspace = MSBuildWorkspace.Create())
            {
                workspace.WorkspaceFailed += (sender, e) =>
                    diagnostics.Add(new Diagnostic(DiagnosticCodes.UnresolvedSymbol,
                        e.Diagnostic.Kind == WorkspaceDiagnosticKind.Failure ? Severity.Error : Severity.Warning,
                        Path.GetFileName(path), "while loading: " + e.Diagnostic.Message));

                IEnumerable<Project> projects;
                if (path.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
                    || path.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
                    projects = (await workspace.OpenSolutionAsync(path).ConfigureAwait(false)).Projects;
                else
                    projects = (await workspace.OpenProjectAsync(path).ConfigureAwait(false)).Solution.Projects;

                var compilations = new List<Compilation>();
                foreach (var project in projects.OrderBy(p => p.FilePath, StringComparer.OrdinalIgnoreCase))
                {
                    var compilation = await project.GetCompilationAsync().ConfigureAwait(false);
                    if (compilation == null)
                    {
                        diagnostics.Add(new Diagnostic(DiagnosticCodes.UnresolvedSymbol, Severity.Error, project.Name,
                            "the project could not be compiled for analysis (unsupported language?)"));
                        continue;
                    }
                    compilations.Add(compilation);
                }
                return new LoadedSource(compilations, diagnostics, Path.GetDirectoryName(path));
            }
        }
    }

    /// <summary>
    /// One or more source files on their own, with no solution or project around
    /// them (--source). They are compiled together against the framework this
    /// program runs on, C# and Visual Basic each as a compilation of its own. There
    /// is no project to say what else the code refers to, so a file that uses a
    /// package or another project has symbols that cannot be resolved, those are
    /// reported where they are used (CM-4.1, V-17) and the rest is still
    /// translated. For code like that, a project file is the right thing to give.
    /// </summary>
    public sealed class SourceFileLoader : ISourceLoader
    {
        private readonly List<string> paths;

        /// <summary>A file is missing, or is neither a .cs nor a .vb file.</summary>
        public SourceFileLoader(IEnumerable<string> files)
        {
            paths = files.Select(Path.GetFullPath).ToList();
            if (paths.Count == 0) throw new ArgumentException("--source needs a file.");
            foreach (var path in paths)
            {
                if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".vb", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("--source takes a .cs or a .vb file; '" + path + "' is neither. For a solution or project file use --solution.");
                if (!File.Exists(path)) throw new ArgumentException("The source file '" + path + "' does not exist.");
            }
        }

        public LoadedSource Load()
        {
            var folder = Path.GetDirectoryName(paths[0]);
            var memory = new InMemorySourceLoader(Path.GetFileName(folder) ?? "Source");
            foreach (var path in paths) memory.Add(path, File.ReadAllText(path));
            var loaded = memory.Load();
            return new LoadedSource(loaded.Compilations, loaded.Diagnostics, folder);
        }
    }

    /// <summary>
    /// Source text held in memory, compiled against the running framework. Used by
    /// tests, and by the code generator to check that what it wrote compiles
    /// (AC-4).
    /// </summary>
    public sealed class InMemorySourceLoader : ISourceLoader
    {
        private readonly List<KeyValuePair<string, string>> files = new List<KeyValuePair<string, string>>();
        private readonly string assemblyName;

        public InMemorySourceLoader(string assemblyName = "InMemory")
        {
            this.assemblyName = assemblyName;
        }

        /// <summary>Ends in .cs or .vb, decides the language.</summary>
        public InMemorySourceLoader Add(string fileName, string text)
        {
            files.Add(new KeyValuePair<string, string>(fileName, text));
            return this;
        }

        public static IReadOnlyList<MetadataReference> FrameworkReferences()
        {
            var trusted = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "";
            return trusted.Split(Path.PathSeparator)
                .Where(p => p.Length > 0 && File.Exists(p))
                .Where(p =>
                {
                    var name = Path.GetFileName(p);
                    return name.StartsWith("System.", StringComparison.Ordinal) || name == "mscorlib.dll"
                        || name == "netstandard.dll" || name.StartsWith("Microsoft.VisualBasic", StringComparison.Ordinal);
                })
                .OrderBy(p => p, StringComparer.Ordinal)
                .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
                .ToList();
        }

        public LoadedSource Load()
        {
            var references = FrameworkReferences();
            var compilations = new List<Compilation>();
            var csharp = files.Where(f => f.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).ToList();
            var basic = files.Where(f => f.Key.EndsWith(".vb", StringComparison.OrdinalIgnoreCase)).ToList();
            if (csharp.Count > 0)
            {
                compilations.Add(CSharpCompilation.Create(assemblyName,
                    csharp.Select(f => CSharpSyntaxTree.ParseText(f.Value, path: f.Key)), references,
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));
            }
            if (basic.Count > 0)
            {
                compilations.Add(VisualBasicCompilation.Create(assemblyName + (csharp.Count > 0 ? ".VB" : ""),
                    basic.Select(f => VisualBasicSyntaxTree.ParseText(f.Value, path: f.Key)), references,
                    new VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));
            }
            return new LoadedSource(compilations, new List<Diagnostic>());
        }
    }
}
