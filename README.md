# BanaNotes

A private notebook for Windows, made for pen tablets. Write by hand, drop in lecture PDFs, and write on top of them.

- **Private.** No account, no telemetry, and no network code at all. Notes are plain files on your PC. They leave it only if you choose a cloud for automatic backups. That cloud's own app on your PC then uploads them. AI agents get in only if you let them.
- **Portable.** Run `BanaNotes.exe`. Nothing gets installed.
- **Open source.** MIT licence.

## Start

1. Download the zip from [Releases](https://github.com/Bananaio/bananotes/releases/latest) and unpack it.
2. Open `BanaNotes.exe` in the unpacked folder.

It runs on any 64-bit Windows 10 or 11 PC. .NET is included. The app isn't signed, so Windows may warn about an unknown publisher; **More info > Run anyway** starts it. You can also [build it yourself](#build). To move the app, move the whole `BanaNotes` folder, not just the exe.

### Pen tablet

1. Install your tablet's driver (Wacom, Huion, XP-Pen and others).
2. In the driver's settings, turn on **Windows Ink**. Without it the pen acts as a mouse and has no pressure.
3. In BanaNotes, draw on a page, then open **Pen settings** on the Draw tab. It shows the last pressure it read.

The eraser end of the pen erases. The side button is a lasso; you can change that in Pen settings. If the side button does nothing, set it to "right-click" in the tablet's driver.

## What it does

| | |
|---|---|
| Writing | While you write, the ink goes straight to the screen and stays at the tip of the pen. If it flickers on your PC, choose **Normal** under Pen settings |
| Pens | Four pens and two highlighters. Click the one in use again for colour, thickness and pressure. A quick tap makes a clean dot |
| Sizes | Pens, eraser and paper are in millimetres, text in points. Type a number, or step with − and +, the arrow keys or the wheel |
| Colours | Ready-made colours for pens, text, the page and its lines. **Pick from the page** takes a colour from your notes, a PDF or a picture |
| Paper | Plain, lined, squared or dotted, with your own spacing and colours. Can be made the default for new pages |
| Mouse | Once a pen has been used, the mouse points and selects instead of drawing: over text it selects text, and dragging on an empty spot draws a selection frame. Double-click and keep holding to draw a frame anywhere. Pen settings can turn mouse drawing back on |
| Straight line | Hold the pen still at the end of a stroke, or hold Shift. Lines that are almost level or upright are held exactly there. Pen settings has the strength, and 45°, 30° and 15° as well, or turns it off |
| Straight moves | Pictures and PDF pages you drag almost exactly up, down or sideways stay on a straight line, and a thin line shows it. Shift always keeps them on it. Pen settings has the strength, and can turn it on for everything or off |
| PDFs | Use the PDF button, or drop or paste a file. Pages are added one below the other |
| Part of a PDF | **Copy area**: drag a frame, then Ctrl+V. Or select a page and choose **Crop** to cut it, or **Copy this area** to leave it as it is. Crops stay sharp and can be reopened |
| Make room | The up/down arrow tool: drag down to push everything below, or up to close a gap |
| Search | Page titles, typed text, and text inside PDFs. Not handwriting, and not scanned pages |
| Menus | **File** for new things, export, print, backup and the bin. **Draw** for pens and selecting, **Insert** for PDFs and pictures, **View** for appearance, paper and fullscreen |
| Appearance | Light, dark or black, a highlight colour, and large, medium or small spacing. Small leaves the most room for the page. Notebooks in two columns, one column, or hidden until needed |
| Pen style | On **View**: full colour, outline, dots or classic pens in the toolbar, with five rims and three sizes |
| Undo and redo | The first two tools on Draw and in fullscreen, or Ctrl+Z and Ctrl+Y |
| Selection area | On **View**, under Pointer: eight ready-made looks, one of them like OneNote, or your own mix of colour, transparency, texture, rim, corners and a glow around selected ink. Also whether the frame and the lasso select what they touch, what is half inside or only what is completely inside |
| Pointer | On **View**: the shape that follows the pen or mouse, separately for drawing and selecting, with size, colour and five rims. The size can follow the pen. It disappears while the pen writes, unless you choose otherwise. Without a rim it still keeps a hair-thin edge where it would be hard to see |
| Toolbars | Hold a tool, a pen or a tab for a moment and drag it to its new place. Esc puts it back. Right-click a bar to add and remove things, and for **Toolbar settings**, where moving can be locked |
| Fullscreen | F11. The bar at the top shows undo, redo, your pens and the eraser. The three dots switch it to all tools or to nothing, and add more to it. It can be arranged like the other bars |
| Pens | The plus next to the pens adds one. Right-click a pen to change, duplicate, move or remove it. Removed pens can be brought back |
| Pages inside pages | Drag a page to the right, or drop it on another page, to put it inside. There are three positions. The small arrow hides and shows the pages inside, and moving or deleting a page takes them along |
| Several pages | Ctrl or Shift and click, or draw a frame from an empty spot in the list. Then drag them, also onto another section, or right-click to change the paper and colour of all of them, or to duplicate, move, export, print or delete them |
| Notebooks and sections | Right-click for a new section, a name or a colour. Hold one and drag it to its new place. Sections can go to another notebook. Notebooks show their colour on the whole row or as a small book |
| My tools (beta) | A toolbar of your own. Add pens and tools with the plus or a right-click, and rename the tab |
| Colours and sizes | Every colour panel starts with the last 10 colours you used, separately for ink and for pages. Unusual sizes are remembered too |
| Textures (experimental) | Every colour panel for pens, ink, pages, notebooks and sections has **Add a texture**. It repeats a picture with a pattern in place of a colour, in the size you choose. On pages it can also be softer. In OneNote files it becomes one colour |
| Moving around | On a touchpad, the page follows two fingers directly in every direction, glides on when you let go, and pinching zooms. With a wheel, scrolling and zooming glide |
| Export | A page, a section or a whole notebook as A4 PDF, long PDF or OneNote file. A single page also as a picture. A4 can be portrait, landscape, or automatic, which picks for each page: landscape for slides and wide notes. In landscape, slides fill a sheet each |
| Import | Pages from OneNote, see below |
| Print | With a preview, from File or with Ctrl+P. Portrait, landscape or automatic, like Export |
| AI agents | Can read your notes and add to them, if you allow it under File, see below |
| Deleted things | Go to the bin under File until you empty it |

### OneNote

If the OneNote desktop app is installed, **File > Import** copies notebooks, sections or single pages from it, or from a `.one` or `.onepkg` file. The originals are not changed. **File > Export > OneNote file** goes the other way. BanaNotes asks the OneNote app on this PC for the pages and does not go online for it. OneNote itself may still sync as usual.

- Handwriting stays handwriting, with colour, thickness and pressure. Text keeps its looks, printed PDFs become the real PDF pages, and pictures, dates and paper lines come along.
- Simplified: tables become text and lines, formulas become one line of text, most tags become a star, and pens with a pattern (Galaxy) become one colour. The import lists the pages this affects.
- Not copied: recordings and attached files other than PDFs. Their names are noted on the page. Sections with a password have to be unlocked in OneNote first.
- OneNote hands over about 60 separate pieces of handwriting a second, so a page with 1000 strokes takes about 17 seconds. You can keep writing in the meantime.
- In exported files, shapes become pen strokes.

### AI agents

Under **File > AI agents** you can let AI programs on your PC, such as Claude, read your notes, or read and add. They can search, read text and PDFs, look at a page with handwriting, and add text and pages. They can't change or delete anything. It is off until you turn it on, and the same page has what you need to connect them.

What an agent reads usually goes to the company behind it. More in [docs/AI-AGENTS.md](docs/AI-AGENTS.md). Agents that work on the code start with [AGENTS.md](AGENTS.md).

### Keys

| Key | | Key | |
|---|---|---|---|
| 1 to 6 | Pens and highlighters | Ctrl+Z / Ctrl+Y | Undo / redo |
| V | Select | Ctrl+C / X / V / D | Copy / cut / paste / duplicate |
| L | Lasso | Ctrl+N | New page |
| T | Text | Ctrl+F | Search |
| E | Eraser | Ctrl+wheel | Zoom |
| S | Shapes | Space | Hold to move the page |
| A | Copy area | F11 | Fullscreen |
| I | Insert space | F2 | Rename the page |
| | | F9 | Show or hide the notebooks |
| | | Ctrl+P | Print |

## Your notes

They are in `%USERPROFILE%\BanaNotes`, not in Documents, because OneDrive often uploads that folder.

- `library.json` lists notebooks, sections and pages. `pages` has one readable file per page. `assets` holds PDFs and pictures. The format is described in [docs/FILE-FORMAT.md](docs/FILE-FORMAT.md).
- **Back up** with File > Backup, or by copying the folder. To go back to a backup file, close the app and unpack it into this folder. **Automatic backups** can be turned on there too, to one or several places: Let's Go Cloud (Jottacloud), OneDrive, Google Drive, Dropbox, iCloud Drive or Nextcloud if their app is set up on this PC, or any folder, such as a USB stick. While you work, changes go to `Backups/BanaNotes` there every half hour, unencrypted, with one backup kept for each day. Bringing a day back adds its notebooks next to yours. The code for it can be used by other apps, see [app-backup/APP-BACKUP.md](app-backup/APP-BACKUP.md). Changes save by themselves about a second after you make them, and text every few seconds while you type.
- The files are not encrypted. Turn on BitLocker or device encryption if others can reach your PC.
- To keep notes elsewhere, close the app, move everything to the new folder, then create `%USERPROFILE%\BanaNotes\location.txt` containing the new path.

## Build

Needs the .NET 10 SDK, either installed or unpacked in `.tools\dotnet`. There are no other downloads.

```powershell
.\build.ps1 -Package
```

This builds, runs the checks and writes `dist\BanaNotes`. To test the real window with a simulated pressure pen (it uses the pointer and clipboard for a few seconds):

```powershell
.\tests\BanaNotes.Tests\bin\Release\net10.0-windows\BanaNotes.Tests.exe --ui C:\temp\shots --library C:\temp\testnotes
```

`--pages` instead of `--ui` tests the list of pages with the mouse, `--bars` the toolbars, scrolling and selections, and `--fingers` a simulated touchpad (recent Windows 11 only). To test every colour, spacing and layout without touching the pointer, use `--looks` instead of `--ui`. With OneNote installed, `--onenote` added to that also tests export and import through the window, and `--onwrite C:\temp\one` tests a round trip in detail.

| File | |
|---|---|
| `PenInput.cs` | Reads the pen from Windows Ink |
| `NoteCanvas*.cs` | The page: drawing and zoom, tools, editing |
| `MainWindow*.cs`, `Look.cs` | The window: menus and layout, the File page, colours and spacing |
| `PageTree.cs`, `MainWindow.Pages.cs` | Pages inside pages, and choosing and dragging in the list |
| `MainWindow.Bars.cs`, `MainWindow.Arrange.cs` | What is on the toolbars, and moving it around |
| `WetInk.cs`, `NoteCanvas.Wet.cs` | The stroke being written, straight to the screen |
| `SelectArea.cs` | How the selection area looks and what it takes |
| `Textures.cs`, `MainWindow.Colors.cs` | Pictures used as colours, and the colours of notebooks and sections |
| `MainWindow.Paper.cs` | The paper of one page or several |
| `NoteCanvas.Motion.cs`, `Fingers.cs` | Fluid scrolling and zooming, and two fingers on a touchpad |
| `Panels.cs` | Number boxes and ready-made colours |
| `Library.cs`, `PageDoc.cs`, `Models.cs` | Files, search, undo, and what a page holds |
| `Pdf.cs`, `PdfExport.cs` | Reading and writing PDFs |
| `MainWindow.Backup.cs`, `app-backup` | Automatic backups. The code in `app-backup` can be used by other apps |
| `Agents.cs`, `MainWindow.Agents.cs`, `src/BanaNotes.Agent` | Access for AI agents, and the tool they use |
| `OneNote*.cs`, `MainWindow.OneNote.cs` | Talking to the OneNote app, and turning its pages into BanaNotes pages and back |

PDFs are handled by [PDFium](https://pdfium.googlesource.com/pdfium/) (BSD and Apache licences, in `third_party\pdfium`), from the [pdfium-binaries](https://github.com/bblanchon/pdfium-binaries) build named in `VERSION`.

BanaNotes is an independent project. It contains no OneNote code. OneNote is a Microsoft product; importing and exporting its files needs the OneNote app.
