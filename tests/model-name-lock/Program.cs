using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using HarmonyLib;

// After a Release build, run dotnet run --project tests/model-name-lock [-- <Bin64> <Bugfixes.dll>]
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
var model = Assembly.Load("VRage.Game").GetType("VRage.Game.Models.MyModel", true);
var ids = AccessTools.Field(model, "m_uniqueModelIds");
var names = AccessTools.Field(model, "m_uniqueModelNames");
var nextId = AccessTools.Field(model, "m_nextUniqueId");
var getId = AccessTools.Method(model, "GetId").CreateDelegate<Func<string, int>>();
var getById = AccessTools.Method(model, "GetById");

const int Known = 1000;
const int Workers = 4;
const int Rounds = 10;
var known = Enumerable.Range(0, Known).Select(i => $"Models/known{i}.mwm").ToArray();
var added = Enumerable
    .Range(0, Workers)
    .Select(w => Enumerable.Range(0, 100_000).Select(i => $"Models/{w}/{i}.mwm").ToArray())
    .ToArray();

// A method that only calls GetById, which the JIT compiler would inline into it. A new one for
// each test, as the plugin also patches before the game's own callers are compiled.
Func<int, string> Caller()
{
    var type = AssemblyBuilder
        .DefineDynamicAssembly(new AssemblyName("Caller"), AssemblyBuilderAccess.Run)
        .DefineDynamicModule("Caller")
        .DefineType("Caller", TypeAttributes.Public);
    var il = type.DefineMethod(
            "Read",
            MethodAttributes.Public | MethodAttributes.Static,
            typeof(string),
            [typeof(int)]
        )
        .GetILGenerator();
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Call, getById);
    il.Emit(OpCodes.Ret);
    return type.CreateType().GetMethod("Read").CreateDelegate<Func<int, string>>();
}

void Reset()
{
    ids.SetValue(null, Activator.CreateInstance(ids.FieldType));
    names.SetValue(null, Activator.CreateInstance(names.FieldType));
    nextId.SetValue(null, 0);
    for (var i = 0; i < Known; i++)
        if (getId(known[i]) != i)
            throw new Exception("Unexpected model id");
}

// Read known ids on this thread while the workers register new models
(long Reads, int Missing, int Wrong, double Nanoseconds) Stress(Func<int, string> read)
{
    long reads = 0;
    int missing = 0,
        wrong = 0;
    var time = TimeSpan.Zero;
    for (var round = 0; round < Rounds; round++)
    {
        Reset();
        var workers = added
            .Select(list => new Thread(() =>
            {
                foreach (var name in list)
                    getId(name);
            }))
            .ToArray();
        foreach (var worker in workers)
            worker.Start();
        var start = Stopwatch.GetTimestamp();
        while (workers.Any(worker => worker.IsAlive))
        {
            for (var id = 0; id < Known; id++)
            {
                reads++;
                try
                {
                    if (read(id) != known[id])
                        wrong++;
                }
                catch (KeyNotFoundException)
                {
                    missing++;
                }
            }
        }
        time += Stopwatch.GetElapsedTime(start);
    }
    return (reads, missing, wrong, Math.Round(time.TotalNanoseconds / reads, 1));
}

// Nanoseconds per call without other threads, the best of 20 runs
double Cost(Func<int, string> read)
{
    Reset();
    var best = double.MaxValue;
    for (var run = 0; run < 20; run++)
    {
        var start = Stopwatch.GetTimestamp();
        for (var i = 0; i < 1_000_000; i++)
            read(i % Known);
        best = Math.Min(best, Stopwatch.GetElapsedTime(start).TotalNanoseconds / 1_000_000);
    }
    return best;
}

void Expect(string what, bool ok, object seen)
{
    if (!ok)
        throw new Exception($"FAIL: {what}: {seen}");
    Console.WriteLine($"PASS: {what}: {seen}");
}

var read = Caller();
var before = Cost(read);
var result = Stress(read);
Expect("without the fix, known models go missing", result.Missing > 0, result);

var patch = plugin.GetType("Shared.Patches.ModelNameLockPatch");
Expect("the fix is in the build", patch != null, dll);
new Harmony("Bugfixes.Tests.ModelNameLock").CreateClassProcessor(patch).Patch();

read = Caller();
var after = Cost(read);
result = Stress(read);
Expect("with the fix, every known model is found", result is { Missing: 0, Wrong: 0 }, result);

Reset();
Exception error = null;
try
{
    read(Known);
}
catch (KeyNotFoundException e)
{
    error = e;
}
Expect("an id that was never given out still throws", error != null, error?.Message);
Console.WriteLine($"GetById: {before:F1} ns without the fix, {after:F1} ns with it");
