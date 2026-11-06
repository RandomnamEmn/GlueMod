using HarmonyLib;
using UnityEngine.InputSystem;

namespace GlueMod;

[HarmonyPatch(typeof(Movement), "PlayerMovementLogic")]
public static class Idle // thats right baby
{
    public static bool Prefix(Block playerBlock)
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard == null || !keyboard.spaceKey.wasPressedThisFrame) return true;
        if (Controls.undo || Controls.redo) return true;

        TryPass(playerBlock);
        return false;
    }

    private static void TryPass(Block playerBlock)
    {
        if (World.State != World.WS.Playing || World.Winning || World.EndZoom || World.unlocking || World.celebrationLevel != null || World.Transitioning) return;
        if (World.InHub() && World.FirstLevelSinceStartup && Draw.TitleT < 1.0) return;

        Floor floor = playerBlock.OuterLevel.floors[playerBlock.xpos, playerBlock.ypos];
        bool floorBlocksSkip = floor != null && (floor.Type == Floor.FloorType.BreakFloor || floor.Type == Floor.FloorType.GalleryFloor || floor.Type == Floor.FloorType.FastTravel);
        if (World.multiPlayerQueued && (!Prefs.AllowSkippingAnimation || floorBlocksSkip)) return;

        bool actionFloor = false;
        if (Prefs.AllowSkippingAnimation)
        {
            Movement.IceMoveInf = false;
            Movement.SkipSounds = true;
            Movement.IceLimit = true;
            while (World.multiPlayerQueued) World.DoNextMultiPlayerImpulse();
            Movement.IceLimit = false;
            Movement.SkipSounds = false;
            if (Movement.IceMoveInf) UndoManager.Undo(noRedo: true);

            if (World.AnyBlockMoving)
            {
                UndoManager.StopAnimations();
                foreach (Level level in World.levels) level.phantoms.Clear();
                foreach (Block player in World.FindPlayerBlocks())
                {
                    player.eyeXOffset = player.eyeXOffsetTo;
                    player.eyeYOffset = player.eyeYOffsetTo;
                    player.LookAnimT = 0f;
                }
                World.AnyBlockMoving = false;
                actionFloor = World.FindPlayerBlock().HandleActionFloor();
            }
        }

        UndoManager.CheckWinCondition();
        if (World.Winning || actionFloor) return;

        World.MoveCount++;
        World.multiPlayerQueued = true;
        World.multiPlayerQueueIndex = 0;
        World.multiPlayerDX = 0;
        World.multiPlayerDY = 0;
        World.multiPlayerAnyMoved = false;
        World.MovedSinceLevelLoad = true;
    }
}

[HarmonyPatch(typeof(Movement), "AttemptToSlide")]
public static class IdleSlideQuiet
{
    public static bool Prefix(int dx, int dy, ref bool __result)
    {
        if (dx != 0 || dy != 0) return true;
        __result = true;
        return false;
    }
}