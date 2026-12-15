using System;
using System.Collections.Generic;
using System.Linq;
using Pentateuch.Absyn.Behaviour;
using Pentateuch.Absyn.Changes;
using Pentateuch.Absyn.Schema;
using Pentateuch.Absyn.Serialization;
using Pentateuch.Absyn.Transforms;

namespace Pentateuch.Genesys.Vendor
{
    /// <summary>
    /// Writes one structure per construct through the adapter, reads each back through
    /// the adapter, and says which came back as written. It is the live check for
    /// everything in VitechStructure.cs that is marked [reflection] or [assumed]:
    /// those lines compile against the Client API and have never been run.
    ///
    ///   --verify-structure --project NAME [--user U --password P] [--keep] [--no-sample]
    ///
    /// Each case has a Function of its own, so one that fails does not hide the others.
    /// Everything it makes is named "Pentateuch vsp ..." and is deleted at the end
    /// unless --keep is given. Use a scratch project.
    ///
    /// Unless --no-sample is given it then opens "SAMPLE: Fast Food" and reads
    /// "Operate FF Restaurant" through the adapter. That part writes nothing.
    /// </summary>
    internal static class StructureAdapterProbe
    {
        public static int Run(string[] args)
        {
            Func<string, string, string> option = (name, fallback) =>
            {
                var at = Array.IndexOf(args, name);
                return at >= 0 && at + 1 < args.Length ? args[at + 1] : fallback;
            };
            var projectName = option("--project", "ScratchProject");
            var keep = args.Contains("--keep");
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var made = new List<string>();
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            var passed = 0;
            var failed = new List<string>();

            using (var repository = new VitechGenesysRepository())
            {
                repository.Connect(option("--user", "Administrator"), option("--password", "admin"));
                repository.OpenProject(projectName);
                Console.WriteLine("connected; project '" + projectName + "' is open");
                Console.WriteLine();

                string Make(string className, string name)
                {
                    var full = "Pentateuch vsp " + name + " " + stamp;
                    var id = repository.CreateEntity(className, full);
                    made.Add(id);
                    names[id] = full;
                    return id;
                }

                string Outline(Branch branch)
                {
                    if (branch == null) return "(no structure)";
                    var model = new BehaviourModel();
                    foreach (var pair in names) model.Add(new FunctionDefinition(pair.Key, pair.Value) { Origin = FunctionOrigin.Action });
                    return BehaviourPrinter.Print(branch, model);
                }

                string Exact(Branch branch)
                {
                    return branch == null ? "null" : Json.Write(WireJson.Write(branch), false);
                }

                void Report(string title, bool ok, string detail)
                {
                    Console.WriteLine((ok ? "PASS  " : "FAIL  ") + title);
                    if (ok) passed++;
                    else failed.Add(title);
                    if (!string.IsNullOrEmpty(detail))
                        foreach (var line in detail.Split('\n')) Console.WriteLine("        " + line.TrimEnd());
                }

                string Describe(Exception ex)
                {
                    var text = ex.GetType().Name + ": " + ex.Message;
                    for (var inner = ex.InnerException; inner != null; inner = inner.InnerException)
                        text += "\n  caused by " + inner.GetType().Name + ": " + inner.Message;
                    return text;
                }

                // Writes what 'build' returns into a Function of its own (or into 'into'), reads it back and compares.
                string Case(string title, Func<string, Branch> build, string into = null)
                {
                    string root = into;
                    try
                    {
                        if (root == null) root = Make("Function", "root " + (passed + failed.Count + 1));
                        var written = build(root);
                        repository.SetStructure(root, written);
                        var read = repository.GetStructure(root);
                        var same = Exact(written) == Exact(read);
                        Report(title, same, same ? null : "written:\n" + Indent(Outline(written)) + "\nread back:\n" + Indent(Outline(read))
                            + "\nwritten, exactly:   " + Exact(written) + "\nread back, exactly: " + Exact(read));
                    }
                    catch (Exception ex)
                    {
                        Report(title, false, Describe(ex));
                    }
                    return root;
                }

                try
                {
                    var a = Make("Function", "a");
                    var b = Make("Function", "b");
                    var c = Make("Function", "c");
                    StructureItem A() { return new FunctionItem(a); }
                    StructureItem B() { return new FunctionItem(b); }
                    StructureItem C() { return new FunctionItem(c); }
                    StructureBranch Of(params StructureItem[] items) { return new StructureBranch(null, items); }
                    SelectionBranch On(string annotation, params StructureItem[] items) { return new SelectionBranch(annotation, items); }
                    KillStatusBranch Lane(params StructureItem[] items) { return new KillStatusBranch(null, items); }
                    // what the plan does for every Iterate and Replicate of a function: GENESYS adds neither without one
                    void DomainFor(string root, string domain)
                    {
                        made.Add(repository.CreateEntity(SchemaConcepts.DomainSet, DomainSetNaming.EntityName(names[root], domain)));
                    }

                    Console.WriteLine("-- already shown to work by --write-structure, here through the adapter");
                    var first = Case("functions in sequence", root => Of(A(), B()));
                    try
                    {
                        // not a pass or a fail: whether GENESYS relates a function to what its structure refers to
                        var related = repository.GetTargets(first, SchemaConcepts.DecomposedBy).Select(e => e.Name).ToList();
                        Console.WriteLine("        note: the tool created no 'decomposed by' here; after the write the root has "
                            + (related.Count == 0 ? "none" : related.Count + " (" + string.Join(", ", related) + ")"));
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("        note: 'decomposed by' could not be read back: " + ex.Message);
                    }
                    Case("a structure over functions the root is already 'decomposed by', as a translation writes it", root =>
                    {
                        repository.CreateRelationship(SchemaConcepts.DecomposedBy, root, a);
                        repository.CreateRelationship(SchemaConcepts.DecomposedBy, root, b);
                        return Of(A(), B(), A());
                    });
                    Case("a Loop with a function in it", root => Of(new LoopItem(null) { Body = Of(A()) }));

                    Console.WriteLine();
                    Console.WriteLine("-- single-branch constructs, the parts never run before");
                    Case("a Loop keeps its annotation", root => Of(new LoopItem("until the queue is empty") { Body = Of(A()) }));
                    Case("a Loop Exit inside a Loop", root => Of(new LoopItem("once") { Body = Of(A(), new LoopExitItem()) }));
                    Case("an Iterate over the DomainSet entity made for its function", root =>
                    {
                        DomainFor(root, "order in orders");
                        return Of(new IterateItem("order in orders") { Body = Of(A()) });
                    });
                    Case("an Iterate over a DomainSet entity a modeller made, under its bare name", root =>
                    {
                        var domain = Make("DomainSet", "domain");
                        return Of(new IterateItem(names[domain]) { Body = Of(A(), B()) });
                    });
                    try
                    {
                        var bare = Make("Function", "root without a domain set");
                        repository.SetStructure(bare, Of(new IterateItem("order in orders") { Body = Of(A()) }));
                        Report("an Iterate with no DomainSet entity is refused", false, "it was accepted");
                    }
                    catch (RepositoryException ex)
                    {
                        Report("an Iterate with no DomainSet entity is refused, and the message says what is missing",
                            ex.Message.Contains("has no DomainSet entity"), ex.Message);
                    }
                    Case("a Replicate with nothing on its coordination branch", root =>
                    {
                        DomainFor(root, "worker in pool");
                        return Of(new ReplicateItem("worker in pool") { Body = Lane(A()) });
                    });
                    Case("a Replicate with a coordination branch", root =>
                    {
                        DomainFor(root, "worker in pool");
                        return Of(new ReplicateItem("worker in pool") { Body = Lane(A()), Coordination = Lane(B()) });
                    });

                    Console.WriteLine();
                    Console.WriteLine("-- multi-branch constructs: never established");
                    Case("a Select with two alternatives, each with its annotation", root =>
                    {
                        var select = new SelectItem(null);
                        select.Alternatives.Add(On("in stock", A()));
                        select.Alternatives.Add(On("sold out"));
                        return Of(select, C());
                    });
                    Case("a Select with three alternatives", root =>
                    {
                        var select = new SelectItem(null);
                        select.Alternatives.Add(On("low", A()));
                        select.Alternatives.Add(On("normal", B()));
                        select.Alternatives.Add(On("high", C()));
                        return Of(select);
                    });
                    Case("a Parallel with two branches", root =>
                    {
                        var parallel = new ParallelItem();
                        parallel.Lanes.Add(Lane(A()));
                        parallel.Lanes.Add(Lane(B(), C()));
                        return Of(parallel);
                    });
                    Case("a Parallel with three branches", root =>
                    {
                        var parallel = new ParallelItem();
                        parallel.Lanes.Add(Lane(A()));
                        parallel.Lanes.Add(Lane(B()));
                        parallel.Lanes.Add(Lane(C()));
                        return Of(parallel);
                    });

                    Console.WriteLine();
                    Console.WriteLine("-- Exit constructs");
                    Case("an Exit construct for an Exit the function exits by", root =>
                    {
                        var exit = repository.CreateEntity("Exit", ExitNaming.EntityName(names[root], "done"));
                        made.Add(exit);
                        repository.CreateRelationship(SchemaConcepts.ExitsBy, root, exit);
                        return Of(A(), new ExitItem("done"));
                    });
                    Case("two Exits, each at the end of an alternative of a Select", root =>
                    {
                        foreach (var name in new[] { "found", "not found" })
                        {
                            var exit = repository.CreateEntity("Exit", ExitNaming.EntityName(names[root], name));
                            made.Add(exit);
                            repository.CreateRelationship(SchemaConcepts.ExitsBy, root, exit);
                        }
                        var select = new SelectItem(null);
                        select.Alternatives.Add(On("match", A(), new ExitItem("found")));
                        select.Alternatives.Add(On("no match", new ExitItem("not found")));
                        return Of(select);
                    });

                    Console.WriteLine();
                    Console.WriteLine("-- relationships, as a second run and its undo meet them");
                    try
                    {
                        var source = Make("Function", "relationship source");
                        repository.CreateRelationship(SchemaConcepts.DecomposedBy, source, a);
                        string again = null;
                        try { repository.CreateRelationship(SchemaConcepts.DecomposedBy, source, a); }
                        catch (Exception ex) { again = ex.Message; }
                        Console.WriteLine("        note: defining the same relationship a second time is "
                            + (again == null ? "accepted" : "refused: " + again));
                        var seen = repository.GetTargets(source, SchemaConcepts.DecomposedBy).Any(e => e.Id == a);
                        Report("a relationship just made is seen when the entity's targets are read", seen, null);
                        repository.DeleteRelationship(SchemaConcepts.DecomposedBy, source, a);
                        var left = repository.GetTargets(source, SchemaConcepts.DecomposedBy).Select(e => e.Name).ToList();
                        Report("a relationship can be removed again, leaving both entities", left.Count == 0
                            && repository.FindEntity("Function", names[a]) != null && repository.FindEntity("Function", names[source]) != null,
                            left.Count == 0 ? null : "still related to: " + string.Join(", ", left));
                    }
                    catch (Exception ex)
                    {
                        Report("a relationship can be removed again, leaving both entities", false, Describe(ex));
                    }

                    Console.WriteLine();
                    Console.WriteLine("-- recursion: a function inside its own structure, as a recursive method is translated");
                    try
                    {
                        var self = Make("Function", "calls itself");
                        string refused = null;
                        try { repository.CreateRelationship(SchemaConcepts.DecomposedBy, self, self); }
                        catch (Exception ex) { refused = ex.Message; }
                        Console.WriteLine("        note: relating a function to itself with 'decomposed by' is " + (refused == null ? "accepted" : "refused: " + refused));
                        Case("a function whose structure refers to itself", root => Of(A(), new FunctionItem(root)), self);

                        var one = Make("Function", "calls the other");
                        var other = Make("Function", "called by and calling the first");
                        Case("two functions whose structures refer to each other", root =>
                        {
                            repository.SetStructure(other, Of(B(), new FunctionItem(root)));
                            return Of(A(), new FunctionItem(other));
                        }, one);
                    }
                    catch (Exception ex)
                    {
                        Report("recursion could be set up", false, Describe(ex));
                    }

                    Console.WriteLine();
                    Console.WriteLine("-- together, and over a structure that is already there");
                    Case("constructs nested four deep", root =>
                    {
                        DomainFor(root, "shelf in shelves");
                        var inner = new SelectItem(null);
                        var lanes = new ParallelItem();
                        lanes.Lanes.Add(Lane(A()));
                        lanes.Lanes.Add(Lane(C()));
                        inner.Alternatives.Add(On("one item", B()));
                        inner.Alternatives.Add(On("several", lanes));
                        var again = new SelectItem(null);
                        again.Alternatives.Add(On("more to do"));
                        again.Alternatives.Add(On("finished", new LoopExitItem()));
                        return Of(A(), new LoopItem("repeat while more to do")
                        {
                            Body = Of(new IterateItem("shelf in shelves") { Body = Of(inner) }, B(), again)
                        }, C());
                    });
                    Case("writing over the structure of the first case replaces it", root => Of(C(), new LoopItem("again") { Body = Of(A()) }), first);
                    try
                    {
                        repository.SetStructure(first, null);
                        var gone = repository.GetStructure(first);
                        Report("taking a structure away leaves the function with none", gone == null, gone == null ? null : Indent(Outline(gone)));
                    }
                    catch (Exception ex)
                    {
                        Report("taking a structure away leaves the function with none", false, Describe(ex));
                    }
                    try
                    {
                        var missing = new[] { a, b, c }.Where(id => repository.FindEntity("Function", names[id]) == null).Select(id => names[id]).ToList();
                        Report("the functions that were in the removed structures still exist", missing.Count == 0,
                            missing.Count == 0 ? null : "GONE: " + string.Join(", ", missing) + "\nremoving a construct deleted the entity it referred to");
                    }
                    catch (Exception ex)
                    {
                        Report("the functions that were in the removed structures still exist", false, Describe(ex));
                    }
                }
                finally
                {
                    Console.WriteLine();
                    if (keep)
                    {
                        Console.WriteLine("--keep given, leaving " + made.Count + " entities in '" + projectName + "'.");
                    }
                    else
                    {
                        Console.Write("cleaning up " + made.Count + " entities... ");
                        var left = new List<string>();
                        for (var i = made.Count - 1; i >= 0; i--)
                        {
                            try { repository.DeleteEntity(made[i]); }
                            catch (Exception) { left.Add(names.ContainsKey(made[i]) ? names[made[i]] : made[i]); }
                        }
                        Console.WriteLine(left.Count == 0 ? "done." : left.Count + " could not be deleted; remove them by hand: " + string.Join(", ", left));
                    }
                }

                if (!args.Contains("--no-sample"))
                {
                    Console.WriteLine();
                    Console.WriteLine("-- reading a structure GENESYS people made (read only)");
                    try
                    {
                        repository.OpenProject("SAMPLE: Fast Food");
                        var function = repository.FindEntity("Function", "Operate FF Restaurant");
                        if (function == null) throw new RepositoryException("'SAMPLE: Fast Food' has no Function named 'Operate FF Restaurant'");
                        var read = repository.GetStructure(function.Id);
                        var counter = new ConstructCounter();
                        if (read != null) counter.Walk(read);
                        new FunctionNames(repository, names).Walk(read ?? new StructureBranch());
                        // what --structure counted in the same structure: 12 Function, 4 Iterate, 2 Parallel, 1 Loop,
                        // and 4 ExitBranches under 2 Functions, which the reader turns into 2 Selects
                        var ok = counter.Count(ConstructKind.Function) == 12 && counter.Count(ConstructKind.Iterate) == 4
                                 && counter.Count(ConstructKind.Parallel) == 2 && counter.Count(ConstructKind.Loop) == 1
                                 && counter.Count(ConstructKind.Select) == 2;
                        Report("'Operate FF Restaurant' reads as 12 Function, 4 Iterate, 2 Parallel, 1 Loop and 2 decisions", ok,
                            "found " + counter.Summary() + "\n" + Indent(Outline(read)));
                    }
                    catch (Exception ex)
                    {
                        Report("'Operate FF Restaurant' can be read through the adapter", false, Describe(ex));
                    }
                }
            }

            Console.WriteLine();
            Console.WriteLine(passed + " passed, " + failed.Count + " failed.");
            foreach (var title in failed) Console.WriteLine("  failed: " + title);
            return failed.Count == 0 ? 0 : 1;
        }

        private static string Indent(string text)
        {
            return string.Join("\n", text.Split('\n').Select(l => "   " + l));
        }

        /// <summary>Looks up the names of the functions in a structure that was read, for printing.</summary>
        private sealed class FunctionNames : StructureWalker
        {
            private readonly IGenesysRepository repository;
            private readonly Dictionary<string, string> names;

            public FunctionNames(IGenesysRepository repository, Dictionary<string, string> names)
            {
                this.repository = repository;
                this.names = names;
            }

            protected override void OnFunction(FunctionItem item)
            {
                if (!names.ContainsKey(item.FunctionId)) names[item.FunctionId] = repository.GetEntity(item.FunctionId).Name;
            }
        }
    }
}
