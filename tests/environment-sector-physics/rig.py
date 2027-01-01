"""Planet sector rig (Docs/environment-sector-physics.md).

    python3 rig.py control|fix

One Magnetar server with one small ship. The probe in probe/ adds a planet, holds the ship over a
sector with a boulder and takes it away, so that the sector loses its physics. It does that twice:
the boulder is left alone first, then it is dug into just before the sector loses its physics.

control runs without Bugfixes and expects the server to stop with the game's exception in the second
case. fix runs with this working copy as a dev folder and expects the server to run on. Prints what
the probe saw, one line per check and a RESULT line, and exits 0 when every check passed. Builds on
tests/thrust-flames/rig.py for the server; its environment variables apply here too (RIG_TASK
defaults to SE-3442).
"""

from __future__ import annotations

import importlib.util
import os
import sys
from pathlib import Path

os.environ.setdefault("RIG_TASK", "SE-3442")
HERE = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location(
    "flames", HERE.parent / "thrust-flames/rig.py"
)
flames = importlib.util.module_from_spec(spec)
spec.loader.exec_module(flames)
check = flames.check

CRASH = "MyEnvironmentSector.DoSerialWork"
FIXED = "has no physics body to turn off"


class Server(flames.Server):
    def __init__(self, slot: dict, bugfixes: bool):
        super().__init__(slot, ())
        plugins = {"sector-probe": (HERE / "probe", "SectorProbe.xml")}
        if bugfixes:
            plugins["bugfixes"] = (flames.REPO, "BugfixesServer.xml")
        for core in flames.CORE_PLUGINS:
            plugins[core.name] = (core, "ServerPlugin/ServerPlugin.xml")
        flames.write_sources(self.config / "Sources/sources.xml", plugins)
        (self.config / "Profiles/Current.xml").write_text(
            flames.profile_xml(plugins), encoding="utf-8"
        )
        self.output = self.data / "sector-probe.txt"

    def logs(self) -> str:
        return "".join(
            flames.text(p) for p in (self.log, *sorted(self.data.glob("*.log")))
        )


def scenario(slot: dict, fix: bool) -> None:
    server = Server(slot, fix)
    server.start()
    server.wait()
    flames.until(
        "the end of the probe or of the server",
        lambda: "DONE" in flames.text(server.output)
        or "no boulder" in flames.text(server.output)
        or server.process.poll() is not None
        or CRASH in server.logs(),
        900,
    )
    seen, logs = flames.text(server.output), server.logs()
    print(seen, flush=True)
    for line in logs.splitlines():
        if CRASH in line or FIXED in line or "NullReferenceException" in line:
            print(line, flush=True)

    for name in ("untouched", "dug"):
        check(
            f"{name}: the sector has physics, but no body",
            f"{name}|before|physics=True|body=False" in seen,
            "",
        )
    check(
        "untouched: the sector closes",
        "untouched|after|physics=False|closed=True" in seen,
        "",
    )
    check(
        "dug: the shape waits for a rebuild at the pass",
        "dug|at the pass|physics=True|rebuild=True" in seen,
        "",
    )
    check(
        f"dug: the server {'runs on' if fix else 'stops with the exception'}",
        (CRASH not in logs and "DONE" in seen) if fix else CRASH in logs,
        "",
    )
    if fix:
        check(
            "dug: the sector closes and the boulder stays",
            "dug|after|physics=False|closed=True" in seen
            and "dug|boulder kept=True" in seen,
            "",
        )
        check("the fix names the sector once", logs.count(FIXED) == 1, "")


def main() -> int:
    variant = sys.argv[1] if len(sys.argv) > 1 else ""
    assert variant in ("control", "fix"), __doc__
    flames.ROOT.mkdir(parents=True, exist_ok=True)
    slot = flames.claim_slot()
    error = None
    try:
        scenario(slot, variant == "fix")
    except Exception as e:  # noqa: BLE001 -- reported in the RESULT line
        error = f"{type(e).__name__}: {e}"
        print(f"ERROR {error}", flush=True)
    finally:
        flames.stop_all()
    checks = flames.checks
    passed = error is None and bool(checks) and all(checks)
    print(
        f"RESULT variant={variant} slot={slot['SLOT']} checks={len(checks)} "
        f"failed={checks.count(False)} passed={passed}"
    )
    return 0 if passed else 1


if __name__ == "__main__":
    sys.exit(main())
