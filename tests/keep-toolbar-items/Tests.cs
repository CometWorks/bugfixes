using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Game.Screens.Helpers;
using Sandbox.Game.World;
using Shared.Patches;
using VRage;
using VRage.Game;
using VRage.Game.ObjectBuilder;
using VRage.ObjectBuilders;
using VRage.ObjectBuilders.Private;

internal static class Tests
{
    private const string Marker = "ToolbarManager:a6d17c55d9b24a06b3cbc2cce9571659";
    private static int failures;

    public static int Run()
    {
        MyXmlSerializerManager.RegisterSerializableBaseType(typeof(MyObjectBuilder_Base));
        foreach (
            var assembly in new[]
            {
                typeof(MyObjectBuilder_Toolbar).Assembly,
                typeof(MyObjectBuilder_ToolbarItemTerminalGroup).Assembly,
                typeof(MyToolbar).Assembly,
            }.Distinct()
        )
            MyGlobalTypeMetadata.Static.RegisterAssembly(assembly);

        var harmony = new Harmony("Bugfixes.Tests.KeepToolbarItems");
        FakePlatform.Install(harmony);

        // A toolbar asks the session for the local character while it loads
        var session = RuntimeHelpers.GetUninitializedObject(typeof(MySession));
        AccessTools.Field(typeof(MySession), "m_static").SetValue(null, session);

        Limits();

        var saved = Toolbar(
            (0, Group(Marker)),
            (1, Group("ToolbarManager:tools")),
            (2, new MyObjectBuilder_ToolbarItemVoxelHand()),
            (3, Group("Lights", 42, "OnOff")),
            (4, Group("bad\u0001")),
            (80, new MyObjectBuilder_ToolbarItemWeapon())
        );

        // The way back: a server without the fix loads what one with the fix saved
        harmony.CreateClassProcessor(typeof(FakeItems)).Patch();
        var good = Toolbar(
            (0, Group(Marker)),
            (3, Group("Lights", 42, "OnOff")),
            (80, new MyObjectBuilder_ToolbarItemWeapon())
        );
        var without = Load(ThroughXml(good));
        Check(
            Slots(without) == "80:plain",
            $"without the fix the other slots stay ({Slots(without)})"
        );
        Check(Throws(() => Load(saved)), "without the fix an item that throws stops the loading");

        harmony.CreateClassProcessor(typeof(KeepToolbarItemsPatch)).Patch();
        var with = Load(saved);
        const string expected = $"0:{Marker} 1:ToolbarManager:tools 3:Lights 80:plain";
        Check(
            Slots(with) == expected,
            $"with the fix only the bad items are missing ({Slots(with)})"
        );

        var again = Load(ThroughXml(Load(good).GetObjectBuilder()));
        Check(
            Slots(again) == $"0:{Marker} 3:Lights 80:plain",
            $"the items survive a save and a load ({Slots(again)})"
        );
        var lights = (MyObjectBuilder_ToolbarItemTerminalGroup)Item(again, 3);
        Check(lights.BlockEntityId == 42 && lights._Action == "OnOff", "their data is unchanged");
        Check(
            !ReferenceEquals(Item(again, 3), Item(again, 3)),
            "each save gets its own copy of the data"
        );

        var full = new (int, MyObjectBuilder_ToolbarItem)[81];
        for (var i = 0; i < full.Length; i++)
        {
            var item = Group(new string('"', KeptToolbarItem.MaxTextLength - 8));
            for (var p = 0; p < KeptToolbarItem.MaxParameters; p++)
                item.Parameters.Add(Parameter("\""));
            full[i] = (i, item);
        }
        var bytes = Xml(Load(Toolbar(full)).GetObjectBuilder()).Length;
        Check(
            bytes is > 100_000 and < 256 * 1024,
            $"a full toolbar at the limits is {bytes} bytes"
        );

        var ship = new MyToolbar(MyToolbarType.Ship);
        ship.Init(Toolbar((0, Group(Marker))), null, true);
        Check(ship.GetItemAtIndex(0) == null, "the toolbars of blocks work as before");

        Console.WriteLine(failures == 0 ? "PASS" : $"FAIL ({failures})");
        return failures == 0 ? 0 : 1;
    }

    private static void Limits()
    {
        bool Kept(MyObjectBuilder_ToolbarItem item) => KeptToolbarItem.TryCreate(item) != null;
        var limit = KeptToolbarItem.MaxTextLength;

        Check(Kept(Group(Marker)), "a group is kept");
        Check(
            Kept(new MyObjectBuilder_ToolbarItemTerminalBlock { BlockEntityId = 1 }),
            "so is a block"
        );
        Check(
            !Kept(null) && !Kept(new MyObjectBuilder_ToolbarItemWeapon()),
            "other items are left to the game"
        );
        Check(Kept(Group(new string('x', limit))), "text at the limit is kept");
        Check(!Kept(Group(new string('x', limit + 1))), "text over the limit is refused");
        Check(!Kept(Group(new string('x', limit), 1, "a")), "the limit is for all texts together");
        Check(Kept(Group("Fény \U0001F600")), "accents and emoji are kept");
        Check(
            !Kept(Group("a\0b")) && !Kept(Group("a\uD83D")) && !Kept(Group("\uFFFF")),
            "text XML can't hold is refused"
        );

        var parameters = Group("p");
        for (var i = 0; i < KeptToolbarItem.MaxParameters; i++)
            parameters.Parameters.Add(Parameter("1"));
        Check(Kept(parameters), "parameters at the limit are kept");
        parameters.Parameters.Add(Parameter("1"));
        Check(!Kept(parameters), "more parameters are refused");
        var empty = Group("p");
        empty.Parameters.Add(null);
        Check(!Kept(empty), "a missing parameter is refused");
    }

    private static MyObjectBuilder_ToolbarItemTerminalGroup Group(
        string name,
        long block = 0,
        string action = null
    ) =>
        new()
        {
            GroupName = name,
            BlockEntityId = block,
            _Action = action,
        };

    private static MyObjectBuilder_ToolbarItemActionParameter Parameter(string value) =>
        new() { TypeCode = TypeCode.String, Value = value };

    private static MyObjectBuilder_Toolbar Toolbar(
        params (int Index, MyObjectBuilder_ToolbarItem Item)[] slots
    ) =>
        new()
        {
            ToolbarType = MyToolbarType.Character,
            Slots = slots
                .Select(slot => new MyObjectBuilder_Toolbar.Slot
                {
                    Index = slot.Index,
                    Item = "",
                    Data = slot.Item,
                })
                .ToList(),
        };

    private static MyToolbar Load(MyObjectBuilder_Toolbar builder)
    {
        var toolbar = new MyToolbar(MyToolbarType.Character);
        toolbar.Init(builder, null, true);
        return toolbar;
    }

    private static MyObjectBuilder_ToolbarItem Item(MyToolbar toolbar, int index) =>
        toolbar.GetItemAtIndex(index).GetObjectBuilder();

    private static string Slots(MyToolbar toolbar) =>
        string.Join(
            " ",
            toolbar
                .GetObjectBuilder()
                .Slots.Select(slot =>
                    $"{slot.Index}:{(slot.Data as MyObjectBuilder_ToolbarItemTerminalGroup)?.GroupName ?? "plain"}"
                )
        );

    private static byte[] Xml(MyObjectBuilder_Toolbar builder)
    {
        using var stream = new MemoryStream();
        MyXmlSerializerManager.GetSerializer(builder.GetType()).Serialize(stream, builder);
        return stream.ToArray();
    }

    private static MyObjectBuilder_Toolbar ThroughXml(MyObjectBuilder_Toolbar builder)
    {
        using var stream = new MemoryStream(Xml(builder));
        if (!MyObjectBuilderSerializerKeen.DeserializeXML(stream, out MyObjectBuilder_Toolbar read))
            throw new InvalidOperationException("Not deserialized");
        return read;
    }

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (Exception)
        {
            return true;
        }
    }

    private static void Check(bool condition, string what)
    {
        Console.WriteLine((condition ? "ok   " : "FAIL ") + what);
        if (!condition)
            failures++;
    }
}
