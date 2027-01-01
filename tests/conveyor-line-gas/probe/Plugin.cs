using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Blocks;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GameSystems.Conveyors;
using Sandbox.Game.World;
using VRage;
using VRage.FileSystem;
using VRage.Game;
using VRage.Library.Utils;
using VRage.ObjectBuilders;
using VRage.Plugins;
using VRageMath;

namespace GasProbe;

// Builds a battery, an O2/H2 generator with ice, conveyors, a hydrogen tank and a hydrogen thruster
// in different orders and checks whether the tank fills. Every case runs once with two junctions
// side by side ("direct", no tube) and once with three straight tubes between them ("tube"). The
// cases run at the same time, each on its own grid. Writes gas.txt into the server's data folder.
public class Plugin : IPlugin
{
    private const int Step = 30;
    private const int Settle = 600;

    private sealed class Run
    {
        public IEnumerator<int> Script;
        public int Wait;
    }

    private static readonly List<string> Results = new List<string>();
    private List<Run> runs;
    private int tick;

    public void Init(object gameInstance) { }

    public void Dispose() { }

    public void Update()
    {
        if (MySession.Static?.Ready != true || ++tick < 120)
            return;
        runs ??= new[] { false, true }
            .SelectMany(Cases)
            .Select(c => new Run { Script = c.GetEnumerator() })
            .ToList();
        if (runs.Count == 0)
            return;
        foreach (var run in runs.ToArray())
        {
            if (run.Wait-- > 0)
                continue;
            var more = false;
            try
            {
                more = run.Script.MoveNext();
            }
            catch (Exception e)
            {
                Results.Add("FAIL error " + e);
            }
            if (more)
                run.Wait = run.Script.Current;
            else
                runs.Remove(run);
        }
        if (runs.Count == 0)
            File.WriteAllText(
                Path.Combine(MyFileSystem.UserDataPath, "gas.txt"),
                string.Join("\n", Results.OrderBy(r => r.Substring(5))) + "\nend\n"
            );
    }

    // name -> object builder at full integrity
    private sealed class Plan : Dictionary<string, MyObjectBuilder_CubeBlock>
    {
        public string[] Conveyors;
    }

    private static MyObjectBuilder_CubeBlock Ob(string type, string subtype) =>
        (MyObjectBuilder_CubeBlock)
            MyObjectBuilderSerializer.CreateNewObject(
                MyObjectBuilderType.Parse("MyObjectBuilder_" + type),
                subtype
            );

    private static int gridCount;

    private static MyCubeGrid NewGrid(params MyObjectBuilder_CubeBlock[] blocks)
    {
        var ob = new MyObjectBuilder_CubeGrid
        {
            GridSizeEnum = MyCubeSize.Large,
            PersistentFlags = MyPersistentEntityFlags2.Enabled | MyPersistentEntityFlags2.InScene,
            PositionAndOrientation = new MyPositionAndOrientation(
                new Vector3D(200.0 * gridCount++, 5000, 0),
                Vector3.Forward,
                Vector3.Up
            ),
            IsStatic = false,
            DampenersEnabled = false,
        };
        ob.CubeBlocks.AddRange(blocks.Select(b => (MyObjectBuilder_CubeBlock)b.Clone()));
        return (MyCubeGrid)MyEntities.CreateFromObjectBuilderAndAdd(ob, false);
    }

    private static MySlimBlock Add(
        MyCubeGrid grid,
        MyObjectBuilder_CubeBlock block,
        float integrity
    )
    {
        var ob = (MyObjectBuilder_CubeBlock)block.Clone();
        ob.EntityId = 0;
        ob.IntegrityPercent = ob.BuildPercent = integrity;
        return (MySlimBlock)((VRage.Game.ModAPI.IMyCubeGrid)grid).AddBlock(ob, false);
    }

    private static IEnumerable<ConveyorLinePosition> Ports(MySlimBlock b)
    {
        var e = ((IMyConveyorEndpointBlock)b.FatBlock).ConveyorEndpoint;
        for (var i = 0; i < e.GetLineCount(); i++)
            yield return e.GetPosition(i);
    }

    // Finds a place for a block so that one of its ports faces the junction
    private static MyObjectBuilder_CubeBlock Attach(
        MyCubeGrid grid,
        MyObjectBuilder_CubeBlock template,
        Vector3I junction,
        HashSet<Vector3I> reserved
    )
    {
        foreach (var forward in Base6Directions.EnumDirections)
        foreach (var up in Base6Directions.EnumDirections)
        {
            if (Base6Directions.GetAxis(forward) == Base6Directions.GetAxis(up))
                continue;
            var ob = (MyObjectBuilder_CubeBlock)template.Clone();
            ob.BlockOrientation = new MyBlockOrientation(forward, up);
            ob.Min = Vector3I.Zero;
            var probe = NewGrid(ob);
            var slim = probe.GetBlocks().First();
            var size = slim.Max - slim.Min;
            var ports = Ports(slim).ToList();
            var min = slim.Min;
            probe.Close();
            foreach (var port in ports)
            {
                var offset = junction - port.NeighbourGridPosition;
                var free = true;
                for (var x = 0; x <= size.X; x++)
                for (var y = 0; y <= size.Y; y++)
                for (var z = 0; z <= size.Z; z++)
                {
                    var cell = min + offset + new Vector3I(x, y, z);
                    free &= !grid.CubeExists(cell) && !reserved.Contains(cell);
                }
                if (!free)
                    continue;
                ob.Min = min + offset;
                return ob;
            }
        }
        throw new Exception("no place for " + template.SubtypeName + template.TypeId);
    }

    private static Plan MakePlan(bool tubes)
    {
        var plan = new Plan();
        var junction = Ob("Conveyor", "LargeBlockConveyor");
        var length = tubes ? 4 : 1;
        var reserved = new HashSet<Vector3I> { new(0, 1, 0) };
        for (var x = 0; x <= length; x++)
            reserved.Add(new Vector3I(x, 0, 0));
        var j1 = (MyObjectBuilder_CubeBlock)junction.Clone();
        j1.Min = Vector3I.Zero;
        plan["J1"] = j1;
        var grid = NewGrid(j1);
        var names = new List<string> { "J1" };
        if (tubes)
            for (var x = 1; x < length; x++)
            {
                plan["T" + x] = Tube(new Vector3I(x, 0, 0));
                names.Add("T" + x);
                Add(grid, plan["T" + x], 1);
            }
        var j2 = (MyObjectBuilder_CubeBlock)junction.Clone();
        j2.Min = new Vector3I(length, 0, 0);
        plan["J2"] = j2;
        names.Add("J2");
        Add(grid, j2, 1);
        var battery = (MyObjectBuilder_BatteryBlock)Ob("BatteryBlock", "LargeBlockBatteryBlock");
        battery.CurrentStoredPower = 3;
        battery.Enabled = true;
        battery.ProducerEnabled = true;
        battery.Min = new Vector3I(0, 1, 0);
        plan["battery"] = battery;
        Add(grid, battery, 1);
        plan["gen"] = Attach(grid, Ob("OxygenGenerator", ""), j1.Min, reserved);
        Add(grid, plan["gen"], 1);
        plan["tank"] = Attach(grid, Ob("OxygenTank", "LargeHydrogenTankSmall"), j2.Min, reserved);
        Add(grid, plan["tank"], 1);
        plan["thruster"] = Attach(
            grid,
            Ob("Thrust", "LargeBlockSmallHydrogenThrust"),
            j2.Min,
            reserved
        );
        plan.Conveyors = names.ToArray();
        grid.Close();
        return plan;
    }

    private static MyObjectBuilder_CubeBlock Tube(Vector3I at)
    {
        foreach (var forward in Base6Directions.EnumDirections)
        foreach (var up in Base6Directions.EnumDirections)
        {
            if (Base6Directions.GetAxis(forward) == Base6Directions.GetAxis(up))
                continue;
            var ob = Ob("ConveyorConnector", "ConveyorTube");
            ob.BlockOrientation = new MyBlockOrientation(forward, up);
            ob.Min = Vector3I.Zero;
            var probe = NewGrid(ob);
            var segment = (
                (IMyConveyorSegmentBlock)probe.GetBlocks().First().FatBlock
            ).ConveyorSegment;
            // ConnectingPosition is the neighbor's port position: the neighbor cell itself
            var ok = Math.Abs(segment.ConnectingPosition1.LocalGridPosition.X) == 1;
            probe.Close();
            if (!ok)
                continue;
            ob.Min = at;
            return ob;
        }
        throw new Exception("no tube orientation");
    }

    private static MySlimBlock At(MyCubeGrid grid, MyObjectBuilder_CubeBlock ob) =>
        grid.GetCubeBlock(ob.Min);

    private static void Weld(MyCubeGrid grid, MyObjectBuilder_CubeBlock ob, float ratio = 1)
    {
        var slim = At(grid, ob);
        var settings = MySession.Static.Settings;
        var mode = settings.GameMode;
        settings.GameMode = MyGameModeEnum.Creative;
        try
        {
            slim.IncreaseMountLevelToDesiredRatio(ratio, 0);
        }
        finally
        {
            settings.GameMode = mode;
        }
    }

    private static void Damage(MyCubeGrid grid, MyObjectBuilder_CubeBlock ob)
    {
        var slim = At(grid, ob);
        slim.DecreaseMountLevelToDesiredRatio(0.1f, null);
    }

    private static void Ice(MyCubeGrid grid, Plan plan)
    {
        if (At(grid, plan["gen"])?.FatBlock is MyGasGenerator gen)
        {
            var inventory = gen.GetInventory();
            if (inventory.CurrentVolume == 0)
                inventory.AddItems(
                    500,
                    (MyObjectBuilder_PhysicalObject)
                        MyObjectBuilderSerializer.CreateNewObject(
                            typeof(MyObjectBuilder_Ore),
                            "Ice"
                        )
                );
        }
    }

    private static double Fill(MyCubeGrid grid, Plan plan) =>
        At(grid, plan["tank"])?.FatBlock is MyGasTank t ? t.FilledRatio : -1;

    private static IEnumerable<int> Orders(
        MyCubeGrid[] g,
        Plan plan,
        string[] place,
        string[] weld,
        bool batteryFirst
    )
    {
        // The battery is there from the start (batteryFirst) or welded last
        var battery = (MyObjectBuilder_CubeBlock)plan["battery"].Clone();
        if (!batteryFirst)
            battery.IntegrityPercent = battery.BuildPercent = 0.05f;
        g[0] = NewGrid(battery);
        yield return Step;
        foreach (var n in place)
        {
            Add(g[0], plan[n], 0.05f);
            yield return Step;
        }
        foreach (var n in weld)
        {
            Weld(g[0], plan[n]);
            Ice(g[0], plan);
            yield return Step;
        }
        if (!batteryFirst)
            Weld(g[0], plan["battery"]);
    }

    private static IEnumerable<IEnumerable<int>> Cases(bool tubes)
    {
        var plan = MakePlan(tubes);
        var c = plan.Conveyors;
        var forward = new[] { "gen" }.Concat(c).Concat(new[] { "tank", "thruster" }).ToArray();
        var backward = forward.Reverse().ToArray();
        var conveyorsLast = new[] { "gen", "tank", "thruster" }.Concat(c).ToArray();
        var conveyorsFirst = c.Concat(new[] { "gen", "tank", "thruster" }).ToArray();
        var all = plan.Values.ToArray();

        IEnumerable<int> Whole(MyCubeGrid[] g)
        {
            g[0] = NewGrid(all);
            Ice(g[0], plan);
            yield return Step;
        }
        IEnumerable<int> Complete(MyCubeGrid[] g, string[] order)
        {
            g[0] = NewGrid(plan["battery"]);
            foreach (var n in order)
            {
                Add(g[0], plan[n], 1);
                Ice(g[0], plan);
                yield return Step;
            }
        }
        IEnumerable<int> PowerLater(MyCubeGrid[] g)
        {
            var battery = (MyObjectBuilder_BatteryBlock)plan["battery"].Clone();
            battery.Enabled = false;
            g[0] = NewGrid(
                all.Select(b => b is MyObjectBuilder_BatteryBlock ? battery : b).ToArray()
            );
            Ice(g[0], plan);
            yield return 600;
            ((MyFunctionalBlock)At(g[0], battery).FatBlock).Enabled = true;
        }
        IEnumerable<int> Repaired(MyCubeGrid[] g, string name)
        {
            g[0] = NewGrid(all);
            yield return 300;
            Damage(g[0], plan[name]);
            yield return 300;
            Ice(g[0], plan);
            Weld(g[0], plan[name]);
        }
        IEnumerable<int> Reloaded(MyCubeGrid[] g, string unfinished)
        {
            g[0] = NewGrid(
                all.Select(b =>
                    {
                        var o = (MyObjectBuilder_CubeBlock)b.Clone();
                        if (unfinished != null && ReferenceEquals(b, plan[unfinished]))
                            o.IntegrityPercent = o.BuildPercent = 0.05f;
                        return o;
                    })
                    .ToArray()
            );
            yield return 300;
            var ob = (MyObjectBuilder_CubeGrid)g[0].GetObjectBuilder();
            g[0].Close();
            yield return 60;
            g[0] = (MyCubeGrid)MyEntities.CreateFromObjectBuilderAndAdd(ob, false);
            yield return 300;
            Ice(g[0], plan);
            if (unfinished != null)
                Weld(g[0], plan[unfinished]);
        }
        var cases = new List<(string, Func<MyCubeGrid[], IEnumerable<int>>)>
        {
            ("spawned whole", Whole),
            ("complete blocks one by one", g => Complete(g, forward)),
            ("complete blocks, conveyors last", g => Complete(g, conveyorsLast)),
            ("welded generator to tank", g => Orders(g, plan, forward, forward, true)),
            ("welded tank to generator", g => Orders(g, plan, forward, backward, true)),
            ("welded, conveyors last", g => Orders(g, plan, forward, conveyorsLast, true)),
            ("welded, conveyors first", g => Orders(g, plan, forward, conveyorsFirst, true)),
            (
                "welded generator to tank, battery last",
                g => Orders(g, plan, forward, forward, false)
            ),
            (
                "welded tank to generator, battery last",
                g => Orders(g, plan, forward, backward, false)
            ),
            ("battery switched on later", PowerLater),
            ("generator repaired", g => Repaired(g, "gen")),
            ("tank repaired", g => Repaired(g, "tank")),
            ("conveyor J1 repaired", g => Repaired(g, "J1")),
            ("reloaded", g => Reloaded(g, null)),
            ("reloaded, then tank welded", g => Reloaded(g, "tank")),
            ("reloaded, then J2 welded", g => Reloaded(g, "J2")),
        };
        if (tubes)
        {
            cases.Add(("tube T2 repaired", g => Repaired(g, "T2")));
            cases.Add(("reloaded, then tube T2 welded", g => Reloaded(g, "T2")));
        }

        return cases
            .Select(x => Check(tubes, plan, x.Item1, x.Item2))
            .Append(Broken(tubes, plan, all));
    }

    private static IEnumerable<int> Check(
        bool tubes,
        Plan plan,
        string name,
        Func<MyCubeGrid[], IEnumerable<int>> build
    )
    {
        var g = new MyCubeGrid[1];
        foreach (var wait in build(g))
            yield return wait;
        yield return Settle;
        var fill = Fill(g[0], plan);
        var fueled = ((MyThrust)At(g[0], plan["thruster"]).FatBlock).IsPowered;
        var line =
            $"{(fill > 0 && fueled ? "PASS" : "FAIL")} {(tubes ? "tube" : "direct")}, {name}: tank {fill:P2}, thruster fueled {fueled}";
        if (fill <= 0)
        {
            // What players do about it: add one more conveyor block
            var extra = (MyObjectBuilder_CubeBlock)plan["J1"].Clone();
            extra.Min = new[]
            {
                Vector3I.Up,
                Vector3I.Down,
                Vector3I.Forward,
                Vector3I.Backward,
                Vector3I.Left,
            }
                .Select(d => (Vector3I)plan["J1"].Min + d)
                .First(p => !g[0].CubeExists(p));
            Add(g[0], extra, 1);
            yield return Settle;
            line += $"; {Fill(g[0], plan):P2} after adding a conveyor";
        }
        Results.Add(line);
        g[0].Close();
    }

    // Gas must not pass a conveyor that is no longer functional
    private static IEnumerable<int> Broken(bool tubes, Plan plan, MyObjectBuilder_CubeBlock[] all)
    {
        var grid = NewGrid(all);
        Ice(grid, plan);
        yield return Settle;
        Damage(grid, plan["J1"]);
        yield return 60;
        var before = Fill(grid, plan);
        yield return Settle;
        var after = Fill(grid, plan);
        var ok = before > 0 && after <= before && !At(grid, plan["J1"]).FatBlock.IsFunctional;
        Results.Add(
            $"{(ok ? "PASS" : "FAIL")} {(tubes ? "tube" : "direct")}, conveyor J1 ground down: tank {before:P2}, later {after:P2}"
        );
        grid.Close();
    }
}
