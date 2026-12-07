using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace GlueMod;

[HarmonyPatch]
public static class ConveyorMovementPatch
{
    public static bool CarryPlayers = true;

    private struct Rider
    {
        public Block Block;
        public Level Level;
        public int X, Y, Dx, Dy, LevelIndex, Lead;
    }

    private sealed class PendingPulse
    {
        public int MoveCount;
        public HashSet<Block> Pushed;
    }

    private static readonly MethodInfo SlideMethod = AccessTools.Method(typeof(Movement), "AttemptToSlide");
    private static readonly MethodInfo ResetMethod = AccessTools.Method(typeof(Movement), "ResetAttemptState");
    private static readonly FieldInfo InterloperField = AccessTools.Field(typeof(Movement), "Interloper");
    private static readonly Action ResetDelegate = BindReset();

    private static int _slideDepth;
    private static int _suppressDepth;
    private static bool _processingPulse;
    private static int _conveyedTurn = -1;
    private static readonly Queue<PendingPulse> PendingPulses = new Queue<PendingPulse>();
    private static readonly HashSet<Block> ConveyedThisTurn = new HashSet<Block>();
    private static readonly HashSet<Block> MovedInChain = new HashSet<Block>();
    private static bool _chaining;
    internal static bool Chaining => _chaining;
    internal static bool MovedThisChain(Block block) => MovedInChain.Contains(block);

    private static Action BindReset()
    {
        if (ResetMethod == null) return null;
        try { return (Action)Delegate.CreateDelegate(typeof(Action), ResetMethod); }
        catch { return null; }
    }

    public static void BeginSuppress()
    {
        _suppressDepth++;
        PendingPulses.Clear();
        ClearConveyed();
    }

    public static void EndSuppress()
    {
        if (_suppressDepth > 0) _suppressDepth--;
    }

    public static void ClearPending()
    {
        PendingPulses.Clear();
        ClearConveyed();
        PortalMovementPatch.ClearPending();
    }

    private static void ClearConveyed()
    {
        ConveyedThisTurn.Clear();
        MovedInChain.Clear();
        _conveyedTurn = -1;
    }

    public static bool Prepare() => SlideMethod != null;

    public static MethodBase TargetMethod() => SlideMethod;

    [HarmonyPriority(Priority.First)]
    public static void Prefix() => _slideDepth++;

    [HarmonyPriority(Priority.Last)]
    public static void Postfix(Block block, bool __result)
    {
        if (_slideDepth != 1 || _suppressDepth > 0 || _processingPulse) return;
        if (!__result || block == null || !block.IsPlayer) return;
        if (World.Transitioning) return;

        var pushed = new HashSet<Block>();
        foreach (Movement.Move move in Movement.moves)
        {
            if (move.block != null && !move.block.IsPlayer) pushed.Add(move.block);
        }

        PendingPulses.Enqueue(new PendingPulse { MoveCount = World.MoveCount, Pushed = pushed });
    }

    public static void Finalizer()
    {
        if (_slideDepth > 0) _slideDepth--;
    }

    public static void ProcessPendingPulse()
    {
        if (PendingPulses.Count == 0 || World.AnyBlockMoving || World.Transitioning || _suppressDepth > 0 || _processingPulse) return;

        if (RunPending(PendingPulses.Dequeue()))
            World.AnyBlockMoving = true;
    }

    private static bool ChainEnabled => Plugin.DisablePlayerOrderDelay != null && Plugin.DisablePlayerOrderDelay.Value;

    private sealed class VisualState
    {
        public Dictionary<Level, List<Phantom>> Phantoms = new Dictionary<Level, List<Phantom>>();
        public Dictionary<Block, Block[]> Entered = new Dictionary<Block, Block[]>();
    }
    private static VisualState SaveVisuals()
    {
        var state = new VisualState();
        foreach (Level level in World.levels)
            state.Phantoms[level] = new List<Phantom>(level.phantoms);
        foreach (Block block in World.blocks)
            if (block.justEnteredArray != null) state.Entered[block] = block.justEnteredArray;
        return state;
    }

    private static void RestoreVisuals(VisualState state)
    {
        foreach (KeyValuePair<Level, List<Phantom>> pair in state.Phantoms)
            pair.Key.phantoms.InsertRange(0, pair.Value);

        var movedNow = new HashSet<Block>();
        foreach (Movement.Move move in Movement.moves)
            if (move.block != null) movedNow.Add(move.block);

        foreach (KeyValuePair<Block, Block[]> pair in state.Entered)
            if (pair.Key.justEnteredArray == null && !movedNow.Contains(pair.Key))
                pair.Key.justEnteredArray = pair.Value;
    }

    public static void BeginChainStep()
    {
        if (ChainEnabled && !_chaining && !World.AnyBlockMoving) MovedInChain.Clear();
    }

    public static void RecordTurnMoves()
    {
        if (!ChainEnabled) return;
        foreach (Movement.Move move in Movement.moves)
        {
            if (move.block != null) MovedInChain.Add(move.block);
        }
    }

    public static void ChainAfterImpulse()
    {
        if (!ChainEnabled || _chaining || _processingPulse || _suppressDepth > 0) return;

        _chaining = true;
        try
        {
            for (int guard = 0; guard < 64; guard++)
            {
                if (World.Transitioning || World.Winning) break;
                bool conveyorsDone = ChainPulses();
                bool portalsDone = PortalMovementPatch.ChainPulses();
                if (!conveyorsDone || !portalsDone) break;
                if (!World.multiPlayerQueued || !NextPlayerIsFree()) break;

                int index = World.multiPlayerQueueIndex;
                VisualState saved = SaveVisuals();
                World.DoNextMultiPlayerImpulse();
                RestoreVisuals(saved);
                if (World.multiPlayerQueued && World.multiPlayerQueueIndex == index) break;
            }
        }
        catch (Exception e)
        {
            Plugin.Log?.LogWarning("[Conveyor] chained step failed: " + e.Message);
        }
        finally
        {
            _chaining = false;
        }
    }

    private static bool ChainPulses()
    {
        while (PendingPulses.Count > 0)
        {
            PendingPulse pending = PendingPulses.Peek();

            if (pending.MoveCount != _conveyedTurn)
            {
                ConveyedThisTurn.Clear();
                _conveyedTurn = pending.MoveCount;
            }

            foreach (Rider rider in CollectRiders(pending))
            {
                if (MovedInChain.Contains(rider.Block)) return false;
            }

            PendingPulses.Dequeue();
            if (RunPending(pending)) World.AnyBlockMoving = true;
            if (World.Transitioning) return false;
        }
        return true;
    }

    private static bool NextPlayerIsFree()
    {
        int dx = World.multiPlayerDX;
        int dy = World.multiPlayerDY;
        if (dx == 0 && dy == 0) return true;

        Block next = null;
        int i = 0;
        foreach (Block player in World.FindPlayerBlocks())
        {
            if (i++ == World.multiPlayerQueueIndex)
            {
                next = player;
                break;
            }
        }
        if (next == null || next.OuterLevel == null || MovedInChain.Contains(next)) return false;

        int x = next.xpos + dx;
        int y = next.ypos + dy;
        if (!next.OuterLevel.InBounds(x, y)) return false;

        Block target = next.OuterLevel.blocks[x, y];
        return target == null || ReferenceEquals(target, World.dummyBlock);
    }

    public static void FlushPendingPulses()
    {
        if (PendingPulses.Count == 0 || _processingPulse || _chaining || _suppressDepth > 0 || World.Transitioning) return;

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
        if (pending.MoveCount != _conveyedTurn)
        {
            ConveyedThisTurn.Clear();
            _conveyedTurn = pending.MoveCount;
        }

        bool nudge = Modded.Nudge;
        bool possess = Movement.Possess;
        object interloper = InterloperField?.GetValue(null);
        int moveCount = World.MoveCount;
        bool moved = false;

        try
        {
            _processingPulse = true;
            World.MoveCount = pending.MoveCount;
            moved = Pulse(pending);
            if (moved) UndoManager.CheckWinCondition();
        }
        catch (Exception e)
        {
            Plugin.Log?.LogWarning("[Conveyor] pulse failed: " + e.Message);
        }
        finally
        {
            _processingPulse = false;
            World.MoveCount = moveCount;
            Modded.Nudge = nudge;
            Movement.Possess = possess;
            InterloperField?.SetValue(null, interloper);
        }

        return moved;
    }

    private static bool Pulse(PendingPulse pending)
    {
        List<Rider> riders = CollectRiders(pending);
        if (riders.Count == 0) return false;

        bool movedAny = false;

        foreach (Rider rider in riders)
        {
            if (World.Transitioning) break;
            if (ConveyedThisTurn.Contains(rider.Block)) continue;
            if (rider.Block.OuterLevel != rider.Level || rider.Block.xpos != rider.X || rider.Block.ypos != rider.Y) continue;

            ResetAttempt();
            rider.Block.justEnteredArray = null;

            UndoManager.CurrentTurn.FromCameraFlipH = Draw.FlipH;
            UndoManager.CurrentTurn.ToCameraFlipH = Draw.FlipH;
            Modded.SyncCameraFlipV(UndoManager.CurrentTurn);

            var removed = new List<(Level, Phantom)>();
            foreach (Level level in World.levels)
            {
                for (int i = level.phantoms.Count - 1; i >= 0; i--)
                {
                    if (level.phantoms[i].block != rider.Block) continue;
                    removed.Add((level, level.phantoms[i]));
                    level.phantoms.RemoveAt(i);
                }
            }

            if (!Slide(rider.Block, rider.Dx, rider.Dy))
            {
                foreach ((Level level, Phantom phantom) in removed) level.phantoms.Add(phantom);
                continue;
            }

            foreach (Movement.Move move in Movement.moves)
            {
                if (move.block != null) ConveyedThisTurn.Add(move.block);
            }

            if (!Movement.SkipSounds)
            {
                Modded.ImpulseMovedSounds(rider.Block, UndoManager.CurrentTurn.AnimLength);
            }

            UndoManager.TurnCompleted();
            movedAny = true;
        }

        return movedAny;
    }

    private static void ResetAttempt()
    {
        if (ResetDelegate != null)
        {
            ResetDelegate();
        }
        else
        {
            Movement.moves.Clear();
            InterloperField?.SetValue(null, null);
        }

        Modded.Nudge = false;
        Movement.Possess = false;
    }

    private static List<Rider> CollectRiders(PendingPulse pending)
    {
        var riders = new List<Rider>();

        if (ConveyorDataPatch.Links.Count > 0) GateDataPatch.Refresh();

        foreach (KeyValuePair<(Level, int, int), ConveyorDir> pair in ConveyorDataPatch.TileConveyors)
        {
            (Level level, int x, int y) = pair.Key;
            if (level == null || level.blocks == null || pair.Value == ConveyorDir.None) continue;
            if (!level.InBounds(x, y)) continue;

            Block block = level.blocks[x, y];
            if (!CanRide(block) || ConveyedThisTurn.Contains(block)) continue;
            if (!ConveyorDataPatch.IsOn(level, x, y)) continue;

            (int dx, int dy) = ConveyorDataPatch.Delta(pair.Value);
            riders.Add(new Rider
            {
                Block = block,
                Level = level,
                X = x,
                Y = y,
                Dx = dx,
                Dy = dy,
                LevelIndex = World.levels.IndexOf(level),
                Lead = x * dx + y * dy
            });
        }

        riders.Sort(CompareShiftOrder);

        return ResolveConflicts(riders, pending);
    }

    private static List<Rider> ResolveConflicts(List<Rider> riders, PendingPulse pending)
    {
        var byTile = new Dictionary<(Level, int, int), List<Rider>>();
        foreach (Rider rider in riders)
        {
            GetDestination(rider, out int x, out int y);
            var key = (rider.Level, x, y);
            if (!byTile.TryGetValue(key, out List<Rider> group))
            {
                group = new List<Rider>();
                byTile[key] = group;
            }
            group.Add(rider);
        }

        var held = new HashSet<Block>();
        foreach (List<Rider> group in byTile.Values)
        {
            if (group.Count < 2) continue;

            int best = 0;
            int bestCount = 0;
            foreach (Rider rider in group)
            {
                int rank = Rank(rider.Block, pending);
                if (rank > best)
                {
                    best = rank;
                    bestCount = 1;
                }
                else if (rank == best)
                {
                    bestCount++;
                }
            }

            foreach (Rider rider in group)
            {
                if (bestCount > 1 || Rank(rider.Block, pending) < best) held.Add(rider.Block);
            }
        }

        var result = new List<Rider>(riders.Count);
        foreach (Rider rider in riders)
        {
            if (!held.Contains(rider.Block)) result.Add(rider);
        }
        return result;
    }

    private static int Rank(Block block, PendingPulse pending)
    {
        if (block.IsPlayer) return 3;
        return pending.Pushed != null && pending.Pushed.Contains(block) ? 2 : 1;
    }

    private static void GetDestination(Rider rider, out int x, out int y)
    {
        x = rider.X + rider.Dx;
        y = rider.Y + rider.Dy;
        Modded.WrapTargetPos(rider.Level, ref x, ref y);
    }

    private static int CompareShiftOrder(Rider a, Rider b)
    {
        int c = a.LevelIndex.CompareTo(b.LevelIndex);
        if (c != 0) return c;
        c = b.Lead.CompareTo(a.Lead);
        if (c != 0) return c;
        c = a.Y.CompareTo(b.Y);
        return c != 0 ? c : a.X.CompareTo(b.X);
    }

    private static bool CanRide(Block block)
    {
        if (block == null || ReferenceEquals(block, World.dummyBlock) || block.OuterLevel == null) return false;
        if (block.IsPlayer) return CarryPlayers;
        return block.SubLevel != null && !Compat.IsPinned(block);
    }

    private static bool Slide(Block block, int dx, int dy)
    {
        try
        {
            return (bool)SlideMethod.Invoke(null, new object[] { block, dx, dy });
        }
        catch (Exception e)
        {
            Movement.moves.Clear();
            Plugin.Log?.LogWarning("[Conveyor] rider slide failed: " + e.Message);
            return false;
        }
    }
}

[HarmonyPatch]
public static class ConveyorAfterAnimationPatch
{
    public static bool Prepare() => AccessTools.Method(typeof(World), "Update") != null;

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(World), "Update");

    public static void Prefix() => ConveyorMovementPatch.ProcessPendingPulse();
}

[HarmonyPatch]
public static class ConveyorChainPatch
{
    public static bool Prepare() => AccessTools.Method(typeof(World), "DoNextMultiPlayerImpulse", Type.EmptyTypes) != null;

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(World), "DoNextMultiPlayerImpulse", Type.EmptyTypes);

    [HarmonyPriority(Priority.First)]
    public static void Prefix() => ConveyorMovementPatch.BeginChainStep();

    [HarmonyPriority(Priority.Last)]
    public static void Postfix() => ConveyorMovementPatch.ChainAfterImpulse();
}

[HarmonyPatch]
public static class ConveyorTurnRecordPatch
{
    public static bool Prepare() => AccessTools.Method(typeof(UndoManager), "TurnCompleted", Type.EmptyTypes) != null;

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(UndoManager), "TurnCompleted", Type.EmptyTypes);

    [HarmonyPriority(Priority.First)]
    public static void Prefix() => ConveyorMovementPatch.RecordTurnMoves();
}

[HarmonyPatch]
public static class ConveyorImpulseFlushPatch
{
    public static bool Prepare() => AccessTools.Method(typeof(Movement), "Impulse") != null;

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(Movement), "Impulse");

    [HarmonyPriority(Priority.First)]
    public static void Prefix() => ConveyorMovementPatch.FlushPendingPulses();
}

[HarmonyPatch]
public static class ConveyorRestartGuardPatch
{
    public static bool Prepare() => AccessTools.Method(typeof(UndoManager), "RestartLevel") != null;

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(UndoManager), "RestartLevel");

    public static void Prefix() => ConveyorMovementPatch.BeginSuppress();

    public static void Finalizer() => ConveyorMovementPatch.EndSuppress();
}

[HarmonyPatch]
public static class ConveyorUndoGuardPatch
{
    public static bool Prepare() => AccessTools.Method(typeof(UndoManager), "Undo") != null;

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(UndoManager), "Undo");

    public static void Prefix() => ConveyorMovementPatch.BeginSuppress();

    public static void Finalizer() => ConveyorMovementPatch.EndSuppress();
}

[HarmonyPatch]
public static class ConveyorRedoGuardPatch
{
    public static bool Prepare() => AccessTools.Method(typeof(UndoManager), "Redo") != null;

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(UndoManager), "Redo");

    public static void Prefix() => ConveyorMovementPatch.BeginSuppress();

    public static void Finalizer() => ConveyorMovementPatch.EndSuppress();
}