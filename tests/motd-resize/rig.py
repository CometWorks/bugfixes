"""Message of the Day resize rig (Docs/motd-resize.md).

    python3 rig.py control|fix

One Magnetar server with a Message of the Day and one rendering headless client. The client joins
and respawns, its game closes and it joins again while its character is still in the world, so
the server shows it the Message of the Day dialog (MyGuiScreenMotD) instead of the respawn screen.
With the dialog open, the probe in probe/ switches the backbuffer to 640x544 and then back to
640x480, as a window manager resizing the game window does. The game recreates the controls of
every open screen after each size change.

The rig counts the dialog's text controls through the Remote plugin and takes a screenshot after
each step. control runs the client without Bugfixes: every resize must add one more copy of the
text (1, 2, 3). fix runs it with this working copy as a dev folder: the dialog must keep one.

Prints one line per check and a RESULT line, exits 0 when every check passed.

Builds on tests/thrust-flames/rig.py for the server and client setup; its environment variables
apply here too (RIG_TASK defaults to SE-2909). Needs a GPU for the screenshots.
"""

from __future__ import annotations

import importlib.util
import os
import re
import shutil
import sys
import time
from pathlib import Path

os.environ.setdefault("RIG_TASK", "SE-2909")
HERE = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location(
    "flames", HERE.parent / "thrust-flames/rig.py"
)
flames = importlib.util.module_from_spec(spec)
spec.loader.exec_module(flames)

PROBE = HERE / "probe"
MOTD = "Welcome to the MotD rig!\n\nLine two of the message.\n\nLine three, a bit longer than the others."
CLIENT_GIB = 5.5  # rendering headless client
SIZES = ("640x480", "640x544", "640x480")
checks = flames.checks
check = flames.check


class Client(flames.Client):
    def __init__(self, slot, bugfixes):
        super().__init__(slot, 0, "Returner", bugfixes)
        loader = self.pulsar / "Interim"
        plugins = {
            "remote": (flames.REMOTE_REPO, "Remote.xml"),
            "direct-transport": (
                flames.DIRECT_TRANSPORT_REPO,
                "DirectTransportClient.xml",
            ),
            "motd-probe": (PROBE, "MotdProbe.xml"),
        }
        if bugfixes:
            plugins["bugfixes"] = (flames.REPO, "BugfixesClient.xml")
        for core in flames.CORE_PLUGINS:
            plugins[core.name] = (core, "ClientPlugin/ClientPlugin.xml")
        flames.write_sources(loader / "Sources/sources.xml", plugins)
        (loader / "Profiles/Current.xml").write_text(
            flames.profile_xml(plugins), encoding="utf-8"
        )
        # A server with plugins runs in experimental mode and turns away a client that does not.
        cfg = self.appdata / "SpaceEngineers.cfg"
        cfg.write_text(
            re.sub(
                r"(<Key>ExperimentalMode</Key>\s*<Value[^>]*>\s*<Value[^>]*>)\w+",
                r"\g<1>True",
                cfg.read_text(encoding="utf-8"),
            ),
            encoding="utf-8",
        )

    def start(self, server_port: int) -> None:
        # thrust-flames runs its clients with --no-render; this one renders for the screenshots
        self.process = flames.start(
            [
                self.pulsar / "Interim.bin",
                "-multiInstance",
                "-bin64",
                flames.GAME / "Bin64",
                "-lazySteam",
                "-noprompt",
                "-noupdate",
                "-nosplash",
                "-stablelogs",
                "-sources",
                "--no-steam",
                "--client-id",
                self.steam_id,
                "--client-name",
                self.name,
                "-appdata",
                self.appdata,
                "--quality",
                "minimal",
                "--resolution",
                SIZES[0],
                "--no-audio",
                "--headless",
                "--connect",
                f"127.0.0.1:{server_port}",
            ],
            CLIENT_GIB,
            self.pulsar,
            self.launch_log,
            {},
        )
        self.api = flames.RemoteAPI(
            f"http://127.0.0.1:{self.port}", username="admin", password="SpaceEngineers"
        )

    def log(self) -> str:
        return flames.text(self.appdata / "SpaceEngineers.log")

    def motd(self):
        """Index of the Message of the Day dialog, None until it is open"""
        screens = self.api.list_screens()
        return next(
            (i for i, s in enumerate(screens) if s.get("type") == "MyGuiScreenMotD"),
            None,
        )

    def texts(self, screen: int) -> int:
        controls = self.api.get_controls(screen, depth=0)
        return sum(1 for c in controls if c.get("type") == "MyGuiControlMultilineText")


def scenario(slot: dict, variant: str, out: Path) -> None:
    fix = variant == "fix"
    client = Client(slot, fix)
    server = flames.Server(slot, (client.steam_id,))
    cfg = server.data / "SpaceEngineers-Dedicated.cfg"
    cfg.write_text(
        cfg.read_text(encoding="utf-8").replace(
            "</MyConfigDedicated>",
            f"<MessageOfTheDay>{MOTD}</MessageOfTheDay></MyConfigDedicated>",
        ),
        encoding="utf-8",
    )
    server.start()
    server.wait()

    # First join: no character yet, the respawn screen carries the message
    client.start(server.port)
    client.join()
    print("first join: respawned", flush=True)
    time.sleep(10)  # let the server see the character before the game closes
    try:
        client.api.exit_game(force=True)
    except Exception:  # noqa: BLE001 -- the client going away mid-call
        pass
    flames.until("the first game to close", lambda: not client.alive(), 120)
    shutil.copy(client.appdata / "SpaceEngineers.log", out / "first-join.log")

    # Second join: the character is still in the world, so the server sends ShowMotD
    client.start(server.port)
    flames.until("world ready again", client.ready, 1800, client.alive)
    screen = flames.until(
        "the Message of the Day dialog",
        lambda: client.motd() is not None,
        300,
        client.alive,
    )
    check("the server showed MyGuiScreenMotD on the second join", bool(screen), "")
    time.sleep(3)  # the screen's opening transition

    counts = []
    for step, size in enumerate(SIZES):
        if step:
            (client.appdata / "motd-probe.txt").write_text(size)
            flames.until(
                f"screen size {size}",
                lambda: f"MotdProbe: screen size {size}"
                in client.log().split("MotdProbe: switching")[-1],
                120,
                client.alive,
            )
            time.sleep(3)
        index = client.motd()
        counts.append(client.texts(index))
        (out / f"{step}-{size}.png").write_bytes(client.api.screenshot_bytes())
        print(f"step {step}: {size}, {counts[-1]} text control(s)", flush=True)

    check("one text control before any resize", counts[0] == 1, counts)
    if fix:
        check(
            "the dialog keeps one text control through both resizes",
            counts == [1, 1, 1],
            counts,
        )
    else:
        check(
            "vanilla adds a copy of the text on every resize",
            counts == [1, 2, 3],
            counts,
        )


def main() -> int:
    variant = sys.argv[1] if len(sys.argv) > 1 else ""
    assert variant in ("control", "fix"), __doc__
    flames.ROOT.mkdir(parents=True, exist_ok=True)
    out = flames.ROOT / f"logs-{variant}"
    shutil.rmtree(out, ignore_errors=True)
    out.mkdir()
    slot = flames.claim_slot()
    error = None
    try:
        scenario(slot, variant, out)
    except Exception as e:  # noqa: BLE001 -- reported in the RESULT line
        error = f"{type(e).__name__}: {e}"
        print(f"ERROR {error}", flush=True)
    finally:
        flames.stop_all()
        for log in (
            flames.ROOT / "ds0/server.log",
            flames.ROOT / "Returner.log",
            flames.ROOT / "c0-data/SpaceEngineers.log",
        ):
            if log.exists():
                shutil.copy(log, out / f"{log.parent.name}-{log.name}")
    passed = error is None and bool(checks) and all(checks)
    print(
        f"RESULT variant={variant} slot={slot['SLOT']} checks={len(checks)} "
        f"failed={checks.count(False)} passed={passed}"
    )
    return 0 if passed else 1


if __name__ == "__main__":
    sys.exit(main())
