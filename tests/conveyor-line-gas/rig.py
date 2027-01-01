"""Regression rig of the conveyor line gas group fix (Docs/conveyor-line-gas-groups.md).

    uv run --no-project --with httpx python rig.py control|fix

The probe plugin on a Magnetar server builds an O2/H2 generator, conveyors, a hydrogen tank and a
hydrogen thruster in different orders, then checks that the tank fills and the thruster has fuel.
control runs with the fix switched off in Bugfixes.cfg and must find a tank that stays empty until
one more conveyor block is added.

Prints one line per case and a RESULT line, exits 0 on pass. Uses the server part of
tests/merge-block-physics/rig.py, see there for the environment variables.
"""

import argparse
import os
import sys
import time
from pathlib import Path

HERE = Path(__file__).resolve().parent
os.environ.setdefault("RIG_TASK", "conveyor-line-gas")
sys.path.insert(0, str(HERE.parent / "merge-block-physics"))
import rig  # noqa: E402

BUG = "FAIL direct, welded, conveyors last"


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("variant", choices=["control", "fix"])
    variant = parser.parse_args().variant
    rig.SETTINGS["GameMode"] = "Survival"
    slot = rig.claim_slot()
    try:
        server = rig.Server(
            slot,
            rig.DEDICATED / "DedicatedServer64",
            bugfixes=True,
            admin=slot["CLIENT_ID_BASE"],
            extra_plugins={"gas-probe": (HERE / "probe", "GasProbe.xml")},
        )
        if variant == "control":
            (server.data / "Bugfixes.cfg").write_text(
                "<PluginConfig><ConveyorLineGasGroupsPatch>false</ConveyorLineGasGroupsPatch></PluginConfig>"
            )
        server.start()
        if not server.wait(600):
            raise RuntimeError(f"Server exited during startup, see {server.log}")
        output = server.data / "gas.txt"
        deadline = time.monotonic() + 300
        while "end\n" not in rig.text(output):
            if server.process.poll() is not None or time.monotonic() > deadline:
                print(f"The server did not finish, see {server.log}")
                return 1
            time.sleep(2)
        lines = rig.text(output).splitlines()[:-1]
        print("\n".join(lines))
        failed = [line for line in lines if line.startswith("FAIL")]
        passed = (
            any(line.startswith(BUG) for line in failed)
            if variant == "control"
            else lines and not failed
        )
        print(
            f"RESULT {variant}: {'PASS' if passed else 'FAIL'}, {len(lines) - len(failed)}/{len(lines)} cases fine"
        )
        return 0 if passed else 1
    finally:
        rig.stop_all()
        rig.run(rig.PARALLEL / "slot.sh", "release", slot["SLOT"])


if __name__ == "__main__":
    sys.exit(main())
