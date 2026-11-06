using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using GlueMod;
using HarmonyLib;

namespace GlueMod;

[BepInPlugin("com.you.gluemod", "Glue Mod", "1.0.0")]
public class Plugin : BaseUnityPlugin
{
    public static ManualLogSource Log;
    public static ConfigEntry<bool> CrossReferenceGlue;
    public static ConfigEntry<bool> DebugLogging;
    private void Awake()
    {
        Log = Logger;
        CrossReferenceGlue = Config.Bind(
            "Glue",
            "CrossReferenceGlue",
            true,
            "Glue stays bonded between blocks that visibly touch across the border of references (e.g. a glued box at the edge of one reference and a box at the edge of the reference next to it). Turn off to only bond blocks inside the same level.");
        DebugLogging = Config.Bind(
            "Debug",
            "Logging",
            false,
            "Log every glued group that gets pushed (members, levels, directions) and the decision made for it.");
        Log.LogInfo("Glue Mod is loading...");

        // tell the level parser which tags exist, MUST happen before any level is parsed due to LoadLevel logic.
        GlueDataPatch.Register();
        OneWayDataPatch.Register();
		ConveyorDataPatch.Register();
        GateDataPatch.Register();
        PortalDataPatch.Register();
        var harmony = new Harmony("com.you.gluemod");
        int applied = 0;
        int failed = 0;
        foreach (Type type in AccessTools.GetTypesFromAssembly(typeof(Plugin).Assembly))
        {
            if (!type.IsDefined(typeof(HarmonyPatch), false)) continue;

            try
            {
                harmony.CreateClassProcessor(type).Patch();
                applied++;
            }
            catch (Exception e)
            {
                failed++;
                Log.LogError($"Patch class {type.Name} failed and was skipped: {e.Message}");
            }
        }
        Log.LogInfo($"Glue Mod loaded, {applied} patch classes processed, {failed} failed");
    }
}

// clear glue when a level starts loading
[HarmonyPatch(typeof(World), "GoToLevel")]
public class World_GoToLevel_Patch
{
    public static bool Prepare()
    {
        try { return AccessTools.Method(typeof(World), "GoToLevel") != null; }
        catch { return false; }
    }

    public static void Prefix()
    {
        LevelTags.ClearAll();
    }
}   