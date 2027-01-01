using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Planet;
using Sandbox.Game.World;
using Sandbox.Game.WorldEnvironment;
using Sandbox.Game.WorldEnvironment.Modules;
using VRage.FileSystem;
using VRage.Plugins;
using VRageMath;

namespace SectorProbe;

// Test only, for tests/environment-sector-physics/rig.py. Adds a planet and holds the world's one
// ship over its ground until a sector below has a boulder and nothing with a collision shape. Then
// the ship leaves, and the game takes the physics of the sector away at its next pass over the
// unused sectors. In the first case nobody touches the boulder, in the second one it is dug into a
// few frames before that pass. The probe only moves the ship and digs, the game does the rest.
// Writes to sector-probe.txt in the user data folder.
// ReSharper disable once UnusedType.Global
public class Plugin : IPlugin
{
    private const int Lazy = 10; // MyPlanetEnvironmentSessionComponent.UPDATES_TO_LAZY_UPDATE
    private IEnumerator<int> steps;
    private int wait;
    private Vector3D hold;
    private MyCubeGrid ship;

    private static string Output => Path.Combine(MyFileSystem.UserDataPath, "sector-probe.txt");

    public void Init(object gameInstance) { }

    public void Dispose() { }

    private static void Report(string line) => File.AppendAllText(Output, line + "\n");

    private static T Field<T>(object of, string name) =>
        (T)AccessTools.Field(of.GetType(), name).GetValue(of);

    private static int LazyCount =>
        Field<int>(
            MySession.Static.GetComponent<MyPlanetEnvironmentSessionComponent>(),
            "m_lazyUpdateInterval"
        );

    public void Update()
    {
        if (MySession.Static is not { Ready: true })
            return;
        steps ??= Steps();
        if (ship != null)
        {
            ship.Physics.LinearVelocity = Vector3.Zero;
            ship.Physics.AngularVelocity = Vector3.Zero;
            ship.PositionComp.SetPosition(hold);
        }
        if (wait-- > 0)
            return;
        wait = steps.MoveNext() ? steps.Current : int.MaxValue;
    }

    private static MyVoxelMap Boulder(MyEnvironmentSector sector)
    {
        var proxy = sector.GetModule<MyVoxelMapEnvironmentProxy>();
        return proxy == null
            ? null
            : Field<Dictionary<MyVoxelMap, int>>(proxy, "m_voxelMaps").Keys.FirstOrDefault();
    }

    private IEnumerator<int> Steps()
    {
        var planet = MyWorldGenerator.AddPlanet(
            "Pertam-3442d19000",
            "Pertam",
            "Pertam",
            new Vector3D(50000),
            3442,
            19000,
            false,
            3442
        );
        var environment = planet.Components.Get<MyPlanetEnvironmentComponent>();
        var away = planet.PositionComp.GetPosition() + Vector3D.Up * 60000;
        hold = away;
        ship = MyEntities.GetEntities().OfType<MyCubeGrid>().Single();
        yield return 300;

        var place = 0;
        foreach (var dig in new[] { false, true })
        {
            var name = dig ? "dug" : "untouched";
            MyEnvironmentSector sector = null;
            MyVoxelMap boulder = null;
            while (boulder == null)
            {
                if (++place > 100)
                {
                    Report($"{name}|no boulder found");
                    yield break;
                }
                // Spots spread evenly over the planet
                var height = 1 - 2 * (place * 0.618034 % 1);
                var angle = place * 2.399963;
                var direction = new Vector3D(
                    Math.Cos(angle) * Math.Sqrt(1 - height * height),
                    height,
                    Math.Sin(angle) * Math.Sqrt(1 - height * height)
                );
                var point = planet.PositionComp.GetPosition() + direction * planet.AverageRadius;
                hold = planet.GetClosestSurfacePointGlobal(ref point) + direction * 30;
                yield return 60;
                foreach (var s in environment.PhysicsSectors.Values.Where(s => s.HasPhysics))
                    if (!s.HasWorkPending() && s.Physics == null && (boulder = Boulder(s)) != null)
                    {
                        sector = s;
                        break;
                    }
            }

            Report($"# {name}: boulder at spot {place}");
            Report($"{name}|before|physics={sector.HasPhysics}|body={sector.Physics != null}");
            while (LazyCount != 0)
                yield return 0;
            hold = away;
            while (LazyCount != Lazy)
                yield return 0;
            if (dig)
            {
                // Gives the boulder its own copy of the voxels first, as a drill does
                boulder.BeforeContentChanged = true;
                boulder.PerformCutOutSphereFast(boulder.PositionComp.WorldAABB.Center, 2, true);
            }
            Report(
                $"{name}|at the pass|physics={sector.HasPhysics}"
                    + $"|rebuild={Field<bool>(sector, "m_recalculateShape")}"
            );
            yield return 400;
            Report($"{name}|after|physics={sector.HasPhysics}|closed={sector.IsClosed}");
            Report($"{name}|boulder kept={!boulder.Closed}");
        }
        Report("DONE");
    }
}
