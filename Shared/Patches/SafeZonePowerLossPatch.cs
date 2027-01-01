using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Sandbox;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Game.Entities;
using Sandbox.Game.Multiplayer;
using Shared.Plugin;
using SpaceEngineers.Game.Entities.Blocks.SafeZone;
using SpaceEngineers.Game.EntityComponents.Blocks;
using VRage.Game.ObjectBuilders.Components.Beacon;
using VRage.Game.ObjectBuilders.ComponentSystem;
using VRageMath;

namespace Shared.Patches;

// Client + Server
//
// Starts a safe zone again after a power loss when its paid time ran out meanwhile and its block
// has zone chips. See Docs/safe-zone-power-loss.md.
//
// The block removes its zone when it stops working and calls SafeZoneCreate_Server when it works
// again, which does nothing once the paid time is over. Here a zone that was running then pays for
// the next period first, as it would have done without the power loss. Only a zone the block lost
// by itself is started, not one that was switched off or ran out of chips.
//
// ReSharper disable once UnusedType.Global
[SuppressMessage("ReSharper", "UnusedType.Global")]
[SuppressMessage("ReSharper", "UnusedType.Local")]
[SuppressMessage("ReSharper", "UnusedMember.Local")]
[SuppressMessage("ReSharper", "InconsistentNaming")]
public static class SafeZonePowerLossPatch
{
    // Saved as the activation time of a component that isn't activating, which the game doesn't read
    private const long SavedMark = 3324_000_000_000_000;

    private static readonly AccessTools.FieldRef<MySafeZoneComponent, TimeSpan> UpkeepTime =
        AccessTools.FieldRefAccess<MySafeZoneComponent, TimeSpan>("m_upkeepTime");
    private static readonly AccessTools.FieldRef<MySafeZoneComponent, TimeSpan> TimeLeft =
        AccessTools.FieldRefAccess<MySafeZoneComponent, TimeSpan>("m_timeLeft");
    private static readonly AccessTools.FieldRef<MySafeZoneComponent, bool> Activating =
        AccessTools.FieldRefAccess<MySafeZoneComponent, bool>("m_activating");
    private static readonly AccessTools.FieldRef<
        MySafeZoneComponent,
        MyObjectBuilder_SafeZone
    > KeptSettings = AccessTools.FieldRefAccess<MySafeZoneComponent, MyObjectBuilder_SafeZone>(
        "m_obSafezoneWhenDisabled"
    );
    private static readonly Func<MySafeZoneComponent, float> GetRadius = AccessTools.MethodDelegate<
        Func<MySafeZoneComponent, float>
    >(AccessTools.Method(typeof(MySafeZoneComponent), "GetRadius"));
    private static readonly Func<MySafeZoneComponent, bool> TryConsumeUpkeep =
        AccessTools.MethodDelegate<Func<MySafeZoneComponent, bool>>(
            AccessTools.Method(typeof(MySafeZoneComponent), "TryConsumeUpkeep")
        );

    // The components whose zone was running when the block stopped working
    private static readonly ConditionalWeakTable<MySafeZoneComponent, object> Interrupted =
        new ConditionalWeakTable<MySafeZoneComponent, object>();

    // The game creates a zone that overlaps another one, but doesn't start it. The game's switch
    // checks that before it uses a chip, with the same sphere.
    private static bool Overlaps(MySafeZoneComponent component)
    {
        var radius = GetRadius(component);
        if (KeptSettings(component) is { } kept && kept.Radius.IsValid())
            radius = MathHelper.Clamp(kept.Radius, MySafeZone.MIN_RADIUS, MySafeZone.MAX_RADIUS);
        return MySessionComponentSafeZones.IsSafeZoneColliding(
            0,
            component.Entity.PositionComp.WorldMatrixRef,
            MySafeZoneShape.Sphere,
            radius
        );
    }

    private static bool IsInterrupted(MySafeZoneComponent component) =>
        Interrupted.TryGetValue(component, out _);

    private static void Mark(MySafeZoneComponent component, bool interrupted)
    {
        Interrupted.Remove(component);
        if (interrupted)
            Interrupted.Add(component, null);
    }

    [HarmonyPatch(typeof(MySafeZoneComponent), "SafeZoneRemove_Server")]
    private static class Remove
    {
        private static void Prefix(MySafeZoneComponent __instance)
        {
            if (!Sync.IsServer || __instance.SafeZoneEntityId == 0)
                return;

            // A zone without chips goes while its block works
            Mark(
                __instance,
                __instance.Entity
                    is MySafeZoneBlock { Enabled: true, IsWorking: false, CubeGrid.IsStatic: true }
                    && (Activating(__instance) || __instance.IsSafeZoneEnabled())
            );
        }
    }

    [HarmonyPatch(typeof(MySafeZoneComponent), "SafeZoneCreate_Server")]
    private static class Create
    {
        private static void Prefix(MySafeZoneComponent __instance)
        {
            if (
                !Sync.IsServer
                || __instance.SafeZoneEntityId != 0
                || TimeLeft(__instance) > TimeSpan.Zero
                || !IsInterrupted(__instance)
                || Overlaps(__instance)
                || !TryConsumeUpkeep(__instance)
            )
                return;

            // Nothing is paid in creative mode or on a grid spawned for NPCs. The zone stays off as in the game.
            var paid =
                UpkeepTime(__instance)
                - TimeSpan.FromMilliseconds(MySandboxGame.TotalGamePlayTimeInMilliseconds);
            if (paid <= TimeSpan.Zero)
                return;

            TimeLeft(__instance) = paid;
            Common.Logger.Info(
                "Starting the safe zone of block {0} again after a power loss, paid for {1:F0} s",
                __instance.Entity?.EntityId,
                paid.TotalSeconds
            );
        }
    }

    [HarmonyPatch(typeof(MySafeZoneComponent), "OnSafezoneCreateRemove")]
    private static class Switch
    {
        private static void Postfix(MySafeZoneComponent __instance) => Mark(__instance, false);
    }

    [HarmonyPatch(typeof(MySafeZoneBlock), "OnEnabledChanged")]
    private static class SwitchBlock
    {
        private static void Postfix(MySafeZoneBlock __instance)
        {
            if (
                !__instance.Enabled
                && __instance.Components.TryGet(out MySafeZoneComponent component)
            )
                Mark(component, false);
        }
    }

    [HarmonyPatch(typeof(MySafeZoneComponent), nameof(MySafeZoneComponent.Serialize))]
    private static class Save
    {
        private static void Postfix(
            MySafeZoneComponent __instance,
            bool copy,
            MyObjectBuilder_ComponentBase __result
        )
        {
            if (
                !copy
                && IsInterrupted(__instance)
                && __result is MyObjectBuilder_SafeZoneComponent { Activating: false } builder
            )
                builder.ActivationTime = SavedMark;
        }
    }

    [HarmonyPatch(typeof(MySafeZoneComponent), nameof(MySafeZoneComponent.Deserialize))]
    private static class Load
    {
        private static void Postfix(
            MySafeZoneComponent __instance,
            MyObjectBuilder_ComponentBase builder
        )
        {
            if (
                builder is MyObjectBuilder_SafeZoneComponent
                {
                    Activating: false,
                    ActivationTime: SavedMark
                }
            )
                Mark(__instance, true);
        }
    }
}
