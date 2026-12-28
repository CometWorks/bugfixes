using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using HarmonyLib;

// After a Release build, run dotnet run --project tests/safe-zone-closed-meteor [-- <Bin64> <Bugfixes.dll>]
var bin = Path.GetFullPath(
    args.Length > 0
        ? args[0]
        : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".steam/steam/steamapps/common/SpaceEngineers/Bin64"
        )
);
var dll = Path.GetFullPath(
    args.Length > 1
        ? args[1]
        : Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../ClientPlugin/bin/Release/net10.0/Bugfixes.dll"
        )
);
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    var file = Path.Combine(bin, name.Name + ".dll");
    return File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
};

var plugin = AssemblyLoadContext.Default.LoadFromAssemblyPath(dll);
var game = Assembly.Load("Sandbox.Game");
var gameType = game.GetType("Sandbox.MySandboxGame", true);
var zoneType = game.GetType("Sandbox.Game.Entities.MySafeZone", true);
var meteorType = game.GetType("Sandbox.Game.Entities.MyMeteor", true);
var logicType = meteorType.GetNestedType("MyMeteorGameLogic");
var bodyType = game.GetType("Sandbox.Engine.Physics.MyPhysicsBody", true);
var entityType = Assembly.Load("VRage.Game").GetType("VRage.Game.Entity.MyEntity", true);

// Count the meteors destroyed instead of playing the effects and the sound
var harmony = new Harmony("Bugfixes.Tests.SafeZoneClosedMeteor");
harmony.Patch(
    AccessTools.Method(logicType, "MarkForClose"),
    prefix: new HarmonyMethod(typeof(Stubs), nameof(Stubs.Destroy))
);

// The game with its real queue, and a safe zone that forbids shooting
var sandbox = RuntimeHelpers.GetUninitializedObject(gameType);
foreach (var name in new[] { "m_invokeQueue", "m_invokeQueueExecuting" })
{
    var field = AccessTools.Field(gameType, name);
    field.SetValue(sandbox, Activator.CreateInstance(field.FieldType, 32));
}
AccessTools.Field(gameType, "Static").SetValue(null, sandbox);

// The queue asks the platform for an input method editor at its end
var library = AccessTools.TypeByName("VRage.MyVRage");
var platform = AccessTools.Property(library, "Platform");
platform.SetValue(
    null,
    typeof(DispatchProxy)
        .GetMethods()
        .Single(m => m.Name == "Create" && m.IsGenericMethod)
        .MakeGenericMethod(platform.PropertyType, typeof(NoPlatform))
        .Invoke(null, null)
);

var zone = RuntimeHelpers.GetUninitializedObject(zoneType);
AccessTools.Property(zoneType, "Enabled").SetValue(zone, true);
var insert = AccessTools.Method(zoneType, "InsertEntityInternal");
var process = AccessTools.Method(gameType, "ProcessInvoke");

object Meteor()
{
    var meteor = RuntimeHelpers.GetUninitializedObject(meteorType);
    AccessTools
        .Field(entityType, "m_physics")
        .SetValue(meteor, RuntimeHelpers.GetUninitializedObject(bodyType));
    AccessTools
        .Field(entityType, "m_gameLogic")
        .SetValue(meteor, RuntimeHelpers.GetUninitializedObject(logicType));
    return meteor;
}

// What MyEntity.Close and MyEntity.Delete leave behind
void Close(object meteor)
{
    AccessTools.Property(entityType, "MarkedForClose").SetValue(meteor, true);
    AccessTools.Property(entityType, "Closed").SetValue(meteor, true);
    AccessTools.Field(entityType, "m_physics").SetValue(meteor, null);
    AccessTools.Field(entityType, "m_gameLogic").SetValue(meteor, null);
}

// The error of the next update, after the zone queued the meteor
Exception Run(object meteor, bool close)
{
    Stubs.Destroyed = 0;
    if (!Equals(insert.Invoke(zone, [meteor]), true))
        throw new Exception("The safe zone did not take the meteor");
    if (close)
        Close(meteor);
    try
    {
        process.Invoke(sandbox, [false]);
        return null;
    }
    catch (TargetInvocationException e)
    {
        return e.InnerException;
    }
}

void Expect(string what, bool ok, object seen)
{
    if (!ok)
        throw new Exception($"FAIL: {what}: {seen}");
    Console.WriteLine("PASS: " + what);
}

var error = Run(Meteor(), true);
Expect(
    "without the fix, a meteor closed before the queue runs ends the game",
    error is NullReferenceException && error.StackTrace.Contains("InsertEntityInternal"),
    error
);

var patch = plugin.GetType("Shared.Patches.SafeZoneClosedMeteorPatch");
Expect("the fix is in the build", patch != null, dll);
harmony.CreateClassProcessor(patch).Patch();

error = Run(Meteor(), true);
Expect("a closed meteor is left alone", error == null && Stubs.Destroyed == 0, error);
error = Run(Meteor(), false);
Expect("a living meteor is destroyed", error == null && Stubs.Destroyed == 1, error);

public class NoPlatform : DispatchProxy
{
    protected override object Invoke(MethodInfo method, object[] args) => null;
}

static class Stubs
{
    public static int Destroyed;

    public static bool Destroy()
    {
        Destroyed++;
        return false;
    }
}
