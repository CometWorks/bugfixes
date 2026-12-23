using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using HarmonyLib;

// After a Release build, run dotnet run --project tests/cancel-window-close [-- <Bin64> <Bugfixes.dll>]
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
var graphics = Assembly.Load("Sandbox.Graphics");
var game = Assembly.Load("Sandbox.Game");
var screenBase = graphics.GetType("Sandbox.Graphics.GUI.MyGuiScreenBase", true);
var boxType = graphics.GetType("Sandbox.Graphics.GUI.MyGuiScreenMessageBox", true);
var resultType = boxType.GetNestedType("ResultEnum", BindingFlags.Public);
var callbackType = typeof(Action<>).MakeGenericType(resultType);
var gameType = game.GetType("Sandbox.MySandboxGame", true);
var session = game.GetType("Sandbox.Game.World.MySession", true);
var yes = Enum.Parse(resultType, "YES");
var no = Enum.Parse(resultType, "NO");

// Keep the box from playing sounds and closing a screen that was never opened, and record what
// the game's save prompt callback receives instead of saving and exiting. The box's static
// constructor only builds its style table, which needs the renderer.
var harmony = new Harmony("Bugfixes.Tests.CancelWindowClose");
harmony.Patch(
    boxType.TypeInitializer,
    prefix: new HarmonyMethod(typeof(Stubs), nameof(Stubs.Skip))
);
harmony.Patch(
    AccessTools.Method(screenBase, "Canceling"),
    prefix: new HarmonyMethod(typeof(Stubs), nameof(Stubs.Skip))
);
harmony.Patch(
    AccessTools.Method(screenBase, "CloseScreen"),
    prefix: new HarmonyMethod(typeof(Stubs), nameof(Stubs.SkipClose))
);
var saveCallback = AccessTools.Method(gameType, "OnSaveWorldMessageBoxCallback");
harmony.Patch(saveCallback, prefix: new HarmonyMethod(typeof(Stubs), nameof(Stubs.Record)));

var canceling = AccessTools.Method(boxType, "Canceling");
var onClick = AccessTools.Method(boxType, "OnClick");

// Bind the callback with ldftn, as Window_OnManualWindowCloseRequest does. Delegate.CreateDelegate
// on a patched method would report Harmony's replacement as the delegate's Method instead.
var bind = new DynamicMethod("BindSaveCallback", callbackType, [typeof(object)], gameType, true);
var il = bind.GetILGenerator();
il.Emit(OpCodes.Ldarg_0);
il.Emit(OpCodes.Ldftn, saveCallback);
il.Emit(OpCodes.Newobj, callbackType.GetConstructor([typeof(object), typeof(IntPtr)]));
il.Emit(OpCodes.Ret);
var gameCallback = (Delegate)bind.Invoke(null, [RuntimeHelpers.GetUninitializedObject(gameType)]);
if (gameCallback.Method.Name != saveCallback.Name)
    throw new Exception($"The bound callback reports {gameCallback.Method} as its method");
var parameter = Expression.Parameter(resultType);
var otherCallback = Expression
    .Lambda(
        callbackType,
        Expression.Call(
            typeof(Stubs).GetMethod(nameof(Stubs.RecordOther)),
            Expression.Convert(parameter, typeof(object))
        ),
        parameter
    )
    .Compile();

object Answer(Delegate callback, bool withSession, Action<object> act)
{
    AccessTools
        .Field(session, "m_static")
        .SetValue(null, withSession ? RuntimeHelpers.GetUninitializedObject(session) : null);
    var box = RuntimeHelpers.GetUninitializedObject(boxType);
    AccessTools
        .Field(boxType, "m_buttonType")
        .SetValue(box, Enum.Parse(AccessTools.Field(boxType, "m_buttonType").FieldType, "YES_NO"));
    AccessTools.Field(boxType, "ResultCallback").SetValue(box, callback);
    Stubs.Received = null;
    act(box);
    return Stubs.Received;
}

object Escape(Delegate callback, bool withSession) =>
    Answer(callback, withSession, box => canceling.Invoke(box, null));

object Click(Delegate callback, object result) =>
    Answer(callback, true, box => onClick.Invoke(box, [result]));

void Expect(string what, object actual, object expected)
{
    if (!Equals(actual, expected))
        throw new Exception(
            $"{what}: expected {expected ?? "no answer"}, got {actual ?? "no answer"}"
        );
}

Expect("Escape without Bugfixes", Escape(gameCallback, true), no);
Console.WriteLine("PASS: without the fix, Escape answers the save prompt with No and quits");

var patch = plugin.GetType("ClientPlugin.Patches.CancelWindowClosePatch", true);
harmony.CreateClassProcessor(patch).Patch();
if (
    Harmony.GetPatchInfo(canceling)?.Prefixes.Any(p => p.PatchMethod.DeclaringType == patch) != true
)
    throw new Exception("CancelWindowClosePatch did not patch MyGuiScreenMessageBox.Canceling");

Expect("Escape at the save prompt", Escape(gameCallback, true), null);
Console.WriteLine("PASS: Escape closes the save prompt without answering it");

Expect("Yes at the save prompt", Click(gameCallback, yes), yes);
Expect("No at the save prompt", Click(gameCallback, no), no);
Console.WriteLine("PASS: the Yes and No buttons still reach the save prompt callback");

Expect("Escape with no session", Escape(gameCallback, false), no);
Console.WriteLine("PASS: with no session, Escape still answers No for the unload fix");

Expect("Escape on another Yes/No box", Escape(otherCallback, true), $"other {no}");
Console.WriteLine("PASS: Escape on another Yes/No box still answers No");

static class Stubs
{
    public static object Received;

    public static bool Skip() => false;

    public static bool SkipClose(ref bool __result)
    {
        __result = true;
        return false;
    }

    public static bool Record(object[] __args)
    {
        Received = __args[0];
        return false;
    }

    public static void RecordOther(object result) => Received = $"other {result}";
}
