"""Backups of one app to Let's Go Cloud (Jottacloud) or a folder. One file, only the standard library, Python 3.10 or newer.

The same rules and files as CloudBackup.cs, so either can read the other's backups. See APP-BACKUP.md.
For Let's Go Cloud it starts jotta-cli, which comes with that app and uses its sign-in. Any other place is a folder: one that
OneDrive, Google Drive or Dropbox uploads, a USB stick, another disk. Nothing is ever deleted there.

    import cloud_backup as cb
    cb.save("MyApp", {"data.json": r"C:\\...\\data.json"}, once={"media/3f2a.mp4": r"C:\\...\\3f2a.mp4"})
    newest = cb.copies("MyApp")[0]
    cb.load("MyApp", newest, r"C:\\some\\empty\\folder")
    cb.save("MyApp", {...}, place=r"C:\\Users\\me\\OneDrive")   # the same in OneDrive\\Backups\\MyApp
"""
import datetime, hashlib, json, os, platform, re, shutil, subprocess, tempfile, time, zipfile
from pathlib import Path

ROOT = "Backups"  # The cloud minds capital letters.


class BackupError(Exception):
    """Something the user should read. The message is written for them."""


def find_tool():
    places = [os.environ.get("JOTTA_CLI"),
              os.path.join(os.environ.get("ProgramW6432") or os.environ.get("ProgramFiles", r"C:\Program Files"), "LetsGo", "Update", "Data", "Current", "jotta-cli.exe"),
              shutil.which("jotta-cli")]
    for p in places:
        if p and os.path.isfile(p):
            return p
    raise BackupError("The Let's Go Cloud app isn't installed on this PC.")


def _run(*args, patience=60, to=None):
    try:
        r = subprocess.run([find_tool(), *args], stdin=subprocess.DEVNULL, stdout=to or subprocess.PIPE, stderr=subprocess.PIPE,
                           timeout=patience, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    except subprocess.TimeoutExpired:
        raise BackupError("Let's Go Cloud did not answer in time. Is the PC online?") from None
    out = b"" if to else r.stdout
    said = (r.stderr + b"\n" + out).decode("utf-8", "replace").strip()
    if r.returncode or said.startswith("ERROR"):
        if "connect" in said.lower() or "login" in said.lower():
            raise BackupError(f"The Let's Go Cloud app isn't running or isn't signed in. Open it once, then try again. ({said[:200]})")
        raise BackupError("Let's Go Cloud reports: " + said[:200])
    return out.decode("utf-8")


def _reach(place):
    if not os.path.isdir(place):  # A stick that isn't plugged in must not turn into a new folder somewhere else.
        raise BackupError(f"{place} can't be reached. Is it connected?")
    return Path(place, ROOT)


def _look(folder, place):
    """What is in a folder, as {"Files": [...], "Folders": [...]}. A folder that isn't there is empty, not an error."""
    if place:
        there = _reach(place) / folder
        if not there.is_dir() or not any(there.iterdir()):
            return {}
        # Only names and sizes: reading the files could download all of them again where the cloud app keeps them online only.
        return {"Files": [{"Name": f.name, "Size": f.stat().st_size, "Checksum": ""} for f in there.iterdir() if f.is_file() and f.suffix != ".part"]}
    text = _run("ls", f"Archive/{ROOT}/{folder}", "--json").strip()
    return {} if text.lower().startswith("nothing found") else json.loads(text)


def _files(folder, place):
    return {f["Name"]: f for f in _look(folder, place).get("Files") or []}


def _upload(path, to, place):
    if place:
        there = _reach(place) / to
        there.parent.mkdir(parents=True, exist_ok=True)
        part = there.with_name(there.name + ".part")
        try:
            shutil.copyfile(path, part)
            if _md5(part) != _md5(path):
                raise BackupError(f"{there.name} did not arrive completely in {place}.")
            os.replace(part, there)
        finally:
            part.unlink(missing_ok=True)
        return
    _run("archive", str(path), f"--remote={ROOT}/{to}", "--nogui", patience=300 + os.path.getsize(path) / 100_000)


def _download(source, path, place):
    if place:
        shutil.copyfile(_reach(place) / source, path)
        return
    with open(path, "wb") as f:  # With -O it waits until everything is here.
        _run("download", "-O", f"Archive/{ROOT}/{source}", patience=7200, to=f)


def _md5(path):
    with open(path, "rb") as f:
        return hashlib.file_digest(f, "md5").hexdigest() if hasattr(hashlib, "file_digest") else _md5_slow(f)


def _md5_slow(f):
    h = hashlib.md5()
    while block := f.read(1 << 20):
        h.update(block)
    return h.hexdigest()


def _arrived(folder, sent, place, patience=60):
    """Waits until the cloud lists the files with the right content. A new file is listed only after about five seconds."""
    end = time.monotonic() + patience
    while True:
        there = _files(folder, place)
        missing = [n for n, md5 in sent.items() if n not in there or there[n]["Checksum"] not in ("", md5)]
        if not missing:
            return
        if time.monotonic() >= end:
            raise BackupError(f"{missing[0]} did not arrive completely.")
        time.sleep(1)


def _check_app(app):
    if not app or app != app.strip() or app in (".", "..") or re.search(r'[<>:"/\\|?*\x00-\x1f]', app):
        raise ValueError("Not usable as a folder name: " + repr(app))


def _claim(app, work, place):
    look = _look(app, place)
    if any(f["Name"] == "about.txt" for f in look.get("Files") or []):
        return
    if look:
        raise BackupError(f"The folder {ROOT}/{app} is already used for something else.")
    about = Path(work, "about.txt")
    about.write_text(f"""Automatic backups of {app}. Please don't rename or change these files.

Each zip file is the state of one day on one computer. The folder "once" holds large files that several of them share.

To get everything back without the app: unpack a zip file. Its backup.json lists the shared files under "Once".
Copy each of them from the folder "once" to the place that "Name" says.
""", encoding="utf-8")
    _upload(about, f"{app}/about.txt", place)


def save(app, files, once=None, computer=None, place=None):
    """Makes today's backup, checks that it arrived and returns its name.

    files: {name inside the backup, with / between folders: path}. Files that disappear in the meantime are left out.
    once:  the same for large files whose content never changes under the same name. Their last names have to be unique.
    place: None for Let's Go Cloud, or a folder. The backups go into Backups/<app> in it.
    """
    _check_app(app)
    computer = re.sub(r"[^\w-]", "-", computer or os.environ.get("COMPUTERNAME") or platform.node() or "PC")
    now = datetime.datetime.now()
    with tempfile.TemporaryDirectory(prefix="app-backup-") as work:
        _claim(app, work, place)
        there, shared, sent = _files(app + "/once", place), [], []
        for name, path in (once or {}).items():
            last, size = name.rsplit("/", 1)[-1], os.path.getsize(path)
            if last in there and there[last]["Size"] == size:
                shared.append({"Name": name, "Size": size, "Md5": there[last]["Checksum"] or _md5(path)})
                continue
            entry = {"Name": name, "Size": size, "Md5": _md5(path)}
            _upload(path, f"{app}/once/{last}", place)
            shared.append(entry)
            sent.append(entry)
        if sent:
            _arrived(app + "/once", {e["Name"].rsplit("/", 1)[-1]: e["Md5"] for e in sent}, place)
        packed = Path(work, "backup.zip")
        with zipfile.ZipFile(packed, "w", zipfile.ZIP_DEFLATED) as z:
            for name, path in files.items():
                try:
                    z.write(path, name)
                except FileNotFoundError:
                    pass
            z.writestr("backup.json", json.dumps({"Format": 1, "App": app, "Computer": computer, "Made": now.isoformat(), "Once": shared}, indent=2))
        file, md5 = f"{now:%Y-%m-%d} {computer}.zip", _md5(packed)
        _upload(packed, f"{app}/{file}", place)
        _arrived(app, {file: md5}, place)
        return file


def copies(app, place=None):
    """The names of all backups, newest first."""
    _check_app(app)
    return sorted((n for n in _files(app, place) if re.fullmatch(r"\d{4}-\d\d-\d\d .+\.zip", n)), reverse=True)


def load(app, copy, folder, place=None):
    """Puts a backup into an empty folder. It never writes over the app's own data."""
    _check_app(app)
    folder = Path(folder).resolve()
    folder.mkdir(parents=True, exist_ok=True)
    if any(folder.iterdir()):
        raise ValueError("The folder has to be empty.")
    want = _files(app, place).get(copy)
    if not want:
        raise BackupError("This backup isn't there any more.")
    packed = folder / ".backup.zip"
    _download(f"{app}/{copy}", packed, place)
    if want["Checksum"] not in ("", _md5(packed)):
        raise BackupError("The backup did not come back completely. Try again.")
    try:
        with zipfile.ZipFile(packed) as z:  # Unpacking checks every file in it as well.
            z.extractall(folder)
    except zipfile.BadZipFile:
        raise BackupError("The backup did not come back completely. Try again.") from None
    packed.unlink()
    manifest = json.loads((folder / "backup.json").read_text(encoding="utf-8"))
    if manifest["Format"] > 1:
        raise BackupError("This backup was made by a newer version of the app.")
    for e in manifest["Once"]:
        to = (folder / e["Name"]).resolve()
        if folder not in to.parents:
            raise BackupError("The backup contains a file outside its folder.")
        to.parent.mkdir(parents=True, exist_ok=True)
        _download(f"{app}/once/{e['Name'].rsplit('/', 1)[-1]}", to, place)
        if _md5(to) != e["Md5"]:
            raise BackupError(f"{e['Name']} did not come back completely. Try again.")
    (folder / "backup.json").unlink()
