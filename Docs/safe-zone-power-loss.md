# Safe zone stays off after a power loss although its block has zone chips

**Category:** Client + Server
**Patch:** `Shared/Patches/SafeZonePowerLossPatch.cs`
**Setting:** `SafeZonePowerLossPatch`, on by default

## The bug

A safe zone block removes its zone when it stops working and starts it again, with the 120 s
countdown, when it works again. `MySafeZoneComponent.SafeZoneCreate_Server` does that only while paid
time is left. When the paid hour has ended meanwhile it does nothing, and it never tries to use the
next zone chip. The zone stays off until a player switches it on, although the block works and has
chips. The player gets no message about it.

It takes one of these:

- Two power losses. The paid hour keeps running during the countdown after the first one. If it ends
  in that time and the power drops again, the time left is negative.
- One power loss right at the end of the hour. A running zone checks every 100 ticks whether it has to
  use the next chip, so the time can be up to 1.7 s over when the power drops.
- One power loss during which the hour ends and the server restarts. Without the restart the game keeps
  the time that was left, but the saved world has only the end of the hour.

## The fix

The patch remembers that a zone was on or in its countdown when its block stopped working. When the
block works again and no paid time is left, it uses a chip first, the way a running zone does at the
end of its hour. The game then starts the zone as after any power loss, with the countdown. Without
enough chips, or with another safe zone in the way, the zone stays off and no chip is used. The block
tries again after the next power loss. While paid time is left nothing changes and no chip is used.

The zone isn't started when

- a player switched it off, before or during the power loss;
- the block was switched off, before or during the power loss;
- it went off because the chips were used up;
- nothing is paid for it, which is the case in creative mode and for an NPC's block on a grid that was
  spawned for NPCs. The zone stays off there, as in the game. An NPC's block on a grid that players
  built does pay, and its zone starts again.

The mark is saved with the world, as an activation time in a block that isn't activating. The game
doesn't read that value, so the world loads without the plugin too. Copies like blueprints don't have
the mark.

On a dedicated server this needs Magnetar 2.4.3.3 or newer. Older versions load the world before the
plugins start, so the mark isn't read and the zone stays off after a restart, as in the game.

## Left as they are

Two more things the game does, both printed by the rig:

- A zone that a player switched off while paid time was left starts again by itself after a power loss.
- A zone that a player switches on while the block has no power stays inactive when the power is back,
  until it is switched off and on or the chips in the block change.

## Testing

`python3 tests/safe-zone-power-loss/rig.py control|fix` starts a dedicated server with a station for each
case. Its probe plugin switches the zones on, moves the end of the paid hour close and cuts the power,
with a countdown of 8 s. The server then saves and starts again with two stations still without power.
It takes about two minutes. Results on Linux with Magnetar 2.4.3.19:

| Case | Without the fix | With the fix |
| --- | --- | --- |
| Two power losses, the hour ends between them | off | on, 1 chip |
| One power loss at the end of the hour | off | on, 1 chip |
| The hour ends and the server restarts during a power loss | off | on, 1 chip |
| Another zone in the way when the power is back | off | off, no chip |
| Power loss again without the other zone | off | on, 1 chip |
| Power loss with paid time left | on, no chip | on, no chip |
| Zone switched off before or during the power loss | off | off, no chip |
| The same with a restart during the power loss | off | off, no chip |
| Block switched off before or during the power loss | off | off, no chip |
| No chips, chips added later | off | off |
| Chips used up, then new chips and a power loss | off | off, no chip |

On a cluster (0.4.56) the mark also went along with the block: power lost at the end of the hour, then a
handover, the grid offline and back, and a restart of its node. With the fix the zone started when the
power was back and used one chip, without it the zone stayed off.

It has not run in a game client or on .NET Framework 4.8.
