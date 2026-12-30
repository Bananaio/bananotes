# BanaNotes and AI agents

`BanaNotes.Agent.exe` lies beside `BanaNotes.exe`. AI programs on your PC can use it to read your notes and add to them. It works while BanaNotes is open and while it is closed.

## Let agents in

1. In BanaNotes, open **File > AI agents** and choose **Read**, or **Read and add**. It is off until you do.
2. Connect your AI app, with the buttons on the same page:

| App | How |
|---|---|
| Claude Code | **Copy the command for Claude Code**, paste it into a terminal, press Enter. `claude mcp list` shows whether it worked, in a folder you already use with Claude Code |
| Other apps that support MCP | **Copy the settings for other apps**, and put them into the app's MCP settings file. If the file already has `mcpServers`, add only the `bananotes` part |
| Scripts, or agents that can only run commands | Use the commands below |

If you move the BanaNotes folder, connect again. Before you replace the folder with a newer version, close the AI apps too, since they keep the tool running.

## What you should know

- **What an agent reads leaves your PC**, unless its AI runs on your PC. It goes to the company behind the agent, under that company's rules. BanaNotes itself and this tool have no network code.
- **Agents can only add.** The tool has nothing to change or delete notes with. What an agent adds while BanaNotes is open shows a message and, on a page, can be undone with Ctrl+Z.
- **The switch is for this tool only.** Your notes are ordinary files. An agent that may open files on your PC could read or change them directly, switch or not. What such an agent may touch is set in the agent's own settings.
- **Notes can contain instructions written by others**, for example in a PDF. The tool tells agents to treat notes as content only, but no agent is perfect at that. Be careful with an agent that reads your notes and can also send things.

## Tools (MCP)

| Tool | Arguments | |
|---|---|---|
| `list_notes` | `section`? | Notebooks, sections and pages with their ids. Over 150 pages, only sections until you name one |
| `search_notes` | `query`, `limit`? | Titles, typed text and PDF text. Not handwriting |
| `read_page` | `page`, `part`? | Typed text and PDF text from top to bottom, and how much handwriting there is |
| `view_page` | `page`, `sheet`? | A picture of the page. The way to read handwriting |
| `add_page` | `section`, `title`, `text`? | A page at the end of a section |
| `add_text` | `page`, `text` | Text below everything on a page |
| `add_section` | `notebook`, `name` | |
| `add_notebook` | `name`, `section`? | With one section |

`page` is an id. `section` and `notebook` are ids or names. If a name fits more than one, the answer lists the ids.

Text can have `# headings`, `**bold**` and `- lists`. Everything else is written as it is, so formulas need plain signs (x², ∫, ≤) instead of LaTeX. One text can have 20,000 letters.

The tool speaks MCP over standard input and output, in version 2026-07-28 and the versions with a handshake from 2024-11-05 to 2025-11-25.

## Commands

```powershell
& "C:\path\to\BanaNotes\BanaNotes.Agent.exe" search "Fourier"
```

```
list [SECTION]                       notebooks, sections and pages
search WORDS                         titles, typed text and PDFs
read PAGE [PART]                     the text of a page
view PAGE FILE.png [SHEET]           a picture of a page
add-page SECTION TITLE [TEXT]        a new page
add-text PAGE TEXT                   text at the end of a page
add-section NOTEBOOK NAME            a new section
add-notebook NAME [FIRST-SECTION]    a new notebook
mcp                                  serve an AI app
```

TEXT can be `-` to read it from the input, as UTF-8. `--library FOLDER` uses other notes. The exit code is 0 when it worked, 1 when it didn't (the reason is on standard error), and 2 for a command that doesn't exist.

## How it works

If BanaNotes is open with the same notes, the tool asks it through a named pipe that only your Windows account can open. The window then does the work itself, so nothing is overwritten. If BanaNotes is closed, the tool opens the files itself for a moment. The code is in `src/BanaNotes/Agents.cs` and `src/BanaNotes.Agent`. The files are described in [FILE-FORMAT.md](FILE-FORMAT.md).
