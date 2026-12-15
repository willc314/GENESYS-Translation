using System.Collections.Generic;
using Pentateuch.Absyn.Behaviour;
using Pentateuch.Absyn.Schema;
using Pentateuch.Genesys;

namespace Pentateuch.GenesysAddin
{
    /// <summary>
    /// The repository as the panel and the pipe host use it: every call is carried
    /// to the GENESYS thread (ApiThread), whichever thread makes it. Dispose does
    /// nothing. The host loop disposes its repository when a translation ends, but
    /// the panel runs many translations on one repository and is the one to let it
    /// go, when it closes.
    /// </summary>
    public sealed class ThreadBoundRepository : IGenesysRepository
    {
        private readonly IGenesysRepository inner;
        private readonly ApiThread thread;

        public ThreadBoundRepository(IGenesysRepository inner, ApiThread thread)
        {
            this.inner = inner;
            this.thread = thread;
        }

        public void Connect(string user, string password) { thread.Invoke(() => inner.Connect(user, password)); }
        public bool ProjectExists(string name) { return thread.Invoke(() => inner.ProjectExists(name)); }
        public void CreateProject(string name) { thread.Invoke(() => inner.CreateProject(name)); }
        public void OpenProject(string name) { thread.Invoke(() => inner.OpenProject(name)); }
        public SchemaInfo ReadSchema() { return thread.Invoke(() => inner.ReadSchema()); }
        public IReadOnlyList<EntityInfo> GetEntities(string className) { return thread.Invoke(() => inner.GetEntities(className)); }
        public EntityInfo FindEntity(string className, string name) { return thread.Invoke(() => inner.FindEntity(className, name)); }
        public EntityInfo GetEntity(string id) { return thread.Invoke(() => inner.GetEntity(id)); }
        public string GetAttribute(string entityId, string attribute) { return thread.Invoke(() => inner.GetAttribute(entityId, attribute)); }
        public IReadOnlyList<EntityInfo> GetTargets(string entityId, string relation) { return thread.Invoke(() => inner.GetTargets(entityId, relation)); }
        public string CreateEntity(string className, string name) { return thread.Invoke(() => inner.CreateEntity(className, name)); }
        public void SetAttribute(string entityId, string attribute, string value) { thread.Invoke(() => inner.SetAttribute(entityId, attribute, value)); }
        public void DeleteEntity(string entityId) { thread.Invoke(() => inner.DeleteEntity(entityId)); }
        public void CreateRelationship(string relation, string sourceId, string targetId) { thread.Invoke(() => inner.CreateRelationship(relation, sourceId, targetId)); }
        public void DeleteRelationship(string relation, string sourceId, string targetId) { thread.Invoke(() => inner.DeleteRelationship(relation, sourceId, targetId)); }
        public Branch GetStructure(string functionId) { return thread.Invoke(() => inner.GetStructure(functionId)); }
        public void SetStructure(string functionId, Branch structure) { thread.Invoke(() => inner.SetStructure(functionId, structure)); }

        public void Dispose() { }
    }
}
