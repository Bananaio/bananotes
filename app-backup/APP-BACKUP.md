# Backing up an app

This is for whoever (person or AI chat) adds automatic backups to an app. It describes what every app does the same way, so that all backups end up in one place and can be brought back the same way.

The code backs up to Let's Go Cloud, MediaMarkt's version of Jottacloud, through the app that comes with it. That is the default. The same code also backs up to OneDrive, Google Drive, Dropbox, iCloud Drive, Nextcloud, or any folder, such as a USB stick. An app that others may use should offer all of them and turn none on by itself.

## In short

- Every app backs itself up. There is no central service.
- In Let's Go Cloud, backups go to **`Archive/Backups/<App name>/`**, for example `Archive/Backups/BanaNotes/`. In a folder they go to `Backups\<App name>\` inside it. Each app uses only its own folder.
- No password and no encryption, on purpose: a backup can be opened without the app, and there is no password to lose. So don't add either. The app has to say that its backups aren't encrypted.
- Use the ready-made code next to this file, and copy it into the app:
  - C#: `CloudBackup.cs` (one file, no packages, .NET 10)
  - Python: `cloud_backup.py` (one file, standard library only, Python 3.10 or newer)
  - Another language: follow "How it is stored" and "What the tool does" below.
- BanaNotes is the example to copy from: `../src/BanaNotes/MainWindow.Backup.cs`.

## Rules

1. **Only touch `Backups/<App name>/`.** Other folders there belong to other apps, or to the user. Never list, change or delete anything in them. The code refuses a folder that already holds something else.
2. **Never delete a backup.** They are small, and code that can't delete can't destroy a backup. If old backups ever have to go, the user deletes them.
3. **Never write a backup over the app's current data.** Bring it back into an empty folder, then let the app add it next to what is there, or swap it in only after keeping a copy of the current data.
4. **Check that every backup arrived**, by comparing its MD5. "The command didn't fail" is not enough.
5. **Say when it doesn't work.** Show the time of the last good backup, and warn by itself when it is more than 3 days old. A backup that stopped quietly is the worst case.
6. **Don't get in the way.** Run it in the background, never while the user is in the middle of something, and never make closing the app wait for it.
7. **No secrets in a backup**: no passwords, tokens or keys. If the app keeps some, leave them out and tell the user.
8. **Ask the user before the first upload of a new app**, and let them turn it on and off in the app.

## Using the code

C#:

```csharp
using AppBackup;

var backups = new AppBackups(new LetsGoCloud(), "MyApp");

// Blocks for some seconds, so not on the window's thread.
await Task.Run(() => backups.Save(
    files: [new("data.json", @"C:\...\data.json"), new("pages/1.json", @"C:\...\pages\1.json")],
    once:  [new("media/3f2a9c.mp4", @"C:\...\media\3f2a9c.mp4")]));

List<BackupCopy> all = backups.All();          // newest first
backups.Load(all[0], @"C:\...\an empty folder");
```

Python:

```python
import cloud_backup as cb

cb.save("MyApp", {"data.json": r"C:\...\data.json"}, once={"media/3f2a9c.mp4": r"C:\...\3f2a9c.mp4"})
newest = cb.copies("MyApp")[0]
cb.load("MyApp", newest, r"C:\...\an empty folder")
```

### Other places

C#: `BackupPlace.Find()` lists the services that are set up on this PC. Show them as choices, remember the `Id` of each chosen one, and open it later:

```csharp
foreach (var id in chosen)
{
    var place = BackupPlace.Get(id);                      // null if it isn't on this PC any more
    if (place != null) new AppBackups(place.Open(), "MyApp").Save(files, once);
}
var stick = BackupPlace.Of(@"E:\", "MyApp");              // a folder the user picked
```

Python: every function takes `place=`, a folder, for example `cb.save("MyApp", files, place=r"C:\...\OneDrive")`. Without it, Let's Go Cloud is used.

- These services keep a folder on the PC, and their own app uploads it. So there is no sign-in, no key and no network code. It also means that "backed up" only says the file is in that folder. `BackupPlace.Uploads` tells whether the service's app is running.
- Back up to each place separately, and catch errors for each. A stick that isn't plugged in must not keep the others from getting theirs.
- Don't read files in these folders just to compare them. They may be online only, and reading downloads them.
- OneDrive was found on a real PC. How Google Drive, Dropbox, iCloud Drive and Nextcloud are found comes from their documentation or usual setup, and **isn't tested with the real apps**. If one doesn't show up, its folder can be picked by hand.

Problems come as `BackupException` (C#) or `BackupError` (Python), with a message that can be shown to the user as it is.

**What goes where**

- `files`: everything small or changing. Packed into one zip each time.
- `once`: large files that never change under the same name, such as PDFs, pictures or videos. Each is uploaded only once. **The name has to come from the content** (a hash). If a file can change but keep its name and size, the change is *not* noticed, so it belongs in `files`.
- Leave out caches, search indexes, logs and anything the app can make again.

**A complete state.** Save everything first and don't write while packing. For SQLite, don't copy the open database file: make a copy with `VACUUM INTO` or the backup API, and back up that copy.

**When.** What BanaNotes does, and what fits most apps:

- one minute after start, then every 5 minutes, look whether something changed
- if so, and the last backup is at least 30 minutes old, make one
- nothing changed: no backup
- it failed: try again at the next look
- a "Back up now" button that always makes one

Remember the time of the last backup, a fingerprint of the data at that moment and the last problem in a small file on the PC, not in the backup.

## How it is stored

```
Backups/MyApp/
  about.txt                   says what this is, and marks the folder as this app's
  2026-12-29 MYPC.zip         one for each day and computer
  2026-12-30 MYPC.zip         a later backup on the same day replaces it
  once/
    3f2a9c.mp4                large files, shared by all days
```

The computer's name keeps two PCs from replacing each other's backups. In the name, everything except letters, digits, `_` and `-` becomes `-`.

Every zip holds the app's files and a `backup.json`:

```json
{
  "Format": 1,
  "App": "MyApp",
  "Computer": "MYPC",
  "Made": "2026-12-30T20:15:00",
  "Once": [ { "Name": "media/3f2a9c.mp4", "Size": 1234567, "Md5": "..." } ]
}
```

`Name` is where the file belongs. In the cloud it is `once/` plus the last part of the name, so those last parts have to be unique.

**Bringing it back by hand**, without the app: unpack the zip, then copy each file in the list from `once` to its `Name`.

## What the Let's Go Cloud tool does

The code runs `jotta-cli.exe`, which comes with the Let's Go Cloud app and talks to it on the same PC:

`C:\Program Files\LetsGo\Update\Data\Current\jotta-cli.exe`

The Let's Go Cloud app has to be running. It starts with Windows.

| To | Command |
| --- | --- |
| Upload a file | `jotta-cli archive "C:\...\file.zip" "--remote=Backups/MyApp/file.zip" --nogui` |
| List a folder | `jotta-cli ls "Archive/Backups/MyApp" --json` |
| Download a file | `jotta-cli download -O "Archive/Backups/MyApp/file.zip"` (the content comes as output) |

These were tried in December 2026, with version 26.12 of the app. They are worth knowing before writing anything of your own:

- **Capital letters count.** The folder is `Backups`. With `backups` it stops with an error.
- With `archive`, the place starts *inside* Archive (`Backups/...`). With `ls` and `download` it starts with `Archive/`.
- **A new or replaced file shows up in the list only after about 5 seconds.** Look again every second, for up to a minute, before calling it a failure.
- **`download` without `-O` returns before the file is there.** It only starts the download. With `-O` it waits.
- **A folder that doesn't exist is not an error**: `ls --json` says `nothing found`, which isn't JSON, with exit code 0.
- Uploading to a name that exists replaces the file. Missing folders are made by themselves.
- Upload single files. Uploading a folder runs in the background, so you don't learn whether it worked.
- `Checksum` in the list is the MD5 of the file. An empty list has no `Files` entry.
- Errors start with `ERROR` and give exit code 1.
- Always set a time limit, and give the command no input, so that it can't wait for an answer.
- Start it without a window (`CreateNoWindow`, `CREATE_NO_WINDOW`).

Jottacloud calls this tool a beta, so an update could change it. The check in rule 4 and the warning in rule 5 are there for that.

## Before saying it is done

- [ ] Test with a pretend cloud (a folder) first. `ICloud` in the C# file is made for that, and `PretendCloud` in BanaNotes' `tests\BanaNotes.Tests\BackupTest.cs` can be copied.
- [ ] Test once with the real cloud, in `Archive/Backups/<App name> test`, never in the app's real folder. Ask the user before deleting that test folder.
- [ ] Bring a backup back and compare it byte for byte.
- [ ] Try it offline, or with a pretend cloud that fails: the app keeps working and shows the problem.
- [ ] Try it with an unchanged app: nothing is uploaded.
- [ ] Look at the real folder in the cloud after the first real backup.

## Apps that use it

| App | Folder | Notes |
| --- | --- | --- |
| BanaNotes | `Backups/BanaNotes` | Choosing places and bringing back: File > Backup |

Add your app here.
