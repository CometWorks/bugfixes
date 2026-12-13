using System.Reflection;
using System.Runtime.Loader;

// After a Release build, run dotnet run --project tests/dual-renderer [-- <Bin64> <Bugfixes.dll>]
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
if (!plugin.CustomAttributes.Any(a => a.AttributeType.FullName == "SEVulkan.DualRendererAttribute"))
    throw new Exception("Missing SE-Vulkan opt-in");

var select = plugin
    .GetType("Shared.Patches.PatchHelpers", true)
    .GetMethod("GetPatchTypes", BindingFlags.Static | BindingFlags.NonPublic)
    .CreateDelegate<Func<string, Type[]>>();
var all = plugin.GetTypes();
var dx11 = select("VRageRender.MyDX11Render");
if (!all.ToHashSet().SetEquals(dx11))
    throw new Exception("DX11 must keep every patch candidate");

string[] dx11Fixes =
[
    "MeshIndexHashPatch",
    "OffscreenRenderMessageReusePatch",
    "TextAtlasAlphamaskPatch",
];
var excluded = all.Where(t => dx11Fixes.Contains((t.DeclaringType ?? t).Name)).ToArray();
if (!dx11Fixes.All(name => excluded.Any(t => t.Name == name)) || !excluded.Any(t => t.IsNested))
    throw new Exception("Missing DX11 patches or nested comparers in the test assembly");

var expected = all.Except(excluded).ToHashSet();
foreach (
    var renderer in new[]
    {
        "ClientPlugin.Rendering.MyVulkanRender",
        "VRageRender.MyNullRender",
        null,
    }
)
{
    if (!expected.SetEquals(select(renderer)))
        throw new Exception($"Wrong patch candidates for {renderer ?? "uninitialized renderer"}");
}
Console.WriteLine(
    $"PASS SE-Vulkan opt-in, DX11 keeps all {all.Length} types, other renderers skip only {excluded.Length} DX11 types"
);
