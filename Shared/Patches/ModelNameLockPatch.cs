using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using VRage.Game.Models;

namespace Shared.Patches;

// Client + Server
//
// Reads a model's name under the lock that registers new models, instead of crashing the game when
// a worker thread registers one at that moment. See Docs/model-name-lock.md.
//
// ReSharper disable once UnusedType.Global
[HarmonyPatch(typeof(MyModel), nameof(MyModel.GetById))]
[SuppressMessage("ReSharper", "UnusedType.Global")]
[SuppressMessage("ReSharper", "UnusedMember.Local")]
[SuppressMessage("ReSharper", "InconsistentNaming")]
public static class ModelNameLockPatch
{
    private static bool Prefix(
        int id,
        Dictionary<string, int> ___m_uniqueModelIds,
        Dictionary<int, string> ___m_uniqueModelNames,
        out string __result
    )
    {
        // MyModel.GetId adds to both dictionaries under this lock
        lock (___m_uniqueModelIds)
            __result = ___m_uniqueModelNames[id];

        return false;
    }
}
