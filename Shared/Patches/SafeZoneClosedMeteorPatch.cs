using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Sandbox.Game.Entities;
using Shared.Plugin;

namespace Shared.Patches;

// Client + Server
//
// Skips a safe zone's queued destruction of a meteor that closed in the meantime, instead of
// crashing the game. See Docs/safe-zone-closed-meteor.md.
//
// ReSharper disable once UnusedType.Global
[HarmonyPatch]
[SuppressMessage("ReSharper", "UnusedType.Global")]
[SuppressMessage("ReSharper", "UnusedMember.Local")]
[SuppressMessage("ReSharper", "InconsistentNaming")]
public static class SafeZoneClosedMeteorPatch
{
    // The closure of the "Safezone - destroy meteor" lambda is the only one that holds a meteor,
    // <>c__DisplayClass115_2 in 1.211.
    private static readonly FieldInfo Meteor = typeof(MySafeZone)
        .GetNestedTypes(BindingFlags.NonPublic)
        .SelectMany(AccessTools.GetDeclaredFields)
        .Single(field => field.FieldType == typeof(MyMeteor));

    private static MethodBase TargetMethod() =>
        AccessTools
            .GetDeclaredMethods(Meteor.DeclaringType)
            .Single(method => method.Name.StartsWith("<InsertEntityInternal>b__"));

    private static bool Prefix(object __instance)
    {
        if (Meteor.GetValue(__instance) is MyMeteor { MarkedForClose: false, GameLogic: not null })
            return true;

        Common.Logger?.Info("Skipped a meteor that closed before the safe zone destroyed it");
        return false;
    }
}
