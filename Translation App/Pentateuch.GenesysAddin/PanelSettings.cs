using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pentateuch.GenesysAddin
{
    /// <summary>
    /// What the panel remembers between uses: the last values of its fields, and
    /// where the translator is. A plain name=value file in %APPDATA%\Pentateuch.
    /// </summary>
    public sealed class PanelSettings
    {
        private readonly Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly string path;

        private PanelSettings(string path)
        {
            this.path = path;
        }

        public static string Folder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pentateuch"); }
        }

        public static PanelSettings Load()
        {
            var settings = new PanelSettings(Path.Combine(Folder, "panel.settings"));
            try
            {
                if (File.Exists(settings.path))
                    foreach (var line in File.ReadAllLines(settings.path))
                    {
                        var at = line.IndexOf('=');
                        if (at > 0) settings.values[line.Substring(0, at)] = Unescape(line.Substring(at + 1));
                    }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return settings;
        }

        public string Get(string key, string fallback = "")
        {
            string value;
            return values.TryGetValue(key, out value) ? value : fallback;
        }

        public void Set(string key, string value)
        {
            values[key] = value ?? "";
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllLines(path, values.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + Escape(p.Value)));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static string Escape(string value)
        {
            return value.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n");
        }

        private static string Unescape(string value)
        {
            var result = new System.Text.StringBuilder();
            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] != '\\' || i + 1 == value.Length) { result.Append(value[i]); continue; }
                var next = value[++i];
                result.Append(next == 'n' ? '\n' : next == 'r' ? '\r' : next);
            }
            return result.ToString();
        }
    }
}
