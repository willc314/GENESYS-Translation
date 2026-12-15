# Introduction
Team Pentateuch's senior design project: a tool that translates between GENESYS models and code in both directions, and keeps the two in sync afterwards. The goal is to let engineers who model in GENESYS share their logic as code, and bring existing code into GENESYS, without rebuilding it by hand.

| Project | Framework | What it is |
|---|---|---|
| `Pentateuch.Absyn` | .NET Standard 2.0 | Shared model classes, the control flow structuring, and the messages the two programs exchange |
| `Pentateuch.Absyn.Tests` | .NET 10 | xunit tests for the above; they need neither GENESYS nor Roslyn |
| `Pentateuch.Genesys` | .NET Framework 4.8 | Talks to GENESYS through its API. The translator starts it and speaks to it over standard input and output |
| `Pentateuch.GenesysAddin` | .NET Framework 4.8 | The Pentateuch panel inside GENESYS, opened from a button on the custom ribbon |
| `Pentateuch.ModelToCode` | .NET Framework 4.8 | Model to code, step 1 (unfinished): reads a function's structure out of GENESYS |
| `Pentateuch.Translator` | .NET 10 | Reads and writes C# and Visual Basic with Roslyn; the command line |
| `GenesysSchemaCheck` | .NET Framework 4.8 | Reports how each schema class the tool needs can be reached |

The GENESYS API only runs on .NET Framework 4.8, so Roslyn lives in a separate .NET 10 program.

# Getting Started
1. **Installation process**
   - Install GENESYS 2026 University Edition, and Visual Studio 2026 with the **.NET desktop development** workload.
   - Clone the repo and open `Pentateuch.slnx`. The Roslyn packages download automatically the first time it builds.
   - If GENESYS isn't installed in `C:\Program Files\Vitech\GENESYS 2026 University Edition`, set a `GenesysDir` environment variable to your install folder, for example `setx GenesysDir "D:\GENESYS 2026 University Edition"`, then restart Visual Studio.
2. **Software dependencies**
   - Windows (GENESYS only runs there)
   - .NET Framework 4.8 and the .NET 10 SDK (both come with the Visual Studio workload)
   - The GENESYS API DLLs, which are referenced from your GENESYS install folder rather than stored in the repo
   - Roslyn NuGet packages: `Microsoft.CodeAnalysis.CSharp`, `Microsoft.CodeAnalysis.VisualBasic`, their `.Workspaces` packages, `Microsoft.CodeAnalysis.Workspaces.MSBuild` and `Microsoft.Build.Locator`
3. **Latest releases**
   - None yet.
4. **API references**
   - GENESYS API: the [API Getting Started Guide](https://vitechcorp.com/support/documentation/genesys/2026/APIGettingStartedGuide.pdf), and the full reference (`API.chm`) that comes with the [GENESYS documentation](https://www.zuken.com/us/resource/genesys-software-documentation/)
   - Roslyn: [Microsoft.CodeAnalysis.CSharp on Microsoft Learn](https://learn.microsoft.com/en-us/dotnet/api/microsoft.codeanalysis.csharp)

# Build and Test
From this folder:

```powershell
dotnet build Pentateuch.slnx
dotnet test Pentateuch.Absyn.Tests
dotnet run --project Pentateuch.Translator -- --help
dotnet run --project Pentateuch.Translator -- code-to-activity --source "<file.cs>" --entry "<Type.Method>"
dotnet run --project Pentateuch.GenesysAddin -- --fake
dotnet run --project Pentateuch.Genesys -- --sample "<project name>" "<function name>"
dotnet run --project Pentateuch.Translator -- --roslyn-demo
```

- **Translator** is the command line. `--help` lists the four translations and their arguments. Without `--host` or `--host-pipe`, `code-to-activity` shows what it would create in GENESYS and writes nothing. Add `--host Pentateuch.Genesys\bin\Debug\net48\Pentateuch.Genesys.exe --fake-store <file>` to write into an in-memory project kept in a file, with no licence needed.
- **GenesysAddin** with `--fake` opens the panel on the in-memory stand-in, with no GENESYS. `--install` adds the Pentateuch button to GENESYS's custom ribbon and `--uninstall` takes it out again.
- **Genesys** with `--sample` is Vitech's StructureTraversalSample: it logs in with GENESYS's default account (`Administrator` / `admin`, set in `SampleStructureDemo.cs`), prints the function's behavior diagram and the same structure as `Pentateuch.Absyn`, and waits for Enter. Without names, it uses the sample's `"SAMPLE: Fast Food"` and `"Operate FF Restaurant"`. With the GENESYS Software Example imported, try `"GENESYS Software Example" "_Do Engine States State"`. With no arguments the program is the host the translator talks to and is not meant to be run by hand.
- **Translator** with `--roslyn-demo` is the first Roslyn test: it generates classes from `schema.json` and saves them to `Pentateuch.Translator\bin\Debug\net10.0\generated.cs`.

**Demo files.** `Samples` has two C# files to translate. In the Pentateuch panel, choose Code → Model and Loose .cs / .vb files; from the command line, use `--source`:
- `Samples\CoffeeMachine.cs`, method `CoffeeMachine.BrewCup`: one method that uses every construct the translator handles (calls, if/else, a loop with a break, a foreach, an early return).
- `Samples\VendingMachine.cs`, method `VendingMachine.Sell`: several methods that call each other, to try Every method (`--all-methods`), Follow calls (`--depth`) and the state diagram (`--state-diagram`).

If opening a project with `--solution` times out after pulling this change, delete `Pentateuch.Translator\bin` and `obj` and build again.

# Contribute
- Work on a branch and open a pull request into `main`.
- Keep GENESYS API code in `Pentateuch.Genesys` and Roslyn code in `Pentateuch.Translator`. Anything both need goes in `Pentateuch.Absyn`.
- Don't commit the GENESYS DLLs. They're licensed, and each person's build uses their own install.
- The requirements and design documents are in the `Documentation` folder at the root of the repo.
