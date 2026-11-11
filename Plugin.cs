using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using GlueMod;
using HarmonyLib;

namespace GlueMod;

[BepInPlugin("TheBoi.GlueMod", "Glue Mod", "1.0")]
public class Plugin : BaseUnityPlugin
{
    public static ManualLogSource Log;
    public static ConfigEntry<bool> DisablePlayerOrderDelay;
    private void Awake()
    {
        Log = Logger;
        DisablePlayerOrderDelay = Config.Bind(
            "Conveyor",
            "DisablePlayerOrderDelay",
            false,
            "Visual only: the player and conveyor sequence is processed in the same order, but without waiting for each animation so everything looks like it moves at once. although a step that would move a block twice, push something, or interact with a reference still waits so nothing visually teleports.");
        Log.LogInfo("Glue Mod is loading...");

        // tell the level parser which tags exist, MUST happen before any level is parsed due to LoadLevel logic.
        GlueDataPatch.Register();
        OneWayDataPatch.Register();
        ConveyorDataPatch.Register();
        GateDataPatch.Register();
        PortalDataPatch.Register();
        var harmony = new Harmony("TheBoi.gluemod");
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