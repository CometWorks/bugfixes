# Crash when a grid is added while another thread loads a new block model

**Category:** Client + Server
**Patch:** `Shared/Patches/ModelNameLockPatch.cs`

## The bug

A dedicated server stopped while two NPC ships of one encounter spawned:

```
System.Collections.Generic.KeyNotFoundException: The given key '419' was not present in the dictionary.
   at Sandbox.Game.Entities.Cube.MyCubeGridRenderCell.UpdateRenderEntitiesInstanceData
   at Sandbox.Game.Entities.Cube.MyCubeGridRenderCell.RebuildInstanceParts
   ...
   at Sandbox.Game.World.MyPrefabManager.CreateGridsData.OnGridsCreated
```

The game numbers every block model it uses. `MyModel.GetId` gives a new model its number and adds it
to two dictionaries under a lock. `MyModel.GetById` looks up the name of a number without that lock.
When a dictionary grows, its entries can't be found for a moment. If the main thread adds a grid to
the world just then, a model that was registered long ago looks missing, and the exception stops the
game.

Worker threads prepare the grids of a prefab spawn, and any block model that is new to the session
gets its number there. The client and hosted games run the same code.

## The fix

A prefix on `MyModel.GetById` does the lookup under the lock that `GetId` takes, and remembers the
name. Later calls for the same model return it without the lock. A model keeps its number and name
until the game exits, so a remembered name can't go stale. A number that was never given out still
throws.

Taking the lock on every call would have been enough against the crash. But `GetId` takes the same
lock for every block that loads, and the main thread would wait behind those calls (see the
measurements below).

## Who uses the lock

- Only `GetId` and this patch take it. No other code in the game, the plugins of the Octahedron
  cluster or its mods reads the two dictionaries or patches `GetId` or `GetById`.
- While it is held, only dictionary lookups and adds run, and the growing of an array. Nothing in
  there takes another lock, waits, loads a file or calls other code. Static constructors run before
  the lock is taken, and Harmony patches of other plugins run outside of it.
- Callers may hold other locks when they get here, such as the ones of a grid's render cells. As
  nothing takes a lock while holding this one, no deadlock can come from it.

## Testing

`dotnet run -c Release --project tests/model-name-lock` runs without the game, after a Release build.
It loads the game assemblies and has four threads register 400,000 new models while the main thread
keeps reading 1,000 known ones and the newest ones, ten times over. The two arguments select other
binaries, such as the dedicated server's and the server plugin. Four runs each with the client's and
the server's binaries on Linux, .NET 10, game 1.211:

| | without the fix | with the fix |
| --- | --- | --- |
| registered models reported missing, per run | 919 to 2,542 | 0 |
| one `GetById` call for a known model, no other thread | 5.9 to 6.0 ns | 4.3 to 4.6 ns |

An earlier version of the fix, with the lock on every call, ran in a dedicated server (Magnetar on
Linux, .NET 10) with a probe plugin that rebuilt the render entities of a ship on the main thread
while four threads registered 2 million models. Without the fix that threw the exception above from
`UpdateRenderEntitiesInstanceData`, once in 302,754 rebuilds. With it, none came in 21,870 rebuilds,
which alone would prove little.

The calls were counted on a dedicated server with one client, in a world with planets, with the fix
loaded on both. The 12 largest prefabs of the game have about 96,000 blocks together. One run:

| | `GetById` calls per second: average, highest | of all calls, took the lock | `GetId` calls per second: average, highest |
| --- | --- | --- | --- |
| server: start and world load, 29 s | 132, 1,651 | 103 | 20,539, 134,461 |
| server: the 12 prefabs spawn, 31 s | 97, 1,159 | 55 | 31,380, 521,145 |
| server: blocks removed, 5 per second | 2, 14 | 0 | 18, 112 |
| server: player stands still or flies over a forest | 0, 0 | 0 | 0, 6 |
| client: start and join, 22 s | 7, 146 | 12 | 135, 1,266 |
| client: the 12 prefabs stream in, 31 s | 129, 609 | 144 | 37,359, 147,618 |
| client: blocks removed, 5 per second | 2, 14 | 0 | 16, 114 |
| client: placing blocks, another type twice per second | 1, 4 | 19 | 62, 190 |
| client: flying over a forest | 1, 16 | 0 | 118, 136 |

While the prefabs spawned, the longest `GetById` call took 1.9 µs on the server and 3.0 µs on the
client. During startup the longest took 298 µs and 169 µs, which may include compiling the method. In
the same spawn 63,699 `GetId` calls on the server found the lock taken, and one waited 35 ms. That is
the game's own behavior, and the reason why `GetById` takes the lock only once per model.

It has not run on .NET Framework 4.8.
