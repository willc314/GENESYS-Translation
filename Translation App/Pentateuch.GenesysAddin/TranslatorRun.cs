using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Pentateuch.GenesysAddin
{
    /// <summary>
    /// One run of Pentateuch.Translator.exe, started with the arguments the panel
    /// built and a --host-pipe to a PipeHost. Its output is passed on as it comes.
    /// When it asks a yes or no question (whether to apply the proposed changes, or
    /// to make a project), Question is raised and the run waits for Answer, which
    /// is how review before writing (CM-3) carries over to the panel unchanged. The
    /// events are raised on a background thread.
    /// </summary>
    public sealed class TranslatorRun : IDisposable
    {
        private readonly Process process;
        private readonly Thread reader;
        private readonly Thread errorReader;

        public event Action<string> Output;
        public event Action<string> Question;
        public event Action<int> Finished;

        private TranslatorRun(Process process)
        {
            this.process = process;
            reader = new Thread(() => Pump(process.StandardOutput, true)) { IsBackground = true, Name = "Pentateuch translator output" };
            errorReader = new Thread(() => Pump(process.StandardError, false)) { IsBackground = true, Name = "Pentateuch translator errors" };
        }

        /// <summary>
        /// Pentateuch.Translator.exe. The translation and its options, without
        /// --host-pipe. The PipeHost to use.
        /// </summary>
        public static TranslatorRun Start(string translatorPath, IEnumerable<string> arguments, string pipeName)
        {
            var all = arguments.Concat(new[] { "--host-pipe", pipeName }).ToList();
            var info = new ProcessStartInfo(translatorPath, CommandLine(all))
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(translatorPath) ?? Environment.CurrentDirectory
            };
            var process = new Process { StartInfo = info, EnableRaisingEvents = true };
            var run = new TranslatorRun(process);
            process.Start();
            run.reader.Start();
            run.errorReader.Start();
            return run;
        }

        /// <summary>
        /// The command line as the translator would be run by hand, for the panel to
        /// show.
        /// </summary>
        public static string CommandLine(IEnumerable<string> arguments)
        {
            return string.Join(" ", arguments.Select(Quote));
        }

        /// <summary>
        /// Quotes one argument the way the C runtime and .NET read a command line back.
        /// </summary>
        private static string Quote(string argument)
        {
            if (argument.Length > 0 && argument.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return argument;
            var quoted = new StringBuilder("\"");
            var slashes = 0;
            foreach (var c in argument)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') { quoted.Append('\\', slashes * 2 + 1); quoted.Append('"'); slashes = 0; continue; }
                quoted.Append('\\', slashes);
                slashes = 0;
                quoted.Append(c);
            }
            quoted.Append('\\', slashes * 2);
            return quoted.Append('"').ToString();
        }

        private void Pump(StreamReader stream, bool isOutput)
        {
            var buffer = new char[4096];
            var tail = new StringBuilder();
            try
            {
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    var text = new string(buffer, 0, read);
                    var handler = Output;
                    if (handler != null) handler(text);
                    if (!isOutput) continue;
                    // A question ends its line with "[y/N] " and then waits, so it has
                    // to be recognised before a newline arrives.
                    tail.Append(text);
                    if (tail.Length > 400) tail.Remove(0, tail.Length - 400);
                    var sofar = tail.ToString();
                    if (sofar.EndsWith("[y/N] ", StringComparison.Ordinal))
                    {
                        var start = sofar.LastIndexOf('\n') + 1;
                        var ask = Question;
                        if (ask != null) ask(sofar.Substring(start).Trim());
                        tail.Clear();
                    }
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            if (!isOutput) return;
            errorReader.Join(2000);
            process.WaitForExit();
            var done = Finished;
            if (done != null) done(process.ExitCode);
        }

        public void Answer(bool yes)
        {
            try
            {
                process.StandardInput.WriteLine(yes ? "y" : "n");
                process.StandardInput.Flush();
            }
            catch (IOException) { }
            catch (InvalidOperationException) { }
        }

        public bool HasExited
        {
            get
            {
                try { return process.HasExited; }
                catch (InvalidOperationException) { return true; }
            }
        }

        /// <summary>
        /// Stops the translator if it is still running. Changes to the model are
        /// applied by the host inside GENESYS as one set, so a set already being
        /// applied is finished, or undone on failure, there, files not yet written stay
        /// unwritten.
        /// </summary>
        public void Stop()
        {
            try
            {
                if (!process.HasExited) process.Kill();
            }
            catch (Exception) { }
        }

        public void Dispose()
        {
            Stop();
            process.Dispose();
        }
    }
}
