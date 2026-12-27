"""Build the private tsnet helper and collect licenses of its linked modules."""
import os
from pathlib import Path
import subprocess
import sys

root = Path(__file__).resolve().parents[1]
module = root / "src" / "Tbox.SshNetwork"
output, notices = (Path(arg).resolve() for arg in sys.argv[1:])
env = dict(os.environ, GOWORK="off", CGO_ENABLED="0")


def go(*args):
    return subprocess.check_output(["go", *args], cwd=module, env=env, encoding="utf-8").strip()


go("build", "-mod=readonly", "-trimpath", "-buildvcs=false", "-ldflags=-s -w", "-o", output, ".")
deps = go("list", "-mod=readonly", "-deps", "-f", "{{with .Module}}{{if not .Main}}{{.Path}} {{.Version}}|{{.Dir}}{{end}}{{end}}", ".")
sources = {line for line in deps.splitlines() if line}
sources.add(go("env", "GOVERSION") + "|" + go("env", "GOROOT"))
notices.parent.mkdir(parents=True, exist_ok=True)
with notices.open("w", encoding="utf-8") as file:
    for line in sorted(sources):
        name, directory = line.split("|", 1)
        files = sorted(f for f in Path(directory).iterdir() if f.is_file() and
                       f.name.upper().startswith(("LICENSE", "NOTICE", "COPYING", "PATENTS")))
        if not files:
            raise RuntimeError(f"Missing license text for {name}")
        file.write(f"\n=== {name} ===\n")
        for license_file in files:
            file.write(license_file.read_text(encoding="utf-8") + "\n")
