# Hydrogen and oxygen not flowing through a conveyor welded after the blocks next to it

**Category:** Client + Server
**Patch:** `Shared/Patches/ConveyorLineGasGroupsPatch.cs`

## The bug

A hydrogen tank stays empty and a hydrogen thruster gets no fuel, although a running O2/H2
generator is connected to them and items pass through the same conveyors. It happens when the last
block welded is a conveyor junction whose neighbors touch it directly. Adding or removing any
conveyor block on the grid makes the gas flow.

`MyResourceDistributorComponent` sorts gas producers and consumers into groups by their conveyor
connections, and gas flows only within a group. It keeps the groups until something marks them
dirty: a conveyor block added or removed, or `MyConveyorLine.ScheduleResourceDistributorUpdate`.
The game calls the latter only from `MyConveyorConnector.UpdateOnceBeforeFrame`, so only from the
conveyor tubes on a line. A line between two blocks that touch each other has no tube. When such a
line starts working because its junction gets welded, the groups stay as they were, with the
generator in one and the tank in another.

A block placed at full integrity isn't affected, since adding it marks the groups dirty. A line
with at least one tube isn't affected either.

## The fix

A prefix and a postfix on `MyConveyorLine.UpdateIsWorking` call
`ScheduleResourceDistributorUpdate` when the working state of the line has changed, with or without
tubes. That only marks the groups; the game rebuilds them once, on its next update.

When a junction between two hydrogen thrusters breaks, the thruster that is cut off loses its fuel
only if it was built first. If the one at the tank was built first, the other keeps its fuel. The
unpatched game does the same with a tube between them, because it keeps both in one thruster group.

## Testing

`tests/conveyor-line-gas/rig.py` starts a Magnetar server on Linux with a probe plugin. The probe
builds a battery, an O2/H2 generator with ice, two conveyor junctions, a hydrogen tank and a
hydrogen thruster, and checks whether the tank fills. It does so in 17 ways with the junctions next
to each other and in 19 with three tubes between them: placed whole or block by block, welded in
several orders, damaged and repaired, and recreated from the saved grid before the last weld.
`control` runs with the setting off in `Bugfixes.cfg`.

| Case (junctions side by side) | Without the fix | With the fix |
|-------------------------------|-----------------|--------------|
| welded, conveyors last | tank 0.00 %, thruster without fuel; 0.50 % after adding a conveyor | tank 0.53 %, thruster fueled |
| recreated from the save, then the junction welded | tank 0.00 %, thruster without fuel; 0.50 % after adding a conveyor | tank 0.50 %, thruster fueled |
| junction ground down | tank still fills, 0.55 % to 1.01 % | tank stays at 0.50 % |
| the other 33 cases | tank fills | tank fills |

The same probe in a headless Pulsar client on Linux with an offline world gives the same result: 33
of 36 cases fine without the fix, 36 with it.

The same build on a cluster of two nodes, by a one-off test that isn't in the repository. The tank was watched for 12 s after each step:

| Step | Without the fix | With the fix |
|------|-----------------|--------------|
| whole ship, before and after a handover | fills | fills |
| handed over, then the junction welded on the new node | no new gas, no fuel | fills |
| junction welded on the first node | no new gas, no fuel | fills |
| that ship handed over | fills | fills |
| junction welded during the handover, then on the new node | fills | fills |
| that ship handed back to the first node | no new gas, no fuel | fills |
