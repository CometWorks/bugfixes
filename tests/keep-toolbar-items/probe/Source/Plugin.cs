using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Definitions;
using Sandbox.Engine.Multiplayer;
using Sandbox.Game.Entities;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.Screens.Helpers;
using Sandbox.Game.World;
using VRage.FileSystem;
using VRage.Game;
using VRage.Plugins;

namespace ToolbarProbe;

// Test plugin of tests/keep-toolbar-items/rig.py, for the client and the server.
//
// Twice a second it writes <user data>/toolbar-probe/state: one tab separated line per used slot,
//   owner  index  item
// where owner is "client" (the client's own character toolbar), the player's Steam id (the
// server's copy of the player's toolbar) or "cockpit:<entity id>". The first line holds the
// number of commands done.
//
// Commands are lines in <user data>/toolbar-probe/command, which is deleted once they ran:
//   group INDEX NAME          a group without a block, as Toolbar Manager stores its groups
//   def INDEX TYPE/SUBTYPE    a tool, block or emote
//   cockpit INDEX GROUP ACTION  a block group in the toolbar of the cockpit nearest to the player
//   save                      saves the world
public class Plugin : IPlugin
{
    private string folder;
    private int frames;
    private int done;

    public void Init(object gameInstance)
    {
        folder = Path.Combine(MyFileSystem.UserDataPath, "toolbar-probe");
        Directory.CreateDirectory(folder);
    }

    public void Dispose() { }

    public void Update()
    {
        if (++frames % 30 != 0 || MySession.Static is not { Ready: true })
            return;

        var command = Path.Combine(folder, "command");
        if (File.Exists(command))
        {
            var lines = File.ReadAllLines(command);
            File.Delete(command);
            foreach (var line in lines)
            {
                Run(line.Split(' '));
                done++;
            }
        }

        var state = Path.Combine(folder, "state");
        File.WriteAllLines(state + ".new", State());
        File.Move(state + ".new", state, true);
    }

    private static void Run(string[] words)
    {
        if (words[0] == "save")
        {
            Console.WriteLine($"toolbar-probe: saved={MySession.Static.Save()}");
            return;
        }

        var index = int.Parse(words[1]);
        var toolbar = MyToolbarComponent.CharacterToolbar;
        MyObjectBuilder_ToolbarItem data;
        switch (words[0])
        {
            case "group":
                data = new MyObjectBuilder_ToolbarItemTerminalGroup { GroupName = words[2] };
                break;
            case "def":
                data = MyToolbarItemFactory.ObjectBuilderFromDefinition(
                    MyDefinitionManager.Static.GetDefinition(
                        MyDefinitionId.Parse("MyObjectBuilder_" + words[2])
                    )
                );
                break;
            case "cockpit":
                var position = MySession.Static.LocalCharacter.PositionComp.GetPosition();
                var cockpit = Cockpits()
                    .OrderBy(c => (c.PositionComp.GetPosition() - position).LengthSquared())
                    .First();
                toolbar = cockpit.Toolbar;
                data = new MyObjectBuilder_ToolbarItemTerminalGroup
                {
                    GroupName = words[2],
                    _Action = words[3],
                    BlockEntityId = cockpit.EntityId,
                };
                break;
            default:
                throw new ArgumentException(words[0]);
        }

        toolbar.SetItemAtIndex(index, MyToolbarItemFactory.CreateToolbarItem(data));
    }

    private static IEnumerable<MyCockpit> Cockpits() =>
        MyEntities
            .GetEntities()
            .OfType<MyCubeGrid>()
            .SelectMany(grid => grid.GetFatBlocks().OfType<MyCockpit>());

    private IEnumerable<string> State()
    {
        yield return $"done\t{done}";

        if (!Sync.IsDedicated)
        {
            foreach (var line in Slots("client", MyToolbarComponent.CharacterToolbar))
                yield return line;
        }

        foreach (var player in Sync.IsServer ? Sync.Players.GetAllPlayers() : [])
        {
            foreach (
                var line in Slots(
                    player.SteamId.ToString(),
                    MySession.Static.Toolbars.TryGetPlayerToolbar(player)
                )
            )
                yield return line;
        }

        foreach (var cockpit in Cockpits())
        {
            foreach (var line in Slots($"cockpit:{cockpit.EntityId}", cockpit.Toolbar))
                yield return line;
        }
    }

    private static IEnumerable<string> Slots(string owner, MyToolbar toolbar)
    {
        for (var i = 0; i < (toolbar?.ItemCount ?? 0); i++)
        {
            if (toolbar.GetItemAtIndex(i)?.GetObjectBuilder() is { } data)
                yield return $"{owner}\t{i}\t{Describe(data)}";
        }
    }

    private static string Describe(MyObjectBuilder_ToolbarItem data) =>
        data switch
        {
            MyObjectBuilder_ToolbarItemTerminalGroup g => $"group {g.GroupName} {g._Action}".Trim(),
            MyObjectBuilder_ToolbarItemDefinition d => d.DefinitionId.ToString(),
            _ => data.GetType().Name,
        };
}
