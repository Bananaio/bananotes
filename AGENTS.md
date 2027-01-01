# For AI agents

BanaNotes is a private notebook for Windows, for pen tablets. C#, WPF, .NET 10, no packages.

**Do you want to use someone's notes?** Read [docs/AI-AGENTS.md](docs/AI-AGENTS.md). The rest of this file is about changing the code.

## Rules

- **Never test with real notes.** They are in `%USERPROFILE%\BanaNotes`. Always pass `--library SOME-TEMP-FOLDER`.
- **No network code**, no telemetry, no accounts. The app must be able to say so.
- **No packages.** `nuget.config` has no sources on purpose. PDFium in `third_party` is the only foreign code.
- **Old notes have to open.** Only add fields to the stored classes, with a value that fits when they are missing. Say so in [docs/FILE-FORMAT.md](docs/FILE-FORMAT.md).
- **Agents only add.** Don't give the agent tool ways to change or delete notes, and keep it off by default.
- **Nothing personal** in code, tests or examples.
- Words on screen are short and plain. Say what happened and what to do.

## Build and test

The SDK is in `.tools\dotnet` if there is one, otherwise the installed one is used.

```powershell
.\build.ps1
```

This builds and runs the unit tests in a few seconds. `-Package` also writes `dist\BanaNotes`, and replaces what is there.

The window has its own tests. Build first, then use `$t = ".\tests\BanaNotes.Tests\bin\Release\net10.0-windows\BanaNotes.Tests.exe"`:

| | |
|---|---|
| `& $t --looks SHOTS --library TEMP` | Everything that works without a pointer, about a minute. Writes screenshots. Uses the clipboard |
| `& $t --colors SHOTS --library TEMP` | Colours, textures, several pages at once, straight moves. No pointer, can run beside `--looks` |
| `& $t --ui SHOTS --library TEMP` | A simulated pressure pen. **Moves the real pointer**, so nobody may use the PC meanwhile |
| `& $t --pages SHOTS --library TEMP` | The list of pages, with the real pointer |
| `& $t --bars SHOTS --library TEMP` | Moving tools by holding them, scrolling in all directions, looks of selections. With the real pointer |
| `& $t --fingers --library TEMP` | A simulated touchpad: directions, evenness, throwing, pinching. With the real pointer. Needs a recent Windows 11 |
| `& $t --lag --library TEMP` | How far the ink is behind the pen on screen, and whether the fast ink matches the finished one. With the real pointer |
| `& $t --thick --library TEMP` | Painting fast with thick pens, and pages full of thick strokes. The screen has to be on |
| `& $t --perf --library TEMP` | Speed on a usual page and with thousands of strokes |
| `python tests\agent_check.py dist\BanaNotes TEMP` | The packaged agent tool while the window starts, is open and closes |

Use a new, empty TEMP folder each time. The last line says how many checks failed. For a change on screen, look at the screenshots too.

## How it fits together

| | |
|---|---|
| `Models.cs` | What a page holds. Items never change: an edit swaps an item for a new one with the same `Id` |
| `PageDoc.cs` | An open page. Every edit goes through `Change(removed, added)`, which gives undo and saving for free |
| `Library.cs` | The files, the list of pages, the search. Every file is written beside the old one and then swapped |
| `NoteCanvas*.cs` | The page on screen: drawing, input, editing |
| `WetInk.cs`, `NoteCanvas.Wet.cs` | The stroke being written: Direct2D on a layer above the window, ahead of WPF by about two pictures. WPF draws it instead if that fails or `Settings.FastInk` is off |
| `Fingers.cs` | Two fingers on a touchpad, through Direct Manipulation. Wheel messages are held to one direction by Windows, so they are only used where this isn't there |
| `MainWindow.Bars.cs`, `.Arrange.cs` | Every bar is a list of names in the settings. Dragging changes that list |
| `Textures.cs` | Pictures used as colours. Whatever has a `Texture` also has a plain `Color` that fits, so everything that only knows colours keeps working |
| `PenInput.cs` | The pen, straight from Windows. WPF's own pen input is turned off in the project file |
| `MainWindow*.cs` | The window. One file for each area, such as `.File`, `.Pages`, `.Backup`, `.Agents` |
| `Agents.cs`, `src/BanaNotes.Agent` | What agents may do, the pipe to the open window, and the tool with MCP |
| `Pdf.cs`, `PdfExport.cs` | PDFium, and PDFs written by hand. PDFium allows one call at a time (`Pdf.Gate`) |
| `OneNote*.cs` | Import and export through the OneNote app |
| `app-backup/` | Backups into a cloud folder. Also meant for other apps, so it can't use anything from BanaNotes |

The [README](README.md) says what the app does and lists the other files.
