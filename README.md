# .NET Variable Dumper

A Windows desktop tool that lists the fields in a .NET program, shows their values and lets you change them. It works in two modes:

- **Static (DLL)** reads a `.dll` or `.exe` from disk without running any of its code.
- **Live (Process)** reads current values from a running process or a memory dump.

![Static mode showing field values recovered from a DLL](DotNetVariableDumper/docs/static-mode.png)

## Features

| | Static mode | Live mode |
|---|---|---|
| Source | .NET DLL or EXE file | Running process or `.dmp` file |
| Engine | [AsmResolver](https://github.com/Washi1337/AsmResolver) | [ClrMD](https://github.com/microsoft/clrmd) |
| `const` fields and enum members | Yes | No, they do not exist at runtime |
| Static fields | Starting value, where it can be worked out | Current value |
| Instance fields | Name and type only | Values from reachable objects |
| Structs, classes, arrays, lists | Primitive array initializers | Expanded inline |
| Editing | Saved to a new file | Written to the running process |

You can also browse by module, type and field, choose which types to list, filter and sort the results, and export them to JSON or CSV.

## Getting started

You need Windows 10 or 11 and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) or later.

```powershell
git clone <https://github.com/qutrishot-cmd/VariableDumper>
cd DotNetVariableDumper
dotnet run -c Release
```

You can also open `DotNetVariableDumper.csproj` in Visual Studio 2022 and press F5. NuGet restores both libraries, and there is nothing native to install.

To build a standalone copy that runs without .NET installed:

```powershell
dotnet publish -c Release -r win-x64 --self-contained -o publish/win-x64
```

## Usage

### Read a file

1. Select **Static (DLL)**.
2. Click **Open File** and choose a .NET assembly, or drag one onto the window.
3. Click **Dump**.

For apps built with .NET Core or .NET 5 and later, open `App.dll`. The `App.exe` next to it is only a native launcher.

### Read a running process

1. Select **Live (Process)**.
2. Click **Attach Process**, then pick a process or type its PID.
3. Click **Dump**. Click it again whenever you want fresh values.

The process is paused while a dump is running and resumes when it ends. **Open File** loads a memory dump in this mode.

![Live mode showing values from a running process](DotNetVariableDumper/docs/live-mode.png)

The **Live Options** menu controls whether instance fields are read, whether framework types are included, and how many objects of each type are listed (10 by default).

### Choose which types to show

Use the **Types** button next to the filter box to tick the types you want, such as `string`, `int` or `uint`. The tree and the list both follow it. Exports always include every type.

![The Types button set to string, int and uint](DotNetVariableDumper/docs/type-picker.png)

### Change a value

Select a field and click **Edit Value**, or double-click its row. Numbers can be decimal or hex (`0xFF`), and enums accept names, numbers or combinations such as `Read | Write`.

![The Edit Value dialog](DotNetVariableDumper/docs/edit-value.png)

**In static mode**, edits stay in memory until you click **Save Modified**, which writes a new file. The original is never overwritten. You can edit:

- `const` fields, except `decimal`
- static fields that start with a simple constant
- static fields that nothing assigns yet

**In live mode**, the new value goes straight into the running process. You can edit numbers, `bool`, `char`, `decimal`, enums and strings, in both static and instance fields.

### Shortcuts

| Key | Action |
|---|---|
| Ctrl+O | Open file |
| Ctrl+P | Attach to process |
| F5 | Dump |
| F2 | Edit the selected value |
| Ctrl+S | Save the modified assembly |
| Esc | Cancel the dump |
| Ctrl+E | Export |
| Ctrl+F | Filter |

## Reading the results

The **Source** column says where each value came from:

| Source | Meaning |
|---|---|
| `Constant table` | A `const` field or enum member, read exactly |
| `DecimalConstant attribute` | A `const decimal`, which C# stores in an attribute |
| `FieldRva data` | Raw bytes embedded in the file |
| `inferred from .cctor` | Worked out from the static constructor's IL |
| `inferred from .cctor (conditional)` | Same, but the constructor has branches, so this assignment may not run |
| `Metadata only` | The field exists, but the file does not contain its value |
| `Static field`, `Thread static`, `Instance ...` | Read from memory in live mode |
| `Unreferenced instance ...` | .NET Framework only. An object found on the heap with no visible reference. It may be garbage |

Text in angle brackets is a status, not a value:

| Status | Meaning |
|---|---|
| `<computed at runtime>` | The static constructor calculates the value, so it is not guessed |
| `<no initial value found>` | Nothing in the static constructor assigns the field. It usually starts as `0`, `false` or `null` |
| `<not initialized>` | The type has not been used yet in the running process |
| `<unavailable>` | ClrMD could not find where the field is stored |
| `<memory not available>` | The memory could not be read, usually because a dump file does not include it |

## Limitations

- **Types appear in live mode only after they are loaded.** A type the program has not used yet is not listed.
- **Generic and `[ThreadStatic]` statics need .NET 9 or later.** On .NET 8 and .NET Framework, ClrMD cannot locate them and they show as `<unavailable>`. Ordinary statics work on all of them.
- **.NET 10 allocates static storage lazily.** The tool checks that a field is initialized and readable before reading it, so you see a status instead of a misleading `0`.
- **Use full memory dumps.** Heap-only dumps leave out many primitive static fields.
- **32-bit processes need a 32-bit build.** Publish one with `-r win-x86`. It cannot read 64-bit processes.
- **Some processes need administrator rights.** Run the tool as administrator to read a process that is elevated or belongs to another user.
- **Static analysis is pattern matching.** It recognizes constants, strings and primitive arrays. It does not run or emulate code, so obfuscated or encrypted values are not recovered.
- **Single-file and Native AOT apps** cannot be opened in static mode.

When you open a memory dump from another computer, ClrMD may download a matching debugging library from Microsoft's public symbol server.

### Limits on editing

- **A changed `const` does not affect code that already uses it.** The compiler copies constants into the code that uses them.
- **Live strings must keep their length.** Pad shorter text with spaces. Identical strings are often shared, so other variables may change too.
- **`readonly` fields may appear not to change.** Code that is already compiled can keep using the old value.
- **Live edits can crash the target or corrupt its data** if the program does not expect the new value. Save your work in it first.
- **Editing a signed assembly breaks its signature.** Programs that check it will refuse to load the file.
- **Memory dumps are read-only.** So are arrays, nested struct members, `null` strings and object references.

## Project structure

```
Forms/        Windows and layout. No dumping logic.
ViewModels/   UI state and commands, with no Windows Forms code.
Services/     IVariableDumper, both engines, value editing, export and process listing.
Models/       DumpResult, FieldEntry and options.
```

Both engines implement `IVariableDumper` and return the same `DumpResult`, so the UI, filtering and export work the same way for each.

## Responsible use

Use this tool only on software and processes you own or have permission to inspect or modify. Do not use it to cheat in online games or get around licensing. Dumps and exports can contain passwords, tokens and personal data, so check them before you share them.
