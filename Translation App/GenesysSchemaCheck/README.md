# GENESYS Schema Check

A small read-only program that logs in to a GENESYS project and reports how each
entity class the Translation Tool needs can be reached through the Client API.

## Why it exists

Three things in the requirements depend on one unanswered question.

- **`C-7`** holds that entity classes are defined per project and may be aliased,
  so the tool must not assume class names.
- **`CM-2.1` and `CM-2.2`** require the tool to read the project schema at run
  time and address classes by what the schema reports.
- **`V-13`** is the verification test: against a project whose schema renames a
  class, the tool connects, opens the project and addresses that class correctly.

Vitech's API guide documents no way to enumerate a schema, so this document measures
it live instead.

## Build and run

The GENESYS assemblies are licensed and are not in this repository. Point the
build at a local installation:

```powershell
dotnet build "-p:GenesysDir=C:\Program Files\Vitech\GENESYS 2026 University Edition"
```

`GenesysDir` is the property `Pentateuch.Genesys` already uses in this
repository. The build fails with a clear message if that path does not contain
`Vitech.Genesys.Client.dll`, rather than quietly producing an executable with no
vendor code in it.

```powershell
.\bin\Debug\net48\GenesysSchemaCheck.exe --project ScratchProject
.\bin\Debug\net48\GenesysSchemaCheck.exe --project ScratchProject --all
.\bin\Debug\net48\GenesysSchemaCheck.exe --project ScratchProject --class Requirement
```

It logs in, reads, and changes nothing. The GENESYS service must be running.
