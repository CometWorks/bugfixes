// #define LIST_ALL_TYPES

using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Shared.Config;
using Shared.Logging;
using Shared.Plugin;
using Shared.Tools;

namespace Shared.Patches;

// ReSharper disable once UnusedType.Global
public static class PatchHelpers
{
    public static bool HarmonyPatchAll(
        IPluginLogger log,
        Harmony harmony,
        PluginConfig config,
        string renderer = null
    )
    {
        if (!config.Enabled)
            return true;

#if DEBUG && LIST_ALL_TYPES
        log.Info("All types:");
        foreach (var typ in AccessTools.AllTypes())
        {
            log.Info(typ.FullName);
        }
#endif

        Type[] patchTypes;
        log.Debug("Scanning for conflicting code changes");
        try
        {
            patchTypes = GetPatchTypes(renderer);
            var codeChanges = EnsureCode.Verify(patchTypes).ToList();
            if (codeChanges.Count != 0)
            {
                log.Critical("Detected conflicting code changes:");
                foreach (var codeChange in codeChanges)
                    log.Critical(codeChange.ToString());
                return false;
            }
        }
        catch (Exception ex)
        {
            log.Critical(ex, "Failed to scan for conflicting code changes");
            return false;
        }

        log.Debug("Applying Harmony patches");
        try
        {
            foreach (var type in patchTypes)
            {
                if (!type.IsDefined(typeof(HarmonyPatch), false))
                    continue;

                var property = typeof(PluginConfig).GetProperty(GetFixId(type));
                if (property == null || property.PropertyType != typeof(bool))
                    throw new InvalidOperationException(
                        $"Missing boolean setting for {type.FullName}"
                    );

                if ((bool)property.GetValue(config))
                    harmony.CreateClassProcessor(type).Patch();
            }
        }
        catch (Exception ex)
        {
            log.Critical(ex, "Failed to apply Harmony patches");
            return false;
        }

        return true;
    }

    private static Type[] GetPatchTypes(string renderer)
    {
        // Exclude the whole namespace, including nested comparers, before inspecting any methods or Harmony attributes.
        var types = AccessTools.GetTypesFromAssembly(Assembly.GetExecutingAssembly());
        return renderer == "VRageRender.MyDX11Render"
            ? types
            : types.Where(type => type.Namespace != "ClientPlugin.Patches.Dx11").ToArray();
    }

    private static string GetFixId(Type patch)
    {
        // Nested patch classes belong to the same fix as their enclosing class.
        while (patch.DeclaringType != null)
            patch = patch.DeclaringType;

        return patch.Name switch
        {
            "MyLocalCacheVicinityModelPathPatch" or "MySessionVicinityModelPathPatch" => nameof(
                PluginConfig.VicinityModelPaths
            ),
            nameof(ScriptCompilerNamePatch) => nameof(PluginConfig.IsolateMathStatics),
            nameof(WorldSavePathPatch) => nameof(PluginConfig.WorldStorageInWorldFolder),
            _ => patch.Name,
        };
    }

    // Called after loading configuration, but before patching
    public static void Configure()
    {
        // Call the Configure public static method on each of your patch
        // classes requiring one-time configuration (no world is loaded yet)
        // For example:
        //MyPatch.Configure();
    }

    // Called on every update
    public static void PatchUpdates()
    {
        // Call the Update public static method on each of your
        // patch classes which needs periodic updates, it is
        // called on each game update (tick).
        // For example:
        //MyPatch.Update();
    }
}
