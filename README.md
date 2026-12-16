# GENESYS Translation Tool

A tool that translates between GENESYS models and source code, so engineers who model in GENESYS can
share their logic as code and bring existing code into GENESYS without
rebuilding it by hand.

## What works

- **Code to activity.** Point the tool at a C# or Visual Basic solution,
  project or file and name a method. It builds that method's activity diagram
  in a GENESYS project, lists the changes it proposes, and writes them once you
  agree.
- **Panel inside GENESYS.** A Pentateuch button on the Custom ribbon runs the
  same translation on the project you have open.


## What's in this repository

| Folder | What it holds |
|---|---|
| [Translation App](Translation%20App) | The tool itself: the translator, the GENESYS host, the in-GENESYS panel and their tests |
| [Documentation](Documentation) | Requirements, software design, UML design, architecture choices and tool selection |
| [Sample API](Sample%20API) | Vitech's GENESYS API samples, kept for reference |
| [Sample GENESYS](Sample%20GENESYS) | Example GENESYS projects (`.gnux`) to import and experiment with |

## Getting started

You need Windows, the .NET 10 SDK and .NET Framework 4.8. Writing to a real
project also needs GENESYS 2026 University Edition.

```powershell
cd "Translation App"
dotnet build Pentateuch.slnx
dotnet test Pentateuch.Absyn.Tests
```

Then preview a translation of one of the samples:

```powershell
dotnet run --project Pentateuch.Translator -- code-to-activity --source Samples\CoffeeMachine.cs --entry CoffeeMachine.BrewCup
```
