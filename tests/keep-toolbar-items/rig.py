"""Game test of the kept toolbar items (Docs/keep-toolbar-items.md).

    python3 rig.py fix        a server with this working copy keeps Toolbar Manager's groups
    python3 rig.py control    without Bugfixes the same groups are gone after a reconnect

One Magnetar server and one headless client over DirectTransport. The client has Toolbar Manager
and Camera Group, and sets these slots the way a player's drag and drop does:

    character toolbar  a welder, a block, an emote, Toolbar Manager's default group, a custom
                       group and, on page 2, a group the client doesn't have
    cockpit toolbar    a camera group with the View action, which Camera Group works with

fix compares the toolbars after each step: a reconnect, a login without Toolbar Manager, a login
with it again, a save and restart, and last the way back: the saved world on a server without
Bugfixes, which may lose the groups but no other slot.

Prints one line per check and a RESULT line, exits 0 when all passed. control passes when the
groups are lost and the other slots are kept, which is what the fix is for.

It reuses the server and the client of tests/merge-block-physics/rig.py; see there for the
RIG_ variables. Two more: RIG_TOOLBAR_MANAGER and RIG_CAMERA_GROUP, the plugins' working copies.
"""

from __future__ import annotations

import os
import shutil
import signal
import sys
import time
from pathlib import Path

os.environ.setdefault("RIG_TASK", "SE-3302")
HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "merge-block-physics"))
import rig as base  # noqa: E402

PLUGINS = base.WORKSPACE / "se1/plugins"
TOOLBAR_MANAGER = Path(
    os.environ.get("RIG_TOOLBAR_MANAGER", PLUGINS / "se-toolbar-manager")
)
CAMERA_GROUP = Path(os.environ.get("RIG_CAMERA_GROUP", PLUGINS / "se-camera-group"))
PROBE = {"toolbar-probe": (HERE / "probe", "ToolbarProbe.xml")}
MANAGER = {"toolbar-manager": (TOOLBAR_MANAGER, "ToolbarManager.xml")}
CAMERAS = {"camera-group": (CAMERA_GROUP, "CameraGroup.xml")}

COCKPIT_ID = 144000000000330202
CUSTOM = "26abf3fa3019468ead9ef7b1b2636f52"
GROUPS = {"Tools": "tools", "Thrusters": CUSTOM}
PLAIN = {
    0: "PhysicalGunObject/WelderItem",
    1: "CubeBlock/LargeBlockArmorBlock",
    2: "AnimationDefinition/Wave",
}
GROUP_SLOTS = {
    3: "ToolbarManager:tools",
    4: f"ToolbarManager:{CUSTOM}",
    12: "ToolbarManager:0123456789abcdef0123456789abcdef",
}
CAMERA_SLOT = (0, "Cameras", "View")

results: list[bool] = []


def check(name: str, passed: bool, detail: object = "") -> None:
    results.append(passed)
    print(
        f"{'ok  ' if passed else 'FAIL'} {name}{'' if passed else f': {detail}'}",
        flush=True,
    )


def ship() -> str:
    cameras = "".join(
        base.block(
            "CameraBlock",
            "LargeCameraBlock",
            (x, 1, 0),
            f"<EntityId>{COCKPIT_ID + x}</EntityId>",
        )
        for x in (1, 2)
    )
    armor = "".join(
        base.block("CubeBlock", "LargeBlockArmorBlock", (x, 0, 0)) for x in range(3)
    )
    cockpit = base.block(
        "Cockpit",
        "OpenCockpitLarge",
        (0, 1, 0),
        f"<EntityId>{COCKPIT_ID}</EntityId>",
    )
    blocks = "".join(f"<Vector3I><X>{x}</X><Y>1</Y><Z>0</Z></Vector3I>" for x in (1, 2))
    return (
        '<MyObjectBuilder_EntityBase xsi:type="MyObjectBuilder_CubeGrid">'
        f"<SubtypeName /><EntityId>{base.GRID_ID}</EntityId>"
        "<PersistentFlags>CastShadows InScene</PersistentFlags>"
        '<PositionAndOrientation><Position x="0" y="0" z="0" />'
        '<Forward x="0" y="0" z="-1" /><Up x="0" y="1" z="0" /></PositionAndOrientation>'
        f"<GridSizeEnum>Large</GridSizeEnum><CubeBlocks>{armor}{cockpit}{cameras}</CubeBlocks>"
        "<IsStatic>true</IsStatic><DisplayName>CameraShip</DisplayName><BlockGroups>"
        f"<MyObjectBuilder_BlockGroup><Name>Cameras</Name><Blocks>{blocks}</Blocks>"
        "</MyObjectBuilder_BlockGroup></BlockGroups></MyObjectBuilder_EntityBase>"
    )


class Probe:
    """The probe plugin of a server or a client, see probe/Source/Plugin.cs"""

    def __init__(self, data: Path):
        self.folder = data / "toolbar-probe"

    def lines(self) -> list[list[str]]:
        return [
            line.split("\t") for line in base.text(self.folder / "state").splitlines()
        ]

    def done(self) -> int:
        lines = self.lines()
        return int(lines[0][1]) if lines else -1

    def slots(self, owner: str) -> dict[int, str]:
        return {int(line[1]): line[2] for line in self.lines() if line[0] == owner}

    def run(self, *commands: str, timeout: float = 120) -> None:
        wait("the probe to start", lambda: self.done() >= 0, timeout)
        target = self.done() + len(commands)
        new = self.folder / "command.new"
        new.write_text("".join(f"{c}\n" for c in commands))
        new.rename(self.folder / "command")
        wait(f"the commands {commands}", lambda: self.done() >= target, timeout)


def wait(what: str, predicate, timeout: float) -> None:
    deadline = time.monotonic() + timeout
    while not predicate():
        if time.monotonic() > deadline:
            raise TimeoutError(what)
        time.sleep(0.5)


def settle(read, expected, timeout: float = 30):
    """What read returns once it equals expected, or its last value after the timeout"""
    deadline = time.monotonic() + timeout
    while (value := read()) != expected and time.monotonic() < deadline:
        time.sleep(0.5)
    return value


def kill(process) -> None:
    try:
        os.killpg(process.pid, signal.SIGKILL)
    except ProcessLookupError:
        pass
    process.wait()


class Rig:
    def __init__(self, bugfixes: bool):
        self.slot = base.claim_slot()
        self.steam_id = self.slot["CLIENT_ID_BASE"]
        self.server = base.Server(
            self.slot,
            base.DEDICATED / "DedicatedServer64",
            bugfixes,
            self.steam_id,
            grid_xml=ship(),
            extra_plugins=PROBE,
        )
        self.server_probe = Probe(self.server.data)
        self.client = None

    def start_server(self) -> None:
        shutil.rmtree(self.server_probe.folder, ignore_errors=True)
        self.server.start()
        if not self.server.wait():
            raise RuntimeError(f"The server exited, see {self.server.log}")

    def drop_bugfixes(self) -> None:
        plugins = {
            "direct-transport": (
                base.DIRECT_TRANSPORT_REPO,
                "DirectTransportServer.xml",
            ),
            **PROBE,
        }
        config = self.server.config
        base.write_sources(config / "Sources/sources.xml", plugins)
        (config / "Profiles/Current.xml").write_text(
            base.profile_xml(plugins), encoding="utf-8"
        )

    def join(self, manager: bool = True) -> None:
        """A new client process with an empty data folder, so nothing but the server's copy"""
        self.leave()
        client = base.Client(self.slot, base.GAME / "Bin64", False)
        plugins = {
            "remote": (base.REMOTE_REPO, "Remote.xml"),
            "direct-transport": (
                base.DIRECT_TRANSPORT_REPO,
                "DirectTransportClient.xml",
            ),
            **PROBE,
            **(MANAGER | CAMERAS if manager else {}),
        }
        legacy = client.pulsar / "Legacy"
        base.write_sources(legacy / "Sources/sources.xml", plugins)
        (legacy / "Profiles/Current.xml").write_text(
            base.profile_xml(plugins), encoding="utf-8"
        )
        groups = client.appdata / "ToolbarManager/Groups"
        groups.mkdir(parents=True)
        for name, group_id in GROUPS.items():
            (groups / f"{name}.xml").write_text(
                f"<ItemGroup><Id>{group_id}</Id><Name>{name}</Name><Order>0</Order><Items>"
                "<string>MyObjectBuilder_PhysicalGunObject/WelderItem</string>"
                "<string>MyObjectBuilder_PhysicalGunObject/AngleGrinderItem</string>"
                "</Items></ItemGroup>",
                encoding="utf-8",
            )
        client.start(self.server.port)
        self.client, self.probe = client, Probe(client.appdata)
        for what, predicate, timeout in (
            ("world ready", client.ready, 900),
            ("character", client.character, 300),
        ):
            if not client.until(what, predicate, timeout):
                raise RuntimeError(f"The client exited before {what}")
        client.api.character_teleport(5, 5, 5)
        client.until("ship streamed in", client.sees_grid, 120)

    def leave(self) -> None:
        if self.client:
            kill(self.client.process)
            self.client = None
            time.sleep(5)  # the server notices the disconnect

    def fill(self) -> None:
        index, group, action = CAMERA_SLOT
        self.probe.run(
            *(f"def {i} {item}" for i, item in PLAIN.items()),
            *(f"group {i} {name}" for i, name in GROUP_SLOTS.items()),
            f"cockpit {index} {group} {action}",
        )

    def compare(self, step: str, groups: bool, client_groups: bool | None = None):
        """The marked slots on the server and the client; other slots hold the world's defaults"""
        if client_groups is None:
            client_groups = groups
        marked = PLAIN.keys() | GROUP_SLOTS.keys()
        plain = {i: f"MyObjectBuilder_{item}" for i, item in PLAIN.items()}
        kept = {i: f"group {name}" for i, name in GROUP_SLOTS.items()}
        sides = [("server", self.server_probe, str(self.steam_id), groups)]
        if self.client:
            sides.append(("client", self.probe, "client", client_groups))
        for side, probe, owner, has_groups in sides:

            def read():
                return {i: x for i, x in probe.slots(owner).items() if i in marked}

            expected = plain | (kept if has_groups else {})
            seen = settle(read, expected)
            what = "all slots" if has_groups else "the plain slots only"
            check(f"{step}: the {side} has {what}", seen == expected, seen)

            index, group, action = CAMERA_SLOT
            camera = settle(
                lambda: probe.slots(f"cockpit:{COCKPIT_ID}").get(index),
                f"group {group} {action}",
            )
            check(
                f"{step}: the {side}'s cockpit has the camera group",
                camera == f"group {group} {action}",
                camera,
            )

    def restart(self) -> None:
        """Saves the world and starts the server from it"""
        self.leave()
        self.server_probe.run("save")
        kill(self.server.process)
        saved = "toolbar-probe: saved=True" in base.text(self.server.log)
        check("the world was saved", saved, self.server.log)

    def load_errors(self) -> list[str]:
        return [
            line
            for line in base.text(self.server.game_log).splitlines()
            if "oolbar" in line and ("ERROR" in line or "Exception" in line)
        ]


def fix(rig: Rig) -> None:
    rig.start_server()
    rig.join()
    rig.fill()
    rig.compare("set", True)

    rig.join()
    rig.compare("reconnect", True)

    rig.join(manager=False)
    rig.compare("without Toolbar Manager", True, client_groups=False)

    rig.join()
    rig.compare("Toolbar Manager again", True)

    rig.restart()
    rig.start_server()
    rig.compare("restarted, nobody online", True)
    rig.join()
    rig.compare("restart", True)

    rig.restart()
    rig.drop_bugfixes()
    rig.start_server()
    check("way back: no toolbar errors", not rig.load_errors(), rig.load_errors())
    rig.join()
    rig.compare("way back", False)


def control(rig: Rig) -> None:
    rig.start_server()
    rig.join()
    rig.fill()
    rig.compare("set", False, client_groups=True)
    rig.join()
    rig.compare("reconnect", False)


def main() -> int:
    variant = sys.argv[1] if len(sys.argv) > 1 else ""
    if variant not in ("fix", "control"):
        print(__doc__)
        return 2
    base.ROOT.mkdir(parents=True, exist_ok=True)
    started = time.monotonic()
    rig = Rig(variant == "fix")
    try:
        (fix if variant == "fix" else control)(rig)
    except (RuntimeError, TimeoutError) as error:
        check("the run finished", False, error)
    finally:
        base.stop_all()
    print(
        f"RESULT {variant} {'PASS' if all(results) else 'FAIL'}"
        f" {sum(results)}/{len(results)} in {time.monotonic() - started:.0f} s"
    )
    return 0 if all(results) else 1


if __name__ == "__main__":
    sys.exit(main())
