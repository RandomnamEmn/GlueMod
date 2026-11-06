using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace GlueMod;

[HarmonyPatch]
public static class PortalMovementPatch
{
    public static bool TeleportPlayers = true;

    private const float TeleportAnimLength = 0.15f;
    private const int MaxFlipHops = 16;

    private struct Candidate
    {
        public Block Block;
        public Level Level;
        public int X, Y;
    }

    private sealed class PendingPulse
    {
        public int MoveCount;
        public List<Candidate> Candidates;
    }

    private static readonly MethodInfo SlideMethod = AccessTools.Method(typeof(Movement), "AttemptToSlide");
    private static readonly Queue<PendingPulse> PendingPulses = new Queue<PendingPulse>();

    private static int _slideDepth;
    private static int _suppressDepth;

    public static void BeginSuppress()
    {
        _suppressDepth++;
        PendingPulses.Clear();
    }

    public static void EndSuppress()
    {
        if (_suppressDepth > 0) _suppressDepth--;
    }

    public static void ClearPending()
    {
        PendingPulses.Clear();
    }

    public static bool Prepare() => SlideMethod != null;

    public static MethodBase TargetMethod() => SlideMethod;

    [HarmonyPriority(Priority.First)]
    public static void Prefix() => _slideDepth++;

    [HarmonyPriority(Priority.Last)]
    public static void Postfix(bool __result)
    {
        if (_slideDepth != 1 || _suppressDepth > 0 || !__result || World.Transitioning) return;
        if (PortalDataPatch.TilePortals.Count == 0) return;

        var last = new Dictionary<Block, Movement.Move>();
        foreach (Movement.Move move in Movement.moves)
        {
            if (move.block != null) last[move.block] = move;
        }

        List<Candidate> candidates = null;
        foreach (KeyValuePair<Block, Movement.Move> pair in last)
        {
            Block block = pair.Key;
            Movement.Move move = pair.Value;
            if (move.toLevel == null || !CanTeleport(block)) continue;
            if (move.toLevel == move.fromLevel && move.toX == move.fromX && move.toY == move.fromY) continue;
            if (PortalDataPatch.Get(move.toLevel, move.toX, move.toY) == null) continue;

            if (candidates == null) candidates = new List<Candidate>();
            candidates.Add(new Candidate { Block = block, Level = move.toLevel, X = move.toX, Y = move.toY });
        }

        if (candidates != null)
            PendingPulses.Enqueue(new PendingPulse { MoveCount = World.MoveCount, Candidates = candidates });
    }

    public static void Finalizer()
    {
        if (_slideDepth > 0) _slideDepth--;
    }

    public static void ProcessPendingPulse()
    {
        if (PendingPulses.Count == 0 || World.AnyBlockMoving || World.Transitioning || _suppressDepth > 0) return;

        if (RunPending(PendingPulses.Dequeue()))
            World.AnyBlockMoving = true;
    }

    public static void FlushPendingPulses()
    {
        if (PendingPulses.Count == 0 || _suppressDepth > 0 || World.Transitioning) return;

        bool prevSkip = Movement.SkipSounds;
        Movement.SkipSounds = true;
        bool any = false;
        try
        {
            while (PendingPulses.Count > 0)
                any |= RunPending(PendingPulses.Dequeue());
        }
        finally
        {
            Movement.SkipSounds = prevSkip;
        }

        if (any) UndoManager.StopAnimations();
    }

    private static bool RunPending(PendingPulse pending)
    {
        int moveCount = World.MoveCount;
        try
        {
            World.MoveCount = pending.MoveCount;
            return Teleport(pending);
        }
        catch (Exception e)
        {
            Plugin.Log?.LogWarning("[Portal] pulse failed: " + e.Message);
            return false;
        }
        finally
        {
            World.MoveCount = moveCount;
        }
    }

    private static bool Teleport(PendingPulse pending)
    {
        var moves = new List<UndoManager.Move>();
        Block follow = World.FindPlayerBlock();
        bool camFlipH = false;
        bool camFlipV = false;

        foreach (Candidate c in pending.Candidates)
        {
            Block block = c.Block;
            if (block.OuterLevel != c.Level || block.xpos != c.X || block.ypos != c.Y) continue;
            if (!PortalDataPatch.TryGetExit(c.Level, c.X, c.Y, out PortalInfo exit)) continue;
            if (Occupied(exit)) continue;

            Flips(c.Level, out bool fromH, out bool fromV);
            Flips(exit.Level, out bool toH, out bool toV);
            bool deltaH = fromH != toH;
            bool deltaV = fromV != toV;

            moves.Add(new UndoManager.Move
            {
                block = block,
                fromLevel = c.Level,
                fromX = c.X,
                fromY = c.Y,
                fromFlipH = block.FlipH,
                fromFlipV = block.FlipV,
                toLevel = exit.Level,
                toX = exit.X,
                toY = exit.Y,
                toFlipH = block.FlipH != deltaH,
                toFlipV = block.FlipV != deltaV,
                dx = 0,
                dy = 0,
                AnimXScale = 1f,
                AnimYScale = 1f,
                MovedSinceRestart = block.MovedSinceRestart
            });

            if (block == follow)
            {
                camFlipH = deltaH;
                camFlipV = deltaV;
            }
        }

        if (moves.Count == 0) return false;

        UndoManager.Turn turn = UndoManager.CurrentTurn;
        int start = turn.moves.Count;
        try
        {
            foreach (UndoManager.Move move in moves) UndoManager.RegisterMove(move);
            UndoManager.RegisterAnimLength(TeleportAnimLength);
            turn.FromCameraFlipH = Draw.FlipH;
            turn.FromCameraFlipV = Draw.FlipV;
            turn.ToCameraFlipH = Draw.FlipH != camFlipH;
            turn.ToCameraFlipV = Draw.FlipV != camFlipV;
            UndoManager.TurnCompleted();
        }
        catch
        {
            if (ReferenceEquals(UndoManager.CurrentTurn, turn) && turn.moves.Count > start)
                turn.moves.RemoveRange(start, turn.moves.Count - start);
            throw;
        }

        UndoManager.CheckWinCondition();
        return true;
    }

    private static bool Occupied(PortalInfo exit)
    {
        Level level = exit.Level;
        if (level == null || !level.InBounds(exit.X, exit.Y)) return true;

        Block at = level.blocks[exit.X, exit.Y];
        return at != null && !ReferenceEquals(at, World.dummyBlock);
    }

    private static bool CanTeleport(Block block)
    {
        if (block == null || ReferenceEquals(block, World.dummyBlock) || block.OuterLevel == null) return false;
        if (block.IsPlayer) return TeleportPlayers;
        return block.SubLevel != null && !Compat.IsPinned(block);
    }

    private static Block ExitOf(Level level)
    {
        if (level == null || level.InfZone) return null;
        if (level.BlocksWithThisAsTheirSubLevel.Count == 0) return null;

        Block exit = level.GetExitBlock();
        if (exit == null || exit.OuterLevel == null || exit.GeneratedInf) return null;
        return exit;
    }

    private static void Flips(Level level, out bool flipH, out bool flipV)
    {
        flipH = false;
        flipV = false;

        for (int hop = 0; hop < MaxFlipHops && level != null; hop++)
        {
            Block exit = ExitOf(level);
            if (exit == null) return;

            if (exit.FlipH) flipH = !flipH;
            if (exit.FlipV) flipV = !flipV;
            level = exit.OuterLevel;
        }
    }
}

[HarmonyPatch]
public static class PortalAfterAnimationPatch
{
    public static bool Prepare() => AccessTools.Method(typeof(World), "Update") != null;

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(World), "Update");

    public static void Prefix() => PortalMovementPatch.ProcessPendingPulse();
}

[HarmonyPatch]
public static class PortalImpulseFlushPatch
{
    public static bool Prepare() => AccessTools.Method(typeof(Movement), "Impulse") != null;

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(Movement), "Impulse");

    [HarmonyPriority(Priority.First)]
    public static void Prefix() => PortalMovementPatch.FlushPendingPulses();
}

[HarmonyPatch]
public static class PortalRestartGuardPatch
{
    public static bool Prepare() => AccessTools.Method(typeof(UndoManager), "RestartLevel") != null;

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(UndoManager), "RestartLevel");

    public static void Prefix() => PortalMovementPatch.BeginSuppress();

    public static void Finalizer() => PortalMovementPatch.EndSuppress();
}

[HarmonyPatch]
public static class PortalUndoGuardPatch
{
    public static bool Prepare() => AccessTools.Method(typeof(UndoManager), "Undo") != null;

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(UndoManager), "Undo");

    public static void Prefix() => PortalMovementPatch.BeginSuppress();

    public static void Finalizer() => PortalMovementPatch.EndSuppress();
}

[HarmonyPatch]
public static class PortalRedoGuardPatch
{
    public static bool Prepare() => AccessTools.Method(typeof(UndoManager), "Redo") != null;

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(UndoManager), "Redo");

    public static void Prefix() => PortalMovementPatch.BeginSuppress();

    public static void Finalizer() => PortalMovementPatch.EndSuppress();
}
