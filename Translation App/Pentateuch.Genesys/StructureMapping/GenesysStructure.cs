using System;
using System.Collections.Generic;
using System.Linq;
using Pentateuch.Absyn.Behaviour;
using Pentateuch.Absyn.Changes;

namespace Pentateuch.Genesys.StructureMapping
{
    // A behaviour structure in GENESYS is not shaped like the tool's own tree, and
    // this file is the whole of the difference. Nothing in it touches the vendor's
    // API, so all of it runs, and is checked, without a licence. Vendor\ holds only
    // the calls: it fills RawItem from the Client API on the way in and implements
    // IStructureTarget over it on the way out.
    //
    // The GENESYS shape, as read from 'Operate FF Restaurant' in SAMPLE: Fast Food:
    //   - the root is a branch, not a construct;
    //   - a construct holds its children only through branches, so the tree
    //     alternates branch, construct, branch;
    //   - a decision is a Function owning one ExitBranch per exit, not a Select.

    public enum RawKind
    {
        Function,
        Loop,
        LoopExit,
        Iterate,
        Select,
        Parallel,
        Replicate,
        Exit,
        StructureBranch,
        SelectionBranch,
        KillStatusBranch,
        ExitBranch
    }

    /// <summary>One item of a structure as GENESYS holds it: a construct or a branch.</summary>
    public sealed class RawItem
    {
        public RawItem(RawKind kind)
        {
            Kind = kind;
            Children = new List<RawItem>();
        }

        public RawKind Kind { get; }

        /// <summary>
        /// The entity the item refers to: the function of a Function construct, the
        /// exit of an Exit construct or an ExitBranch, the domain set of an Iterate or
        /// Replicate. Null when it refers to none.
        /// </summary>
        public string EntityId { get; set; }
        public string EntityName { get; set; }

        /// <summary>The annotation of a Loop, or of any branch.</summary>
        public string Annotation { get; set; }

        /// <summary>
        /// On a branch of a Replicate: this is its coordination branch, not its body.
        /// </summary>
        public bool IsCoordination { get; set; }

        /// <summary>
        /// For a construct its branches, for a branch its constructs, in order.
        /// </summary>
        public List<RawItem> Children { get; }

        public bool IsBranch { get { return Kind >= RawKind.StructureBranch; } }
    }

    /// <summary>From the GENESYS shape to the tool's own (AS-1).</summary>
    public static class GenesysStructureReader
    {
        /// <summary>
        /// The branch that has no owner. Name of the Function entity whose structure
        /// this is, its exits are named after it.
        /// </summary>
        public static StructureBranch ToBranch(RawItem mainBranch, string functionName)
        {
            if (mainBranch == null) throw new RepositoryException("the structure has no main branch");
            if (!mainBranch.IsBranch) throw new RepositoryException("the structure starts with a " + mainBranch.Kind + ", not with a branch");
            return new StructureBranch(null, Constructs(mainBranch, functionName).ToArray());
        }

        private static string Text(string value)
        {
            return string.IsNullOrEmpty(value) ? null : value;
        }

        /// <summary>
        /// What an Iterate or Replicate runs over: its DomainSet entity, by the name
        /// the function knows it under. GENESYS does not let either be added without
        /// one, should a structure hold one all the same, the annotation of its body is
        /// the next best thing.
        /// </summary>
        private static string Domain(RawItem construct, RawItem body, string functionName)
        {
            if (!string.IsNullOrEmpty(construct.EntityName)) return DomainSetNaming.LocalName(functionName, construct.EntityName);
            return body != null ? Text(body.Annotation) : null;
        }

        private static IEnumerable<StructureItem> Constructs(RawItem branch, string functionName)
        {
            return branch.Children.SelectMany(c => Construct(c, functionName));
        }

        private static SelectionBranch Alternative(RawItem branch, string annotation, string functionName)
        {
            return new SelectionBranch(Text(annotation), Constructs(branch, functionName).ToArray());
        }

        /// <summary>The body of a Loop or an Iterate, which owns a structure branch.</summary>
        private static StructureBranch BodyBranch(RawItem branch, string functionName)
        {
            return new StructureBranch(null, Constructs(branch, functionName).ToArray());
        }

        /// <summary>A lane of a Replicate, which owns kill status branches.</summary>
        private static KillStatusBranch Lane(RawItem branch, string functionName)
        {
            return new KillStatusBranch(null, Constructs(branch, functionName).ToArray());
        }

        /// <summary>A lane of a Parallel, which keeps the annotation GENESYS holds for it.</summary>
        private static KillStatusBranch Lane(RawItem branch, string annotation, string functionName)
        {
            return new KillStatusBranch(Text(annotation), Constructs(branch, functionName).ToArray());
        }

        private static IEnumerable<StructureItem> Construct(RawItem item, string functionName)
        {
            var branches = item.Children.Where(c => c.IsBranch).ToList();
            switch (item.Kind)
            {
                case RawKind.Function:
                {
                    if (item.EntityId == null)
                        throw new RepositoryException("a Function construct in '" + functionName + "' refers to no function");
                    yield return new FunctionItem(item.EntityId);
                    if (branches.Count == 0) yield break;
                    // The GENESYS decision: the function is done, then the path of the exit it
                    // left by is taken. In the tool's tree that is the function followed by a
                    // Select over its exits. The exits are the called function's, so it is that
                    // function's name that comes off the front of theirs.
                    var decision = new SelectItem(item.EntityName);
                    decision.Alternatives.AddRange(branches.Select(b => Alternative(b,
                        b.EntityName != null ? ExitNaming.LocalName(item.EntityName ?? "", b.EntityName) : b.Annotation, functionName)));
                    yield return decision;
                    yield break;
                }
                case RawKind.Loop:
                    yield return new LoopItem(Text(item.Annotation))
                    {
                        Body = branches.Count > 0 ? BodyBranch(branches[0], functionName) : new StructureBranch()
                    };
                    yield break;
                case RawKind.LoopExit:
                    yield return new LoopExitItem();
                    yield break;
                case RawKind.Iterate:
                {
                    var body = branches.FirstOrDefault();
                    yield return new IterateItem(Domain(item, body, functionName))
                    {
                        Body = body != null ? BodyBranch(body, functionName) : new StructureBranch()
                    };
                    yield break;
                }
                case RawKind.Replicate:
                {
                    var body = branches.FirstOrDefault(b => !b.IsCoordination);
                    var coordination = branches.FirstOrDefault(b => b.IsCoordination);
                    var replicate = new ReplicateItem(Domain(item, body, functionName))
                    {
                        Body = body != null ? Lane(body, functionName) : new KillStatusBranch()
                    };
                    // GENESYS always has the coordination branch; the tool's tree has one only when it is used.
                    // Its annotation is GENESYS's own label for it ("With coordination", observed), not
                    // something the model said, so like the annotation of a body it is not carried over.
                    if (coordination != null && coordination.Children.Count > 0)
                        replicate.Coordination = Lane(coordination, functionName);
                    yield return replicate;
                    yield break;
                }
                case RawKind.Select:
                {
                    // GENESYS keeps what each alternative is taken on (the annotation of its
                    // branch) but has nowhere to keep what the Select as a whole decides.
                    var select = new SelectItem(null);
                    select.Alternatives.AddRange(branches.Select(b => Alternative(b, b.Annotation, functionName)));
                    yield return select;
                    yield break;
                }
                case RawKind.Parallel:
                {
                    var parallel = new ParallelItem();
                    parallel.Lanes.AddRange(branches.Select(b => Lane(b, b.Annotation, functionName)));
                    yield return parallel;
                    yield break;
                }
                case RawKind.Exit:
                    yield return new ExitItem(item.EntityName != null ? ExitNaming.LocalName(functionName, item.EntityName) : null);
                    yield break;
                default:
                    throw new RepositoryException("a " + item.Kind + " stands where a construct was expected in '" + functionName + "'");
            }
        }
    }

    /// <summary>
    /// One branch of a structure that is being written. Implemented over the Client
    /// API in Vendor\, and open to a recording stand-in in tests.
    /// </summary>
    public interface IStructureTarget
    {
        void AddFunction(string functionId);
        /// <summary>The body of the new loop.</summary>
        IStructureTarget AddLoop(string annotation);
        void AddLoopExit();
        /// <summary>The body of the new iteration.</summary>
        IStructureTarget AddIterate(string domain);
        IBranchSet AddSelect();
        IBranchSet AddParallel();
        IReplicateTarget AddReplicate(string domain);
        /// <summary>The exit's own text, as the enclosing function knows it.</summary>
        void AddExit(string exit);
    }

    /// <summary>The branches of a Select or a Parallel.</summary>
    public interface IBranchSet
    {
        /// <summary>
        /// The branch at index, added if the construct does not have that many yet.
        /// </summary>
        IStructureTarget Branch(int index, string annotation);
    }

    public interface IReplicateTarget
    {
        IStructureTarget Body { get; }
        IStructureTarget Coordination { get; }
    }

    /// <summary>
    /// From the tool's shape to the GENESYS one: says what to add, in order, to
    /// which branch.
    /// </summary>
    public sealed class GenesysStructureWriter : IStructureItemVisitor<bool>
    {
        private IStructureTarget target;

        private GenesysStructureWriter(IStructureTarget target) { this.target = target; }

        public static void Write(Branch structure, IStructureTarget mainBranch)
        {
            if (structure == null) return;
            new GenesysStructureWriter(mainBranch).Into(mainBranch, structure);
        }

        private void Into(IStructureTarget branch, Branch items)
        {
            if (items == null) return;
            var outer = target;
            target = branch;
            foreach (var item in items.Items) item.Accept(this);
            target = outer;
        }

        // Into walks a branch's items directly, so a branch is never reached through
        // Accept. These satisfy the interface and are not the route anything takes.
        public bool VisitStructureBranch(StructureBranch branch) { Into(target, branch); return true; }
        public bool VisitSelectionBranch(SelectionBranch branch) { Into(target, branch); return true; }
        public bool VisitKillStatusBranch(KillStatusBranch branch) { Into(target, branch); return true; }
        public bool VisitExitBranch(ExitBranch branch) { Into(target, branch); return true; }

        public bool VisitFunction(FunctionItem item)
        {
            target.AddFunction(item.FunctionId);
            return true;
        }

        public bool VisitSelect(SelectItem item)
        {
            var branches = target.AddSelect();
            for (var i = 0; i < item.Alternatives.Count; i++)
                Into(branches.Branch(i, item.Alternatives[i].Annotation), item.Alternatives[i]);
            return true;
        }

        public bool VisitParallel(ParallelItem item)
        {
            var branches = target.AddParallel();
            for (var i = 0; i < item.Lanes.Count; i++)
                Into(branches.Branch(i, item.Lanes[i].Annotation), item.Lanes[i]);
            return true;
        }

        public bool VisitLoop(LoopItem item)
        {
            Into(target.AddLoop(item.Annotation), item.Body);
            return true;
        }

        public bool VisitLoopExit(LoopExitItem item)
        {
            target.AddLoopExit();
            return true;
        }

        public bool VisitIterate(IterateItem item)
        {
            Into(target.AddIterate(item.Domain), item.Body);
            return true;
        }

        public bool VisitReplicate(ReplicateItem item)
        {
            var replicate = target.AddReplicate(item.Domain);
            Into(replicate.Body, item.Body);
            if (item.Coordination != null) Into(replicate.Coordination, item.Coordination);
            return true;
        }

        public bool VisitExit(ExitItem item)
        {
            target.AddExit(item.Name);
            return true;
        }
    }
}
