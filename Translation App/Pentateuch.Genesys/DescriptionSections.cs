using System;
using System.Collections.Generic;
using System.Linq;
using Pentateuch.Absyn.Schema;

namespace Pentateuch.Genesys
{
    /// <summary>
    /// Where a state's entry and exit behaviour and a transition's trigger are kept
    /// in a project whose schema has no attribute for them, which is the case for
    /// the base schema of GENESYS 2026: State has neither 'entry behavior' nor
    /// 'exit behavior', and Transition has 'guard' but no 'trigger' (a trigger
    /// there is an Event the transition is 'triggered by'). Every class does have a
    /// description. Such a text is kept in the description, under a line that names
    /// it: whatever the description already said [entry behavior] lock the arm
    /// [exit behavior] release the arm so nothing the tool was given is dropped and
    /// the reader gets it back. A project whose schema does have the attribute uses
    /// the attribute and none of this.
    /// </summary>
    public static class DescriptionSections
    {
        private static readonly string[] Labels =
        {
            SchemaConcepts.EntryBehaviour, SchemaConcepts.ExitBehaviour, SchemaConcepts.Trigger, SchemaConcepts.Guard
        };

        /// <summary>
        /// Whether this attribute is one that may be kept in the description instead.
        /// </summary>
        public static bool CanHold(string attribute)
        {
            return Labels.Any(l => string.Equals(l, attribute, StringComparison.OrdinalIgnoreCase));
        }

        private static string LabelOf(string line)
        {
            var trimmed = line.Trim();
            if (trimmed.Length < 3 || trimmed[0] != '[' || trimmed[trimmed.Length - 1] != ']') return null;
            var inner = trimmed.Substring(1, trimmed.Length - 2);
            return Labels.FirstOrDefault(l => string.Equals(l, inner, StringComparison.OrdinalIgnoreCase));
        }

        private static void Parse(string description, List<string> body, List<KeyValuePair<string, List<string>>> sections)
        {
            List<string> current = body;
            foreach (var line in (description ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                var label = LabelOf(line);
                if (label == null)
                {
                    current.Add(line);
                    continue;
                }
                current = new List<string>();
                sections.Add(new KeyValuePair<string, List<string>>(label, current));
            }
        }

        private static List<string> Trimmed(List<string> lines)
        {
            var result = lines.ToList();
            while (result.Count > 0 && result[result.Count - 1].Trim().Length == 0) result.RemoveAt(result.Count - 1);
            while (result.Count > 0 && result[0].Trim().Length == 0) result.RemoveAt(0);
            return result;
        }

        /// <summary>The text kept under label, or null.</summary>
        public static string Get(string description, string label)
        {
            var body = new List<string>();
            var sections = new List<KeyValuePair<string, List<string>>>();
            Parse(description, body, sections);
            var found = sections.Where(s => string.Equals(s.Key, label, StringComparison.OrdinalIgnoreCase)).Select(s => Trimmed(s.Value)).LastOrDefault();
            return found == null || found.Count == 0 ? null
                : string.Join(Environment.NewLine, found.Select(l => l.StartsWith("\\", StringComparison.Ordinal) && LabelOf(l.Substring(1)) != null ? l.Substring(1) : l));
        }

        /// <summary>
        /// The description with value kept under label, a null or empty value takes the
        /// section out.
        /// </summary>
        public static string Set(string description, string label, string value)
        {
            var body = new List<string>();
            var sections = new List<KeyValuePair<string, List<string>>>();
            Parse(description, body, sections);
            sections.RemoveAll(s => string.Equals(s.Key, label, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(value))
            {
                // a line of the value that reads like one of the headings is marked, so it cannot open a section
                var lines = value.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
                    .Select(l => LabelOf(l) != null ? "\\" + l : l).ToList();
                sections.Add(new KeyValuePair<string, List<string>>(Labels.First(l => string.Equals(l, label, StringComparison.OrdinalIgnoreCase)), lines));
            }
            var result = Trimmed(body);
            if (sections.Count > 0 && result.Count > 0) result.Add("");
            foreach (var section in sections)
            {
                result.Add("[" + section.Key + "]");
                result.AddRange(Trimmed(section.Value));
            }
            return result.Count == 0 ? null : string.Join(Environment.NewLine, result);
        }
    }
}
