using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Pentateuch.Genesys.Vendor;
using Vitech.Genesys.Client;
using Vitech.Genesys.Common;

namespace Pentateuch.GenesysAddin
{
    /// <summary>
    /// What the Pentateuch script inside GENESYS calls (see ScriptSource). Opens
    /// the panel on the project GENESYS has open and returns when it is closed.
    /// Nothing that goes wrong here is let out into GENESYS (NFR-2): it is shown
    /// and the script ends normally.
    /// </summary>
    public static class AddinEntry
    {
        public static object Run(IProject project, IList<IEntity> selected, string translatorPath)
        {
            try
            {
                if (project == null)
                {
                    MessageBox.Show("Open a project in GENESYS first, then press the Pentateuch button again.",
                        "Pentateuch", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return null;
                }
                var selection = (selected ?? new List<IEntity>())
                    .Where(e => e != null)
                    .Select(e => new Selected(e.Name, VitechGenesysRepository.ConceptOf(e)))
                    .ToList();
                using (var repository = VitechGenesysRepository.Attach(project))
                    PanelLauncher.Run(repository, project.Name, selection,
                        string.IsNullOrEmpty(translatorPath) ? PanelLauncher.DefaultTranslator() : translatorPath,
                        name => StructureOf(project, name));
            }
            catch (Exception ex)
            {
                MessageBox.Show("The Pentateuch panel stopped: " + ex.Message, "Pentateuch", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return null;
        }

        /// <summary>
        /// Model to code as far as it goes (unfinished): the function's structure as
        /// text, by Vitech's StructureTraversal sample (Pentateuch.ModelToCode).
        /// </summary>
        private static string StructureOf(IProject project, string functionName)
        {
            var function = project.GetEntity(functionName, EntityDefinitionConstants.Function);
            if (function == null) throw new ArgumentException("the project has no function named '" + functionName + "'");
            var text = Pentateuch.ModelToCode.StructureItemExporter.Describe(function);
            if (text == null) throw new ArgumentException("'" + functionName + "' has no behaviour structure to traverse");
            return text;
        }
    }
}
