using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using HarmonyLib;

// After a Release build, run dotnet run --project tests/radiation-closed-character [-- <Bin64> <Bugfixes.dll>]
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
var sessionType = game.GetType("Sandbox.Game.World.MySession", true);
var characterType = game.GetType("Sandbox.Game.Entities.Character.MyCharacter", true);
var statType = game.GetType("Sandbox.Game.Entities.MyEntityStat", true);
var logicType = Assembly
    .Load("SpaceEngineers.Game")
    .GetType("SpaceEngineers.Game.EntityComponents.GameLogic.MyRadiationStat", true);
var definitionField = AccessTools.Field(logicType, "m_radiationStatDefinition");
var statsField = AccessTools.Field(logicType, "m_stats");
var entityType = Assembly.Load("VRage.Game").GetType("VRage.Game.Entity.MyEntity", true);

// Count the damage instead of applying it
var harmony = new Harmony("Bugfixes.Tests.RadiationClosedCharacter");
var destroyable = characterType.GetInterfaces().Single(i => i.Name == "IMyDestroyableObject");
var map = characterType.GetInterfaceMap(destroyable);
harmony.Patch(
    map.TargetMethods[Array.FindIndex(map.InterfaceMethods, m => m.Name == "DoDamage")],
    prefix: new HarmonyMethod(typeof(Stubs), nameof(Stubs.Damage))
);

// The game with its real queue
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
platform.SetValue(null, Proxy(platform.PropertyType));

// A survival world with radiation
var session = RuntimeHelpers.GetUninitializedObject(sessionType);
var settingsField = AccessTools.Field(sessionType, "Settings");
var settings = Activator.CreateInstance(settingsField.FieldType);
var modeField = AccessTools.Field(settingsField.FieldType, "GameMode");
modeField.SetValue(settings, Enum.Parse(modeField.FieldType, "Survival"));
AccessTools.Field(settingsField.FieldType, "EnableRadiation").SetValue(settings, true);
settingsField.SetValue(session, settings);
AccessTools.Property(sessionType, "Static").SetValue(null, session);

var queue = AccessTools.Method(logicType, "DoRadiationDamage");
var process = AccessTools.Method(gameType, "ProcessInvoke");
var radiationId = AccessTools
    .Field(game.GetType("Sandbox.Game.Components.MyCharacterStatComponent", true), "RADIATION_ID")
    .GetValue(null);

// The error of the next update, after the worker thread queued the damage of a fully irradiated
// character. Removing the stat component clears the stats it shares with its scripts, and
// MyEntity.Close marks the character.
Exception Run(bool clearStats, bool close)
{
    Stubs.Damaged = 0;
    var character = RuntimeHelpers.GetUninitializedObject(characterType);
    var stat = RuntimeHelpers.GetUninitializedObject(statType);
    AccessTools.Field(statType, "m_currentValue").SetValue(stat, 100f);
    AccessTools.Field(statType, "m_maxValue").SetValue(stat, 100f);
    var stats = (System.Collections.IDictionary)Activator.CreateInstance(statsField.FieldType);
    stats[radiationId] = stat;

    var definition = RuntimeHelpers.GetUninitializedObject(definitionField.FieldType);
    AccessTools.Field(definitionField.FieldType, "CriticalLevel").SetValue(definition, 0.5f);
    AccessTools.Field(definitionField.FieldType, "DamageLevel").SetValue(definition, 0.9f);

    var logic = RuntimeHelpers.GetUninitializedObject(logicType);
    statsField.SetValue(logic, stats);
    definitionField.SetValue(logic, definition);
    AccessTools.Field(logicType, "m_character").SetValue(logic, character);

    queue.Invoke(logic, null);
    if (clearStats)
        stats.Clear();
    if (close)
        AccessTools.Property(entityType, "MarkedForClose").SetValue(character, true);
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

var error = Run(true, true);
Expect(
    "without the fix, a character closed before the queue runs ends the game",
    error is NullReferenceException && error.StackTrace.Contains("DoRadiationDamage"),
    error
);

// The fix reads the master switch and logs what it skips
var common = plugin.GetType("Shared.Plugin.Common", true);
AccessTools
    .Property(common, "Config")
    .SetValue(null, Activator.CreateInstance(plugin.GetType("Shared.Config.PluginConfig", true)));
var logger = AccessTools.Property(common, "Logger");
logger.SetValue(null, Proxy(logger.PropertyType));
var patch = plugin.GetType("Shared.Patches.RadiationStatClosedCharacterPatch");
Expect("the fix is in the build", patch != null, dll);
harmony.CreateClassProcessor(patch).Patch();

error = Run(true, true);
Expect("a closed character is left alone", error == null && Stubs.Damaged == 0, error);
error = Run(true, false);
Expect("a character without stats is left alone", error == null && Stubs.Damaged == 0, error);
error = Run(false, true);
Expect("a closing character is left alone", error == null && Stubs.Damaged == 0, error);
error = Run(false, false);
Expect("a living character is damaged", error == null && Stubs.Damaged == 1, error);

static object Proxy(Type type) =>
    typeof(DispatchProxy)
        .GetMethods()
        .Single(m => m.Name == "Create" && m.IsGenericMethod)
        .MakeGenericMethod(type, typeof(NoOp))
        .Invoke(null, null);

public class NoOp : DispatchProxy
{
    protected override object Invoke(MethodInfo method, object[] args) => null;
}

static class Stubs
{
    public static int Damaged;

    public static bool Damage()
    {
        Damaged++;
        return false;
    }
}
