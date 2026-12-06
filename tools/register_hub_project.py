"""Register the CGSSViewer project in Unity Hub's project list.

Hub keeps its list in %APPDATA%/UnityHub/projects-v1.json while it runs, so it
must be closed first or it writes the old list back on exit.
"""
import json
import os
import shutil
import sys
import time
import uuid

BACKSLASH = chr(92)
REG = os.path.join(os.environ["APPDATA"], "UnityHub", "projects-v1.json")

PATH = "G:/R/Aidoru/viewer/CGSSViewer".replace("/", BACKSLASH)
PARENT = "G:/R/Aidoru/viewer".replace("/", BACKSLASH)

# Hub keeps entries for folders that no longer exist; this one is dead weight.
PRUNE = ["D:" + BACKSLASH + "UmaViewer"]


def main():
    data = json.load(open(REG, encoding="utf-8"))
    entries = data["data"]

    # Drop anything that is this project under a mangled or stale key.
    for key in list(entries):
        if key.lower().endswith("cgssviewer"):
            del entries[key]

    for key in PRUNE:
        if key in entries and not os.path.isdir(key):
            del entries[key]
            print(f"pruned dead entry {key}")

    entries[PATH] = {
        "title": "CGSSViewer",
        "lastModified": int(time.time() * 1000),
        "isCustomEditor": False,
        "path": PATH,
        "containingFolderPath": PARENT,
        "version": "2022.3.62f3",
        "architecture": "x86_64",
        "changeset": "96770f904ca7",
        "isFavorite": False,
        "cloudProjectId": None,
        "organizationId": None,
        "localProjectId": uuid.uuid4().hex,
        "cloudEnabled": False,
        "projectName": None,
        "organizationName": None,
    }

    shutil.copy(REG, REG + ".bak")
    with open(REG, "w", encoding="utf-8") as fh:
        json.dump(data, fh, ensure_ascii=False, separators=(",", ":"))

    print(f"{len(entries)} projects registered:")
    for key, value in entries.items():
        print(f"  {key}  ->  {value['version']}")
    return 0 if os.path.isdir(PATH) else 1


if __name__ == "__main__":
    sys.exit(main())
