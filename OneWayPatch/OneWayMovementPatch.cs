using System;
using System.Reflection;
using HarmonyLib;

namespace GlueMod;

[HarmonyPatch(typeof(Movement), "AttemptToMoveToSpot")]
public class OneWayMovementPatch
{
    private static Action popMove;

    public static bool Prepare()
    {
        MethodInfo target = AccessTools.Method(typeof(Movement), "AttemptToMoveToSpot");
        MethodInfo pop = AccessTools.Method(typeof(Movement), "PopMove");
        if (target == null || pop == null)
        {
            Plugin.Log?.LogError("[OneWay] Movement.AttemptToMoveToSpot/PopMove not found - passage gates are disabled.");
            return false;
        }

        popMove = (Action)Delegate.CreateDelegate(typeof(Action), pop);
        return true;
    }

    public static bool Prefix(Block block, Level targetLevel, int targetX, int targetY, ref bool __result)
    {
        try
        {
            if (block == null || targetLevel == null) return true;

            if (ReferenceEquals(block, World.dummyBlock)) return true;

            if (!block.IsPlayer && (block.SubLevel == null || Compat.IsPinned(block))) return true;

            if (Movement.moves.Count == 0) return true;
            Movement.Move move = Movement.moves[Movement.moves.Count - 1];
            bool isPlayer = block.IsPlayer;

            if (move.moveType == Movement.MoveType.Enter)
            {
                if (!Allows(OneWayDataPatch.GetBlock(move.toLevelBlock), isPlayer)) return Veto(ref __result);
                if (!Allows(OneWayDataPatch.GetBlock(move.infEnterSourceBlock), isPlayer)) return Veto(ref __result);
            }
            else if (move.moveType == Movement.MoveType.Exit)
            {
                if (!Allows(OneWayDataPatch.GetBlock(move.fromLevelBlock), isPlayer)) return Veto(ref __result);
            }

            Modded.WrapTargetPos(targetLevel, ref targetX, ref targetY);

            if (!Modded.InBoundsHole(targetLevel, targetX, targetY)) return true;

            if (!Allows(OneWayDataPatch.GetTile(targetLevel, targetX, targetY), isPlayer)) return Veto(ref __result);

            return true;
        }
        catch (Exception e)
        {
            Plugin.Log?.LogError($"[OneWay] movement check failed: {e}");
            return true; // fail-open: never break base movement
        }
    }

    public static bool CanEnterTile(Block block, Level level, int x, int y)
    {
        try
        {
            if (block == null || level == null || ReferenceEquals(block, World.dummyBlock)) return true;
            if (!block.IsPlayer && (block.SubLevel == null || Compat.IsPinned(block))) return true;
            if (!Modded.InBoundsHole(level, x, y)) return true;

            return Allows(OneWayDataPatch.GetTile(level, x, y), block.IsPlayer);
        }
        catch (Exception e)
        {
            Plugin.Log?.LogError($"[OneWay] tile check failed: {e}");
            return true;
        }
    }

    private static bool Veto(ref bool result)
    {
        popMove();
        result = false;
        return false;
    }

    private static bool Allows(Passage gate, bool isPlayer)
    {
        if (gate == Passage.None) return true;
        if ((gate & Passage.PlayersOnly) != 0 && !isPlayer) return false;
        if ((gate & Passage.BoxesOnly) != 0 && isPlayer) return false;
        return true;
    }
}