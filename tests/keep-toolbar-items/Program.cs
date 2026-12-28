// Checks the kept toolbar items (Docs/keep-toolbar-items.md) on the dedicated server's own assemblies,
// without starting a server. After a Release build of ServerPlugin:
//
//     dotnet run --project tests/keep-toolbar-items
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

var bin = Assembly
    .GetExecutingAssembly()
    .GetCustomAttributes<AssemblyMetadataAttribute>()
    .First(attribute => attribute.Key == "Dedicated64")
    .Value;
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    var file = Path.Combine(bin, name.Name + ".dll");
    return File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
};
return Tests.Run();
