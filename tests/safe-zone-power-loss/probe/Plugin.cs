using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using Sandbox;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Definitions;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using SpaceEngineers.Game.Definitions.SafeZone;
using SpaceEngineers.Game.Entities.Blocks.SafeZone;
using SpaceEngineers.Game.EntityComponents.Blocks;
using VRage.FileSystem;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Game.ObjectBuilders.ComponentSystem;
using VRage.Network;
using VRage.ObjectBuilders.Private;
using VRage.Plugins;
using VRage.Utils;
using VRageMath;

namespace SafeZoneProbe;

// Test only, for tests/safe-zone-power-loss/rig.py. Each station of the world is one case: a safe
// zone block with chips and a battery. The cases run at the same time. The start countdown is set
// to 8 s in the block's definition and the end of the paid hour is moved close. Every case writes
// its states to safe-zone-probe.txt in the user data folder. The stations whose name starts with
// "saved" are left without power in the first run, which saves the world. The second run gives
// them power.
// ReSharper disable once UnusedType.Global
public class Plugin : IPlugin
{
    private const int Countdown = 8;
    private static readonly MyDefinitionId Chip = MyDefinitionId.Parse(
        "MyObjectBuilder_Component/ZoneChip"
    );

    private readonly List<(IEnumerator<double> Steps, double[] Until)> running = new();
    private bool started;
    private bool finished;

    private static double Now => MySandboxGame.TotalGamePlayTimeInMilliseconds / 1000.0;
    private static string Output => Path.Combine(MyFileSystem.UserDataPath, "safe-zone-probe.txt");

    public void Init(object gameInstance)
    {
        // There is no player on this server to use the terminal switch
        new Harmony("safe-zone-probe").Patch(
            AccessTools.Method(typeof(MySessionComponentSafeZones), "IsPlayerValid"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(AnyPlayerIsValid))
        );
    }

    public void Dispose() { }

    private static bool AnyPlayerIsValid(
        long safeZoneBlockId,
        out MyIdentity playerIdentity,
        out MyCubeBlock beaconBlock,
        out bool __result
    )
    {
        MyEntities.TryGetEntityById(safeZoneBlockId, out beaconBlock);
        playerIdentity = MySession.Static.Players.GetAllIdentities().First();
        return !(__result = beaconBlock != null);
    }

    public void Update()
    {
        if (finished || MySession.Static is not { Ready: true })
            return;
        if (!started)
        {
            started = true;
            var second = File.Exists(Output);
            foreach (var grid in MyEntities.GetEntities().OfType<MyCubeGrid>().ToList())
            {
                var station = new Station(grid);
                station.Definition.SafeZoneActivationTimeS = Countdown;
                running.Add((Steps(station, second), new double[1]));
            }
        }

        foreach (var (steps, until) in running.ToList())
        {
            if (Now < until[0])
                continue;
            if (steps.MoveNext())
                until[0] = Now + steps.Current;
            else
                running.RemoveAll(one => one.Steps == steps);
        }
        if (running.Count != 0)
            return;

        finished = true;
        MyLog.Default.Flush();
        if (!File.ReadAllText(Output).Contains("SAVED"))
        {
            MySession.Static.Save();
            File.AppendAllText(Output, "SAVED\n");
        }
        else
            File.AppendAllText(Output, "DONE\n");
    }

    private static IEnumerator<double> Steps(Station s, bool second)
    {
        if (second)
        {
            if (!s.Name.StartsWith("saved"))
                yield break;
            yield return 5;
            s.Report("loaded");
            s.Power(true);
            yield return 3;
            s.Report("powered");
            yield return Countdown + 2;
            s.Report("later");
            yield break;
        }

        yield return 5;
        s.Switch(true);
        yield return Countdown + 3;
        s.Report("running");

        switch (s.Name)
        {
            // The paid hour ends in the countdown after the first power loss
            case "two losses":
            case "switched off between":
            case "switched off during loss":
            case "block switched off":
            case "block switched off during loss":
            case "no chips":
            case "saved":
            case "saved switched off":
                s.PaidFor(4);
                s.Power(false);
                yield return 1;
                s.Report("first loss");
                s.Power(true);
                yield return 4.5;
                s.Report("first return");
                if (s.Name is "switched off between" or "saved switched off")
                    s.Switch(false);
                if (s.Name == "no chips")
                    s.Chips(0);
                if (s.Name == "block switched off")
                    s.Block.Enabled = false;
                else
                    s.Power(false);
                yield return 1;
                s.Report("second loss");
                if (s.Name.StartsWith("saved"))
                    yield break;
                if (s.Name == "switched off during loss")
                    s.Switch(false);
                if (s.Name == "block switched off during loss")
                {
                    s.Block.Enabled = false;
                    yield return 0.5;
                }
                s.Block.Enabled = true;
                s.Power(true);
                yield return 3;
                s.Report("second return");
                yield return Countdown + 2;
                s.Report("later");
                if (s.Name == "no chips")
                {
                    s.Chips(5);
                    yield return 3;
                    s.Report("chips added");
                }
                break;

            // The paid hour is over, the block has just not used the next chip yet
            case "at the end":
                s.PaidFor(-0.1);
                s.Power(false);
                yield return 2;
                s.Report("second loss");
                s.Power(true);
                yield return 3;
                s.Report("second return");
                yield return Countdown + 2;
                s.Report("later");
                break;

            // Another zone is in the way when the power is back, and gone at the next power loss
            case "overlap":
                s.PaidFor(-0.1);
                s.Power(false);
                yield return 2;
                s.Report("second loss");
                var other = s.OtherZone();
                s.Power(true);
                yield return 3;
                s.Report("in the way");
                other.Close();
                yield return 1;
                s.Power(false);
                yield return 1;
                s.Power(true);
                yield return 3;
                s.Report("second return");
                yield return Countdown + 2;
                s.Report("later");
                break;

            // Paid time is left: no second chip
            case "time left":
                s.Power(false);
                yield return 2;
                s.Report("second loss");
                s.Power(true);
                yield return 3;
                s.Report("second return");
                yield return Countdown + 2;
                s.Report("later");
                break;

            // The zone goes because the chips are used up, and then the power blinks with new chips there
            case "chips used up":
                s.Chips(0);
                s.PaidFor(0);
                yield return 4;
                s.Report("second loss");
                s.Chips(5);
                s.Power(false);
                yield return 1;
                s.Power(true);
                yield return 3;
                s.Report("second return");
                break;

            case "switched on without power":
                s.Power(false);
                yield return 1;
                s.Report("second loss");
                s.Switch(true);
                yield return 1;
                s.Power(true);
                yield return 3;
                s.Report("second return");
                yield return Countdown + 2;
                s.Report("later");
                break;

            // Of the game: on again by itself while paid time is left
            case "switched off, time left":
                s.Switch(false);
                yield return 1;
                s.Power(false);
                yield return 1;
                s.Report("second loss");
                s.Power(true);
                yield return 3;
                s.Report("second return");
                break;

            default:
                throw new InvalidOperationException(s.Name);
        }
    }

    private sealed class Station
    {
        public readonly string Name;
        public readonly MySafeZoneBlock Block;
        private readonly MyCubeGrid grid;
        private readonly MySafeZoneComponent component;

        public Station(MyCubeGrid grid)
        {
            this.grid = grid;
            Name = grid.DisplayName;
            Block = grid.GetFatBlocks<MySafeZoneBlock>().Single();
            component = Block.Components.Get<MySafeZoneComponent>();
        }

        public MySafeZoneBlockDefinition Definition =>
            (MySafeZoneBlockDefinition)Block.BlockDefinition;

        public void Power(bool on)
        {
            foreach (var battery in grid.GetFatBlocks<MyBatteryBlock>())
                battery.Enabled = on;
        }

        public void Switch(bool on)
        {
            using (MyEventContext.Set(new EndpointId(1UL), null, false))
                AccessTools
                    .Method(typeof(MySafeZoneComponent), "OnSafezoneCreateRemove")
                    .Invoke(component, new object[] { on });
        }

        public MyEntity OtherZone() =>
            (MyEntity)
                MySessionComponentSafeZones.CrateSafeZone(
                    MatrixD.CreateWorld(Block.WorldMatrix.Translation + new Vector3D(0, 15, 0)),
                    MySafeZoneShape.Sphere,
                    MySafeZoneAccess.Blacklist,
                    null,
                    null,
                    10f,
                    enable: true,
                    isVisible: true
                );

        public void PaidFor(double seconds) =>
            AccessTools
                .Field(typeof(MySafeZoneComponent), "m_upkeepTime")
                .SetValue(component, TimeSpan.FromSeconds(Now + seconds));

        public void Chips(int count)
        {
            var inventory = Block.GetInventory();
            inventory.RemoveItemsOfType(inventory.GetItemAmount(Chip), Chip);
            if (count > 0)
                inventory.AddItems(count, MyObjectBuilderSerializerKeen.CreateNewObject(Chip));
        }

        private T Private<T>(string field) =>
            (T)AccessTools.Field(typeof(MySafeZoneComponent), field).GetValue(component);

        public void Report(string when)
        {
            var state =
                component.SafeZoneEntityId == 0 ? "off"
                : component.IsSafeZoneEnabled() ? "on"
                : Private<bool>("m_activating") ? "starting"
                : "inactive";
            File.AppendAllText(
                Output,
                $"{Name}|{when}|{state}|chips={Block.GetInventory().GetItemAmount(Chip)}"
                    + $"|working={Block.IsWorking}"
                    + $"|paid={Private<TimeSpan>("m_upkeepTime").TotalSeconds - Now:F0}"
                    + $"|left={Private<TimeSpan>("m_timeLeft").TotalSeconds:F0}\n"
            );
        }
    }
}
