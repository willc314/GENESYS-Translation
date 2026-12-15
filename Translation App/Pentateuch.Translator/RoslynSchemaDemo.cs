using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Pentateuch.Translator
{
    /// <summary>
    /// Basic Roslyn test, kept from before the translator had a command line of its
    /// own. Follows this tutorial:
    /// https://www.stevejgordon.co.uk/getting-started-with-the-roslyn-apis-writing-code-with-code
    /// Reads the type names from schema.json and generates an empty public class
    /// for each, inside a CodeGen namespace. Reached from the command line as
    /// --roslyn-demo rather than being the program's own entry point.
    /// </summary>
    public static class RoslynSchemaDemo
    {
        public static int Run()
        {
            // 1. Read the schema. The build copies schema.json next to the program
            Schema schema;
            using (var input = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "schema.json")))
                schema = JsonSerializer.Deserialize<Schema>(input, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            // 2. Build the syntax tree: one class per type, all inside the CodeGen namespace.
            var members = schema?.Types.Select(type => (MemberDeclarationSyntax)CreateClass(type.TypeName)).ToArray() ?? Array.Empty<MemberDeclarationSyntax>();
            var ns = NamespaceDeclaration(ParseName("CodeGen")).AddMembers(members);

            // 3. Format it and save it. NormalizeWhitespace adds the line breaks and indentation
            var outputPath = Path.Combine(AppContext.BaseDirectory, "generated.cs");
            using (var writer = new StreamWriter(outputPath, append: false))
            {
                ns.NormalizeWhitespace().WriteTo(writer);
            }

            Console.WriteLine(File.ReadAllText(outputPath));
            Console.WriteLine();
            Console.WriteLine($"Saved to {outputPath}");
            return 0;
        }

        private static ClassDeclarationSyntax CreateClass(string name) =>
            ClassDeclaration(Identifier(name))
                .AddModifiers(Token(SyntaxKind.PublicKeyword));

        // The shape of schema.json
        private sealed class Schema
        {
            public IReadOnlyCollection<SchemaTypes> Types { get; init; } = [];
        }

        private sealed class SchemaTypes
        {
            public string TypeName { get; init; } = "";

            // Not used yet
            public IReadOnlyCollection<string> Properties { get; init; } = [];
        }
    }
}
