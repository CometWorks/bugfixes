using System.IO;
using HarmonyLib;
using Sandbox;
using Sandbox.Engine.Platform.VideoMode;
using VRage.FileSystem;
using VRage.Plugins;
using VRage.Utils;

namespace MotdProbe;

// Test only, for tests/motd-resize/rig.py. A file motd-probe.txt in the user data folder holding a
// size such as 640x544 makes the probe switch the backbuffer to that size with
// MySandboxGame.SwitchSettings, as LinuxCompat does when the window changes size. The render thread
// then reports the new size and MySandboxGame.UpdateScreenSize recreates the controls of every open
// screen. The probe logs each size UpdateScreenSize applies, so the rig knows when it happened.
// ReSharper disable once UnusedType.Global
public class Plugin : IPlugin
{
    public void Init(object gameInstance)
    {
        new Harmony("motd-probe").Patch(
            AccessTools.Method(typeof(MySandboxGame), nameof(MySandboxGame.UpdateScreenSize)),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterUpdateScreenSize))
        );
    }

    private static void AfterUpdateScreenSize(int width, int height) =>
        MyLog.Default.WriteLine($"MotdProbe: screen size {width}x{height}");

    public void Dispose() { }

    public void Update()
    {
        var request = Path.Combine(MyFileSystem.UserDataPath, "motd-probe.txt");
        if (!File.Exists(request))
            return;
        var size = File.ReadAllText(request).Trim().Split('x');
        File.Delete(request);
        var settings = MyVideoSettingsManager.CurrentDeviceSettings;
        settings.BackBufferWidth = int.Parse(size[0]);
        settings.BackBufferHeight = int.Parse(size[1]);
        MyLog.Default.WriteLine($"MotdProbe: switching the backbuffer to {size[0]}x{size[1]}");
        MySandboxGame.Static.SwitchSettings(settings);
    }
}
