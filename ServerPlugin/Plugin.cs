using System;
using System.IO;
using System.Threading;
using HarmonyLib;
using Microsoft.CodeAnalysis.CSharp;
using Shared.Config;
using Shared.Logging;
using Shared.Patches;
using Shared.Plugin;
using Shared.Rewriter;
using VRage.FileSystem;
using VRage.Game;
using VRage.Plugins;
using VRage.Scripting;
// Define assembly version when compiled by Magnetar
#if !LOCAL_BUILD
using System.Reflection;

[assembly: AssemblyVersion("1.30.1.0")]
[assembly: AssemblyFileVersion("1.30.1.0")]

#endif

namespace ServerPlugin;

// ReSharper disable once UnusedType.Global
public class Plugin : IPlugin, ICommonPlugin
{
    public const string Name = "Bugfixes";
    public static Plugin Instance { get; private set; }

    public long Tick { get; private set; }
    private static bool failed;

    public IPluginLogger Log => Logger;
    private static readonly IPluginLogger Logger = new PluginLogger(Name);

    public IPluginConfig Config => config?.Data;
    private PersistentConfig<PluginConfig> config;

    // Called by Magnetar for every script and mod compilation, before the game's own rewriters
    // and the whitelist check
    // ReSharper disable once UnusedMember.Global
    public static CSharpCompilation Rewrite(CSharpCompilation compilation, MyApiTarget target)
    {
        return IsolatesMathStatics
            ? MathStaticsRewriter.Rewrite(compilation, target, Logger)
            : compilation;
    }

    // Called by the Performance plugin for the keys of its compile cache, so switching the setting
    // compiles the scripts and mods again. Has to tell every setting Rewrite depends on.
    // ReSharper disable once UnusedMember.Global
    public static string RewriteSettings() =>
        $"{nameof(IPluginConfig.IsolateMathStatics)}={(IsolatesMathStatics ? "on" : "off")}";

    private static bool IsolatesMathStatics
    {
        get
        {
            var current = Common.Config ?? ConfigBeforeInit();
            return current.Enabled && current.IsolateMathStatics;
        }
    }

    // Scripts of the first world can be compiled before Init loads the config, on a dedicated
    // server always. Read the file as it is then, or take the defaults.
    private static IPluginConfig configBeforeInit;

    private static IPluginConfig ConfigBeforeInit()
    {
        if (configBeforeInit != null)
            return configBeforeInit;

        var userDataPath = UserDataPathBeforeInit();
        if (userDataPath == null)
            return new PluginConfig();

        var file = PersistentConfig<PluginConfig>.Peek(
            Path.Combine(userDataPath, PluginConfig.FileName)
        );
        return configBeforeInit = file ?? new PluginConfig();
    }

    // MyFileSystem is set up by MyInitializer.InvokeBeforeRun, and its getters throw before that.
    // A compilation can come earlier than that, so take the folder from the server's -path
    // argument then, the one InvokeBeforeRun is going to use.
    private static string UserDataPathBeforeInit()
    {
        if (MyFileSystem.IsInitialized)
            return MyFileSystem.UserDataPath;

        var args = Environment.GetCommandLineArgs();
        var i = Array.IndexOf(args, "-path");
        return i >= 0 && i + 1 < args.Length ? args[i + 1].Trim('"') : null;
    }

    [System.Runtime.CompilerServices.MethodImpl(
        System.Runtime.CompilerServices.MethodImplOptions.NoInlining
    )]
    public void Init(object gameInstance)
    {
#if DEBUG
        // Allow the debugger some time to connect once the plugin assembly is loaded
        Thread.Sleep(100);
#endif

        Instance = this;

        Log.Info("Loading");

        var configPath = Path.Combine(MyFileSystem.UserDataPath, PluginConfig.FileName);
        config = PersistentConfig<PluginConfig>.Load(Log, configPath);

        var gameVersion = MyFinalBuildConstants.APP_VERSION_STRING.ToString();
        Common.SetPlugin(this, gameVersion, MyFileSystem.UserDataPath);

        if (!PatchHelpers.HarmonyPatchAll(Log, new Harmony(Name), config.Data))
        {
            failed = true;
            return;
        }

        Log.Debug("Successfully loaded");
    }

    public void Dispose()
    {
        try
        {
            // TODO: Save state and close resources here, called when the game exists (not guaranteed!)
            // IMPORTANT: Do NOT call harmony.UnpatchAll() here! It may break other plugins.
        }
        catch (Exception ex)
        {
            Log.Critical(ex, "Dispose failed");
        }

        Instance = null;
    }

    public void Update()
    {
        if (failed)
            return;

#if DEBUG
        CustomUpdate();
        Tick++;
#else
        try
        {
            CustomUpdate();
            Tick++;
        }
        catch (Exception e)
        {
            Log.Critical(e, "Update failed");
            failed = true;
        }
#endif
    }

    private void CustomUpdate()
    {
        // TODO: Put your update code here. It is called on every simulation frame!
        PatchHelpers.PatchUpdates();
    }
}
