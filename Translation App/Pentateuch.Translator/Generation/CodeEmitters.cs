using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Pentateuch.Absyn.Behaviour;

namespace Pentateuch.Translator.Generation
{
    public enum LoopKind
    {
        Loop,
        Iterate
    }

    /// <summary>
    /// Strategy: how the target language spells the constructs the generator needs.
    /// ActivityCodeGenerator decides what to emit by walking the
    /// behaviour, an emitter decides only how it is written. Adding a language is
    /// adding an emitter.
    /// </summary>
    public interface ICodeEmitter
    {
        string LanguageName { get; }
        string FileExtension { get; }

        /// <summary>Makes the text a legal, non-reserved identifier.</summary>
        string Identifier(string text);
        /// <summary>The spelling of a type name from the model in this language, object when unknown.</summary>
        string TypeName(string modelType);

        void BeginFile(string namespaceName);
        void EndFile();
        void BeginClass(string name, IEnumerable<string> summary);
        void EndClass();

        /// <summary>The prototype of a function class (AC-2.2): signature from inputs and outputs.</summary>
        void BeginExecute(IReadOnlyList<Parameter> inputs, IReadOnlyList<Parameter> outputs, bool overridable);
        /// <summary>
        /// Closes the prototype. emitReturn is false when the body already ends by
        /// leaving the function.
        /// </summary>
        void EndExecute(IReadOnlyList<Parameter> outputs, bool emitReturn);

        /// <summary>A decision prototype: returns the index of the branch to take.</summary>
        void SelectPrototype(string methodName, string condition, IReadOnlyList<string> guards);
        /// <summary>An iteration prototype: returns the members of the domain set.</summary>
        void DomainPrototype(string methodName, string domain);

        void Comment(string text);
        void Call(string className, IReadOnlyList<Parameter> inputs, IReadOnlyList<Parameter> outputs);
        void DeclareChoice(string variable, string selectMethod);
        void BeginBranch(string variable, int index, bool first, bool last, string guard);
        void EndBranches();
        void BeginLoop(string annotation);
        void EndLoop();
        void LoopExit(LoopKind innermost);
        void BeginIterate(string variable, string domainMethod, string domain);
        void EndIterate();
        void BeginParallel();
        void BeginLane();
        void EndLane(bool last);
        void EndParallel();
        void BeginReplicate(string variable, string domainMethod, string domain);
        void EndReplicate();
        void Exit(string name, IReadOnlyList<Parameter> outputs);

        string Text { get; }
    }

    public abstract class EmitterBase
    {
        private readonly StringBuilder text = new StringBuilder();
        protected int Depth;

        public string Text { get { return text.ToString(); } }

        protected void Line(string line = "")
        {
            if (line.Length == 0) text.Append('\n');
            else text.Append(' ', Depth * 4).Append(line).Append('\n');
        }

        protected static string Pascal(string source)
        {
            var sb = new StringBuilder();
            var upper = true;
            foreach (var c in source ?? "")
            {
                if (char.IsLetterOrDigit(c) || c == '_')
                {
                    sb.Append(upper ? char.ToUpperInvariant(c) : c);
                    upper = false;
                }
                else
                {
                    upper = true;
                }
            }
            if (sb.Length == 0) sb.Append("Unnamed");
            if (char.IsDigit(sb[0])) sb.Insert(0, '_');
            var id = sb.Length > 60 ? sb.ToString(0, 60) : sb.ToString();
            // a class cannot share the name of its own member
            return string.Equals(id, "Execute", StringComparison.OrdinalIgnoreCase) ? id + "Function" : id;
        }
    }

    public sealed class CSharpEmitter : EmitterBase, ICodeEmitter
    {
        private static readonly HashSet<string> Keywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const",
            "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern",
            "false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface",
            "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override",
            "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
            "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof",
            "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while"
        };

        private static readonly HashSet<string> KnownTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "bool", "byte", "sbyte", "char", "decimal", "double", "float", "int", "uint", "long", "ulong", "short",
            "ushort", "object", "string"
        };

        public string LanguageName { get { return "C#"; } }
        public string FileExtension { get { return ".cs"; } }

        public string Identifier(string source)
        {
            var id = Pascal(source);
            return Keywords.Contains(id) ? "@" + id : id;
        }

        public string TypeName(string modelType)
        {
            if (modelType == null) return "object";
            var t = modelType.Trim();
            if (KnownTypes.Contains(t)) return t;
            if (t.EndsWith("[]", StringComparison.Ordinal) && KnownTypes.Contains(t.Substring(0, t.Length - 2))) return t;
            return "object";        // a type of the analysed code base is not visible to the generated code
        }

        public void BeginFile(string namespaceName)
        {
            Line("// Generated by the GENESYS Translation Tool from an activity diagram.");
            Line("// Bodies are prototypes: the diagram carries control flow, not data flow, so");
            Line("// arguments and decisions are placeholders to be filled in.");
            Line();
            Line("namespace " + namespaceName);
            Line("{");
            Depth++;
        }

        public void EndFile()
        {
            Depth--;
            Line("}");
        }

        public void BeginClass(string name, IEnumerable<string> summary)
        {
            Line("/// <summary>");
            foreach (var s in summary) Line("/// " + Xml(s));
            Line("/// </summary>");
            Line("public partial class " + name);
            Line("{");
            Depth++;
        }

        public void EndClass()
        {
            Depth--;
            Line("}");
        }

        private static string Xml(string s)
        {
            return (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\r", "").Replace("\n", " ");
        }

        private string ReturnType(IReadOnlyList<Parameter> outputs)
        {
            return outputs.Count == 1 ? TypeName(outputs[0].Type) : "void";
        }

        private string Parameters(IReadOnlyList<Parameter> inputs, IReadOnlyList<Parameter> outputs)
        {
            var parts = inputs.Select(p => TypeName(p.Type) + " " + Local(p.Name)).ToList();
            if (outputs.Count > 1) parts.AddRange(outputs.Select(p => "out " + TypeName(p.Type) + " " + Local(p.Name)));
            return string.Join(", ", parts);
        }

        private static string Local(string name)
        {
            var id = Pascal(name);
            id = char.ToLowerInvariant(id[0]) + id.Substring(1);
            return Keywords.Contains(id) ? "@" + id : id;
        }

        public void BeginExecute(IReadOnlyList<Parameter> inputs, IReadOnlyList<Parameter> outputs, bool overridable)
        {
            Line("public " + (overridable ? "virtual " : "") + ReturnType(outputs) + " Execute(" + Parameters(inputs, outputs) + ")");
            Line("{");
            Depth++;
            if (outputs.Count > 1)
                foreach (var o in outputs) Line(Local(o.Name) + " = default(" + TypeName(o.Type) + ");");
        }

        public void EndExecute(IReadOnlyList<Parameter> outputs, bool emitReturn)
        {
            if (outputs.Count == 1 && emitReturn) Line("return default(" + TypeName(outputs[0].Type) + ");");
            Depth--;
            Line("}");
        }

        public void SelectPrototype(string methodName, string condition, IReadOnlyList<string> guards)
        {
            Line();
            Line("/// <summary>Decision: " + Xml(condition) + "</summary>");
            Line("/// <returns>" + Xml(string.Join("; ", guards.Select((g, i) => i + " = " + g))) + "</returns>");
            Line("protected virtual int " + methodName + "()");
            Line("{");
            Line("    return 0;");
            Line("}");
        }

        public void DomainPrototype(string methodName, string domain)
        {
            Line();
            Line("/// <summary>Domain set: " + Xml(domain) + "</summary>");
            Line("protected virtual global::System.Collections.Generic.IEnumerable<object> " + methodName + "()");
            Line("{");
            Line("    return new object[0];");
            Line("}");
        }

        public void Comment(string comment)
        {
            Line("// " + (comment ?? "").Replace("\r", "").Replace("\n", " "));
        }

        public void Call(string className, IReadOnlyList<Parameter> inputs, IReadOnlyList<Parameter> outputs)
        {
            var arguments = inputs.Select(p => "default(" + TypeName(p.Type) + ")").ToList();
            if (outputs.Count > 1) arguments.AddRange(outputs.Select(p => "out _"));
            Line("new " + className + "().Execute(" + string.Join(", ", arguments) + ");");
        }

        public void DeclareChoice(string variable, string selectMethod)
        {
            Line("int " + variable + " = " + selectMethod + "();");
        }

        public void BeginBranch(string variable, int index, bool first, bool last, string guard)
        {
            if (!first)
            {
                Depth--;
                Line("}");
            }
            if (last && !first) Line("else // " + (guard ?? "").Replace("\n", " "));
            else Line((first ? "if (" : "else if (") + variable + " == " + index + ") // " + (guard ?? "").Replace("\n", " "));
            Line("{");
            Depth++;
        }

        public void EndBranches()
        {
            Depth--;
            Line("}");
        }

        public void BeginLoop(string annotation)
        {
            Line("while (true) // " + annotation);
            Line("{");
            Depth++;
        }

        public void EndLoop()
        {
            Depth--;
            Line("}");
        }

        public void LoopExit(LoopKind innermost)
        {
            Line("break;");
        }

        public void BeginIterate(string variable, string domainMethod, string domain)
        {
            Line("foreach (object " + variable + " in " + domainMethod + "()) // " + domain);
            Line("{");
            Depth++;
        }

        public void EndIterate()
        {
            Depth--;
            Line("}");
        }

        public void BeginParallel()
        {
            Line("global::System.Threading.Tasks.Parallel.Invoke(");
            Depth++;
        }

        public void BeginLane()
        {
            Line("() =>");
            Line("{");
            Depth++;
        }

        public void EndLane(bool last)
        {
            Depth--;
            Line(last ? "}" : "},");
        }

        public void EndParallel()
        {
            Depth--;
            Line(");");
        }

        public void BeginReplicate(string variable, string domainMethod, string domain)
        {
            Line("global::System.Threading.Tasks.Parallel.ForEach(" + domainMethod + "(), " + variable + " => // " + domain);
            Line("{");
            Depth++;
        }

        public void EndReplicate()
        {
            Depth--;
            Line("});");
        }

        public void Exit(string name, IReadOnlyList<Parameter> outputs)
        {
            Comment("exit: " + name);
            Line(outputs.Count == 1 ? "return default(" + TypeName(outputs[0].Type) + ");" : "return;");
        }
    }

    public sealed class VisualBasicEmitter : EmitterBase, ICodeEmitter
    {
        private static readonly HashSet<string> Keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "AddHandler", "AddressOf", "Alias", "And", "AndAlso", "As", "Boolean", "ByRef", "Byte", "ByVal", "Call",
            "Case", "Catch", "Char", "Class", "Const", "Continue", "Date", "Decimal", "Declare", "Default", "Delegate",
            "Dim", "Do", "Double", "Each", "Else", "ElseIf", "End", "Enum", "Erase", "Error", "Event", "Exit", "False",
            "Finally", "For", "Friend", "Function", "Get", "GetType", "Global", "GoTo", "Handles", "If", "Implements",
            "Imports", "In", "Inherits", "Integer", "Interface", "Is", "IsNot", "Let", "Lib", "Like", "Long", "Loop",
            "Me", "Mod", "Module", "MustInherit", "MustOverride", "MyBase", "MyClass", "Namespace", "New", "Next",
            "Not", "Nothing", "Object", "Of", "On", "Operator", "Option", "Optional", "Or", "OrElse", "Overloads",
            "Overridable", "Overrides", "ParamArray", "Partial", "Private", "Property", "Protected", "Public",
            "RaiseEvent", "ReadOnly", "ReDim", "REM", "RemoveHandler", "Resume", "Return", "Select", "Set", "Shadows",
            "Shared", "Short", "Single", "Static", "Step", "Stop", "String", "Structure", "Sub", "SyncLock", "Then",
            "Throw", "To", "True", "Try", "TypeOf", "Using", "Variant", "Wend", "When", "While", "With", "WithEvents",
            "WriteOnly", "Xor"
        };

        private static readonly Dictionary<string, string> Types = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "bool", "Boolean" }, { "byte", "Byte" }, { "char", "Char" }, { "decimal", "Decimal" },
            { "double", "Double" }, { "float", "Single" }, { "int", "Integer" }, { "long", "Long" },
            { "short", "Short" }, { "object", "Object" }, { "string", "String" },
            { "Boolean", "Boolean" }, { "Integer", "Integer" }, { "String", "String" }, { "Double", "Double" },
            { "Long", "Long" }, { "Object", "Object" }, { "Decimal", "Decimal" }
        };

        public string LanguageName { get { return "Visual Basic"; } }
        public string FileExtension { get { return ".vb"; } }

        public string Identifier(string source)
        {
            var id = Pascal(source);
            return Keywords.Contains(id) ? "[" + id + "]" : id;
        }

        public string TypeName(string modelType)
        {
            string known;
            return modelType != null && Types.TryGetValue(modelType.Trim(), out known) ? known : "Object";
        }

        private string Local(string name)
        {
            var id = Pascal(name);
            id = char.ToLowerInvariant(id[0]) + id.Substring(1);
            return Keywords.Contains(id) ? "[" + id + "]" : id;
        }

        public void BeginFile(string namespaceName)
        {
            Line("' Generated by the GENESYS Translation Tool from an activity diagram.");
            Line("' Bodies are prototypes: the diagram carries control flow, not data flow, so");
            Line("' arguments and decisions are placeholders to be filled in.");
            Line("Option Strict On");
            Line("Option Explicit On");
            Line();
            Line("Namespace " + namespaceName);
            Depth++;
        }

        public void EndFile()
        {
            Depth--;
            Line("End Namespace");
        }

        public void BeginClass(string name, IEnumerable<string> summary)
        {
            Line("''' <summary>");
            foreach (var s in summary) Line("''' " + Xml(s));
            Line("''' </summary>");
            Line("Partial Public Class " + name);
            Depth++;
        }

        public void EndClass()
        {
            Depth--;
            Line("End Class");
        }

        private static string Xml(string s)
        {
            return (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\r", "").Replace("\n", " ");
        }

        public void BeginExecute(IReadOnlyList<Parameter> inputs, IReadOnlyList<Parameter> outputs, bool overridable)
        {
            var parts = inputs.Select(p => "ByVal " + Local(p.Name) + " As " + TypeName(p.Type)).ToList();
            if (outputs.Count > 1) parts.AddRange(outputs.Select(p => "ByRef " + Local(p.Name) + " As " + TypeName(p.Type)));
            var isFunction = outputs.Count == 1;
            var modifiers = "Public " + (overridable ? "Overridable " : "");
            Line(modifiers + (isFunction ? "Function" : "Sub") + " Execute(" + string.Join(", ", parts) + ")"
                + (isFunction ? " As " + TypeName(outputs[0].Type) : ""));
            Depth++;
        }

        public void EndExecute(IReadOnlyList<Parameter> outputs, bool emitReturn)
        {
            if (outputs.Count == 1 && emitReturn) Line("Return Nothing");
            Depth--;
            Line(outputs.Count == 1 ? "End Function" : "End Sub");
        }

        public void SelectPrototype(string methodName, string condition, IReadOnlyList<string> guards)
        {
            Line();
            Line("''' <summary>Decision: " + Xml(condition) + "</summary>");
            Line("''' <returns>" + Xml(string.Join("; ", guards.Select((g, i) => i + " = " + g))) + "</returns>");
            Line("Protected Overridable Function " + methodName + "() As Integer");
            Line("    Return 0");
            Line("End Function");
        }

        public void DomainPrototype(string methodName, string domain)
        {
            Line();
            Line("''' <summary>Domain set: " + Xml(domain) + "</summary>");
            Line("Protected Overridable Function " + methodName + "() As Global.System.Collections.Generic.IEnumerable(Of Object)");
            Line("    Return New Object() {}");
            Line("End Function");
        }

        public void Comment(string comment)
        {
            Line("' " + (comment ?? "").Replace("\r", "").Replace("\n", " "));
        }

        public void Call(string className, IReadOnlyList<Parameter> inputs, IReadOnlyList<Parameter> outputs)
        {
            var arguments = inputs.Select(p => "CType(Nothing, " + TypeName(p.Type) + ")").ToList();
            if (outputs.Count > 1) arguments.AddRange(outputs.Select(p => "CType(Nothing, " + TypeName(p.Type) + ")"));
            Line("Call New " + className + "().Execute(" + string.Join(", ", arguments) + ")");
        }

        public void DeclareChoice(string variable, string selectMethod)
        {
            Line("Dim " + variable + " As Integer = " + selectMethod + "()");
        }

        public void BeginBranch(string variable, int index, bool first, bool last, string guard)
        {
            if (!first) Depth--;
            var note = " ' " + (guard ?? "").Replace("\n", " ");
            if (last && !first) Line("Else" + note);
            else Line((first ? "If " : "ElseIf ") + variable + " = " + index + " Then" + note);
            Depth++;
        }

        public void EndBranches()
        {
            Depth--;
            Line("End If");
        }

        public void BeginLoop(string annotation)
        {
            Line("Do ' " + annotation);
            Depth++;
        }

        public void EndLoop()
        {
            Depth--;
            Line("Loop");
        }

        public void LoopExit(LoopKind innermost)
        {
            Line(innermost == LoopKind.Iterate ? "Exit For" : "Exit Do");
        }

        public void BeginIterate(string variable, string domainMethod, string domain)
        {
            Line("For Each " + variable + " As Object In " + domainMethod + "() ' " + domain);
            Depth++;
        }

        public void EndIterate()
        {
            Depth--;
            Line("Next");
        }

        public void BeginParallel()
        {
            Line("Global.System.Threading.Tasks.Parallel.Invoke(");
            Depth++;
        }

        public void BeginLane()
        {
            Line("Sub()");
            Depth++;
        }

        public void EndLane(bool last)
        {
            Depth--;
            Line(last ? "End Sub" : "End Sub,");
        }

        public void EndParallel()
        {
            Depth--;
            Line(")");
        }

        public void BeginReplicate(string variable, string domainMethod, string domain)
        {
            Line("Global.System.Threading.Tasks.Parallel.ForEach(" + domainMethod + "(), Sub(" + variable + " As Object) ' " + domain);
            Depth++;
        }

        public void EndReplicate()
        {
            Depth--;
            Line("End Sub)");
        }

        public void Exit(string name, IReadOnlyList<Parameter> outputs)
        {
            Comment("exit: " + name);
            Line(outputs.Count == 1 ? "Return Nothing" : "Return");
        }
    }
}
