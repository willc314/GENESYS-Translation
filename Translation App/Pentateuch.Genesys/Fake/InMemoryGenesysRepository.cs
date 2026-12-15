using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Pentateuch.Absyn.Behaviour;
using Pentateuch.Absyn.Changes;
using Pentateuch.Absyn.Schema;
using Pentateuch.Absyn.Serialization;

namespace Pentateuch.Genesys.Fake
{
    /// <summary>
    /// A GENESYS project held in memory. It keeps the rules the tool relies on:
    /// classes and relations exist only if the schema says so, entity names are
    /// unique within a class, a relationship needs both ends to exist. It can be
    /// told to fail after a number of writes, to exercise undo (NFR-3), and to
    /// carry an aliased schema (V-13).
    /// </summary>
    public sealed class InMemoryGenesysRepository : IGenesysRepository
    {
        private sealed class Entity
        {
            public string Id;
            public string Name;
            public string ClassName;
            public readonly Dictionary<string, string> Attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public string StructureJson;
        }

        private sealed class Relationship
        {
            public string Relation;
            public string Source;
            public string Target;
        }

        private readonly SchemaInfo schema;
        private readonly List<Entity> entities = new List<Entity>();
        private readonly List<Relationship> relationships = new List<Relationship>();
        private bool connected;
        private bool open;
        private int nextId = 1;

        /// <summary>When set, the write with this ordinal (1-based) throws.</summary>
        public int? FailAtWrite { get; set; }
        /// <summary>
        /// With FailAtWrite: every later write throws too, as when the connection is
        /// lost.
        /// </summary>
        public bool StayFailed { get; set; }
        public int Writes { get; private set; }

        public InMemoryGenesysRepository(SchemaInfo schema = null)
        {
            this.schema = schema ?? BaseSchema();
        }

        // -- keeping a fake project between runs -----------------------------------------

        private const string StoreFormat = "pentateuch-fake-project/1";
        private string storePath;
        private bool dirty;

        /// <summary>
        /// A fake project that outlives the process: read from path when the file
        /// exists, written back when the repository is closed if anything was written
        /// to it. The host starts afresh for every translation, so without this a
        /// project made by one run is gone before the next can read it, and the
        /// translations that read the model have nothing to read without a licence.
        /// </summary>
        public static InMemoryGenesysRepository OpenFile(string path, SchemaInfo schema = null)
        {
            var repository = new InMemoryGenesysRepository(schema) { storePath = Path.GetFullPath(path) };
            if (File.Exists(repository.storePath))
            {
                try
                {
                    repository.Import(File.ReadAllText(repository.storePath, Encoding.UTF8));
                }
                catch (JsonException ex)
                {
                    throw new RepositoryException("'" + repository.storePath + "' is not a stored fake project: " + ex.Message, ex);
                }
            }
            return repository;
        }

        /// <summary>
        /// Everything in the project as JSON, one entity or relationship to a line.
        /// </summary>
        public string Export()
        {
            var entityLines = entities.Select(e => Json.Write(new Dictionary<string, object>
            {
                { "id", e.Id }, { "class", e.ClassName }, { "name", e.Name },
                { "attributes", e.Attributes.ToDictionary(a => a.Key, a => (object)a.Value) },
                { "structure", e.StructureJson == null ? null : Json.Read(e.StructureJson) }
            }, false));
            var relationshipLines = relationships.Select(r => Json.Write(new Dictionary<string, object>
            {
                { "relation", r.Relation }, { "source", r.Source }, { "target", r.Target }
            }, false));
            var text = new StringBuilder();
            text.Append("{\"format\":").Append(Json.Write(StoreFormat, false)).Append(",\"nextId\":").Append(nextId).Append(",\n");
            text.Append("\"projects\":").Append(Json.Write(projects.Cast<object>().ToList(), false)).Append(",\n");
            text.Append("\"entities\":[\n").Append(string.Join(",\n", entityLines)).Append("\n],\n");
            text.Append("\"relationships\":[\n").Append(string.Join(",\n", relationshipLines)).Append("\n]}\n");
            return text.ToString();
        }

        /// <summary>Replaces the contents of the project by what Export wrote.</summary>
        public void Import(string json)
        {
            var map = JsonRead.Map(Json.Read(json));
            if (JsonRead.Text(map, "format") != StoreFormat)
                throw new JsonException("expected format '" + StoreFormat + "'");
            var loaded = new List<Entity>();
            foreach (var e in JsonRead.List(JsonRead.Get(map, "entities")).Select(JsonRead.Map))
            {
                var entity = new Entity { Id = JsonRead.Text(e, "id"), ClassName = JsonRead.Text(e, "class"), Name = JsonRead.Text(e, "name") };
                if (entity.Id == null || entity.ClassName == null || entity.Name == null)
                    throw new JsonException("an entity lacks its id, class or name");
                var attributes = JsonRead.Get(e, "attributes");
                if (attributes != null)
                    foreach (var a in JsonRead.Map(attributes)) entity.Attributes[a.Key] = a.Value as string;
                var structure = JsonRead.Get(e, "structure");
                if (structure != null)
                {
                    WireJson.ReadBranch(structure);                         // refuse now what could not be read back later
                    entity.StructureJson = Json.Write(structure, false);
                }
                loaded.Add(entity);
            }
            var related = JsonRead.List(JsonRead.Get(map, "relationships")).Select(JsonRead.Map).Select(r => new Relationship
            {
                Relation = JsonRead.Text(r, "relation"), Source = JsonRead.Text(r, "source"), Target = JsonRead.Text(r, "target")
            }).ToList();
            projects.Clear();
            projects.AddRange(JsonRead.List(JsonRead.Get(map, "projects")).OfType<string>());
            entities.Clear();
            entities.AddRange(loaded);
            relationships.Clear();
            relationships.AddRange(related);
            nextId = JsonRead.Int(map, "nextId") ?? entities.Count + 1;
            dirty = false;
        }

        private void Save()
        {
            var folder = Path.GetDirectoryName(storePath);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            // written beside the target and then swapped in, so an interrupted save leaves the old project
            var partial = storePath + ".saving";
            File.WriteAllText(partial, Export(), new UTF8Encoding(false));
            if (File.Exists(storePath)) File.Replace(partial, storePath, null);
            else File.Move(partial, storePath);
        }

        /// <summary>
        /// The part of the base schema the translations use, unaliased, with the
        /// attributes GENESYS 2026 really has: every class a description, Transition a
        /// guard, and nothing for a state's entry or exit behaviour or a transition's
        /// trigger. (The tool once assumed all three, the first state diagram written
        /// to a real project failed on 'entry behavior'.) withStateTexts gives a
        /// project whose schema has been extended with them.
        /// </summary>
        public static SchemaInfo BaseSchema(string functionAlias = null, bool withStateTexts = false)
        {
            var info = new SchemaInfo();
            var function = new SchemaClass(SchemaConcepts.Function, functionAlias);
            function.Attributes.Add(new SchemaAttribute(SchemaConcepts.Description, null));
            info.Classes.Add(function);
            var exit = new SchemaClass(SchemaConcepts.Exit, null);
            exit.Attributes.Add(new SchemaAttribute(SchemaConcepts.Description, null));
            info.Classes.Add(exit);
            var state = new SchemaClass(SchemaConcepts.State, null);
            state.Attributes.Add(new SchemaAttribute(SchemaConcepts.Description, null));
            if (withStateTexts)
            {
                state.Attributes.Add(new SchemaAttribute(SchemaConcepts.EntryBehaviour, null));
                state.Attributes.Add(new SchemaAttribute(SchemaConcepts.ExitBehaviour, null));
            }
            info.Classes.Add(state);
            var transition = new SchemaClass(SchemaConcepts.Transition, null);
            transition.Attributes.Add(new SchemaAttribute(SchemaConcepts.Description, null));
            if (withStateTexts) transition.Attributes.Add(new SchemaAttribute(SchemaConcepts.Trigger, null));
            transition.Attributes.Add(new SchemaAttribute(SchemaConcepts.Guard, null));
            info.Classes.Add(transition);
            var domainSet = new SchemaClass(SchemaConcepts.DomainSet, null);
            domainSet.Attributes.Add(new SchemaAttribute(SchemaConcepts.Description, null));
            info.Classes.Add(domainSet);
            foreach (var relation in SchemaConcepts.Relations)
                info.Relations.Add(new SchemaRelation(relation, null));
            return info;
        }

        /// <summary>
        /// A snapshot of everything in the project, for comparing before and after
        /// (V-9).
        /// </summary>
        public string Snapshot()
        {
            var lines = new List<string>();
            foreach (var e in entities.OrderBy(e => e.Id, StringComparer.Ordinal))
            {
                lines.Add(e.Id + " " + e.ClassName + " '" + e.Name + "'");
                foreach (var a in e.Attributes.OrderBy(a => a.Key, StringComparer.Ordinal))
                    lines.Add("  " + a.Key + " = " + a.Value);
                if (e.StructureJson != null) lines.Add("  structure " + e.StructureJson);
            }
            foreach (var r in relationships)
                lines.Add(r.Source + " " + r.Relation + " " + r.Target);
            return string.Join("\n", lines);
        }

        private void RequireOpen()
        {
            if (!connected) throw new RepositoryException("not connected to a repository");
            if (!open) throw new RepositoryException("no project is open");
        }

        private void Writing()
        {
            RequireOpen();
            dirty = true;
            Writes++;
            if (FailAtWrite.HasValue && (Writes == FailAtWrite.Value || (StayFailed && Writes > FailAtWrite.Value)))
                throw new RepositoryException("the repository refused the change (induced failure at write " + Writes + ")");
        }

        private SchemaClass ClassOf(string className)
        {
            var found = schema.Classes.FirstOrDefault(c => string.Equals(string.IsNullOrEmpty(c.Alias) ? c.Name : c.Alias,
                className, StringComparison.OrdinalIgnoreCase));
            if (found == null) throw new RepositoryException("the project has no class '" + className + "'");
            return found;
        }

        private void RequireRelation(string relation)
        {
            if (!schema.Relations.Any(r => string.Equals(string.IsNullOrEmpty(r.Alias) ? r.Name : r.Alias, relation,
                StringComparison.OrdinalIgnoreCase)))
                throw new RepositoryException("the project has no relation '" + relation + "'");
        }

        private Entity Require(string id)
        {
            var found = entities.FirstOrDefault(e => e.Id == id);
            if (found == null) throw new RepositoryException("no entity with id '" + id + "'");
            return found;
        }

        private static EntityInfo Info(Entity e) { return new EntityInfo(e.Id, e.Name, e.ClassName); }

        public void Connect(string user, string password) { connected = true; }

        // The stand-in holds one model whatever project is opened; it keeps the names of the
        // projects that were created only so that creating one can be asked for and answered.
        private readonly List<string> projects = new List<string>();

        public bool ProjectExists(string name)
        {
            if (!connected) throw new RepositoryException("not connected to a repository");
            return projects.Contains(name);
        }

        public void CreateProject(string name)
        {
            if (!connected) throw new RepositoryException("not connected to a repository");
            if (string.IsNullOrWhiteSpace(name)) throw new RepositoryException("no project name was given");
            if (projects.Contains(name)) throw new RepositoryException("the repository already has a project named '" + name + "'");
            projects.Add(name);
            dirty = true;
        }

        public void OpenProject(string name)
        {
            if (!connected) throw new RepositoryException("not connected to a repository");
            if (string.IsNullOrWhiteSpace(name)) throw new RepositoryException("no project name was given");
            open = true;
        }

        public SchemaInfo ReadSchema()
        {
            RequireOpen();
            return schema;
        }

        public IReadOnlyList<EntityInfo> GetEntities(string className)
        {
            RequireOpen();
            ClassOf(className);
            return entities.Where(e => string.Equals(e.ClassName, className, StringComparison.OrdinalIgnoreCase)).Select(Info).ToList();
        }

        public EntityInfo FindEntity(string className, string name)
        {
            return GetEntities(className).FirstOrDefault(e => e.Name == name);
        }

        public EntityInfo GetEntity(string id)
        {
            RequireOpen();
            return Info(Require(id));
        }

        public string GetAttribute(string entityId, string attribute)
        {
            RequireOpen();
            string value;
            return Require(entityId).Attributes.TryGetValue(attribute, out value) ? value : null;
        }

        public IReadOnlyList<EntityInfo> GetTargets(string entityId, string relation)
        {
            RequireOpen();
            RequireRelation(relation);
            return relationships.Where(r => r.Source == entityId && string.Equals(r.Relation, relation, StringComparison.OrdinalIgnoreCase))
                .Select(r => Info(Require(r.Target))).ToList();
        }

        public string CreateEntity(string className, string name)
        {
            Writing();
            ClassOf(className);
            if (entities.Any(e => string.Equals(e.ClassName, className, StringComparison.OrdinalIgnoreCase) && e.Name == name))
                throw new RepositoryException("a " + className + " named '" + name + "' already exists");
            var entity = new Entity { Id = "E" + nextId++, Name = name, ClassName = className };
            entities.Add(entity);
            return entity.Id;
        }

        public void SetAttribute(string entityId, string attribute, string value)
        {
            Writing();
            var entity = Require(entityId);
            var owner = ClassOf(entity.ClassName);
            if (!owner.Attributes.Any(a => string.Equals(string.IsNullOrEmpty(a.Alias) ? a.Name : a.Alias, attribute,
                StringComparison.OrdinalIgnoreCase)))
                throw new RepositoryException("class '" + entity.ClassName + "' has no attribute '" + attribute + "'");
            if (value == null) entity.Attributes.Remove(attribute);
            else entity.Attributes[attribute] = value;
        }

        public void DeleteEntity(string entityId)
        {
            Writing();
            var entity = Require(entityId);
            entities.Remove(entity);
            relationships.RemoveAll(r => r.Source == entityId || r.Target == entityId);
        }

        public void CreateRelationship(string relation, string sourceId, string targetId)
        {
            Writing();
            RequireRelation(relation);
            Require(sourceId);
            Require(targetId);
            // as the real thing, word for word: GENESYS 2026 refused a second 'decomposed by' between the same two entities
            if (relationships.Any(r => r.Relation == relation && r.Source == sourceId && r.Target == targetId))
                throw new RepositoryException("The relationship is already defined.");
            relationships.Add(new Relationship { Relation = relation, Source = sourceId, Target = targetId });
        }

        public void DeleteRelationship(string relation, string sourceId, string targetId)
        {
            Writing();
            relationships.RemoveAll(r => r.Relation == relation && r.Source == sourceId && r.Target == targetId);
        }

        public Branch GetStructure(string functionId)
        {
            RequireOpen();
            var json = Require(functionId).StructureJson;
            return json == null ? null : WireJson.ReadBranch(Json.Read(json));
        }

        public void SetStructure(string functionId, Branch structure)
        {
            Writing();
            var entity = Require(functionId);
            if (structure != null)
            {
                var check = new ReferenceCheck(this, entity.Name);
                check.Walk(structure);
            }
            entity.StructureJson = structure == null ? null : Json.Write(WireJson.Write(structure), false);
        }

        private sealed class ReferenceCheck : StructureWalker
        {
            private readonly InMemoryGenesysRepository owner;
            private readonly string functionName;

            public ReferenceCheck(InMemoryGenesysRepository owner, string functionName)
            {
                this.owner = owner;
                this.functionName = functionName;
            }

            protected override void OnFunction(FunctionItem item) { owner.Require(item.FunctionId); }

            protected override void OnIterate(IterateItem item) { RequireDomainSet("Iterate", item.Domain); }
            protected override void OnReplicate(ReplicateItem item) { RequireDomainSet("Replicate", item.Domain); }

            /// <summary>
            /// As the real thing: adding an Iterate or Replicate with no DomainSet entity
            /// was refused by GENESYS 2026 (ArgumentNullException, parameter 'domainSet').
            /// </summary>
            private void RequireDomainSet(string construct, string domain)
            {
                var domainSets = owner.schema.Classes.FirstOrDefault(c => c.Name == SchemaConcepts.DomainSet);
                var className = domainSets == null ? null : string.IsNullOrEmpty(domainSets.Alias) ? domainSets.Name : domainSets.Alias;
                var found = className != null && !string.IsNullOrEmpty(domain) && owner.entities.Any(e =>
                    string.Equals(e.ClassName, className, StringComparison.OrdinalIgnoreCase)
                    && (e.Name == DomainSetNaming.EntityName(functionName, domain) || e.Name == domain));
                if (!found)
                    throw new RepositoryException("the " + construct + " over '" + domain + "' in '" + functionName
                        + "' has no DomainSet entity to run over (Value cannot be null. Parameter name: domainSet)");
            }
        }

        public void Dispose()
        {
            if (storePath != null && dirty)
            {
                Save();              // if this throws, dirty stays set and the failure is not mistaken for a save
                dirty = false;
            }
            connected = false;
            open = false;
        }
    }
}
