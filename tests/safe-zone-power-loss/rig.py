"""Safe zone power loss rig (Docs/safe-zone-power-loss.md).

    python3 rig.py control|fix

One Magnetar server with a station for each case: a safe zone block with five chips and a battery.
The probe in probe/ switches the zones on, cuts the power and gives it back around the end of the
paid hour, which it moves close. The start countdown is 8 s. The server then saves the world with
two stations still without power and starts again from that save.

control runs without Bugfixes, fix with this working copy as a dev folder. Prints the states of each
case, one line per check and a RESULT line, and exits 0 when every check passed. Takes about three
minutes. Builds on tests/thrust-flames/rig.py for the server; its environment variables apply here
too (RIG_TASK defaults to SE-3324).
"""

from __future__ import annotations

import importlib.util
import os
import sys
from pathlib import Path

os.environ.setdefault("RIG_TASK", "SE-3324")
HERE = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location(
    "flames", HERE.parent / "thrust-flames/rig.py"
)
flames = importlib.util.module_from_spec(spec)
spec.loader.exec_module(flames)
check = flames.check

# case -> the states to expect: in the game, with the fix and the chips used with the fix.
# "starting" is the countdown, "later" is after it.
CASES = {
    "two losses": {
        "first return": ("starting", "starting", 1),
        "second return": ("off", "starting", 2),
        "later": ("off", "on", 2),
    },
    "at the end": {
        "second return": ("off", "starting", 2),
        "later": ("off", "on", 2),
    },
    "overlap": {
        "in the way": ("off", "off", 1),
        "second return": ("off", "starting", 2),
        "later": ("off", "on", 2),
    },
    "time left": {
        "second return": ("starting", "starting", 1),
        "later": ("on", "on", 1),
    },
    "switched off between": {
        "second return": ("off", "off", 1),
        "later": ("off", "off", 1),
    },
    "switched off during loss": {
        "second return": ("off", "off", 1),
        "later": ("off", "off", 1),
    },
    "block switched off": {
        "second return": ("off", "off", 1),
        "later": ("off", "off", 1),
    },
    "block switched off during loss": {
        "second return": ("off", "off", 1),
        "later": ("off", "off", 1),
    },
    "no chips": {
        "second return": ("off", "off", 5),
        "chips added": ("off", "off", 0),
    },
    "chips used up": {"second return": ("off", "off", 0)},
    "saved": {
        "loaded": ("off", "off", 1),
        "powered": ("off", "starting", 2),
        "later": ("off", "on", 2),
    },
    "saved switched off": {
        "powered": ("off", "off", 1),
        "later": ("off", "off", 1),
    },
}
# Printed only: what the game does in these cases, which the fix leaves alone
SHOWN = ("switched on without power", "switched off, time left")


def stations() -> str:
    def station(i: int, name: str) -> str:
        blocks = flames.block(
            "SafeZoneBlock",
            "SafeZoneBlock",
            (0, 0, 0),
            extra="<Enabled>true</Enabled><ComponentContainer><Components><ComponentData>"
            "<TypeId>MyInventoryBase</TypeId>"
            '<Component xsi:type="MyObjectBuilder_Inventory"><Items><MyObjectBuilder_InventoryItem>'
            '<Amount>5</Amount><PhysicalContent xsi:type="MyObjectBuilder_Component">'
            "<SubtypeName>ZoneChip</SubtypeName></PhysicalContent><ItemId>0</ItemId>"
            "</MyObjectBuilder_InventoryItem></Items><nextItemId>1</nextItemId></Component>"
            "</ComponentData></Components></ComponentContainer>",
        )
        blocks += flames.block("CubeBlock", "LargeBlockArmorBlock", (0, 0, 3))
        blocks += flames.block(
            "BatteryBlock",
            "LargeBlockBatteryBlock",
            (0, 0, 4),
            extra="<Enabled>true</Enabled><CurrentStoredPower>3</CurrentStoredPower>",
        )
        return (
            '<MyObjectBuilder_EntityBase xsi:type="MyObjectBuilder_CubeGrid"><SubtypeName />'
            f"<EntityId>{144000000000332400 + i}</EntityId>"
            "<PersistentFlags>CastShadows InScene</PersistentFlags>"
            f'<PositionAndOrientation><Position x="{1000 + 500 * i}" y="0" z="0" />'
            '<Forward x="0" y="0" z="-1" /><Up x="0" y="1" z="0" /></PositionAndOrientation>'
            f"<GridSizeEnum>Large</GridSizeEnum><CubeBlocks>{blocks}</CubeBlocks>"
            f"<IsStatic>true</IsStatic><DisplayName>{name}</DisplayName>"
            "<DestructibleBlocks>true</DestructibleBlocks></MyObjectBuilder_EntityBase>"
        )

    return "".join(station(i, name) for i, name in enumerate((*CASES, *SHOWN)))


flames.ship = stations
flames.SETTINGS["GameMode"] = "Survival"


class Server(flames.Server):
    def __init__(self, slot: dict, bugfixes: bool):
        super().__init__(slot, ())
        plugins = {"safe-zone-probe": (HERE / "probe", "SafeZoneProbe.xml")}
        if bugfixes:
            plugins["bugfixes"] = (flames.REPO, "BugfixesServer.xml")
        for core in flames.CORE_PLUGINS:
            plugins[core.name] = (core, "ServerPlugin/ServerPlugin.xml")
        flames.write_sources(self.config / "Sources/sources.xml", plugins)
        (self.config / "Profiles/Current.xml").write_text(
            flames.profile_xml(plugins), encoding="utf-8"
        )
        self.output = self.data / "safe-zone-probe.txt"
        self.game_log = ""

    def run(self, end: str) -> None:
        self.start()
        self.wait()
        flames.until(
            f"{end} of the probe",
            lambda: end in flames.text(self.output),
            300,
            lambda: self.process.poll() is None,
        )
        flames.stop_all()
        flames.started.clear()
        self.game_log += flames.text(self.data / "SpaceEngineersDedicated.log")


def scenario(slot: dict, fix: bool) -> None:
    server = Server(slot, fix)
    server.run("SAVED")
    server.run("DONE")
    print(flames.text(server.output), flush=True)
    states = {}
    for line in flames.text(server.output).splitlines():
        if "|" in line:
            name, when, state, chips, *_ = line.split("|")
            states[name, when] = state, int(float(chips.removeprefix("chips=")))

    for name, steps in CASES.items():
        if name not in ("saved", "saved switched off"):
            check(
                f"{name}: the zone runs at first",
                states.get((name, "running")) == ("on", 4),
                states.get((name, "running")),
            )
        for when, (game, fixed, used) in steps.items():
            expected = (fixed, 5 - used) if fix else game
            found = states.get((name, when))
            check(
                f"{name}, {when}: {expected}",
                (found if fix else found and found[0]) == expected,
                found,
            )
    if fix:
        check(
            "Bugfixes loaded and named the zones it started",
            server.game_log.count("Starting the safe zone of block") == 4,
            server.game_log.count("Starting the safe zone of block"),
        )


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
