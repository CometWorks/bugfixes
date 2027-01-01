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

A prefix on `MyModel.GetById` does the same lookup under the lock that `GetId` takes. A number that
was never given out still throws.

## Testing

`dotnet run -c Release --project tests/model-name-lock` runs without the game, after a Release build.
It loads the game assemblies and has four threads register 400,000 new models while the main thread
keeps reading 1,000 known ones, ten times over. The two arguments select other binaries, such as the
dedicated server's and the server plugin. Four runs each with the client's and the server's binaries
on Linux, .NET 10, game 1.211 (three each for the last row):

| | without the fix | with the fix |
| --- | --- | --- |
| known models reported missing, per run | 59 to 68 | 0 |
| one `GetById` call, no other thread | 2.5 to 6 ns | 12 to 15 ns |
| one `GetById` call while four threads do nothing but register models | 5 to 10 ns | 1.1 to 1.3 µs |

The game calls `GetById` once for each render entity it creates, not on every frame, and it registers
a model only once per session. So the last row is far above what a world can cause.

It also ran in a dedicated server (Magnetar on Linux, .NET 10) with a probe plugin that rebuilt the
render entities of a ship on the main thread while four threads registered 2 million models. Without
the fix that threw the exception above from `UpdateRenderEntitiesInstanceData`, once in 302,754
rebuilds. With the fix it didn't come up in 21,870 rebuilds, which alone would prove little.

It has not run in a game client or on .NET Framework 4.8.
