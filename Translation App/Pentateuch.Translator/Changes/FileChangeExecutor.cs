using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Pentateuch.Absyn.Changes;

namespace Pentateuch.Translator.Changes
{
    /// <summary>
    /// Applies the repository side of a change set, all or nothing (NFR-3). New
    /// content is first written beside its destination under a temporary name, so a
    /// full disk or a locked file is found before anything has changed. Only then
    /// are the files swapped in, each original kept until the last swap has
    /// succeeded, a failure during the swap puts the originals back. The tool
    /// performs no version control operations: it only writes files.
    /// </summary>
    public sealed class FileChangeExecutor : IChangeExecutor, IChangeVisitor<bool>
    {
        private const string NewSuffix = ".pentateuch-new";
        private const string OldSuffix = ".pentateuch-old";

        private readonly string root;
        private readonly List<Action> undo = new List<Action>();
        private readonly List<string> staged = new List<string>();
        private readonly List<string> backups = new List<string>();
        private bool staging;

        /// <summary>Test hook: called before each swap with the file's path, may throw.</summary>
        public Action<string> BeforeCommit { get; set; }

        public FileChangeExecutor(string repositoryRoot)
        {
            root = Path.GetFullPath(repositoryRoot);
        }

        private string Resolve(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
                throw new InvalidOperationException("'" + relativePath + "' is not a path inside the repository");
            var full = Path.GetFullPath(Path.Combine(root, relativePath));
            var prefix = root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? root : root + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, StringComparison.Ordinal))
                throw new InvalidOperationException("'" + relativePath + "' leads outside the repository");
            return full;
        }

        public ApplyResult Apply(ChangeSet changes)
        {
            var mine = changes.On(ChangeSide.Repository).ToList();
            undo.Clear();
            staged.Clear();
            backups.Clear();
            var done = 0;
            try
            {
                staging = true;
                foreach (var change in mine) change.Accept(this);       // 1. stage: nothing visible changes
                staging = false;
                foreach (var change in mine)                            // 2. commit
                {
                    change.Accept(this);
                    done++;
                }
                foreach (var backup in backups) File.Delete(backup);   // 3. forget the originals
                return new ApplyResult(true, done, null, false);
            }
            catch (Exception ex)
            {
                var rolledBack = true;
                for (var i = undo.Count - 1; i >= 0; i--)
                {
                    try { undo[i](); }
                    catch { rolledBack = false; }
                }
                foreach (var file in staged)
                {
                    try { if (File.Exists(file)) File.Delete(file); }
                    catch { rolledBack = false; }
                }
                return new ApplyResult(false, 0, ex.Message, rolledBack);
            }
        }

        public bool Visit(WriteFile change)
        {
            var target = Resolve(change.RelativePath);
            if (staging)
            {
                var directory = Path.GetDirectoryName(target);
                if (!Directory.Exists(directory))
                {
                    var missing = directory;
                    while (!Directory.Exists(Path.GetDirectoryName(missing))) missing = Path.GetDirectoryName(missing);
                    Directory.CreateDirectory(directory);
                    undo.Add(() => { if (Directory.Exists(missing)) Directory.Delete(missing, true); });
                }
                File.WriteAllText(target + NewSuffix, change.Content);
                staged.Add(target + NewSuffix);
                return true;
            }
            BeforeCommit?.Invoke(target);
            if (File.Exists(target))
            {
                File.Move(target, target + OldSuffix);
                backups.Add(target + OldSuffix);
                undo.Add(() =>
                {
                    if (File.Exists(target)) File.Delete(target);
                    File.Move(target + OldSuffix, target);
                });
            }
            else
            {
                undo.Add(() => { if (File.Exists(target)) File.Delete(target); });
            }
            File.Move(target + NewSuffix, target);
            return true;
        }

        public bool Visit(DeleteFile change)
        {
            var target = Resolve(change.RelativePath);
            if (staging) return true;
            BeforeCommit?.Invoke(target);
            if (!File.Exists(target)) return true;
            File.Move(target, target + OldSuffix);
            backups.Add(target + OldSuffix);
            undo.Add(() => File.Move(target + OldSuffix, target));
            return true;
        }

        // model-side changes are not this executor's to apply
        public bool Visit(CreateEntity change) { return false; }
        public bool Visit(SetAttribute change) { return false; }
        public bool Visit(DeleteEntity change) { return false; }
        public bool Visit(CreateRelationship change) { return false; }
        public bool Visit(DeleteRelationship change) { return false; }
        public bool Visit(SetStructure change) { return false; }
    }
}
