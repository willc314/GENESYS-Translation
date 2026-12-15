using System;
using System.Collections.Generic;
using System.IO;
using Pentateuch.Absyn.Changes;
using Pentateuch.Absyn.Schema;
using Pentateuch.Absyn.Serialization;
using Pentateuch.Absyn.Transport;

namespace Pentateuch.Genesys
{
    /// <summary>
    /// Serves the translator's requests: one JSON line in, one JSON line out, until
    /// "close" or end of input. Every failure becomes an error response, nothing
    /// that goes wrong while serving a request is allowed to escape and take the
    /// process, or GENESYS, down (NFR-2).
    /// </summary>
    public sealed class HostLoop
    {
        private readonly IGenesysRepository repository;
        private SchemaMap schema;

        public HostLoop(IGenesysRepository repository)
        {
            this.repository = repository;
        }

        public void Run(TextReader input, TextWriter output)
        {
            while (true)
            {
                Request request;
                try
                {
                    request = LineProtocol.ReadRequest(input);
                }
                catch (Exception ex)
                {
                    LineProtocol.Write(output, Response.Failure(0, "the request could not be read: " + ex.Message));
                    continue;
                }
                if (request == null) return;
                Response response;
                try
                {
                    response = Response.Success(request.Id, Serve(request));
                }
                catch (Exception ex)
                {
                    response = Response.Failure(request.Id, ex.Message);
                }
                LineProtocol.Write(output, response);
                if (request.Command == Commands.Close) return;
            }
        }

        private SchemaMap Schema()
        {
            return schema ?? (schema = new SchemaMap(repository.ReadSchema()));
        }

        private object Serve(Request request)
        {
            switch (request.Command)
            {
                case Commands.Connect:
                    repository.Connect(request.Argument("user"), request.Argument("password"));
                    return true;
                case Commands.ProjectExists:
                    return repository.ProjectExists(request.Argument("project"));
                case Commands.CreateProject:
                    repository.CreateProject(request.Argument("project"));
                    return true;
                case Commands.OpenProject:
                    repository.OpenProject(request.Argument("project"));
                    schema = null;
                    return true;
                case Commands.ReadSchema:
                    return WireJson.Write(repository.ReadSchema());
                case Commands.ReadBehaviour:
                    return WireJson.Write(new ModelReader(repository, Schema()).ReadBehaviour(request.Argument("function")));
                case Commands.ReadStateMachine:
                    return WireJson.Write(new ModelReader(repository, Schema()).ReadStateMachine(request.Argument("name")));
                case Commands.FindEntity:
                {
                    var map = Schema();
                    if (map.FindClass(request.Argument("class")) == null) return null;
                    var found = repository.FindEntity(map.ClassName(request.Argument("class")), request.Argument("name"));
                    return found != null ? found.Id : null;
                }
                case Commands.ApplyChanges:
                {
                    object changes;
                    request.Arguments.TryGetValue("changes", out changes);
                    var result = new ModelChangeExecutor(repository, Schema()).Apply(WireJson.ReadChangeSet(changes));
                    var created = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (var pair in result.CreatedIds) created[pair.Key] = pair.Value;
                    return new Dictionary<string, object>
                    {
                        { "applied", result.Applied }, { "count", result.Count }, { "error", result.Error },
                        { "rolledBack", result.RolledBack }, { "created", created }
                    };
                }
                case Commands.Close:
                    repository.Dispose();
                    return true;
                default:
                    throw new RepositoryException("unknown command '" + request.Command + "'");
            }
        }
    }
}
