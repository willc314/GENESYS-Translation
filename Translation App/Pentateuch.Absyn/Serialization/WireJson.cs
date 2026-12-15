#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Pentateuch.Absyn.Behaviour;
using Pentateuch.Absyn.Changes;
using Pentateuch.Absyn.Schema;
using Pentateuch.Absyn.State;

namespace Pentateuch.Absyn.Serialization
{
    using Map = Dictionary<string, object>;

    /// <summary>
    /// What crosses between the translator and the GENESYS host, as the parsed JSON
    /// a message carries (R-2). Behaviour models and structures are written and read
    /// by ModelJson, so there is one JSON shape for them and the four branch kinds
    /// survive the crossing. State machines, change sets and schemas, which
    /// ModelJson does not know, are shaped here.
    /// </summary>
    public static class WireJson
    {
        // -- behaviour ----------------------------------------------------------------

        private const string CarrierId = "structure";

        public static object Write(BehaviourModel model)
        {
            return Json.Read(ModelJson.WriteModel(model, false));
        }

        public static BehaviourModel ReadBehaviour(object value)
        {
            return ModelJson.ReadModel(Json.Write(JsonRead.Map(Require(value, "a behaviour model")), false));
        }

        /// <summary>
        /// A structure on its own, which is always the root branch of a function.
        /// ModelJson writes whole models only, so the branch crosses as the
        /// decomposition of a function made to carry it.
        /// </summary>
        public static object Write(Branch branch)
        {
            if (branch == null) return null;
            var root = branch as StructureBranch;
            if (root == null)
                throw new JsonException("a structure starts at a structure branch, not a " + branch.Kind + " branch");
            var carrier = new BehaviourModel();
            carrier.Add(new FunctionDefinition(CarrierId) { Decomposition = root });
            var functions = JsonRead.List(JsonRead.Get(JsonRead.Map(Write(carrier)), "functions"));
            return JsonRead.Get(JsonRead.Map(functions[0]), "decomposition");
        }

        public static StructureBranch ReadBranch(object value)
        {
            if (value == null) return null;
            var carrier = new Map
            {
                { "functions", new List<object> { new Map { { "id", CarrierId }, { "decomposition", Require(value, "a structure") } } } }
            };
            var decomposition = ReadBehaviour(carrier).Functions[0].Decomposition;
            if (decomposition == null) throw new JsonException("expected a structure");
            return decomposition;
        }

        private static object Require(object value, string what)
        {
            if (!(value is Map)) throw new JsonException("expected " + what);
            return value;
        }

        // -- state machines -----------------------------------------------------------

        public static object Write(StateMachineModel machine)
        {
            return new Map
            {
                { "name", machine.Name },
                { "states", machine.States.Select(s => (object)new Map
                    {
                        { "id", s.Id }, { "name", s.Name }, { "entry", s.EntryBehaviour }, { "exit", s.ExitBehaviour },
                        { "initial", s.IsInitial }, { "final", s.IsFinal }, { "description", s.Description }
                    }).ToList() },
                { "transitions", machine.Transitions.Select(t => (object)new Map
                    {
                        { "id", t.Id }, { "name", t.Name }, { "from", t.SourceStateId }, { "to", t.TargetStateId },
                        { "trigger", t.Trigger }, { "guard", t.Guard }, { "effect", t.Effect }
                    }).ToList() }
            };
        }

        public static StateMachineModel ReadStateMachine(object value)
        {
            var map = JsonRead.Map(Require(value, "an object"));
            var machine = new StateMachineModel(JsonRead.Text(map, "name"));
            foreach (var s in JsonRead.List(JsonRead.Get(map, "states")).Select(JsonRead.Map))
                machine.States.Add(new StateNode(JsonRead.Text(s, "id"), JsonRead.Text(s, "name"))
                {
                    EntryBehaviour = JsonRead.Text(s, "entry"),
                    ExitBehaviour = JsonRead.Text(s, "exit"),
                    IsInitial = JsonRead.Flag(s, "initial"),
                    IsFinal = JsonRead.Flag(s, "final"),
                    Description = JsonRead.Text(s, "description")
                });
            foreach (var t in JsonRead.List(JsonRead.Get(map, "transitions")).Select(JsonRead.Map))
                machine.Transitions.Add(new TransitionEdge(JsonRead.Text(t, "id"), JsonRead.Text(t, "from"), JsonRead.Text(t, "to"))
                {
                    Name = JsonRead.Text(t, "name"),
                    Trigger = JsonRead.Text(t, "trigger"),
                    Guard = JsonRead.Text(t, "guard"),
                    Effect = JsonRead.Text(t, "effect")
                });
            return machine;
        }

        // -- change sets --------------------------------------------------------------

        private sealed class ChangeWriter : IChangeVisitor<object>
        {
            public object Visit(CreateEntity c)
            {
                return new Map { { "op", "create-entity" }, { "key", c.Key }, { "class", c.ConceptClass }, { "name", c.Name } };
            }

            public object Visit(SetAttribute c)
            {
                return new Map { { "op", "set-attribute" }, { "entity", c.Entity.ToString() }, { "attribute", c.Attribute },
                    { "value", c.Value }, { "label", c.EntityLabel } };
            }

            public object Visit(DeleteEntity c)
            {
                return new Map { { "op", "delete-entity" }, { "entity", c.Entity.ToString() }, { "label", c.EntityLabel } };
            }

            public object Visit(CreateRelationship c)
            {
                return new Map { { "op", "create-relationship" }, { "relation", c.Relation }, { "source", c.Source.ToString() },
                    { "target", c.Target.ToString() }, { "label", c.Label } };
            }

            public object Visit(DeleteRelationship c)
            {
                return new Map { { "op", "delete-relationship" }, { "relation", c.Relation }, { "source", c.Source.ToString() },
                    { "target", c.Target.ToString() }, { "label", c.Label } };
            }

            public object Visit(SetStructure c)
            {
                return new Map { { "op", "set-structure" }, { "function", c.Function.ToString() },
                    { "structure", Write(c.Structure) }, { "label", c.FunctionLabel } };
            }

            public object Visit(WriteFile c)
            {
                return new Map { { "op", "write-file" }, { "path", c.RelativePath }, { "content", c.Content }, { "overwrites", c.Overwrites } };
            }

            public object Visit(DeleteFile c)
            {
                return new Map { { "op", "delete-file" }, { "path", c.RelativePath } };
            }
        }

        public static object Write(ChangeSet set)
        {
            var writer = new ChangeWriter();
            return new Map { { "title", set.Title }, { "changes", set.Changes.Select(c => c.Accept(writer)).ToList() } };
        }

        public static ChangeSet ReadChangeSet(object value)
        {
            var map = JsonRead.Map(Require(value, "an object"));
            var set = new ChangeSet(JsonRead.Text(map, "title"));
            foreach (var c in JsonRead.List(JsonRead.Get(map, "changes")).Select(JsonRead.Map))
            {
                var op = JsonRead.Text(c, "op");
                switch (op)
                {
                    case "create-entity":
                        set.Changes.Add(new CreateEntity(JsonRead.Text(c, "key"), JsonRead.Text(c, "class"), JsonRead.Text(c, "name")));
                        break;
                    case "set-attribute":
                        set.Changes.Add(new SetAttribute(EntityRef.Parse(JsonRead.Text(c, "entity")), JsonRead.Text(c, "attribute"),
                            JsonRead.Text(c, "value"), JsonRead.Text(c, "label")));
                        break;
                    case "delete-entity":
                        set.Changes.Add(new DeleteEntity(EntityRef.Parse(JsonRead.Text(c, "entity")), JsonRead.Text(c, "label")));
                        break;
                    case "create-relationship":
                        set.Changes.Add(new CreateRelationship(JsonRead.Text(c, "relation"), EntityRef.Parse(JsonRead.Text(c, "source")),
                            EntityRef.Parse(JsonRead.Text(c, "target")), JsonRead.Text(c, "label")));
                        break;
                    case "delete-relationship":
                        set.Changes.Add(new DeleteRelationship(JsonRead.Text(c, "relation"), EntityRef.Parse(JsonRead.Text(c, "source")),
                            EntityRef.Parse(JsonRead.Text(c, "target")), JsonRead.Text(c, "label")));
                        break;
                    case "set-structure":
                        set.Changes.Add(new SetStructure(EntityRef.Parse(JsonRead.Text(c, "function")),
                            ReadBranch(JsonRead.Get(c, "structure")), JsonRead.Text(c, "label")));
                        break;
                    case "write-file":
                        set.Changes.Add(new WriteFile(JsonRead.Text(c, "path"), JsonRead.Text(c, "content"), JsonRead.Flag(c, "overwrites")));
                        break;
                    case "delete-file":
                        set.Changes.Add(new DeleteFile(JsonRead.Text(c, "path")));
                        break;
                    default:
                        throw new JsonException("unknown change '" + op + "'");
                }
            }
            return set;
        }

        // -- schema -------------------------------------------------------------------

        public static object Write(SchemaInfo schema)
        {
            return new Map
            {
                { "classes", schema.Classes.Select(c => (object)new Map
                    {
                        { "name", c.Name }, { "alias", c.Alias },
                        { "attributes", c.Attributes.Select(a => (object)new Map { { "name", a.Name }, { "alias", a.Alias } }).ToList() }
                    }).ToList() },
                { "relations", schema.Relations.Select(r => (object)new Map { { "name", r.Name }, { "alias", r.Alias } }).ToList() }
            };
        }

        public static SchemaInfo ReadSchema(object value)
        {
            var map = JsonRead.Map(Require(value, "an object"));
            var schema = new SchemaInfo();
            foreach (var c in JsonRead.List(JsonRead.Get(map, "classes")).Select(JsonRead.Map))
            {
                var cls = new SchemaClass(JsonRead.Text(c, "name"), JsonRead.Text(c, "alias"));
                foreach (var a in JsonRead.List(JsonRead.Get(c, "attributes")).Select(JsonRead.Map))
                    cls.Attributes.Add(new SchemaAttribute(JsonRead.Text(a, "name"), JsonRead.Text(a, "alias")));
                schema.Classes.Add(cls);
            }
            foreach (var r in JsonRead.List(JsonRead.Get(map, "relations")).Select(JsonRead.Map))
                schema.Relations.Add(new SchemaRelation(JsonRead.Text(r, "name"), JsonRead.Text(r, "alias")));
            return schema;
        }
    }
}
