using System;
using System.Collections.Generic;
using Pentateuch.Absyn.Behaviour;
using Pentateuch.Absyn.Schema;

namespace Pentateuch.Genesys
{
    /// <summary>
    /// An entity as the tool sees it: its id, its name and the class it belongs to.
    /// </summary>
    public sealed class EntityInfo
    {
        public EntityInfo(string id, string name, string className)
        {
            Id = id;
            Name = name;
            ClassName = className;
        }

        public string Id { get; }
        public string Name { get; }
        public string ClassName { get; }
    }

    public sealed class RepositoryException : Exception
    {
        public RepositoryException(string message) : base(message) { }
        public RepositoryException(string message, Exception inner) : base(message, inner) { }
    }

    /// <summary>
    /// What the tool needs from a GENESYS project, and nothing more. Target of the
    /// Adapter pattern: Vendor.VitechGenesysRepository adapts the Client API to it,
    /// Fake.InMemoryGenesysRepository stands in for it where there is no licence.
    /// Everything above this interface is written against it alone, which is what
    /// lets it be tested without GENESYS. Class, relation and attribute names
    /// passed in are the names the project uses (already resolved through
    /// SchemaMap, CM-2.2).
    /// </summary>
    public interface IGenesysRepository : IDisposable
    {
        /// <summary>CM-1.1.</summary>
        void Connect(string user, string password);
        /// <summary>Whether the repository has a project of that name.</summary>
        bool ProjectExists(string name);
        /// <summary>
        /// Makes a new, empty project on the repository's default schema. An error if
        /// the name is taken.
        /// </summary>
        void CreateProject(string name);
        /// <summary>CM-1.2.</summary>
        void OpenProject(string name);
        /// <summary>CM-2.1.</summary>
        SchemaInfo ReadSchema();

        IReadOnlyList<EntityInfo> GetEntities(string className);
        /// <summary>Null when there is none.</summary>
        EntityInfo FindEntity(string className, string name);
        EntityInfo GetEntity(string id);
        /// <summary>Null or empty when not set.</summary>
        string GetAttribute(string entityId, string attribute);
        IReadOnlyList<EntityInfo> GetTargets(string entityId, string relation);

        /// <summary>
        /// Creates an entity and returns its id. The assumption A-1 is that this is
        /// permitted.
        /// </summary>
        string CreateEntity(string className, string name);
        void SetAttribute(string entityId, string attribute, string value);
        void DeleteEntity(string entityId);
        void CreateRelationship(string relation, string sourceId, string targetId);
        void DeleteRelationship(string relation, string sourceId, string targetId);

        /// <summary>
        /// The constructs that sequence a function's children, null when it has none.
        /// Function nodes carry entity ids.
        /// </summary>
        Branch GetStructure(string functionId);
        void SetStructure(string functionId, Branch structure);
    }
}
