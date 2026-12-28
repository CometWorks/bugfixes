using HarmonyLib;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Game.Screens.Helpers;
using VRage.Game;
using VRage.Game.Entity;

// The game's definitions are not loaded: a weapon slot stands for any normal item, a voxel hand one
// for an item that throws while it loads.
[HarmonyPatch(typeof(MyToolbarItemFactory), nameof(MyToolbarItemFactory.CreateToolbarItem))]
internal static class FakeItems
{
    private static bool Prefix(MyObjectBuilder_ToolbarItem data, ref MyToolbarItem __result)
    {
        if (data is MyObjectBuilder_ToolbarItemVoxelHand)
            throw new InvalidOperationException("broken item");
        if (data is not MyObjectBuilder_ToolbarItemWeapon)
            return true;
        __result = new PlainItem();
        return false;
    }

    private sealed class PlainItem : MyToolbarItem
    {
        public override bool Activate() => false;

        public override bool Init(MyObjectBuilder_ToolbarItem data) => true;

        public override MyObjectBuilder_ToolbarItem GetObjectBuilder() =>
            new MyObjectBuilder_ToolbarItemWeapon();

        public override bool AllowedInToolbarType(MyToolbarType type) => true;

        public override ChangeInfo Update(MyEntity owner, long playerID, bool anyoneCanUse) =>
            ChangeInfo.None;
    }
}
