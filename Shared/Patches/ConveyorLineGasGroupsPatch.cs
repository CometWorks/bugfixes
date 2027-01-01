using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using Sandbox.Game.GameSystems.Conveyors;

namespace Shared.Patches;

// Client + Server
//
// Gas flows through conveyors as soon as they are welded. See Docs/conveyor-line-gas-groups.md.
//
// MyResourceDistributorComponent sorts gas producers and consumers into groups by their conveyor
// connections. It keeps the groups until something marks them dirty. When a line starts or stops
// working, only the tubes on it do that (MyConveyorConnector.UpdateOnceBeforeFrame). A line between
// two blocks that touch each other has no tube, so welding a junction left the generator and the
// tank next to it in separate groups, and the tank stayed empty (SE-3378).
//
// This marks the groups dirty whenever a line's working state changes, with or without tubes.
//
// ReSharper disable once UnusedType.Global
[HarmonyPatch(typeof(MyConveyorLine), nameof(MyConveyorLine.UpdateIsWorking))]
[SuppressMessage("ReSharper", "UnusedType.Global")]
[SuppressMessage("ReSharper", "UnusedMember.Local")]
[SuppressMessage("ReSharper", "InconsistentNaming")]
public static class ConveyorLineGasGroupsPatch
{
    private static void Prefix(MyConveyorLine __instance, out bool __state)
    {
        __state = __instance.IsWorking;
    }

    private static void Postfix(MyConveyorLine __instance, bool __state)
    {
        if (__instance.IsWorking != __state)
            __instance.ScheduleResourceDistributorUpdate();
    }
}
