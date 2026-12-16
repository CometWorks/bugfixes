using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using HarmonyLib;

// After a Release build, run dotnet run --project tests/respawn-chat [-- <Bin64> <Bugfixes.dll>]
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
var session = game.GetType("Sandbox.Game.World.MySession", true);
var commands = game.GetType("Sandbox.Game.GameSystems.Chat.MyChatCommandSystem", true);
var animations = game.GetType("Sandbox.Game.GameSystems.Chat.AnimationCommands", true);
var system = Activator.CreateInstance(commands);
AccessTools.Method(animations, "LoadAnimations").Invoke(null, [system]);
var canHandle = AccessTools
    .Method(commands, "CanHandle")
    .CreateDelegate<Func<string, bool>>(system);
var harmony = new Harmony("Bugfixes.Tests.RespawnChat");
var patch = plugin.GetType("ClientPlugin.Patches.RespawnChatPatch", true);
harmony.CreateClassProcessor(patch).Patch();
foreach (var current in new[] { null, RuntimeHelpers.GetUninitializedObject(session) })
{
    AccessTools.Field(session, "m_static").SetValue(null, current);
    if (!canHandle("/help"))
        throw new Exception("Registered chat commands must still be recognized");
    foreach (var message in new[] { "!info", "hello world" })
        if (canHandle(message))
            throw new Exception($"Animation lookup swallowed {message}");
}
Console.WriteLine("PASS: !info and ordinary chat fall through without a session or local player");

var getter = AccessTools.PropertyGetter(session, "LocalHumanPlayer");
PlayerStub.Instance = RuntimeHelpers.GetUninitializedObject(getter.ReturnType);
harmony.Patch(getter, prefix: new HarmonyMethod(typeof(PlayerStub), nameof(PlayerStub.Prefix)));
if (!AccessTools.Method(patch, "Prefix").CreateDelegate<Func<bool>>()())
    throw new Exception("Animation commands stayed disabled after the local player returned");
Console.WriteLine("PASS: animation lookup resumes with a local player");

static class PlayerStub
{
    public static object Instance;

    public static bool Prefix(ref object __result)
    {
        __result = Instance;
        return false;
    }
}
