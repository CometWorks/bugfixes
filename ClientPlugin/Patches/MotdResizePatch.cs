using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using HarmonyLib;
using Sandbox.Graphics.GUI;

namespace ClientPlugin.Patches;

// Fixes the Message of the Day text drawn twice, with a small offset, after the game window
// changes size while the dialog is open. See Docs/motd-resize.md.
//
// A server shows MyGuiScreenMotD instead of the respawn screen to a player who joins while their
// character is still in the world. Its RecreateControls overrides MyGuiScreenBase's without
// calling it, so it never clears the controls it added before. MySandboxGame.UpdateScreenSize
// recreates the controls of every open screen when the screen size changes, which leaves the
// old caption, text and button under the new ones. The old caption and button sit at the same
// place as the new ones, but the old text keeps its line layout from the old screen size.
//
// The prefix runs the base method first, as every other screen does, so the old controls are
// gone before the screen adds its new ones. The constructor's own call has nothing to clear.
//
// ReSharper disable once UnusedType.Global
[HarmonyPatch]
[HarmonyPatchCategory("Client")]
[SuppressMessage("ReSharper", "UnusedType.Global")]
[SuppressMessage("ReSharper", "UnusedMember.Local")]
public static class MotdResizePatch
{
    private static readonly Action<MyGuiScreenBase, bool> BaseRecreateControls =
        AccessTools.MethodDelegate<Action<MyGuiScreenBase, bool>>(
            AccessTools.Method(typeof(MyGuiScreenBase), nameof(MyGuiScreenBase.RecreateControls)),
            virtualCall: false
        );

    private static MethodBase TargetMethod() =>
        AccessTools.Method("SpaceEngineers.Game.GUI.MyGuiScreenMotD:RecreateControls");

    private static void Prefix(MyGuiScreenBase __instance, bool constructor)
    {
        if (!constructor)
            BaseRecreateControls(__instance, false);
    }
}
