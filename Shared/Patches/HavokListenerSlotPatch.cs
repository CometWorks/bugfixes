using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using HarmonyLib;
using Havok;
using Sandbox.Engine.Physics;
using Shared.Plugin;
using VRage.Utils;

namespace Shared.Patches;

// Client + Server
//
// Keeps two physics threads from removing the same detached contact listener.
// See Docs/havok-listener-slots.md.
//
// hkpEntity::removeContactListener only nulls the listener's slot in the body's array. The slots
// are dropped later, at the end of the contact callback functions. Workers run those for one body
// at once when it has several contacts, and nothing locks the cleanup: two of them can take the
// 16-bit count from 1 to 65535, and the loop then moves half a megabyte of heap down by 8 bytes.
//
// The patch drops the null slot right after the detach, on the main thread, while no physics step
// runs. A detach during a step or on another thread waits for the start or end of the step.
[HarmonyPatch]
[SuppressMessage("ReSharper", "UnusedMember.Local")]
[SuppressMessage("ReSharper", "InconsistentNaming")]
public static class HavokListenerSlotPatch
{
    // hkpEntity::m_contactListeners, an hkSmallArray: { T* data; ushort size; ushort capacityAndFlags; }
    private const int ListenersData = 0x290;
    private const int ListenersSize = 0x298;
    private const int ListenersCapacity = 0x29a;
    private const int CapacityMask = 0x3fff;
    private const int MaxListeners = 64; // the game attaches two

    private static readonly List<IntPtr> Queue = new();
    private static volatile bool stepping;
    private static volatile bool disabled;

    public static long Dropped;

    private static bool Enabled => !disabled && Common.Config?.Enabled != false;

    private static bool CanDropNow =>
        !stepping && (MyUtils.MainThread == null || Thread.CurrentThread == MyUtils.MainThread);

    // ---- The three places that detach a listener ----

    [HarmonyPatch(
        typeof(HkEntity),
        nameof(HkEntity.ContactPointCallbackEnabled),
        MethodType.Setter
    )]
    [HarmonyPrefix]
    private static void BeforeContactSet(
        HkEntity __instance,
        bool value,
        bool ___m_contactListenerEnabled,
        HkContactListener ___m_contactListener,
        out bool __state
    ) =>
        __state =
            !value && ___m_contactListenerEnabled && IsAttached(__instance, ___m_contactListener);

    [HarmonyPatch(
        typeof(HkEntity),
        nameof(HkEntity.ContactPointCallbackEnabled),
        MethodType.Setter
    )]
    [HarmonyPostfix]
    private static void AfterContactSet(HkEntity __instance, bool __state) =>
        OnDetached(__instance, __state);

    [HarmonyPatch(
        typeof(HkEntity),
        nameof(HkEntity.ContactSoundCallbackEnabled),
        MethodType.Setter
    )]
    [HarmonyPrefix]
    private static void BeforeSoundSet(
        HkEntity __instance,
        bool value,
        bool ___m_soundListenerEnabled,
        HkContactSoundListener ___m_soundListener,
        out bool __state
    ) =>
        __state = !value && ___m_soundListenerEnabled && IsAttached(__instance, ___m_soundListener);

    [HarmonyPatch(
        typeof(HkEntity),
        nameof(HkEntity.ContactSoundCallbackEnabled),
        MethodType.Setter
    )]
    [HarmonyPostfix]
    private static void AfterSoundSet(HkEntity __instance, bool __state) =>
        OnDetached(__instance, __state);

    // Dispose detaches both listeners, then releases the body. The reference taken here keeps the
    // body alive for the postfix. Outside of a world a body has no contacts and needs no cleanup.
    [HarmonyPatch(typeof(HkEntity), "Dispose", typeof(bool))]
    [HarmonyPrefix]
    private static void BeforeDispose(
        HkEntity __instance,
        bool ___m_contactListenerEnabled,
        HkContactListener ___m_contactListener,
        bool ___m_soundListenerEnabled,
        HkContactSoundListener ___m_soundListener,
        out IntPtr __state
    )
    {
        __state = IntPtr.Zero;
        if (
            !(___m_contactListenerEnabled && IsAttached(__instance, ___m_contactListener))
            && !(___m_soundListenerEnabled && IsAttached(__instance, ___m_soundListener))
        )
            return;

        var body = __instance.NativeObject;
        if (HavokEndOfStepCallbackPatch.ReadWorld(body) == IntPtr.Zero)
            return;

        HkReferenceObject.HkReferenceObject_AddReference(body);
        __state = body;
    }

    [HarmonyPatch(typeof(HkEntity), "Dispose", typeof(bool))]
    [HarmonyPostfix]
    private static void AfterDispose(IntPtr __state)
    {
        if (__state == IntPtr.Zero)
            return;

        DropOrQueue(__state);
        HkReferenceObject.HkReferenceObject_RemoveReference(__state);
    }

    // ---- Physics step ----

    [HarmonyPatch(typeof(MyPhysics), "StepWorldsInternal")]
    [HarmonyPrefix]
    private static void BeforeStep()
    {
        Flush();
        stepping = true;
    }

    [HarmonyPatch(typeof(MyPhysics), "StepWorldsInternal")]
    [HarmonyFinalizer]
    private static void AfterStep()
    {
        stepping = false;
        Flush();
    }

    private static void Flush()
    {
        lock (Queue)
        {
            foreach (var body in Queue)
            {
                DropNullSlots(body);
                HkReferenceObject.HkReferenceObject_RemoveReference(body);
            }
            Queue.Clear();
        }
    }

    // ---- The listener array ----

    private static void OnDetached(HkEntity entity, bool detached)
    {
        if (detached)
            DropOrQueue(entity.NativeObject);
    }

    // A queued body is held by a reference until the queue is worked off
    private static void DropOrQueue(IntPtr body)
    {
        if (CanDropNow)
        {
            DropNullSlots(body);
            return;
        }

        lock (Queue)
        {
            HkReferenceObject.HkReferenceObject_AddReference(body);
            Queue.Add(body);
        }
    }

    // Finding the listener where the layout says it is also proves the layout, so nothing is ever
    // written to a body of an unknown Havok version.
    private static unsafe bool IsAttached(HkEntity entity, HkHandle listener)
    {
        if (!Enabled || entity.IsDisposed || listener == null || listener.IsDisposed)
            return false;

        var body = entity.NativeObject;
        var slots = *(IntPtr**)(body + ListenersData);
        int size = *(ushort*)(body + ListenersSize);
        var capacity = *(ushort*)(body + ListenersCapacity) & CapacityMask;
        if (slots != null && size <= capacity && size <= MaxListeners)
            for (var i = 0; i < size; i++)
                if (slots[i] == listener.NativeObject)
                    return true;

        // Another thread may be changing the array right now, so a miss proves nothing
        if (!CanDropNow)
            return false;

        disabled = true;
        Common.Logger.Warning(
            "Havok listener slot fix disabled: attached listener not found, {0} of {1} slots used",
            size,
            capacity
        );
        return false;
    }

    private static unsafe void DropNullSlots(IntPtr body)
    {
        var slots = *(IntPtr**)(body + ListenersData);
        var size = (ushort*)(body + ListenersSize);
        ushort kept = 0;
        for (var i = 0; i < *size; i++)
            if (slots[i] != IntPtr.Zero)
                slots[kept++] = slots[i];

        Interlocked.Add(ref Dropped, *size - kept);
        *size = kept;
    }
}
