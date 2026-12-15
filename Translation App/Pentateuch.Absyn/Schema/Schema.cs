#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pentateuch.Absyn.Schema
{
    /// <summary>
    /// The names this tool uses for the parts of the GENESYS schema it touches.
    /// They are the names in the base schema, a project may show any of them under
    /// an alias (C-7), so nothing addresses the model by these strings directly:
    /// they are looked up in a SchemaMap built from the project (CM-2).
    /// </summary>
    public static class SchemaConcepts
    {
        public const string Function = "Function";
        public const string Exit = "Exit";
        public const string State = "State";
        public const string Transition = "Transition";
        /// <summary>
        /// What an Iterate or a Replicate runs over. GENESYS refuses either construct
        /// without one (observed: ArgumentNullException for 'domainSet'), so it is an
        /// entity the tool has to create, not an optional label.
        /// </summary>
        public const string DomainSet = "DomainSet";

        public const string DecomposedBy = "decomposed by";
        public const string ExitsBy = "exits by";
        /// <summary>From a State to the Transitions entering it.</summary>
        public const string EnteredBy = "entered by";
        /// <summary>From a State to the Transitions leaving it.</summary>
        public const string ExitedBy = "exited by";

        public const string Description = "description";
        public const string Trigger = "trigger";
        public const string Guard = "guard";
        public const string EntryBehaviour = "entry behavior";
        public const string ExitBehaviour = "exit behavior";

        public static readonly string[] Classes = { Function, Exit, State, Transition, DomainSet };
        public static readonly string[] Relations = { DecomposedBy, ExitsBy, EnteredBy, ExitedBy };
    }

    public sealed class SchemaClass
    {
        public SchemaClass(string name, string alias)
        {
            Name = name;
            Alias = alias;
            Attributes = new List<SchemaAttribute>();
        }

        /// <summary>Name in the base schema.</summary>
        public string Name { get; }
        /// <summary>
        /// Name this project shows it under, null or equal to Name when not aliased.
        /// </summary>
        public string Alias { get; }
        public List<SchemaAttribute> Attributes { get; }
    }

    public sealed class SchemaAttribute
    {
        public SchemaAttribute(string name, string alias)
        {
            Name = name;
            Alias = alias;
        }

        public string Name { get; }
        public string Alias { get; }
    }

    public sealed class SchemaRelation
    {
        public SchemaRelation(string name, string alias)
        {
            Name = name;
            Alias = alias;
        }

        public string Name { get; }
        public string Alias { get; }
    }

    /// <summary>The schema as the project reports it at run time (CM-2.1).</summary>
    public sealed class SchemaInfo
    {
        public SchemaInfo()
        {
            Classes = new List<SchemaClass>();
            Relations = new List<SchemaRelation>();
        }

        public List<SchemaClass> Classes { get; }
        public List<SchemaRelation> Relations { get; }
    }

    public sealed class SchemaException : Exception
    {
        public SchemaException(string message) : base(message) { }
    }

    /// <summary>
    /// Resolves the tool's names against what the project's schema reports
    /// (CM-2.2). A concept is found under its base name or under its alias,
    /// whichever the project uses, and the answer is the name the project addresses
    /// it by.
    /// </summary>
    public sealed class SchemaMap
    {
        private readonly SchemaInfo schema;

        public SchemaMap(SchemaInfo schema)
        {
            this.schema = schema ?? throw new ArgumentNullException(nameof(schema));
        }

        private static bool Same(string a, string b)
        {
            return a != null && b != null && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        public SchemaClass FindClass(string concept)
        {
            return schema.Classes.FirstOrDefault(c => Same(c.Name, concept))
                ?? schema.Classes.FirstOrDefault(c => Same(c.Alias, concept));
        }

        /// <summary>The name to address the class by in this project.</summary>
        public string ClassName(string concept)
        {
            var found = FindClass(concept);
            if (found == null)
                throw new SchemaException("The project schema has no class for '" + concept + "'.");
            return string.IsNullOrEmpty(found.Alias) ? found.Name : found.Alias;
        }

        public string RelationName(string concept)
        {
            var found = schema.Relations.FirstOrDefault(r => Same(r.Name, concept))
                ?? schema.Relations.FirstOrDefault(r => Same(r.Alias, concept));
            if (found == null)
                throw new SchemaException("The project schema has no relation for '" + concept + "'.");
            return string.IsNullOrEmpty(found.Alias) ? found.Name : found.Alias;
        }

        public string AttributeName(string classConcept, string attributeConcept)
        {
            var owner = FindClass(classConcept);
            if (owner == null)
                throw new SchemaException("The project schema has no class for '" + classConcept + "'.");
            var found = owner.Attributes.FirstOrDefault(a => Same(a.Name, attributeConcept))
                ?? owner.Attributes.FirstOrDefault(a => Same(a.Alias, attributeConcept));
            if (found == null)
                throw new SchemaException("Class '" + owner.Name + "' has no attribute for '" + attributeConcept + "'.");
            return string.IsNullOrEmpty(found.Alias) ? found.Name : found.Alias;
        }

        /// <summary>
        /// Whether the class has the attribute in this project. Asks, does not throw.
        /// </summary>
        public bool HasAttribute(string classConcept, string attributeConcept)
        {
            var owner = FindClass(classConcept);
            return owner != null && owner.Attributes.Any(a => Same(a.Name, attributeConcept) || Same(a.Alias, attributeConcept));
        }

        /// <summary>
        /// What the translations need that this project's schema does not offer (A-4).
        /// </summary>
        public List<string> Missing()
        {
            var missing = new List<string>();
            foreach (var c in SchemaConcepts.Classes)
                if (FindClass(c) == null) missing.Add("class " + c);
            foreach (var r in SchemaConcepts.Relations)
                if (!schema.Relations.Any(x => Same(x.Name, r) || Same(x.Alias, r))) missing.Add("relation " + r);
            return missing;
        }
    }
}
