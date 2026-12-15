// Compiled only when GenesysInstallDir points at a GENESYS installation.
//
// The calls that read and write a behaviour structure through the Client API, and
// nothing else: what the tree means is decided in StructureMapping\, which has no
// vendor types in it and is checked without a licence.
//
// Every vendor member used here is marked with how it is known:
//
//   [probe]       exercised against a licensed GENESYS 2026 University Edition by
//                 Vendor\StructureProbe.cs or Vendor\WriteStructureProbe.cs, and seen to work
//   [verified]    run by Program --verify-structure against a licensed installation on
//                 2026-11-30 (two runs): written through this file, read back through it,
//                 and equal
//   [reflection]  the member exists with this signature in Vitech.Genesys.Client
//                 17.0.0.7317 (Program --api, and the compiler), but NO code of
//                 ours has ever called it against a repository
//
// Program --verify-structure runs the lines below against a scratch project, one
// construct at a time, and says which hold. Its third run, the same
// day, passed all 21 cases. The one line still marked [reflection] is one its results
// cannot tell apart from the fallback beside it, and it says so.
using System;
using System.Collections.Generic;
using System.Linq;
using Pentateuch.Absyn.Changes;
using Pentateuch.Absyn.Schema;
using Pentateuch.Genesys.StructureMapping;
using Vitech.Genesys.Client;
using Vitech.Genesys.Common;

namespace Pentateuch.Genesys.Vendor
{
    internal static class VitechStructure
    {
        private static string IdOf(IEntity entity)
        {
            return entity == null ? null : entity.Id.ToString();
        }

        // -- reading ---------------------------------------------------------------------

        /// <summary>The main branch of the structure with everything under it.</summary>
        public static RawItem Read(IStructure structure)
        {
            structure.RefreshAll();                                              // [probe] needed before reading back after a write
            var collector = new Collector();
            foreach (IStructureItem item in structure.GetItems<IStructureItem>())   // [probe] every item, flat
                item.Accept(collector);                                          // [probe]
            return collector.Link();
        }

        /// <summary>
        /// GetItems hands the items over flat, the tree is in IStructureItem.Owner.
        /// Children are kept in the order the items arrive, which for the structure
        /// read by the probe was the order of the diagram.
        /// </summary>
        private sealed class Collector : IStructureItemVisitor
        {
            private readonly List<KeyValuePair<IStructureItem, RawItem>> seen = new List<KeyValuePair<IStructureItem, RawItem>>();
            private readonly List<IStructureBranch> coordinationBranches = new List<IStructureBranch>();

            private RawItem Note(IStructureItem item, RawKind kind)
            {
                var raw = new RawItem(kind);
                seen.Add(new KeyValuePair<IStructureItem, RawItem>(item, raw));
                return raw;
            }

            private void Refer(RawItem raw, IEntity entity)
            {
                if (entity == null) return;
                raw.EntityId = IdOf(entity);
                raw.EntityName = entity.Name;
            }

            private void Branch(IStructureBranch branch, RawKind kind)
            {
                Note(branch, kind).Annotation = branch.Annotation;               // [verified]
            }

            public void VisitFunction(IFunctionConstruct c) { Refer(Note(c, RawKind.Function), c.GetFunction()); }      // [probe]
            public void VisitLoop(ILoopConstruct c) { Note(c, RawKind.Loop).Annotation = c.Annotation; }                // [probe] visit, [verified] Annotation
            public void VisitLoopExit(ILoopExitConstruct c) { Note(c, RawKind.LoopExit); }                              // [verified]
            public void VisitIterate(IIterateConstruct c) { Refer(Note(c, RawKind.Iterate), c.GetDomainSet()); }        // [probe]
            public void VisitSelect(ISelectConstruct c) { Note(c, RawKind.Select); }                                    // [verified]
            public void VisitParallel(IParallelConstruct c) { Note(c, RawKind.Parallel); }                              // [probe]
            public void VisitExit(IExitConstruct c) { Refer(Note(c, RawKind.Exit), c.GetExit()); }                      // [verified]

            public void VisitReplicate(IReplicateConstruct c)                                                          // [verified]
            {
                Refer(Note(c, RawKind.Replicate), c.GetDomainSet());
                var coordination = c.CoordinationBranch;                         // [verified] what was written to it read back as the coordination branch
                if (coordination != null) coordinationBranches.Add(coordination);
            }

            public void VisitExitBranch(IExitBranch b)                                                                  // [probe]
            {
                Branch(b, RawKind.ExitBranch);
                Refer(seen[seen.Count - 1].Value, b.GetExit());                  // [probe]
            }

            public void VisitKillStatusBranch(IKillStatusBranch b) { Branch(b, RawKind.KillStatusBranch); }             // [probe]
            public void VisitSelectionBranch(ISelectionBranch b) { Branch(b, RawKind.SelectionBranch); }                // [verified]
            public void VisitStructureBranch(IStructureBranch b) { Branch(b, RawKind.StructureBranch); }                // [probe]

            public RawItem Link()
            {
                RawItem main = null;
                foreach (var pair in seen)
                {
                    var owner = pair.Key.Owner;                                  // [probe] null for the main branch
                    if (owner == null)
                    {
                        if (main == null) main = pair.Value;
                        continue;
                    }
                    var parent = seen.FirstOrDefault(p => ReferenceEquals(p.Key, owner) || p.Key.Equals(owner)).Value;   // [probe] the write probe matched owners by reference
                    if (parent == null)
                        throw new RepositoryException("the structure has a " + pair.Value.Kind + " whose owner is not among its items");
                    parent.Children.Add(pair.Value);
                    if (coordinationBranches.Any(b => ReferenceEquals(b, pair.Key) || b.Equals(pair.Key)))
                        pair.Value.IsCoordination = true;
                }
                return main;
            }
        }

        // -- writing ---------------------------------------------------------------------

        /// <summary>
        /// Takes every construct out of the structure. The entities the constructs
        /// refer to are meant to stay. RemoveAll, not DeleteAll: the API has both, each
        /// with its own fault type. [verified] for RemoveAll: a structure written over
        /// was replaced, one taken away was gone, and the Function entities it had
        /// referred to were still in the project. What DeleteAll does has not been
        /// tried and is not needed. Constructs are handed over innermost first, so the
        /// result is the same whether removing a construct takes its contents with it
        /// or leaves them behind. The first write to a new function never comes here:
        /// its structure is empty.
        /// </summary>
        public static void Clear(IStructure structure)
        {
            structure.RefreshAll();                                              // [probe]
            if (structure.IsEmpty) return;                                       // [probe]
            var constructs = structure.GetItems<IStructureItem>()                // [probe]
                .OfType<IStructureConstruct>().Cast<IStructureItem>().Reverse().ToList();
            var faults = structure.RemoveAll(constructs);                        // [verified]
            if (faults != null && faults.Count > 0)
                throw new RepositoryException("GENESYS refused to remove " + faults.Count + " of the " + constructs.Count
                    + " constructs already in the structure");
            structure.RefreshAll();
            if (!structure.IsEmpty)
                throw new RepositoryException("the structure still has constructs in it after they were removed");
        }

        /// <summary>The main branch of the structure, as something to write into.</summary>
        public static IStructureTarget Target(IStructure structure, IEntity owner, IProject project, Func<string, IEntity> entityById)
        {
            var main = structure.MainBranch;                                     // [probe]
            if (main == null) throw new RepositoryException("the structure of '" + owner.Name + "' has no main branch");
            return new BranchTarget(new Context(structure, owner, project, entityById), main);
        }

        private sealed class Context
        {
            private readonly IStructure structure;
            private readonly IEntity owner;
            private readonly IProject project;
            private readonly Func<string, IEntity> entityById;

            public Context(IStructure structure, IEntity owner, IProject project, Func<string, IEntity> entityById)
            {
                this.structure = structure;
                this.owner = owner;
                this.project = project;
                this.entityById = entityById;
            }

            public IEntity Entity(string id) { return entityById(id); }

            /// <summary>
            /// The Exit entity behind an exit of the function being written: among the
            /// entities it "exits by", the one named after the function and this exit. An
            /// Exit construct refers to an entity, so there has to be one.
            /// </summary>
            public IEntity Exit(string exit)
            {
                var exits = owner.GetRelationshipTargets(SchemaConcepts.ExitsBy).ToList();   // [verified]
                var found = exits.FirstOrDefault(e => e.Name == ExitNaming.EntityName(owner.Name, exit))
                            ?? exits.FirstOrDefault(e => e.Name == exit);
                if (found == null)
                    throw new RepositoryException("'" + owner.Name + "' has no exit '" + exit + "': an Exit construct needs the Exit entity "
                        + "the function exits by, and it has " + (exits.Count == 0 ? "none" : string.Join(", ", exits.Select(e => "'" + e.Name + "'"))));
                return found;
            }

            /// <summary>
            /// The DomainSet entity an Iterate or Replicate of this function runs over: the
            /// one the plan made for it, named after the function, or failing that one a
            /// modeller made under the bare name. There has to be one. AddIterate(null) and
            /// AddReplicate(null) were tried on 2026-11-30 and GENESYS answered
            /// ArgumentNullException for 'domainSet'.
            /// </summary>
            public IEntity DomainSet(string construct, string domain)
            {
                IEntity found = null;
                if (!string.IsNullOrEmpty(domain))
                    found = project.GetEntity(DomainSetNaming.EntityName(owner.Name, domain), EntityDefinitionConstants.DomainSet)   // [verified] with a bare name
                            ?? project.GetEntity(domain, EntityDefinitionConstants.DomainSet);
                if (found == null)
                    throw new RepositoryException("the " + construct + " over '" + domain + "' in '" + owner.Name + "' has no DomainSet entity to run over: "
                        + "GENESYS does not add one without, and the project has neither '" + DomainSetNaming.EntityName(owner.Name, domain ?? "")
                        + "' nor '" + domain + "'");
                return found;
            }

            /// <summary>
            /// The branch a Loop, Iterate or Replicate made for itself when it was added.
            /// </summary>
            public IStructureBranch BranchOf(ISingleBranchConstruct construct)
            {
                var branch = construct.Branch;                                   // [reflection] ISingleBranchConstruct.Branch; this or the search below is [verified], the run does not say which
                if (branch != null) return branch;
                branch = structure.GetItems<IStructureItem>().OfType<IStructureBranch>()   // [probe] how the write probe found a loop's branch
                    .FirstOrDefault(b => ReferenceEquals(b.Owner, construct));
                if (branch == null)
                    throw new RepositoryException("GENESYS added the construct but no branch of it could be found to put its contents in");
                return branch;
            }
        }

        /// <summary>
        /// [verified] with Update() after the change, whether it would be saved without
        /// has not been tried.
        /// </summary>
        private static void Annotate(IStructureBranch branch, string annotation)
        {
            if (string.IsNullOrEmpty(annotation)) return;
            branch.Annotation = annotation;                                      // [verified]
            branch.Update();                                                     // [verified]
        }

        private sealed class BranchTarget : IStructureTarget
        {
            private readonly Context context;
            private readonly IStructureBranch branch;

            public BranchTarget(Context context, IStructureBranch branch)
            {
                this.context = context;
                this.branch = branch;
            }

            public void AddFunction(string functionId)
            {
                // [verified] GENESYS relates the owner to the function ('decomposed by') by itself
                // when this is called, and does not object if that relationship is already there.
                // [verified] The function may be the owner itself, or one whose own structure refers
                // back to the owner: recursion is accepted (2026-12-01).
                branch.AddFunction(context.Entity(functionId));                  // [probe]
            }

            public IStructureTarget AddLoop(string annotation)
            {
                var loop = branch.AddLoop();                                     // [probe]
                if (!string.IsNullOrEmpty(annotation))
                {
                    loop.Annotation = annotation;                                // [verified]
                    loop.Update();                                               // [verified]
                }
                return new BranchTarget(context, context.BranchOf(loop));
            }

            public void AddLoopExit()
            {
                branch.AddLoopExit();                                            // [verified]
            }

            public IStructureTarget AddIterate(string domain)
            {
                var iterate = branch.AddIterate(context.DomainSet("Iterate", domain));   // [verified] with an entity; null is refused
                return new BranchTarget(context, context.BranchOf(iterate));
            }

            public IBranchSet AddSelect()
            {
                var select = branch.AddSelect();                                 // [verified]
                return new BranchSet(context,
                    () => ((IMultiBranchConstruct)select).Branches.ToList(),     // [verified]
                    () => select.AddBranch());                                   // [verified] two and three alternatives both read back right, so it was called
            }

            public IBranchSet AddParallel()
            {
                var parallel = branch.AddParallel();                             // [verified]
                return new BranchSet(context,
                    () => ((IMultiBranchConstruct)parallel).Branches.ToList(),   // [probe] Branches was counted on a Parallel that was read
                    () => parallel.AddBranch());                                 // [verified] two and three branches both read back right, so it was called
            }

            public IReplicateTarget AddReplicate(string domain)
            {
                var replicate = branch.AddReplicate(context.DomainSet("Replicate", domain));   // [verified] with an entity; null is refused
                var body = context.BranchOf(replicate);
                var coordination = replicate.CoordinationBranch;                 // [verified]; GENESYS annotates it "With coordination" itself
                return new ReplicateTarget(new BranchTarget(context, body),
                    coordination == null ? null : new BranchTarget(context, coordination));
            }

            public void AddExit(string exit)
            {
                branch.AddExit(context.Exit(exit));                              // [verified]
            }
        }

        /// <summary>
        /// How many branches a new Select or Parallel starts with is still not known,
        /// only that it is no more than two. Whatever it has is used first and more are
        /// added after it.
        /// </summary>
        private sealed class BranchSet : IBranchSet
        {
            private readonly Context context;
            private readonly Func<List<IStructureBranch>> existing;
            private readonly Func<IStructureBranch> add;

            public BranchSet(Context context, Func<List<IStructureBranch>> existing, Func<IStructureBranch> add)
            {
                this.context = context;
                this.existing = existing;
                this.add = add;
            }

            public IStructureTarget Branch(int index, string annotation)
            {
                var branches = existing();
                IStructureBranch branch = index < branches.Count ? branches[index] : null;
                for (var n = branches.Count; n <= index; n++) branch = add();
                if (branch == null) throw new RepositoryException("GENESYS did not give the construct a branch " + (index + 1));
                Annotate(branch, annotation);
                return new BranchTarget(context, branch);
            }
        }

        private sealed class ReplicateTarget : IReplicateTarget
        {
            private readonly IStructureTarget coordination;

            public ReplicateTarget(IStructureTarget body, IStructureTarget coordination)
            {
                Body = body;
                this.coordination = coordination;
            }

            public IStructureTarget Body { get; }

            public IStructureTarget Coordination
            {
                get
                {
                    if (coordination == null) throw new RepositoryException("GENESYS gave the Replicate no coordination branch");
                    return coordination;
                }
            }
        }
    }
}
