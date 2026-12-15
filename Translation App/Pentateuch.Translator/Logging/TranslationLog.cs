using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Pentateuch.Absyn;
using Pentateuch.Absyn.Changes;

namespace Pentateuch.Translator.Logging
{
    /// <summary>
    /// The record of one translation: its inputs, its configuration and what it
    /// wrote, enough to explain an outcome afterwards (NFR-7, V-16). The body does
    /// not depend on the time of day, so the same translation writes the same log
    /// (NFR-4), the time goes in the header only.
    /// </summary>
    public sealed class TranslationLog
    {
        private readonly List<string> lines = new List<string>();

        public TranslationLog(string translation)
        {
            Translation = translation;
        }

        public string Translation { get; }

        public void Input(string name, string value) { lines.Add("input    " + name + " = " + value); }

        public void Setting(string name, string value) { lines.Add("setting  " + name + " = " + value); }

        public void Report(IEnumerable<Diagnostic> diagnostics)
        {
            foreach (var d in diagnostics)
                lines.Add("report   " + d + (string.IsNullOrEmpty(d.Construct) ? "" : " | construct: " + d.Construct));
        }

        public void Proposed(ChangeSet changes)
        {
            foreach (var line in changes.Describe().Split('\n')) lines.Add("proposed " + line);
        }

        public void Decision(bool accepted)
        {
            lines.Add("decision " + (accepted ? "accepted by the user" : "declined by the user: nothing was written"));
        }

        public void Outcome(ChangeSide side, ApplyResult result)
        {
            var where = side == ChangeSide.Model ? "GENESYS project" : "source repository";
            lines.Add(result.Applied
                ? "written  " + result.Count + " change(s) to the " + where
                : "failed   writing to the " + where + ": " + result.Error
                  + (result.RolledBack ? " (everything was undone)" : " (UNDO INCOMPLETE: inspect the " + where + ")"));
        }

        public void Note(string text) { lines.Add("note     " + text); }

        /// <summary>The log without its timestamp.</summary>
        public string Body()
        {
            return "translation " + Translation + "\n" + string.Join("\n", lines) + "\n";
        }

        public string Save(string folder, DateTime now)
        {
            Directory.CreateDirectory(folder);
            var name = "pentateuch-" + now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".log";
            var path = Path.Combine(folder, name);
            File.WriteAllText(path, "written " + now.ToString("u", CultureInfo.InvariantCulture) + "\n" + Body(), Encoding.UTF8);
            return path;
        }
    }
}
