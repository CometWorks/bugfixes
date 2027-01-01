using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using VRage.Game.Models;

namespace Shared.Patches;

// Client + Server
//
// Reads a model's name under the lock that registers new models, instead of crashing the game when
// a worker thread registers one at that moment. Loading grids keeps that lock busy, so each name is
// read under it only once and remembered. See Docs/model-name-lock.md.
//
// ReSharper disable once UnusedType.Global
[HarmonyPatch(typeof(MyModel), nameof(MyModel.GetById))]
[SuppressMessage("ReSharper", "UnusedType.Global")]
[SuppressMessage("ReSharper", "UnusedMember.Local")]
[SuppressMessage("ReSharper", "InconsistentNaming")]
public static class ModelNameLockPatch
{
    // Names by model id, null until first read. A model keeps its id and name until the game exits.
    private static volatile string[] names = new string[4096];

    private static bool Prefix(
        int id,
        Dictionary<string, int> ___m_uniqueModelIds,
        Dictionary<int, string> ___m_uniqueModelNames,
        out string __result
    )
    {
        var known = names;
        __result = (uint)id < (uint)known.Length ? known[id] : null;
        if (__result != null)
            return false;

        // MyModel.GetId adds to both dictionaries under this lock
        lock (___m_uniqueModelIds)
        {
            __result = ___m_uniqueModelNames[id];

            known = names;
            if (id >= known.Length)
            {
                Array.Resize(ref known, Math.Max(id + 1, known.Length * 2));
                names = known;
            }
            known[id] = __result;
        }

        return false;
    }
}
