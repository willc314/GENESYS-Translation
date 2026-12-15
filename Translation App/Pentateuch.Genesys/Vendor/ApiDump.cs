using System;
using System.Linq;
using System.Reflection;
using Vitech.Genesys.Client;

namespace Pentateuch.Genesys.Vendor
{
    /// <summary>
    /// Prints the real signatures of the structure-writing API by reflection, so the
    /// write probe can be written against what exists rather than against a guess.
    ///
    ///   --api            the types involved in building a structure
    ///   --api --type X   every member of one named type
    ///
    /// Loads assemblies only. No licence, no connection, no repository access.
    /// </summary>
    internal static class ApiDump
    {
        private static readonly string[] Interesting =
        {
            "IStructure", "IStructureBranch", "IStructureBranchOwner",
            "IStructureConstruct", "IStructureConstructOwner", "IStructureConstructList",
            "IFunctionConstruct", "ISelectConstruct", "IParallelConstruct",
            "ILoopConstruct", "IIterateConstruct", "IExitConstruct", "ILoopExitConstruct",
            "ISelectionBranch", "IExitBranch", "IKillStatusBranch", "IStructureItem"
        };

        public static int Run(string[] args)
        {
            var at = Array.IndexOf(args, "--type");
            var only = at >= 0 && at + 1 < args.Length ? args[at + 1] : null;

            var assembly = typeof(IStructureItem).Assembly;
            Console.WriteLine("assembly: " + assembly.GetName().Name + " " + assembly.GetName().Version);
            Console.WriteLine();

            var names = only != null ? new[] { only } : Interesting;
            foreach (var name in names)
            {
                var type = assembly.GetTypes().FirstOrDefault(t => t.Name == name);
                if (type == null) { Console.WriteLine("== " + name + ": not found"); continue; }

                Console.WriteLine("== " + type.Name
                    + (type.GetInterfaces().Any() ? " : " + string.Join(", ", type.GetInterfaces().Select(i => i.Name)) : ""));

                foreach (var m in type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                                      .OrderBy(m => m.MemberType.ToString()).ThenBy(m => m.Name))
                {
                    var method = m as MethodInfo;
                    if (method != null)
                    {
                        if (method.IsSpecialName) continue;   // property accessors
                        Console.WriteLine("   " + Short(method.ReturnType) + " " + method.Name
                            + "(" + string.Join(", ", method.GetParameters()
                                  .Select(p => Short(p.ParameterType) + " " + p.Name)) + ")");
                        continue;
                    }
                    var property = m as PropertyInfo;
                    if (property != null)
                        Console.WriteLine("   " + Short(property.PropertyType) + " " + property.Name
                            + " { " + (property.CanRead ? "get; " : "") + (property.CanWrite ? "set; " : "") + "}");
                }
                Console.WriteLine();
            }
            return 0;
        }

        private static string Short(Type t)
        {
            if (!t.IsGenericType) return t.Name;
            return t.Name.Split('`')[0] + "<" + string.Join(", ", t.GetGenericArguments().Select(Short)) + ">";
        }
    }
}
