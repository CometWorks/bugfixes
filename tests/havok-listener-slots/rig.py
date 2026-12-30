"""Regression rig of the Havok listener slot fix (Docs/havok-listener-slots.md).

    uv run --no-project --with httpx python rig.py control|fix

A Magnetar server loads a station of 50 doors. The probe plugin opens and closes them while 200
pieces of ore fly into the doorways, so the game's own door code detaches contact listeners from
panels in contact. The probe counts the empty listener slots at the start of every physics step.
The fix is there to keep that count at zero, because the physics threads clean up empty slots
without a lock. control runs with the fix switched off in Bugfixes.cfg and must find empty slots.

Prints one line per phase and a RESULT line, exits 0 on pass. Uses the server part of
tests/merge-block-physics/rig.py, see there for the environment variables.
"""

import argparse
import os
import re
import sys
import time
from pathlib import Path

HERE = Path(__file__).resolve().parent
os.environ.setdefault("RIG_TASK", "havok-listener-slots")
sys.path.insert(0, str(HERE.parent / "merge-block-physics"))
import rig  # noqa: E402

PHASES = ("doors", "callback", "thread", "dispose")


def station() -> str:
    blocks = "".join(
        rig.block("CubeBlock", "LargeBlockArmorBlock", (x, 0, z))
        for x in range(10)
        for z in range(10)
    )
    blocks += "".join(
        rig.block("Door", "", (x, 1, z), "<Enabled>true</Enabled><Opening>0</Opening>")
        for x in range(10)
        for z in range(0, 10, 2)
    )
    blocks += rig.block(
        "BatteryBlock",
        "LargeBlockBatteryBlock",
        (0, -1, 0),
        "<Enabled>true</Enabled><CurrentStoredPower>3</CurrentStoredPower><ProducerEnabled>true</ProducerEnabled>",
    )
    return (
        '<MyObjectBuilder_EntityBase xsi:type="MyObjectBuilder_CubeGrid">'
        f"<SubtypeName /><EntityId>{rig.GRID_ID}</EntityId><PersistentFlags>CastShadows InScene</PersistentFlags>"
        '<PositionAndOrientation><Position x="0" y="0" z="0" /><Forward x="0" y="0" z="-1" />'
        '<Up x="0" y="1" z="0" /></PositionAndOrientation>'
        f"<GridSizeEnum>Large</GridSizeEnum><CubeBlocks>{blocks}</CubeBlocks>"
        "<IsStatic>true</IsStatic><DisplayName>Doors</DisplayName>"
        "<DestructibleBlocks>false</DestructibleBlocks></MyObjectBuilder_EntityBase>"
    )


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("variant", choices=["control", "fix"])
    variant = parser.parse_args().variant
    rig.SETTINGS["MaxFloatingObjects"] = "500"
    slot = rig.claim_slot()
    try:
        server = rig.Server(
            slot,
            rig.DEDICATED / "DedicatedServer64",
            bugfixes=True,
            admin=slot["CLIENT_ID_BASE"],
            grid_xml=station(),
            extra_plugins={
                "listener-slot-probe": (HERE / "probe", "ListenerSlotProbe.xml")
            },
        )
        if variant == "control":
            (server.data / "Bugfixes.cfg").write_text(
                "<PluginConfig><HavokListenerSlotPatch>false</HavokListenerSlotPatch></PluginConfig>"
            )
        server.start()
        if not server.wait(600):
            raise RuntimeError(f"Server exited during startup, see {server.log}")
        output = server.data / "listener-slots.txt"
        deadline = time.monotonic() + 900
        while "end\n" not in rig.text(output):
            if server.process.poll() is not None or time.monotonic() > deadline:
                print(rig.text(output), f"The server did not finish, see {server.log}")
                return 1
            time.sleep(2)
        report = rig.text(output)
        print(report, end="")
        empty = dict(re.findall(r"^(\w+) .*?null_slots=(\d+)", report, re.M))
        detaches = int(re.search(r"^doors .*?detaches=(\d+)", report, re.M).group(1))
        clean = all(empty[phase] == "0" for phase in PHASES)
        passed = detaches > 0 and (clean if variant == "fix" else empty["doors"] != "0")
        print(f"RESULT {variant}: {'PASS' if passed else 'FAIL'} {empty}")
        return 0 if passed else 1
    finally:
        rig.stop_all()
        rig.run(rig.PARALLEL / "slot.sh", "release", slot["SLOT"])


if __name__ == "__main__":
    sys.exit(main())
