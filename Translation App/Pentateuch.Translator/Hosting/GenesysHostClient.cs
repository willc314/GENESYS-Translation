using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using Pentateuch.Absyn.Behaviour;
using Pentateuch.Absyn.Changes;
using Pentateuch.Absyn.Schema;
using Pentateuch.Absyn.Serialization;
using Pentateuch.Absyn.State;
using Pentateuch.Absyn.Transport;

namespace Pentateuch.Translator.Hosting
{
    public sealed class GenesysHostException : Exception
    {
        public GenesysHostException(string message) : base(message) { }
    }

    /// <summary>
    /// The translator's view of the GENESYS side: Pentateuch.Genesys.exe, started
    /// as a child process and spoken to in JSON lines over its standard streams
    /// (R-2). The two programs cannot be one: the GENESYS Client API needs .NET
    /// Framework 4.8 and this program needs modern .NET (C-1). Keeping the GENESYS
    /// side in its own process also means a failure here cannot take GENESYS down
    /// with it (NFR-2).
    /// </summary>
    public sealed class GenesysHostClient : IChangeExecutor, IModelIndex, IDisposable
    {
        private readonly TextWriter toHost;
        private readonly TextReader fromHost;
        private readonly Process process;
        private readonly IDisposable channel;
        private int nextId;

        /// <summary>
        /// Over streams already open: used by tests, and by anything that wants to
        /// supply the host itself.
        /// </summary>
        public GenesysHostClient(TextWriter toHost, TextReader fromHost)
        {
            this.toHost = toHost;
            this.fromHost = fromHost;
        }

        private GenesysHostClient(Process process) : this(process.StandardInput, process.StandardOutput)
        {
            this.process = process;
        }

        private GenesysHostClient(TextWriter toHost, TextReader fromHost, IDisposable channel) : this(toHost, fromHost)
        {
            this.channel = channel;
        }

        /// <summary>
        /// To a host that is already running and listening on a named pipe: the add-in
        /// inside GENESYS, which serves the project GENESYS has open. The requests and
        /// responses are the same JSON lines as over a child's streams.
        /// </summary>
        public static GenesysHostClient ConnectPipe(string pipeName, int timeoutMilliseconds = 10000)
        {
            var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
            try
            {
                pipe.Connect(timeoutMilliseconds);
            }
            catch (Exception ex)
            {
                pipe.Dispose();
                throw new GenesysHostException("could not reach GENESYS over the pipe '" + pipeName + "': " + ex.Message);
            }
            var encoding = new UTF8Encoding(false);
            return new GenesysHostClient(new StreamWriter(pipe, encoding) { AutoFlush = true }, new StreamReader(pipe, encoding), pipe);
        }

        /// <summary>
        /// Path to Pentateuch.Genesys.exe. For example --fake to run against the
        /// in-memory repository.
        /// </summary>
        public static GenesysHostClient Start(string hostPath, string arguments = "")
        {
            var info = new ProcessStartInfo(hostPath, arguments)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            Process started;
            try
            {
                started = Process.Start(info);
            }
            catch (Exception ex)
            {
                throw new GenesysHostException("could not start the GENESYS host at '" + hostPath + "': " + ex.Message);
            }
            if (started == null) throw new GenesysHostException("could not start the GENESYS host at '" + hostPath + "'");
            return new GenesysHostClient(started);
        }

        private object Call(string command, Action<Request> fill = null)
        {
            var request = new Request(++nextId, command);
            fill?.Invoke(request);
            Response response;
            try
            {
                LineProtocol.Write(toHost, request);
                response = LineProtocol.ReadResponse(fromHost);
            }
            catch (IOException ex)
            {
                throw new GenesysHostException("the GENESYS host stopped responding: " + ex.Message);
            }
            if (response == null) throw new GenesysHostException("the GENESYS host closed the connection during '" + command + "'");
            if (response.Id != request.Id) throw new GenesysHostException("the GENESYS host answered out of turn");
            if (!response.Ok) throw new GenesysHostException(response.Error ?? "the GENESYS host reported a failure");
            return response.Result;
        }

        /// <summary>CM-1.1.</summary>
        public void Connect(string user, string password)
        {
            Call(Commands.Connect, r => { r.Arguments["user"] = user; r.Arguments["password"] = password; });
        }

        public bool ProjectExists(string name)
        {
            return Call(Commands.ProjectExists, r => r.Arguments["project"] = name) as bool? ?? false;
        }

        /// <summary>Makes a new, empty project of that name.</summary>
        public void CreateProject(string name)
        {
            Call(Commands.CreateProject, r => r.Arguments["project"] = name);
        }

        /// <summary>CM-1.2.</summary>
        public void OpenProject(string name)
        {
            Call(Commands.OpenProject, r => r.Arguments["project"] = name);
        }

        /// <summary>CM-2.1.</summary>
        public SchemaInfo ReadSchema()
        {
            return WireJson.ReadSchema(Call(Commands.ReadSchema));
        }

        public BehaviourModel ReadBehaviour(string functionName)
        {
            return WireJson.ReadBehaviour(Call(Commands.ReadBehaviour, r => r.Arguments["function"] = functionName));
        }

        public StateMachineModel ReadStateMachine(string name)
        {
            return WireJson.ReadStateMachine(Call(Commands.ReadStateMachine, r => r.Arguments["name"] = name));
        }

        public string FindEntity(string conceptClass, string name)
        {
            return Call(Commands.FindEntity, r => { r.Arguments["class"] = conceptClass; r.Arguments["name"] = name; }) as string;
        }

        public ApplyResult Apply(ChangeSet changes)
        {
            var map = JsonRead.Map(Call(Commands.ApplyChanges, r => r.Arguments["changes"] = WireJson.Write(changes)));
            var result = new ApplyResult(JsonRead.Flag(map, "applied"), JsonRead.Int(map, "count") ?? 0,
                JsonRead.Text(map, "error"), JsonRead.Flag(map, "rolledBack"));
            var created = JsonRead.Get(map, "created") as Dictionary<string, object>;
            if (created != null)
                foreach (var pair in created) result.CreatedIds[pair.Key] = pair.Value as string;
            return result;
        }

        public void Dispose()
        {
            try { Call(Commands.Close); }
            catch (GenesysHostException) { }
            if (channel != null) channel.Dispose();
            if (process == null) return;
            if (!process.WaitForExit(5000))
            {
                try { process.Kill(); }
                catch (InvalidOperationException) { }
            }
            process.Dispose();
        }
    }
}
