# The files of BanaNotes

Everything is in one folder, usually `%USERPROFILE%\BanaNotes`. If that folder has a `location.txt`, the notes are in the folder named there. All JSON is UTF-8, and the names are case-sensitive.

Reading the files is safe at any time. **Writing to them while BanaNotes is open is not**, since it keeps pages in memory and would overwrite the change. To add notes, use the tool in [AI-AGENTS.md](AI-AGENTS.md). If you do write files, close BanaNotes and make a copy first.

| | |
|---|---|
| `library.json` | Notebooks, sections, pages and the bin |
| `pages/ID.json` | One page. ID is the page's `Id` without dashes |
| `assets/HASH.pdf`, `.png`… | PDFs and pictures, named after the SHA-256 of their content. Never changed once written |
| `settings.json` | Pens, colours, layout. Can be left out |
| `index/` | Text for the search. Made again when missing |
| `backup.json` | When this PC last made an automatic backup |
| `*.bak` | The version before. Used if a file is damaged |

## library.json

```json
{
  "Format": 1,
  "Notebooks": [{
    "Id": "48f17d15-e5fb-49ff-8a5c-06889e4344cc", "Name": "Winter semester",
    "Sections": [{
      "Id": "21229de0-b312-454f-8f8c-7423c3fee0cc", "Name": "Analysis", "Color": "#3E7C4F",
      "Pages": [{ "Id": "03ae9154-35e0-42bc-a4d8-97bbeb6dbf44", "Title": "Fourier series", "Created": "2026-12-30T13:48:46+01:00", "Level": 1 }]
    }]
  }],
  "Bin": []
}
```

`Level` is how deep a page lies inside the pages above it, from 0 to 2, and is left out when 0. `Folded` hides the pages inside. Pages that exist as files but are missing from the list are added to it at the next start.

A notebook can have a `Color` too. Without one it is shown plain.

## pages/ID.json

```json
{
  "Format": 1, "Id": "03ae9154-35e0-42bc-a4d8-97bbeb6dbf44", "Title": "Fourier series", "Created": "2026-12-30T13:48:46+01:00",
  "Paper": { "Kind": "Lined", "Spacing": 28, "Color": "#FFFFFF", "Line": null },
  "Items": [
    { "type": "text", "Id": "…", "Z": 1, "Text": "Every periodic function is a sum of waves.", "X": 60, "Y": 150, "W": 0, "Size": 16, "Bold": false, "Color": "#1B1B1B" }
  ]
}
```

- Lengths are in units of 1/96 inch, from the top left corner. The page has no end. The title is above y = 112.
- `Paper.Kind` is `Blank`, `Lined`, `Grid` or `Dots`. `Line` null means a colour that fits.
- `type` has to be the first field of an item. `Id` is a GUID. A higher `Z` lies further in front, but pictures and PDFs are always behind ink and text.
- A page with an unknown `type` can't be opened.

| `type` | Fields |
|---|---|
| `stroke` | `Points`: x, y, pressure (0 to 1), again and again. `Color`, `Width`, `Highlighter`, `Pressure` (whether pressure changes the thickness) |
| `shape` | `Kind`: `Line`, `Arrow`, `Rectangle` or `Ellipse`. `X1`, `Y1`, `X2`, `Y2`, `Color`, `Width` |
| `text` | `Text`, `X`, `Y`, `W` (where lines wrap, or 0 for no wrapping), `Size`, `Bold`, `Color`, `Font`?, `Runs`? |
| `media` | `Asset`: file name in `assets`. `Page`: page of the PDF from 0, or -1 for a picture. `X`, `Y`, `W`, `H`: the visible part. `CropX`, `CropY`, `CropW`, `CropH`: which part that is, from 0 to 1 |

`Runs` gives parts of a text their own look: `Start`, `Length`, and any of `Bold`, `Italic`, `Underline`, `Strike`, `Color`, `Mark` (marker colour), `Font`, `Scale` (compared with `Size`).

## Textures

Notebooks, sections, `Paper`, strokes and shapes can have a `Texture` beside their `Color`. It is a picture that is repeated in place of the colour. `Color` is then the average of the picture, or the paper below a softer one, and can be used alone. Programs that don't know textures can leave them out.

```json
"Texture": { "File": "HASH.png", "Size": 76, "X": 12, "Y": 40, "Strength": 1 }
```

`File` is in `assets`. `Size` is the width of the pattern, and `X` and `Y` are where it starts, 0 when left out. `Strength` is from 0 to 1 and only counts for paper. If the left and right or the top and bottom edges of the picture don't meet, it is repeated mirrored.
