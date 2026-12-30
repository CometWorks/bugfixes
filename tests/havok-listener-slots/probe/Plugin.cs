using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using HarmonyLib;
using Havok;
using Sandbox.Engine.Physics;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using VRage;
using VRage.FileSystem;
using VRage.Game;
using VRage.Game.Entity;
using VRage.ObjectBuilders;
using VRage.ObjectBuilders.Private;
using VRage.Plugins;
using VRageMath;

namespace ListenerSlotProbe;

// Test only, for tests/havok-listener-slots/rig.py. Opens and closes the doors of the world while
// ore keeps flying into them, and counts the empty listener slots on all rigid bodies at the start
// of every physics step. Each phase writes a line to listener-slots.txt in the user data folder.
//   doors     only game code detaches listeners
//   callback  a contact handler of the door panels detaches the listener inside the step
//   thread    a worker thread detaches the listeners of the door panels
//   dispose   a body is disposed while it is still in the physics world
//   cost      time of a detach and attach pair, and of the patch's own work around a step
public class Plugin : IPlugin
{
    private const int WarmupFrames = 600;
    private const int DoorFrames = 12000;
    private const int PhaseFrames = 1200;

    private static readonly double NsPerTick = 1e9 / Stopwatch.Frequency;
    private static long steps,
        stepStart,
        stepTicks,
        nullSlots,
        badSteps,
        contacts,
        detaches;

    private readonly List<MyDoor> doors = new();
    private readonly List<MyFloatingObject> ore = new();
    private readonly HashSet<HkEntity> hooked = new();
    private readonly Random random = new(1);
    private int frame;
    private string phase;

    public void Init(object gameInstance)
    {
        var harmony = new Harmony("listener-slot-probe");
        harmony.Patch(
            AccessTools.Method(typeof(MyPhysics), "StepWorldsInternal"),
            new HarmonyMethod(typeof(Plugin), nameof(BeforeStep)) { priority = Priority.Last },
            finalizer: new HarmonyMethod(typeof(Plugin), nameof(AfterStep))
            {
                priority = Priority.First,
            }
        );
        harmony.Patch(
            AccessTools.PropertySetter(
                typeof(HkEntity),
                nameof(HkEntity.ContactPointCallbackEnabled)
            ),
            new HarmonyMethod(typeof(Plugin), nameof(CountDetach)) { priority = Priority.First }
        );
    }

    public void Dispose() { }

    private static void CountDetach(HkEntity __instance, bool value)
    {
        if (!value && __instance.ContactPointCallbackEnabled)
            Interlocked.Increment(ref detaches);
    }

    private static void BeforeStep()
    {
        var found = 0;
        foreach (HkWorld world in MyPhysics.Clusters.GetList())
        foreach (var body in world.RigidBodies)
            if (!body.IsDisposed)
                found += NullSlots(body.NativeObject);
        nullSlots += found;
        if (found > 0)
            badSteps++;
        steps++;
        stepStart = Stopwatch.GetTimestamp();
    }

    private static void AfterStep() => stepTicks += Stopwatch.GetTimestamp() - stepStart;

    private static unsafe int NullSlots(IntPtr body)
    {
        var slots = *(IntPtr**)(body + 0x290);
        int size = *(ushort*)(body + 0x298);
        var empty = 0;
        for (var i = 0; i < size; i++)
            if (slots[i] == IntPtr.Zero)
                empty++;
        return empty;
    }

    public void Update()
    {
        if (MySession.Static?.Ready != true)
            return;

        frame++;
        if (frame == 1)
        {
            foreach (var grid in MyEntities.GetEntities().OfType<MyCubeGrid>())
                doors.AddRange(grid.GetFatBlocks().OfType<MyDoor>());
            for (var i = 0; i < doors.Count * 4; i++)
                SpawnOre(doors[i % doors.Count]);
        }

        for (var i = 0; i < doors.Count; i++)
            if ((frame + i * 7) % 45 == 0)
                doors[i].Open = !doors[i].Open;

        // Keep the ore in the doorways
        for (var i = 0; i < ore.Count; i++)
        {
            var to =
                doors[i % doors.Count].PositionComp.GetPosition()
                - ore[i].PositionComp.GetPosition();
            if (ore[i].Physics != null && (frame + i) % 10 == 0)
                ore[i].Physics.LinearVelocity =
                    (Vector3)to * 2 + new Vector3(Next(), Next(), Next());
        }

        switch (frame)
        {
            case WarmupFrames:
                Start("doors");
                return;
            case WarmupFrames + DoorFrames:
                Report();
                foreach (var body in Panels())
                    if (hooked.Add(body))
                        body.ContactPointCallback += DetachInCallback;
                Start("callback");
                return;
            case WarmupFrames + DoorFrames + PhaseFrames:
                Report();
                foreach (var body in hooked)
                    body.ContactPointCallback -= DetachInCallback;
                Start("thread");
                return;
            case WarmupFrames + DoorFrames + 2 * PhaseFrames:
                Report();
                phase = null;
                MeasureCost();
                CheckDispose();
                File.AppendAllText(Output, "end\n");
                return;
        }

        if (phase == "thread")
        {
            var panels = Panels().ToList();
            var worker = new Thread(() =>
            {
                foreach (var body in panels)
                {
                    body.ContactPointCallbackEnabled = true;
                    body.ContactPointCallbackEnabled = false;
                }
            });
            worker.Start();
            worker.Join();
        }
    }

    private static string Output => Path.Combine(MyFileSystem.UserDataPath, "listener-slots.txt");

    private float Next() => (float)random.NextDouble() * 2 - 1;

    private IEnumerable<HkRigidBody> Panels() =>
        doors
            .SelectMany(door => door.Subparts.Values)
            .Select(subpart => subpart.Physics?.RigidBody)
            .Where(body => body != null);

    private static void DetachInCallback(ref HkContactPointEvent e)
    {
        Interlocked.Increment(ref contacts);
        foreach (var entity in new HkEntity[] { e.Base.BodyA, e.Base.BodyB })
            if (
                entity.ContactPointCallbackEnabled
                && entity.UserObject is MyPhysicsBody { Entity: MyEntitySubpart }
            )
                entity.ContactPointCallbackEnabled = false;
    }

    private void SpawnOre(MyDoor door) =>
        MyFloatingObjects.Spawn(
            new MyPhysicalInventoryItem(
                (MyFixedPoint)20,
                MyObjectBuilderSerializerKeen.CreateNewObject<MyObjectBuilder_Ore>("Iron")
            ),
            door.PositionComp.GetPosition() + new Vector3D(Next(), Next(), Next()) * 0.6,
            Vector3D.Forward,
            Vector3D.Up,
            null,
            entity =>
            {
                if (entity is MyFloatingObject item)
                    ore.Add(item);
            }
        );

    private void Start(string name)
    {
        phase = name;
        steps = stepTicks = nullSlots = badSteps = contacts = detaches = 0;
    }

    private void Report() =>
        File.AppendAllText(
            Output,
            $"{phase} steps={steps} detaches={detaches} null_slots={nullSlots} steps_with_null={badSteps} "
                + $"callbacks={contacts} doors={doors.Count} ore={ore.Count(o => !o.Closed)} "
                + $"step_us={stepTicks * NsPerTick / 1000 / steps:F1}\n"
        );

    private void MeasureCost()
    {
        const int count = 200_000;
        var body = Panels().First();
        for (var round = 0; round < 3; round++)
        {
            var start = Stopwatch.GetTimestamp();
            for (var i = 0; i < count; i++)
            {
                body.ContactPointCallbackEnabled = true;
                body.ContactPointCallbackEnabled = false;
            }
            var pair = (Stopwatch.GetTimestamp() - start) * NsPerTick / count;

            var around = 0.0;
            var patch = AccessTools.TypeByName("Shared.Patches.HavokListenerSlotPatch");
            if (patch != null)
            {
                var before = AccessTools.Method(patch, "BeforeStep").CreateDelegate<Action>();
                var after = AccessTools.Method(patch, "AfterStep").CreateDelegate<Action>();
                start = Stopwatch.GetTimestamp();
                for (var i = 0; i < count; i++)
                {
                    before();
                    after();
                }
                around = (Stopwatch.GetTimestamp() - start) * NsPerTick / count;
            }
            File.AppendAllText(Output, $"cost pair_ns={pair:F0} around_step_ns={around:F0}\n");
        }
    }

    // The native body stays alive through the reference taken here and the one of the world
    private void CheckDispose()
    {
        var body = Panels().First();
        body.ContactPointCallbackEnabled = true;
        var native = body.NativeObject;
        HkReferenceObject.HkReferenceObject_AddReference(native);
        body.Dispose();
        File.AppendAllText(Output, $"dispose null_slots={NullSlots(native)}\n");
    }
}
