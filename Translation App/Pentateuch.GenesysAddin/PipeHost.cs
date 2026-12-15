using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Pentateuch.Genesys;

namespace Pentateuch.GenesysAddin
{
    /// <summary>
    /// Serves one translation's requests from inside GENESYS: the translator,
    /// started with --host-pipe NAME, connects to this pipe and speaks to it
    /// exactly as it speaks to Pentateuch.Genesys.exe over standard streams, and
    /// the same HostLoop answers it. Only the current Windows user can connect, and
    /// nothing from another machine.
    /// </summary>
    public sealed class PipeHost : IDisposable
    {
        private readonly NamedPipeServerStream pipe;
        private readonly Thread thread;
        private readonly IGenesysRepository repository;

        public PipeHost(IGenesysRepository repository)
        {
            this.repository = repository;
            Name = "pentateuch-" + System.Diagnostics.Process.GetCurrentProcess().Id + "-" + Guid.NewGuid().ToString("N");
            var security = new PipeSecurity();
            security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
            pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 0, 0, security);
            thread = new Thread(Serve) { IsBackground = true, Name = "Pentateuch pipe host" };
            thread.Start();
        }

        /// <summary>The name to pass the translator as --host-pipe.</summary>
        public string Name { get; private set; }

        /// <summary>
        /// Set if serving stopped on a failure of its own, not one of a request (those
        /// go back to the translator).
        /// </summary>
        public Exception Failure { get; private set; }

        private void Serve()
        {
            try
            {
                pipe.WaitForConnection();
                var encoding = new UTF8Encoding(false);
                var reader = new StreamReader(pipe, encoding);
                var writer = new StreamWriter(pipe, encoding) { AutoFlush = true };
                new HostLoop(repository).Run(reader, writer);
            }
            catch (ObjectDisposedException)
            {
                // closed before or while the translator was connected: the run is over
            }
            catch (IOException)
            {
                // the translator went away mid-conversation; it reports that itself
            }
            catch (Exception ex)
            {
                Failure = ex;
            }
        }

        public void Dispose()
        {
            // If the translator never connected (it stopped on bad arguments, say), the
            // serving thread is still waiting for it. Connect and leave at once, which it
            // reads as the end of the conversation.
            if (!pipe.IsConnected)
            {
                try
                {
                    using (var nobody = new NamedPipeClientStream(".", Name, PipeDirection.InOut))
                        nobody.Connect(500);
                }
                catch (Exception) { }
            }
            try { pipe.Dispose(); }
            catch (Exception) { }
            thread.Join(2000);
        }
    }
}
