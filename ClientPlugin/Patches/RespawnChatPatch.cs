using HarmonyLib;
using Sandbox.Game.GameSystems.Chat;
using Sandbox.Game.World;

namespace ClientPlugin.Patches;

[HarmonyPatch(typeof(AnimationCommands), "GetAnimationCommands")]
[HarmonyPatchCategory("Client")]
public static class RespawnChatPatch
{
    // Even plain chat checks inventory emote ownership against the local player's Steam ID.
    private static bool Prefix() => MySession.Static?.LocalHumanPlayer != null;
}
