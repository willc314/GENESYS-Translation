// Compiled only when GenesysInstallDir points at a GENESYS installation (see the
// project file). This is the one file in the solution that touches the vendor's API.
//
// STATUS: WRITTEN WITHOUT A COMPILER, AN INSTALLATION OR A LICENCE. It has never
// been built or run. Every member used is marked with where the knowledge of it
// comes from:
//
//   [guide]    appears in Vitech's "API Getting Started Guide" (2026), which shows
//              it in a code sample or names it in the text
//   [assumed]  inferred; the guide does not show it. Expect to correct these.
//
// The guide does not show which namespace each type lives in, how ClientModel is
// constructed, how to look an entity up by id, how to remove a relationship, how
// to enumerate the schema (classes, aliases), or anything at all about reading or
// writing a function's structure. Those are the parts to establish first on a
// licensed machine; Program --probe exercises the [guide] parts.
//
// Reading and writing a structure is no longer one of them: the calls were found
// by the probes beside this file and are in VitechStructure.cs, which marks each
// with whether it has been run against a repository or only compiled.
using System;
using System.Collections.Generic;
using System.Linq;
using Pentateuch.Absyn.Behaviour;
using Pentateuch.Absyn.Schema;
using Pentateuch.Genesys.StructureMapping;
using Vitech.Genesys.Client;       // [assumed] namespace of ClientModel, RepositoryConfiguration, IProject, IEntity, IFolder
using Vitech.Genesys.Common;        // [guide]   namespace of AvailabilityStatus; [assumed] for the credential types

namespace Pentateuch.Genesys.Vendor
{
    /// <summary>Adapter from the GENESYS Client API to IGenesysRepository.</summary>
    public sealed class VitechGenesysRepository : IGenesysRepository
    {
        private ClientModel client;
        private RepositoryConfiguration configuration;
        private IProject project;
        private readonly Dictionary<string, IEntity> byId = new Dictionary<string, IEntity>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> classById = new Dictionary<string, string>(StringComparer.Ordinal);
        // Set when the repository was attached to a project GENESYS already has open (the
        // in-GENESYS add-in): there is then no login of its own, and the open project is
        // the only one it serves.
        private readonly bool attached;

        public VitechGenesysRepository() { }

        private VitechGenesysRepository(IProject open)
        {
            attached = true;
            project = open;
        }

        /// <summary>
        /// Over the project GENESYS has open, as a script run inside GENESYS is given
        /// it. Connect and OpenProject then only check that the translator asked for
        /// this project, nothing logs in or out, and disposing leaves GENESYS's session
        /// alone.
        /// </summary>
        public static VitechGenesysRepository Attach(IProject open)
        {
            if (open == null) throw new RepositoryException("GENESYS has no project open");
            return new VitechGenesysRepository(open);
        }

        public void Connect(string user, string password)
        {
            if (attached) return;
            try
            {
                client = new ClientModel();                                              // [assumed] constructor
                configuration = client.GetKnownRepositories().LocalRepository;           // [guide]
                var credentials = new GenesysClientCredentials(user, password, AuthenticationType.GENESYS);   // [guide]
                configuration.Login(credentials);                                        // [guide]
                // No Status check here. Vitech's own samples go straight from Login to
                // GetRepository(), and Status reads Unknown immediately after a successful
                // login, so gating on Available rejects a working connection.
            }
            catch (RepositoryException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // The guide names FaultException<UserNotFoundFault>, FaultException<PasswordIncorrectFault>,
                // FaultException<InsufficientPrivilegesFault> and EndpointNotFoundException here.
                throw new RepositoryException("could not log in to the GENESYS repository: " + ex.Message, ex);
            }
        }

        public bool ProjectExists(string name)
        {
            if (attached) return string.Equals(name, project.Name, StringComparison.Ordinal);
            RequireConnected();
            try
            {
                return configuration.GetRepository().GetProject(name) != null;           // [verified] by --verify-project, 2026-12-01: false before the project is made, true after, false once removed
            }
            catch (Exception)
            {
                return false;                                                            // if it objects to an unknown name instead of answering null
            }
        }

        /// <summary>
        /// A new, empty project on the repository's default baseline schema. Both calls
        /// were found in the assembly and are [verified] by Program --verify-project
        /// (2026-12-01): the project was made, a second one of the same name was
        /// refused, its schema had every class and relation the translations need, and
        /// a structure written to it read back. A new project is not quite empty: it
        /// already holds one State, '_Exhibit System Context States'.
        /// </summary>
        public void CreateProject(string name)
        {
            if (attached) throw new RepositoryException("inside GENESYS, translations work on the open project '" + project.Name + "'; make new projects in GENESYS itself");
            RequireConnected();
            if (string.IsNullOrWhiteSpace(name)) throw new RepositoryException("no project name was given");
            try
            {
                var repository = configuration.GetRepository();                          // [probe]
                var schema = repository.GetDefaultBaselineSchema();                      // [verified]
                repository.CreateProject(schema, name);                                  // [verified]
            }
            catch (Exception ex)
            {
                throw new RepositoryException("could not create the project '" + name + "': " + ex.Message, ex);
            }
        }

        /// <summary>
        /// Removes a project, everything in it included. Only the live check uses this,
        /// on the project it made itself.
        /// </summary>
        internal void DeleteProject(string name)
        {
            RequireConnected();
            var found = configuration.GetRepository().GetProject(name);
            if (found == null) return;
            if (ReferenceEquals(found, project) || (project != null && found.Equals(project))) { project = null; byId.Clear(); classById.Clear(); }
            found.Delete();                                                              // [verified] IProject is IDelete; the project was gone afterwards
        }

        public void OpenProject(string name)
        {
            if (attached)
            {
                if (!string.Equals(name, project.Name, StringComparison.Ordinal))
                    throw new RepositoryException("GENESYS has the project '" + project.Name + "' open, not '" + name + "'");
                return;
            }
            RequireConnected();
            var repository = configuration.GetRepository();                              // [guide]
            project = repository.GetProject(name);                                       // [guide] (shown commented out)
            if (project == null) throw new RepositoryException("the repository has no project named '" + name + "'");
            byId.Clear();
            classById.Clear();
        }

        private void RequireConnected()
        {
            if (attached) return;
            if (configuration == null) throw new RepositoryException("not connected to a repository");
        }

        private IProject Project()
        {
            RequireConnected();
            if (project == null) throw new RepositoryException("no project is open");
            return project;
        }

        /// <summary>
        /// CM-2.1. A class is found through its definition id, which is the same in
        /// every project, and reported with the name this project shows it under: its
        /// alias when it has one, otherwise its current name. GetFolder with a name
        /// matches only what the project shows, so a lookup by the base name misses a
        /// class that has been aliased or renamed (C-7, V-13). Relations and
        /// attributes are still probed by their base names.
        /// </summary>
        public SchemaInfo ReadSchema()
        {
            var info = new SchemaInfo();
            foreach (var concept in SchemaConcepts.Classes)
            {
                var folder = Folder(concept);
                if (folder == null) continue;
                var shown = ShownName(concept);
                var schemaClass = new SchemaClass(concept, shown == null || SameName(shown, concept) ? null : shown);
                foreach (var attribute in new[] { SchemaConcepts.Description, SchemaConcepts.Trigger, SchemaConcepts.Guard,
                    SchemaConcepts.EntryBehaviour, SchemaConcepts.ExitBehaviour })
                    if (HasAttribute(folder, concept, attribute)) schemaClass.Attributes.Add(new SchemaAttribute(attribute, null));
                info.Classes.Add(schemaClass);
            }
            foreach (var relation in SchemaConcepts.Relations)
            {
                object definition;
                try { definition = Project().Schema.GetRelationDefinition(relation); }   // [guide]
                catch (Exception) { definition = null; }
                if (definition != null) info.Relations.Add(new SchemaRelation(relation, null));
            }
            return info;
        }

        private static bool SameName(string a, string b)
        {
            return a != null && b != null && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The definition id the Client API gives a class of the base schema, null for
        /// a class it has no constant for.
        /// </summary>
        private static Guid? DefinitionId(string concept)
        {
            var field = typeof(EntityDefinitionConstants).GetField(concept.Replace(" ", ""));
            if (field == null || field.FieldType != typeof(Guid)) return null;
            return (Guid)field.GetValue(null);
        }

        /// <summary>
        /// A text property of a definition, null when it has none of that name. Read
        /// by reflection because the guide does not say which interface declares Name
        /// and Alias.
        /// </summary>
        private static string DefinitionText(object definition, string property)
        {
            if (definition == null) return null;
            var found = definition.GetType().GetProperty(property);
            if (found == null) return null;
            try { return Convert.ToString(found.GetValue(definition, null)); }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// The name this project shows a class of the tool under, null when the schema
        /// does not define the class.
        /// </summary>
        private string ShownName(string concept)
        {
            var id = DefinitionId(concept);
            if (id == null) return null;
            try
            {
                var definition = Project().Schema.GetEntityDefinition(id.Value);
                if (definition == null) return null;
                var alias = DefinitionText(definition, "Alias");
                return string.IsNullOrEmpty(alias) ? DefinitionText(definition, "Name") : alias;
            }
            catch (RepositoryException) { throw; }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// The folder of a class, null when the project has none. The name may be the
        /// base name of a class the tool uses, its current name or its alias, and all
        /// three lead to the folder of the same definition. Any other name is looked
        /// up as the project shows it.
        /// </summary>
        private IFolder Folder(string className)
        {
            foreach (var concept in SchemaConcepts.Classes)
            {
                var id = DefinitionId(concept);
                if (id == null) continue;
                try
                {
                    var definition = Project().Schema.GetEntityDefinition(id.Value);
                    if (definition == null) continue;
                    if (!SameName(className, concept) && !SameName(className, DefinitionText(definition, "Name"))
                        && !SameName(className, DefinitionText(definition, "Alias"))) continue;
                    var byDefinition = Project().GetFolder(definition);
                    if (byDefinition != null) return byDefinition;
                }
                catch (RepositoryException) { throw; }
                catch (Exception) { }                                                    // fall through to the lookup by name
            }
            try { return Project().GetFolder(className); }                               // [guide]
            catch (RepositoryException) { throw; }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// Whether a class has an attribute. This used to answer yes to everything, and
        /// the first state diagram written to a real project failed on State's 'entry
        /// behavior', which the base schema does not have. Three sources, any of which
        /// is enough: - description: every class has it (the vendor's constants define
        /// it on Element, the root, written to a Function by the probe and by real
        /// translations), - the vendor's own table of base schema attributes,
        /// EntityAttributeDefinitionConstants, which has a field 'Transition_guard' and
        /// none for 'State_entryBehavior', 'State_exitBehavior' or
        /// 'Transition_trigger', - the project's schema itself, for an attribute a
        /// project has added.
        /// </summary>
        private static bool HasAttribute(IFolder folder, string concept, string attribute)
        {
            if (attribute == SchemaConcepts.Description) return true;                    // written and read back on Function and State by real translations (2026-11-30); [assumed] on the rest
            var words = attribute.Split(' ');
            var field = concept + "_" + words[0] + string.Concat(words.Skip(1).Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1)));
            if (typeof(EntityAttributeDefinitionConstants).GetField(field) != null) return true;   // read from the assembly, no repository involved; 'guard' found this way was then written to real Transitions
            try
            {
                return folder.GetEntityDefinition().GetAttributeDefinition(attribute) != null;   // [reflection] never called against a repository
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string IdOf(IEntity entity)
        {
            return entity.Id.ToString();                                                 // [guide] IEntity.Id
        }

        private EntityInfo Remember(IEntity entity, string className)
        {
            var id = IdOf(entity);
            byId[id] = entity;
            if (!string.IsNullOrEmpty(className)) classById[id] = className;
            return new EntityInfo(id, entity.Name, className);                           // [guide] IEntity.Name
        }

        private IEntity Require(string id)
        {
            IEntity entity;
            if (byId.TryGetValue(id, out entity)) return entity;
            Guid guid;
            if (Guid.TryParse(id, out guid))
            {
                try { entity = Project().GetEntity(guid); }                      // [reflection] IProject.GetEntity(Guid); this or the search below works, the runs do not say which
                catch (RepositoryException) { throw; }
                catch (Exception) { entity = null; }                             // if it objects to an id it does not know, fall back to the search
                if (entity != null)
                {
                    byId[id] = entity;
                    return entity;
                }
            }
            // the way that is known to work: search the classes the tool uses
            foreach (var concept in SchemaConcepts.Classes)
            {
                foreach (var candidate in GetEntities(concept))
                    if (candidate.Id == id) return byId[id];
            }
            throw new RepositoryException("no entity with id '" + id + "'");
        }

        public IReadOnlyList<EntityInfo> GetEntities(string className)
        {
            var folder = Folder(className);
            if (folder == null) throw new RepositoryException("the project has no class '" + className + "'");
            return folder.GetEntities().Select(e => Remember(e, className)).ToList();    // [guide]
        }

        public EntityInfo FindEntity(string className, string name)
        {
            return GetEntities(className).FirstOrDefault(e => e.Name == name);
        }

        public EntityInfo GetEntity(string id)
        {
            var entity = Require(id);
            return new EntityInfo(id, entity.Name, ClassOf(id, entity));
        }

        /// <summary>
        /// The class of an entity. The change executor needs it to find the attributes
        /// of an entity it did not create itself, which is every entity on a second
        /// run, an empty answer there makes the whole set fail. Known already when the
        /// entity was found through its class, otherwise taken from its definition id.
        /// </summary>
        private string ClassOf(string id, IEntity entity)
        {
            string known;
            if (classById.TryGetValue(id, out known)) return known;
            known = ConceptOf(entity);
            if (known == null) return "";
            classById[id] = known;
            return known;
        }

        /// <summary>
        /// The schema concept an entity is an instance of, or null for a class the tool
        /// does not use.
        /// </summary>
        public static string ConceptOf(IEntity entity)
        {
            try
            {
                var definition = entity.EntityDefinitionId;                               // [reflection]; a second run passed through here or through the cache above, it does not say which
                if (definition == EntityDefinitionConstants.Function) return SchemaConcepts.Function;           // [probe] .Function; the rest [reflection]
                if (definition == EntityDefinitionConstants.Exit) return SchemaConcepts.Exit;
                if (definition == EntityDefinitionConstants.State) return SchemaConcepts.State;
                if (definition == EntityDefinitionConstants.Transition) return SchemaConcepts.Transition;
                if (definition == EntityDefinitionConstants.DomainSet) return SchemaConcepts.DomainSet;
            }
            catch (Exception)
            {
                // an entity that cannot say what it is counts as one the tool does not use
            }
            return null;
        }

        public string GetAttribute(string entityId, string attribute)
        {
            var entity = Require(entityId);
            if (Slot(entity, attribute) == null) return null;                            // an attribute the class does not have has no value
            return entity.GetAttributeValueString(attribute);                            // [guide]
        }

        public IReadOnlyList<EntityInfo> GetTargets(string entityId, string relation)
        {
            return Require(entityId).GetRelationshipTargets(relation)                    // [guide] IEnumerable<IEntity>
                .Select(e => Remember(e, "")).ToList();
        }

        public string CreateEntity(string className, string name)
        {
            var folder = Folder(className);
            var entity = Project().CreateEntity(folder, name);                           // [guide]
            return Remember(entity, className).Id;
        }

        public void SetAttribute(string entityId, string attribute, string value)
        {
            var entity = Require(entityId);
            var slot = Slot(entity, attribute);
            if (slot == null)
                throw new RepositoryException("'" + entity.Name + "' has no attribute '" + attribute + "': the class it belongs to does not define one");
            var type = slot.AttributeDefinition.DataType;                                // [guide] DataTypeDefinition
            object converted;
            if (!type.TryConvertValue(value ?? "", out converted))                       // [guide]
                throw new RepositoryException("'" + value + "' is not a valid value for attribute '" + attribute + "'");
            slot.SetValue(converted);                                                    // [guide]
            entity.Update();                                                             // [guide] required to save
        }

        /// <summary>
        /// The attribute of an entity, or null when its class has none of that name.
        /// Asking for 'entry behavior' on a State gave nothing back and the next line
        /// failed with 'Object reference not set to an instance of an object'.
        /// </summary>
        private static IEntityAttributeValue Slot(IEntity entity, string attribute)
        {
            try { return entity.Attributes[attribute]; }                                 // [guide] IEntityAttributeValue
            catch (Exception) { return null; }
        }

        public void DeleteEntity(string entityId)
        {
            Require(entityId).Delete();                                                  // [guide] named in the text, no sample
            byId.Remove(entityId);
            classById.Remove(entityId);
        }

        public void CreateRelationship(string relation, string sourceId, string targetId)
        {
            var definition = Project().Schema.GetRelationDefinition(relation);           // [guide]
            Project().CreateRelationship(definition, Require(sourceId), Require(targetId));   // [guide]
        }

        public void DeleteRelationship(string relation, string sourceId, string targetId)
        {
            // The guide shows no way to remove a relationship; these two members were found in
            // the assembly. The change executor needs this only to undo a relationship it added
            // between two entities that both existed before: one to an entity it created goes
            // with that entity.
            var definition = Project().Schema.GetRelationDefinition(relation);           // [guide]
            var relationship = Require(sourceId).GetRelationship(definition, Require(targetId));   // [verified] by --verify-structure, 2026-11-30: removed, both entities left
            if (relationship == null) return;
            var refused = Project().DeleteRelationships(new[] { relationship });         // [verified]
            if (refused != null && refused.Count > 0)
                throw new RepositoryException("GENESYS refused to remove the relationship '" + relation + "': " + refused[0].Item2);
        }

        // Reading and writing a function's behaviour structure. The vendor calls are in
        // VitechStructure.cs, each marked with how it is known; what the tree means is in
        // StructureMapping\, which is checked without a licence.

        public Branch GetStructure(string functionId)
        {
            var entity = Require(functionId);
            try
            {
                var structure = entity.GetStructure();                               // [probe] null unless the entity is a ProcessingUnit
                if (structure == null) return null;
                var main = VitechStructure.Read(structure);
                // a Function that was never decomposed already has a structure, with an empty main branch
                if (main == null || main.Children.Count == 0) return null;
                return GenesysStructureReader.ToBranch(main, entity.Name);
            }
            catch (RepositoryException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new RepositoryException("could not read the structure of '" + entity.Name + "': " + ex.Message, ex);
            }
        }

        public void SetStructure(string functionId, Branch structure)
        {
            var entity = Require(functionId);
            try
            {
                var target = entity.GetStructure();                                  // [probe]
                if (target == null)
                    throw new RepositoryException("'" + entity.Name + "' cannot be given a structure: in GENESYS only a ProcessingUnit, such as a Function, has one");
                VitechStructure.Clear(target);
                if (structure == null) return;
                GenesysStructureWriter.Write(structure, VitechStructure.Target(target, entity, Project(), Require));
            }
            catch (RepositoryException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new RepositoryException("could not write the structure of '" + entity.Name + "': " + ex.GetType().Name + ": " + ex.Message, ex);
            }
        }

        public void Dispose()
        {
            if (attached)
            {
                // the session and the project belong to GENESYS
                project = null;
                byId.Clear();
                classById.Clear();
                return;
            }
            try
            {
                if (configuration != null) configuration.Logout();                       // [guide]
            }
            catch (Exception)
            {
                // logging out is best effort
            }
            configuration = null;
            project = null;
            var disposable = client as IDisposable;                                      // [guide] "use the Dispose() method", object unnamed
            if (disposable != null) disposable.Dispose();
            client = null;
        }
    }
}
