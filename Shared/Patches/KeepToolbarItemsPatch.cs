using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Xml;
using HarmonyLib;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Game.Entities;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.Screens.Helpers;
using Sandbox.Game.World;
using Shared.Plugin;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Network;

namespace Shared.Patches;

// Client + Server
//
// Keeps the block and block group items client plugins store in a player's character toolbar. See
// Docs/keep-toolbar-items.md.
//
// The server holds a copy of each player's character toolbar (MyToolBarCollection). It is saved
// with the world and handed back to the player on joining. The game accepts no terminal block or
// block group on a character toolbar, so an item of a client plugin stored as one, such as a
// block group of Toolbar Manager, was dropped from the copy and missing after the next join
// (SE-3302).
//
// The patch puts a KeptToolbarItem into the slot instead: a plain copy of the item's data which
// the server never runs or interprets. The data comes from players, so the copy is limited.
//
// Loading a toolbar also survives an item that throws: only its own slot stays empty.
//
// ReSharper disable once UnusedType.Global
[HarmonyPatch]
[SuppressMessage("ReSharper", "UnusedType.Global")]
[SuppressMessage("ReSharper", "UnusedMember.Local")]
[SuppressMessage("ReSharper", "InconsistentNaming")]
public static class KeepToolbarItemsPatch
{
    private delegate void SetItem(
        MyToolbar toolbar,
        int i,
        MyToolbarItem item,
        bool initialization,
        bool gamepad,
        bool batched
    );

    private static readonly SetItem SetItemAtIndexInternal = AccessTools.MethodDelegate<SetItem>(
        AccessTools.Method(typeof(MyToolbar), "SetItemAtIndexInternal")
    );

    // A client changes a slot of its toolbar
    [HarmonyPrefix]
    [HarmonyPatch(typeof(MyToolBarCollection), "OnChangeSlotBuilderItemRequest")]
    private static bool ChangeSlotPrefix(
        int playerSerialId,
        int index,
        MyObjectBuilder_ToolbarItem itemBuilder
    )
    {
        var item = KeptToolbarItem.TryCreate(itemBuilder);
        if (item == null || Common.Config?.Enabled == false)
            return true;

        var context = MyEventContext.Current;
        var steamId = context.IsLocallyInvoked ? Sync.MyId : context.Sender.Value;
        MySession
            .Static.Toolbars.TryGetPlayerToolbar(new MyPlayer.PlayerId(steamId, playerSerialId))
            ?.SetItemAtIndex(index, item);
        return false;
    }

    // A saved toolbar is loaded
    [HarmonyPrefix]
    [HarmonyPatch(typeof(MyToolbar), "SetItemAtSerialized")]
    private static bool LoadSlotPrefix(
        MyToolbar __instance,
        int i,
        MyObjectBuilder_ToolbarItem data,
        bool gamepad
    )
    {
        if (gamepad || !IsSavedCopy(__instance) || Common.Config?.Enabled == false)
            return true;

        var item = KeptToolbarItem.TryCreate(data);
        if (item == null)
            return true;

        SetItemAtIndexInternal(__instance, i, item, true, false, false);
        return false;
    }

    [HarmonyFinalizer]
    [HarmonyPatch(typeof(MyToolbar), "SetItemAtSerialized")]
    private static Exception LoadSlotFinalizer(Exception __exception, MyToolbar __instance, int i)
    {
        if (__exception == null || !IsSavedCopy(__instance))
            return __exception;

        Common.Logger?.Warning(
            "Left slot {0} of a saved character toolbar empty, its item failed to load: {1}",
            i,
            __exception.Message
        );
        return null;
    }

    // Not the toolbar on the player's own screen, which could show the item but not use it
    private static bool IsSavedCopy(MyToolbar toolbar) =>
        toolbar.ToolbarType == MyToolbarType.Character
        && toolbar.Owner == null
        && toolbar != MyToolbarComponent.CharacterToolbar;
}

// The data of a terminal toolbar item, kept in a slot without a meaning to the game
public sealed class KeptToolbarItem : MyToolbarItem
{
    // Of all texts of an item together. A block group of Toolbar Manager takes 47. A full toolbar
    // of 81 such items stays below 256 KB of XML, the limit of a cluster's player record.
    public const int MaxTextLength = 256;
    public const int MaxParameters = 8;

    private readonly MyObjectBuilder_ToolbarItemTerminal data;

    private KeptToolbarItem(MyObjectBuilder_ToolbarItemTerminal data) => this.data = data;

    // Null if the data is not a terminal item or is over the limits
    public static KeptToolbarItem TryCreate(MyObjectBuilder_ToolbarItem source)
    {
        var copy = TryCopy(source);
        return copy == null ? null : new KeptToolbarItem(copy);
    }

    private static MyObjectBuilder_ToolbarItemTerminal TryCopy(MyObjectBuilder_ToolbarItem source)
    {
        MyObjectBuilder_ToolbarItemTerminal copy;
        var room = MaxTextLength;
        switch (source)
        {
            case MyObjectBuilder_ToolbarItemTerminalGroup group:
                if (!Fits(group.GroupName, ref room))
                    return null;
                var groupCopy = new MyObjectBuilder_ToolbarItemTerminalGroup();
                groupCopy.GridEntityId = group.GridEntityId;
                groupCopy.BlockEntityId = group.BlockEntityId;
                groupCopy.GroupName = group.GroupName;
                copy = groupCopy;
                break;

            case MyObjectBuilder_ToolbarItemTerminalBlock block:
                var blockCopy = new MyObjectBuilder_ToolbarItemTerminalBlock();
                blockCopy.BlockEntityId = block.BlockEntityId;
                copy = blockCopy;
                break;

            default:
                return null;
        }

        var terminal = (MyObjectBuilder_ToolbarItemTerminal)source;
        if (!Fits(terminal._Action, ref room) || !Fits(terminal.CustomIconTitle, ref room))
            return null;
        copy._Action = terminal._Action;
        copy.CustomIconTitle = terminal.CustomIconTitle;

        copy.Parameters = new List<MyObjectBuilder_ToolbarItemActionParameter>();
        if (terminal.Parameters == null)
            return copy;
        if (terminal.Parameters.Count > MaxParameters)
            return null;
        foreach (var parameter in terminal.Parameters)
        {
            if (
                parameter == null
                || !Enum.IsDefined(typeof(TypeCode), parameter.TypeCode)
                || !Fits(parameter.Value, ref room)
            )
                return null;
            var parameterCopy = new MyObjectBuilder_ToolbarItemActionParameter();
            parameterCopy.TypeCode = parameter.TypeCode;
            parameterCopy.Value = parameter.Value;
            copy.Parameters.Add(parameterCopy);
        }
        return copy;
    }

    // A character that XML doesn't allow would make the saved world unreadable
    private static bool Fits(string text, ref int room)
    {
        if (string.IsNullOrEmpty(text))
            return true;

        room -= text.Length;
        if (room < 0)
            return false;

        for (var i = 0; i < text.Length; i++)
        {
            if (XmlConvert.IsXmlChar(text[i]))
                continue;
            if (i + 1 == text.Length || !XmlConvert.IsXmlSurrogatePair(text[i + 1], text[i]))
                return false;
            i++;
        }
        return true;
    }

    // A copy each time: a world save writes its builders on another thread
    public override MyObjectBuilder_ToolbarItem GetObjectBuilder() => TryCopy(data);

    public override bool Init(MyObjectBuilder_ToolbarItem _) => false;

    public override bool Activate() => false;

    public override bool AllowedInToolbarType(MyToolbarType type) =>
        type == MyToolbarType.Character;

    public override ChangeInfo Update(
        MyEntity owner,
        long playerID = 0,
        bool anyoneCanUse = false
    ) => ChangeInfo.None;
}
