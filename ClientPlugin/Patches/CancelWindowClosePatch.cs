using System.Reflection;
using HarmonyLib;
using Sandbox;
using Sandbox.Game.World;
using Sandbox.Graphics.GUI;
using Shared.Plugin;

namespace ClientPlugin.Patches;

[HarmonyPatch(typeof(MyGuiScreenMessageBox), "Canceling")]
[HarmonyPatchCategory("Client")]
public static class CancelWindowClosePatch
{
    private static MethodInfo saveWorldCallback;

    // Harmony calls Prepare before it patches this class. Skip the fix with a warning if a game
    // update renamed the callback, so Escape doesn't silently go back to quitting without saving.
    private static bool Prepare()
    {
        saveWorldCallback = AccessTools.DeclaredMethod(
            typeof(MySandboxGame),
            "OnSaveWorldMessageBoxCallback"
        );
        if (saveWorldCallback == null)
            Common.Logger?.Warning(
                "MySandboxGame.OnSaveWorldMessageBoxCallback is missing, Escape at the save prompt stays unchanged"
            );
        return saveWorldCallback != null;
    }

    // Canceling closes the box, then reports No for a Yes/No prompt. Detach the exit
    // callback only on this path. Explicit Yes and No go through OnClick instead.
    private static void Prefix(MyGuiScreenMessageBox __instance)
    {
        var callback = __instance.ResultCallback;
        if (callback != null && callback.Method == saveWorldCallback && MySession.Static != null)
            __instance.ResultCallback = null;
    }
}
