using System.Reflection;
using System.Xml;
using HarmonyLib;
using VRage;
using VRageMath;
using VRageRender;

// Toolbar items use the GUI constants, which ask the platform and the renderer for sizes
public class FakePlatform : DispatchProxy
{
    public static void Install(Harmony harmony)
    {
        AccessTools
            .Property(typeof(MyVRage), nameof(MyVRage.Platform))
            .GetSetMethod(true)
            .Invoke(null, [Fake(typeof(IVRagePlatform))]);
        harmony.Patch(
            AccessTools.Method(typeof(MyRenderProxy), nameof(MyRenderProxy.GetTextureSize)),
            new HarmonyMethod(typeof(FakePlatform), nameof(NoTexture))
        );
        harmony.Patch(
            AccessTools.Method(
                typeof(XmlWriter),
                nameof(XmlWriter.WriteAttributeString),
                [typeof(string), typeof(string)]
            ),
            new HarmonyMethod(typeof(FakePlatform), nameof(WriteXsiType))
        );
    }

    private static object Fake(Type type) =>
        AccessTools
            .Method(typeof(DispatchProxy), nameof(Create), [], [type, typeof(FakePlatform)])
            .Invoke(null, null);

    protected override object Invoke(MethodInfo method, object[] args)
    {
        var type = method.ReturnType;
        if (type == typeof(void))
            return null;
        return type.IsInterface ? Fake(type)
            : type.IsValueType ? Activator.CreateInstance(type)
            : null;
    }

    private static bool NoTexture(ref Vector2 __result)
    {
        __result = Vector2.One;
        return false;
    }

    // The game writes xsi:type as one name, which .NET refuses. Magnetar's compatibility layer fixes it on a server.
    private static bool WriteXsiType(XmlWriter __instance, string localName, string value)
    {
        if (localName != "xsi:type")
            return true;
        __instance.WriteAttributeString(
            "xsi",
            "type",
            "http://www.w3.org/2001/XMLSchema-instance",
            value
        );
        return false;
    }
}
