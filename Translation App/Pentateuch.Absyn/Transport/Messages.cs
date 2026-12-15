#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using Pentateuch.Absyn.Serialization;

namespace Pentateuch.Absyn.Transport
{
    /// <summary>
    /// The conversation between the two programs: one JSON object per line, a
    /// request from the translator and a response from the GENESYS host. Standard
    /// streams carry it (the fallback recorded under R-2), the message shapes do
    /// not depend on that choice.
    /// </summary>
    public static class Commands
    {
        public const string Connect = "connect";
        public const string ProjectExists = "project-exists";
        public const string CreateProject = "create-project";
        public const string OpenProject = "open-project";
        public const string ReadSchema = "read-schema";
        public const string ReadBehaviour = "read-behaviour";
        public const string ReadStateMachine = "read-state-machine";
        public const string FindEntity = "find-entity";
        public const string ApplyChanges = "apply-changes";
        public const string Close = "close";
    }

    public sealed class Request
    {
        public Request(int id, string command)
        {
            Id = id;
            Command = command;
            Arguments = new Dictionary<string, object>(StringComparer.Ordinal);
        }

        public int Id { get; }
        public string Command { get; }
        public Dictionary<string, object> Arguments { get; }

        public string Argument(string name)
        {
            object value;
            return Arguments.TryGetValue(name, out value) ? value as string : null;
        }
    }

    public sealed class Response
    {
        public Response(int id, bool ok, object result, string error)
        {
            Id = id;
            Ok = ok;
            Result = result;
            Error = error;
        }

        public int Id { get; }
        public bool Ok { get; }
        /// <summary>Parsed JSON, its shape depends on the command.</summary>
        public object Result { get; }
        public string Error { get; }

        public static Response Success(int id, object result) { return new Response(id, true, result, null); }
        public static Response Failure(int id, string error) { return new Response(id, false, null, error); }
    }

    public static class LineProtocol
    {
        public static void Write(TextWriter writer, Request request)
        {
            writer.WriteLine(Json.Write(new Dictionary<string, object>
            {
                { "id", request.Id }, { "command", request.Command }, { "arguments", request.Arguments }
            }, false));
            writer.Flush();
        }

        public static void Write(TextWriter writer, Response response)
        {
            writer.WriteLine(Json.Write(new Dictionary<string, object>
            {
                { "id", response.Id }, { "ok", response.Ok }, { "result", response.Result }, { "error", response.Error }
            }, false));
            writer.Flush();
        }

        /// <summary>Null at end of stream.</summary>
        public static Request ReadRequest(TextReader reader)
        {
            var line = NextLine(reader);
            if (line == null) return null;
            var map = JsonRead.Map(Json.Read(line));
            var request = new Request(JsonRead.Int(map, "id") ?? 0, JsonRead.Text(map, "command"));
            var arguments = JsonRead.Get(map, "arguments") as Dictionary<string, object>;
            if (arguments != null)
                foreach (var pair in arguments) request.Arguments[pair.Key] = pair.Value;
            return request;
        }

        /// <summary>Null at end of stream.</summary>
        public static Response ReadResponse(TextReader reader)
        {
            var line = NextLine(reader);
            if (line == null) return null;
            var map = JsonRead.Map(Json.Read(line));
            return new Response(JsonRead.Int(map, "id") ?? 0, JsonRead.Flag(map, "ok"), JsonRead.Get(map, "result"),
                JsonRead.Text(map, "error"));
        }

        private static string NextLine(TextReader reader)
        {
            string line;
            while ((line = reader.ReadLine()) != null)
                if (line.Trim().Length > 0) return line;
            return null;
        }
    }
}
