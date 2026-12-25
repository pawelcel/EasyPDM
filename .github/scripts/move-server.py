"""Moves a server's data between systems through its own API, for test-moving.yml.

  fill    URL TAG         works in the server a little; TAG tells apart what each system added
  list    URL FILE        writes down everything the server shows, with a hash of every file
  backup  URL FILE        downloads a backup
  restore URL FILE        restores it, and fails if anything in it was lost
  compare FILE FILE       fails and says what differs
"""
import hashlib, json, sys, urllib.error, urllib.parse, urllib.request, uuid

args = sys.argv[1:]
URL = args[1] if len(args) > 1 else ""
cookie = None


def call(method, path, body=None, files=None, raw=False):
    headers = {"Cookie": f"pdm_session={cookie}"} if cookie else {}
    data = None
    if files is not None:
        mark = uuid.uuid4().hex
        parts = []
        for field, value in (body or {}).items():
            parts.append(f'--{mark}\r\nContent-Disposition: form-data; name="{field}"\r\n\r\n{value}\r\n'.encode())
        for field, name, content in files:
            quoted = name.replace("\\", "\\\\").replace('"', '\\"')
            parts.append(f'--{mark}\r\nContent-Disposition: form-data; name="{field}"; filename="{quoted}"\r\nContent-Type: application/octet-stream\r\n\r\n'.encode() + content + b"\r\n")
        data = b"".join(parts) + f"--{mark}--\r\n".encode()
        headers["Content-Type"] = f"multipart/form-data; boundary={mark}"
    elif body is not None:
        data = json.dumps(body).encode()
        headers["Content-Type"] = "application/json"
    request = urllib.request.Request(URL + "/api" + path, method=method, data=data, headers=headers)
    try:
        with urllib.request.urlopen(request, timeout=300) as answer:
            content = answer.read()
    except urllib.error.HTTPError as e:
        sys.exit(f"{method} {path}: {e.code} {e.read().decode(errors='replace')[:500]}")
    return content if raw else json.loads(content) if content else None


def login():
    global cookie
    cookie = None
    cookie = call("POST", "/auth/login", {"username": "admin", "password": "admin"})["sessionToken"]


def fill(tag):
    def content(name, size=5000):
        return hashlib.shake_256(f"{tag} {name}".encode()).digest(size)

    project = call("POST", "/projects", {"name": f"Prasa śrubowa {tag}"})["id"]
    call("POST", f"/projects/{project}/attachments", files=[("file", "Zakres prac – żółty.pdf", content("scope"))])
    call("POST", f"/projects/{project}/items", files=[("file", "Oferta № 7.txt", content("offer"))])

    def node(name, kind):
        return call("POST", f"/projects/{project}/nodes", {"name": name, "itemType": kind, "properties": {} if kind == "assembly" else {"rodzaj": "Wykonywana"}})["id"]

    press, shaft, binned = node(f"Rama Größe {tag}", "assembly"), node(f"Śruba żółta {tag}", "part"), node(f"W koszu {tag}", "part")
    call("POST", f"/items/{press}/children", {"childId": shaft, "quantity": 4})
    for item, role, name in [(shaft, "step", "śruba.step"), (shaft, "cad", "Śruba żółta (kopia).FCStd"), (press, "cad", "Rama.SLDASM"), (binned, "cad", "stara.sc")]:
        call("POST", f"/items/{item}/attachments", {"role": role}, files=[("file", name, content(name))])
    # Names one system takes and the other does not: they must not decide whether the file is found.
    for name in ["notatki.a:b", "pytanie.co?", 'cudzysłów."x"', "gwiazdka.*", "spacja.txt ", "kropka.txt.", "aux.con", "ŻÓŁĆ.ŻÓŁ", "bez rozszerzenia", "długi." + "x" * 60]:
        call("POST", f"/items/{shaft}/attachments", files=[("file", name, content(name, 900))])
    for status in ["sprawdzany", "wydany"]:
        call("PATCH", f"/items/{shaft}/status", {"status": status})
    call("POST", f"/projects/{project}/items/{shaft}/client-verifications", {"comment": "Pasuje"}, files=[("files", "odpowiedź klienta.txt", content("answer"))])
    client = call("POST", "/clients", {"name": f"Zakład Łódź {tag}"})["id"]
    folder = call("POST", f"/clients/{client}/nodes/folder", {"name": "Umowy: 2026/27"})["id"]
    call("POST", f"/clients/{client}/nodes/file", {"parentId": folder}, files=[("file", "umowa ęą.pdf", content("contract"))])
    call("DELETE", f"/items/{binned}")


# Where a file lies is this server's business.
def clean(value):
    if isinstance(value, dict):
        return {k: clean(v) for k, v in value.items() if k not in ("filePath", "storageRoot")}
    return [clean(v) for v in value] if isinstance(value, list) else value


def ordered(rows):
    return sorted((clean(r) for r in rows), key=lambda r: json.dumps(r, sort_keys=True))


def digest(path):
    return hashlib.sha256(call("GET", path, raw=True)).hexdigest()


def everything():
    seen = {"items": {}, "projects": {}, "clients": {}}
    for item in call("GET", "/items?limit=500"):
        i = item["id"]
        files = call("GET", f"/items/{i}/attachments")
        seen["items"][i] = {
            "item": clean(call("GET", f"/items/{i}")),
            "children": ordered(call("GET", f"/items/{i}/children")),
            "history": clean(call("GET", f"/items/{i}/history")),
            "files": {f["fileName"] + " " + f["id"]: digest(f"/attachments/{f['id']}/file") for f in files},
            "own file": digest(f"/items/{i}/file") if item["itemType"] == "file" else None,
        }
    for project in call("GET", "/projects"):
        p = project["id"]
        answers = [a for i in seen["items"] for v in call("GET", f"/projects/{p}/items/{i}/client-verifications") for a in v["attachments"]]
        seen["projects"][p] = {
            "project": clean(project),
            "files": {a["fileName"]: digest(f"/project-attachments/{a['id']}/download") for a in call("GET", f"/projects/{p}/attachments")},
            "answers": {a["fileName"] + " " + a["id"]: digest(f"/client-verification-attachments/{a['id']}/download") for a in answers},
        }
    for client in call("GET", "/clients"):
        nodes = call("GET", f"/clients/{client['id']}/nodes")
        seen["clients"][str(client["id"])] = {"client": clean(client), "nodes": ordered(nodes),
            "files": {n["id"]: digest(f"/clients/{client['id']}/nodes/{n['id']}/file") for n in nodes if n["nodeType"] == "file"}}
    seen["bin"] = ordered(call("GET", "/recycle-bin"))
    seen["users"] = [u["username"] for u in call("GET", "/users")]
    return seen


def differences(a, b, at=""):
    if isinstance(a, dict) and isinstance(b, dict):
        for key in sorted(set(a) | set(b)):
            yield from differences(a.get(key), b.get(key), f"{at}/{key}")
    elif a != b:
        yield f"{at}: {json.dumps(a, ensure_ascii=False)[:300]} -> {json.dumps(b, ensure_ascii=False)[:300]}"


sys.stdout.reconfigure(encoding="utf-8")
if args[0] == "compare":
    before, after = (json.load(open(f, encoding="utf-8")) for f in args[1:3])
    found = list(differences(before, after))
    print("\n".join(found) or f"the same: {len(before['items'])} items, {sum(len(i['files']) for i in before['items'].values())} files of items")
    sys.exit(bool(found) or not before["items"])
login()
if args[0] == "fill":
    fill(args[2])
elif args[0] == "list":
    json.dump(everything(), open(args[2], "w", encoding="utf-8"), ensure_ascii=False, indent=1)
elif args[0] == "backup":
    open(args[2], "wb").write(call("GET", "/settings/backup", raw=True))
elif args[0] == "restore":
    result = call("POST", "/settings/restore", files=[("file", "backup.zip", open(args[2], "rb").read())])
    print(json.dumps(result, ensure_ascii=False, indent=1))
    if not result["success"] or result["filesMissing"] or result["filesDamaged"]:
        sys.exit("Something in the backup was lost.")
