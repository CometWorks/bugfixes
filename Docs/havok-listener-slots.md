# Heap corruption when two physics threads remove the same detached contact listener

**Category:** Client + Server
**Patch:** `Shared/Patches/HavokListenerSlotPatch.cs`

## The bug

Now and then the game or the server dies at a random address inside `Havok.dll`, or a little later
somewhere else, because half a megabyte of its native heap has moved down by 8 bytes.

A rigid body keeps its contact listeners in a small array: a pointer at `+0x290`, a 16-bit count at
`+0x298` and a 16-bit capacity at `+0x29a`. Detaching a listener (`hkpEntity::removeContactListener`)
only sets its slot to null. The six Havok functions that call the listeners drop the null slots when
they are done:

```
for (i = count - 1; i >= 0; i--)
    if (listeners[i] == null) { count--; move everything behind i down by one slot; }
```

They run on the physics threads, once per contact, and take no lock. When a body with a null slot
has two contacts that are processed at the same time, both threads can find the same slot. The
first one takes the count from 1 to 0, the second one from 0 to 65535, and then moves 65535 slots,
512 KB, of whatever is behind the array. All 8 cores of such crashes that could be read had a body
with the count 65535, and all 293 bad pointers in them were exactly 8 bytes too low.

The game detaches listeners from bodies that stay in contact on its own, on the client and on the
server. The standard door is the common case. While it closes, its panels have a contact listener.
When something is in the way, `MyDoorBase.ContactCallback` queues `DisableSubpartCallbacks`, which
detaches the listener from the panels that are touching the obstacle. Opening the door again,
switching it off or losing power detaches it too. The physics step is multithreaded by default.

The six functions and the detach are the same machine code in the `Havok.dll` of the client and of
the dedicated server. Windows runs that code directly, Linux runs it through a wrapper library.
The crash was reproduced on Linux only. Nothing in the sequence depends on the platform.

## The fix

The patch drops the null slot right after the detach, so the physics threads find none to remove.
It covers the three places that detach a listener: the setters of
`HkEntity.ContactPointCallbackEnabled` and `HkEntity.ContactSoundCallbackEnabled`, and
`HkEntity.Dispose` for a body that is still in a world.

The array is only changed on the main thread and while no physics step runs. A detach from another
thread, or from a contact handler inside the step, is queued with a reference to the body and done
at the start or the end of the step.

Before a detach the patch looks for the listener in the array. If it isn't there, the layout isn't
the expected one, for example after a Havok update. The patch then logs a warning and turns itself
off without having written anything.

A detach while the step is running, from a contact handler or from another thread, still leaves a
null slot until the end of that step.
