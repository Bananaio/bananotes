"""Checks the packaged agent tool while BanaNotes is closed, starting, open and closing.

    python tests/agent_check.py dist/BanaNotes C:/temp/new-empty-folder

Writes its own notes by hand, the way docs/FILE-FORMAT.md describes them. Needs nothing but Python. Takes about 20 seconds.
"""
import json, os, subprocess, sys, time

app_folder, notes = os.path.abspath(sys.argv[1]), os.path.abspath(sys.argv[2])
if os.path.exists(notes) and os.listdir(notes): sys.exit(f"{notes} isn't empty.")
app, tool = os.path.join(app_folder, "BanaNotes.exe"), os.path.join(app_folder, "BanaNotes.Agent.exe")
PAGE, BOOK, SECTION, TEXT = ("%s0000000-0000-0000-0000-000000000001" % c for c in "abcd")
failed = 0


def check(ok, what):
    global failed
    failed += not ok
    print("ok    " if ok else "FAILED", what)


def write(name, data):
    os.makedirs(os.path.dirname(os.path.join(notes, name)), exist_ok=True)
    with open(os.path.join(notes, name), "w", encoding="utf-8") as f: json.dump(data, f)


created = "2026-01-02T03:04:05+01:00"
page_file = f"pages/{PAGE.replace('-', '')}.json"
write("library.json", {"Format": 1, "Notebooks": [{"Id": BOOK, "Name": "Test", "Sections": [{"Id": SECTION, "Name": "Notes", "Color": "#3E7C4F", "Pages": [{"Id": PAGE, "Title": "Made by hand", "Created": created}]}]}], "Bin": []})
write(page_file, {"Format": 1, "Id": PAGE, "Title": "Made by hand", "Created": created, "Paper": {"Kind": "Lined", "Spacing": 28, "Color": "#FFFFFF", "Line": None},
                  "Items": [{"type": "text", "Id": TEXT, "Z": 1, "Text": "First words", "X": 60, "Y": 150, "W": 0, "Size": 16, "Bold": False, "Color": "#1B1B1B"}]})


def run(*args):
    p = subprocess.run([tool, *args, "--library", notes], capture_output=True, timeout=60)
    return p.returncode, (p.stdout + p.stderr).decode("utf-8")


check(run("list")[0] == 1, "off when nothing was chosen")
write("settings.json", {"Agents": "Add"})
check("Made by hand" in run("list")[1] and "First words" in run("read", PAGE)[1], "reads files written by hand")

server = subprocess.Popen([tool, "mcp", "--library", notes], stdin=subprocess.PIPE, stdout=subprocess.PIPE)
meta = {"io.modelcontextprotocol/protocolVersion": "2026-07-28", "io.modelcontextprotocol/clientCapabilities": {}}
asked, added, refused = 0, [], []


def call(name, **arguments):
    global asked
    asked += 1
    server.stdin.write((json.dumps({"jsonrpc": "2.0", "id": asked, "method": "tools/call", "params": {"name": name, "arguments": arguments, "_meta": meta}}) + "\n").encode())
    server.stdin.flush()
    answer = json.loads(server.stdout.readline())
    return answer["id"] == asked and not answer["result"]["isError"], answer["result"]["content"][0]["text"]


def add():
    text = f"Added {len(added) + len(refused)}"
    ok, said = call("add_text", page=PAGE, text=text)
    (added if ok else refused).append(text if ok else said)


add()
window = subprocess.Popen([app, "--library", notes])
try:
    end = time.time() + 7
    while time.time() < end: add(); time.sleep(.15)
    check(not refused, f"{len(added)} additions while BanaNotes starts and is open {refused[:2]}")
    network = subprocess.run(["netstat", "-ano"], capture_output=True, text=True).stdout.splitlines()
    check(not [l for l in network if l.split()[-1:] and l.split()[-1] in (str(window.pid), str(server.pid))], "no network connections")
    for _ in range(3):  # Someone who hangs up in the middle must not disturb the window.
        q = subprocess.Popen([tool, "view", PAGE, os.path.join(notes, "view.png"), "--library", notes]); time.sleep(.12); q.kill()
    add(); check(not refused, "goes on after a tool was stopped in the middle")
    subprocess.run(["powershell", "-NoProfile", "-Command", f"[void](Get-Process -Id {window.pid}).CloseMainWindow()"])
    end = time.time() + 12
    while window.poll() is None and time.time() < end: add()
    add(); check(window.poll() == 0, "the window closes by itself while additions go on")
    check(not refused, f"and none is refused {refused[:2]}")
finally:
    if window.poll() is None: window.kill()
    server.stdin.close()
check(server.wait(10) == 0, "the tool ends when its input does")
with open(os.path.join(notes, page_file), encoding="utf-8") as f: there = [i.get("Text") for i in json.load(f)["Items"]]
check(sorted(there) == sorted(["First words", *added]), f"all {len(added)} additions are stored, each once")
check(not os.path.exists(os.path.join(notes, "error.log")), "no errors were logged")
print("All passed" if not failed else f"{failed} failed"); sys.exit(bool(failed))
