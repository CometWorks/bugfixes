using HarmonyLib;
using Sandbox;
using Sandbox.Game.World;
using Sandbox.Graphics.GUI;

namespace ClientPlugin.Patches;

[HarmonyPatch(typeof(MyGuiScreenMessageBox), "Canceling")]
[HarmonyPatchCategory("Client")]
public static class CancelWindowClosePatch
{
    // Canceling closes the box, then reports No for a Yes/No prompt. Detach the exit
    // callback only on this path. Explicit Yes and No go through OnClick instead.
    private static void Prefix(MyGuiScreenMessageBox __instance)
    {
        var callback = __instance.ResultCallback;
        if (
            callback?.Target is MySandboxGame
            && callback.Method.Name == "OnSaveWorldMessageBoxCallback"
            && MySession.Static != null
        )
            __instance.ResultCallback = null;
    }
}
