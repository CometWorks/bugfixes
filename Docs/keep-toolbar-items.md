# Items of client plugins lost from the character toolbar after rejoining a server

**Category:** Client + Server
**Patch:** `Shared/Patches/KeepToolbarItemsPatch.cs`

## The bug

The server keeps a copy of each player's character toolbar. It is saved with the world, and a
joining player gets the toolbar from it. The game allows no terminal block or block group on a
character toolbar, so the server drops such an item. Toolbar Manager stores its block groups this
way, because worlds and toolbars with them then still load without the plugin. The groups worked
until the player left, then their slots were empty on the next join. A toolbar made mostly of
groups looked entirely lost.

## The fix

The server keeps a copy of the item's data in the slot and writes it back unchanged when the world
is saved or the player joins. It never runs or interprets the item.

- Only the server's copies of the players' character toolbars are affected. The toolbars of blocks
  and the one on the player's own screen work as before.
- A player without the plugin sees an empty slot. The item is back when they join with the plugin,
  unless they put something else in the slot.
- A server without this fix, or an older Bugfixes, drops the items when it loads the world. The
  other slots stay.
- The items come from players, so they are limited: terminal block and block group items only, 256
  characters of text and 8 parameters per item, and only characters XML allows. An item over the
  limits is handled by the game as before.

An item that throws an exception while a saved character toolbar loads leaves its own slot empty.
Before, it stopped the loading.

Toolbar Manager has to send its groups to the server for this to work. Older versions clear the
slot instead. Update the servers first, on a cluster all nodes, and Toolbar Manager after that.

## Hosted games

The host's game is the server, so the host needs Bugfixes for the other players' groups to stay.

## Test

`tests/keep-toolbar-items` checks the copy, the limits and the loading against the game's own
assemblies.

The game test `tests/keep-toolbar-items/rig.py` does the same with a real server and client: a
reconnect, a client without Toolbar Manager, a server restart and a return to a server without the
fix. `rig.py control` shows the loss without Bugfixes.
