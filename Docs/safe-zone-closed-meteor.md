# Crash when a meteor reaches a safe zone and closes before the zone destroys it

**Category:** Client + Server
**Patch:** `Shared/Patches/SafeZoneClosedMeteorPatch.cs`

## The bug

A dedicated server stopped twice within a week with this:

```
System.NullReferenceException: Object reference not set to an instance of an object.
   at Sandbox.Game.Entities.MySafeZone.<>c__DisplayClass115_2.<InsertEntityInternal>b__2()
   at Sandbox.MySandboxGame.ProcessInvoke(Boolean isClosing)
```

A safe zone that forbids shooting destroys the meteors that enter it. `MySafeZone.InsertEntityInternal`
queues that with `MySandboxGame.Static.Invoke`, and the main thread runs
`meteor.GameLogic.MarkForClose()` at the start of a later update. When the meteor closes in between,
its components are gone, and `GameLogic` is null. Nothing catches an exception out of a queued
invoke, so the game or server stops.

How the meteor closed is not in the logs. It may have hit something at the edge of the zone, or two
overlapping zones may have queued it.

## The fix

A prefix on the queued lambda skips it when the meteor is closed or closing, and logs that at info
level. Any other meteor is destroyed as before.

The other lambdas that safe zones queue stand a closed entity, according to the decompiled code:

- rockets: closing a closed one does nothing;
- "Activate physics": it checks for missing physics, and so does the floating object it calls;
- "Phantom leave", on removal: it has a branch for closed entities;
- the penetration results and the physics check of a grid: both check for closed entities.

## Testing

`dotnet run -c Release --project tests/safe-zone-closed-meteor` runs without the game. It loads the
game assemblies, has the real `InsertEntityInternal` queue a meteor, takes the meteor's physics and
game logic away as closing does, and runs the game's real queue. Without the fix that throws the
exception above. With it a closed meteor is left alone, and a living one is still destroyed. The two
arguments select other binaries, such as the dedicated server's and the server plugin.

Run on Linux with .NET 10 only, not in a running game or server.
