using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using Sandbox.Game.WorldEnvironment;
using Shared.Plugin;
using VRage.Game.Components;

namespace Shared.Patches;

// Client + Server
//
// Keeps a planet sector without a physics body from crashing the game when its physics is turned
// off. See Docs/environment-sector-physics.md.
//
// A sector (MyEnvironmentSector) whose items have no collision shape, like one with boulders only,
// gets no physics body, but its HasPhysics is still true. EnablePhysics checks for the missing body
// when it turns the physics off at once. While a changed item waits for the shape to be rebuilt,
// it leaves that to DoSerialWork, which sets Physics.Enabled without a check (SE-3442).
//
// The transpiler gives that assignment the same check. Nothing else in DoSerialWork changes, so the
// sector ends up without physics, as it does when no item changed.
//
// ReSharper disable once UnusedType.Global
[HarmonyPatch(typeof(MyEnvironmentSector), nameof(MyEnvironmentSector.DoSerialWork))]
[SuppressMessage("ReSharper", "UnusedType.Global")]
[SuppressMessage("ReSharper", "UnusedMember.Local")]
public static class EnvironmentSectorPhysicsPatch
{
    private static IEnumerable<CodeInstruction> Transpiler(
        IEnumerable<CodeInstruction> instructions
    )
    {
        var setEnabled = AccessTools.PropertySetter(
            typeof(MyPhysicsComponentBase),
            nameof(MyPhysicsComponentBase.Enabled)
        );
        var il = instructions.ToList();
        var calls = il.FindAll(i => i.Calls(setEnabled));
        if (calls.Count != 1)
        {
            Common.Logger.Warning(
                "EnvironmentSectorPhysicsPatch: expected one Physics.Enabled assignment in MyEnvironmentSector.DoSerialWork, found {0}, not patched",
                calls.Count
            );
            return il;
        }

        calls[0].opcode = OpCodes.Call;
        calls[0].operand = AccessTools.Method(
            typeof(EnvironmentSectorPhysicsPatch),
            nameof(SetEnabled)
        );
        il.Insert(il.IndexOf(calls[0]), new CodeInstruction(OpCodes.Ldarg_0));
        return il;
    }

    private static void SetEnabled(
        MyPhysicsComponentBase physics,
        bool enabled,
        MyEnvironmentSector sector
    )
    {
        if (physics != null || Common.Config?.Enabled != true)
        {
            physics.Enabled = enabled; // Disabled: throws like the game does
            return;
        }

        Common.Logger.Info(
            "Planet sector {0} (id {1}) of planet {2} at {3} has no physics body to turn off, its items have no collision shape",
            sector,
            sector.SectorId,
            sector.Owner?.Entity?.EntityId,
            sector.SectorCenter
        );
    }
}
