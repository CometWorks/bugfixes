# Crash when a boulder is dug into just before its planet sector loses its physics

**Category:** Client + Server
**Patch:** `Shared/Patches/EnvironmentSectorPhysicsPatch.cs`

## The bug

A dedicated server stopped with this:

```
System.NullReferenceException: Object reference not set to an instance of an object.
   at Sandbox.Game.WorldEnvironment.MyEnvironmentSector.DoSerialWork()
   at Sandbox.Game.Entities.Planet.MyPlanetEnvironmentComponent.SerialWorkCallback()
   at ParallelTasks.Parallel.RunCallbacks()
   at Sandbox.Game.World.MySession.Update(MyTimeSpan updateTime)
```

The game splits the surface of a planet into sectors of about 200 m that hold its trees, bushes and
boulders. A sector near a ship or character has physics. When none of its items has a collision
shape, as with boulders (they are voxel maps of their own), the sector gets no physics body, but its
`HasPhysics` is true all the same.

About every two seconds the game takes the physics away from sectors that nothing needs any more.
`MyEnvironmentSector.EnablePhysics` does that at once and checks for the missing body. It can't do
it at once while a changed item waits for the sector's shape to be rebuilt. `DoSerialWork` does it
after the rebuild then, and sets `Physics.Enabled` without a check.

Digging into a boulder is such a change, because the game takes a changed boulder out of its sector.
The change waits for the next run of the planet code, which comes every 11 frames. So the crash
needs a boulder dug into in the last 11 frames before its sector loses its physics. The log of that
server doesn't show which item changed.

The exception comes out of `Parallel.RunCallbacks`, which doesn't catch it, and the server stops.
If a caller did catch it, the callback would stay in the list and run again in the next update, and
the callbacks behind it would wait until then. The sector would also throw again at every later pass
over the unused sectors, as its serial work never ends.

## The fix

A transpiler gives the assignment in `DoSerialWork` the check that `EnablePhysics` has. A sector
without a body then ends up without physics and closes as usual. The log names the sector, its
planet and its place at info level each time this happens. Any other missing object in
`DoSerialWork` still throws.

## Testing

`tests/environment-sector-physics/rig.py control|fix` starts a dedicated server (Magnetar on Linux,
.NET 10) with a probe plugin. The probe adds a Pertam planet, holds a ship over a sector with a
boulder and no body, and takes the ship away. The game does the rest.

| boulder | without the fix | with the fix |
| --- | --- | --- |
| left alone | the sector closes | the sector closes |
| dug into just before the sector loses its physics | the server stops with the exception above | the sector closes, the boulder stays, the log names the sector once |

It has not run in a game client or on .NET Framework 4.8.
