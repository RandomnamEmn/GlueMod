using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace GlueMod;

[HarmonyPatch(typeof(Movement), "AttemptToSlide")]
public class GlueMovementPatch
{
    public struct BlockTemp
    {
        public Block Target;
        public bool TempFlipH, TempFlipV, TempInnerPush, JustInfEntered;
        public Block[] JustEnteredArray;
    }

    public sealed class Snapshot
    {
        public int ClaimMark;
        public int MoveCount;
        public int TurnMoveCount;
        public int TurnSwitchCount;
        public float AnimLength, CamX, CamY, CamXS, CamYS;
        public bool WentToInfZoneChanged, ToCameraFlipH, ToCameraFlipV;
        public bool CameraMovedThisTurn, Nudge, Possess;
        public object Interloper;
        public Dictionary<Level, int> PhantomCounts;
        public List<BlockTemp> Blocks;
    }

    public sealed class ForcedOrder
    {
        public Level Level;
        public object Previous;
    }

    public sealed class SlideState
    {
        public bool TopLevel;
        public List<Block> Group;
        public Snapshot Snap;
        public bool CrossLevel;
        public ForcedOrder Transfer;
        public Snapshot TransferSnap;
    }

    private struct GroupEntry
    {
        public Block Block;
        public int Dx, Dy;
    }

    private sealed class Claim
    {
        public Block Block;
        public int Dx, Dy;
        public bool Leader;
    }

    private sealed class Conflict
    {
        public Block Winner;
        public Block Loser;
    }

    private const int MaxFailures = 3;
    private const int MaxGroupSize = 256;
    private const int MaxHops = 4;
    private const int MaxDepth = 4;
    private static int _failures;
    private static bool _disabled;

    private static readonly List<Claim> _claims = new List<Claim>();

    private static readonly HashSet<Block> _snapped = new HashSet<Block>();

    private static readonly List<ForcedOrder> _forced = new List<ForcedOrder>();

    private static bool _retrying;

    private static readonly HashSet<Block> _transferTried = new HashSet<Block>();

    private static readonly FieldInfo InterloperField = AccessTools.Field(typeof(Movement), "Interloper");
    private static readonly FieldInfo LocalAttemptOrderField = Compat.Field(typeof(Level), "localAttemptOrder");
    private static readonly MethodInfo AttemptToSlideMethod = AccessTools.Method(typeof(Movement), "AttemptToSlide");

    public static bool Prepare()
    {
        Compat.Report(msg => Plugin.Log?.LogInfo(msg));
        if (AttemptToSlideMethod == null)
        {
            Plugin.Log?.LogError("[Glue] Movement.AttemptToSlide not found - glue movement disabled.");
            return false;
        }
        if (LocalAttemptOrderField == null)
            Plugin.Log?.LogInfo("[Glue] Level.localAttemptOrder: function not found - glue across references may push instead of entering.");
        return true;
    }

    public static bool Prefix(Block block, int dx, int dy, ref bool __result, out SlideState __state)
    {
        __state = null;
        if (_disabled) return true;

        try
        {
            return PrefixCore(block, dx, dy, ref __result, out __state);
        }
        catch (Exception e)
        {
            Fail("Prefix", e);
            RestoreAllForced();
            __state = null;
            return true;
        }
    }

    public static void Postfix(Block block, int dx, int dy, ref bool __result, SlideState __state)
    {
        if (__state == null || _disabled) return;

        try
        {
            PostfixCore(block, dx, dy, ref __result, __state);
        }
        catch (Exception e)
        {
            Fail("Postfix", e);
            RestoreAllForced();
            try { if (__state.Snap != null) Restore(__state.Snap); } catch { }
            __result = false;
        }
    }

    private static void Fail(string where, Exception e)
    {
        _failures++;
        Plugin.Log?.LogError($"[Glue] {where} failed ({_failures}/{MaxFailures}): {e}");
        if (_failures >= MaxFailures)
        {
            _disabled = true;
            Plugin.Log?.LogError("[Glue] Too many failures - glue movement disabled for this session.");
        }
    }

    private static bool PrefixCore(Block block, int dx, int dy, ref bool result, out SlideState state)
    {
        state = null;

        if (Movement.moves.Count == 0 && !_retrying)
        {
            RestoreAllForced();
            _claims.Clear();
            _snapped.Clear();
            state = new SlideState { TopLevel = true };
        }

        if (dx == 0 && dy == 0) return true;

        if (IsAnchored(block))
        {
            result = false;
            return false;
        }

        Claim claim = FindClaim(block);
        if (claim != null)
        {
            if (claim.Dx != dx || claim.Dy != dy)
            {
                result = false;
                return false;
            }
            return true;
        }

        if (_snapped.Contains(block)) return true;

        ForcedOrder transfer = null;
        Snapshot transferSnap = null;
        if (LocalAttemptOrderField != null && !_transferTried.Contains(block) &&
            NeedsTransferFirst(block, dx, dy, out Level transferLevel))
        {
            transferSnap = TakeSnapshot(_claims.Count);
            transfer = ForceEnter(transferLevel);
        }

        List<GroupEntry> entries = BuildGroup(block, dx, dy, _snapped);
        if (entries.Count < 2)
        {
            AttachTransfer(ref state, transfer, transferSnap);
            return true;
        }

        var group = new List<Block>(entries.Count);
        int claimMark = _claims.Count;
        foreach (GroupEntry entry in entries)
        {
            group.Add(entry.Block);
            _claims.Add(new Claim { Block = entry.Block, Dx = entry.Dx, Dy = entry.Dy, Leader = entry.Block == block });
        }

        if (state == null) state = new SlideState();
        state.Group = group;
        state.Snap = TakeSnapshot(claimMark);
        state.CrossLevel = HasCrossLevelMember(group, block.OuterLevel);
        AttachTransfer(ref state, transfer, transferSnap);

        return true;
    }

    private static void AttachTransfer(ref SlideState state, ForcedOrder transfer, Snapshot snap)
    {
        if (transfer == null) return;
        if (state == null) state = new SlideState();
        state.Transfer = transfer;
        state.TransferSnap = snap;
    }

    private static bool NeedsTransferFirst(Block block, int dx, int dy, out Level targetLevel)
    {
        targetLevel = null;
        Level level = block.OuterLevel;
        if (level == null) return false;

        int tx = block.xpos + dx;
        int ty = block.ypos + dy;
        Modded.WrapTargetPos(level, ref tx, ref ty);
        if (level.InBounds(tx, ty)) return false;

        int cdx = dx;
        int cdy = dy;
        Level current = level;
        for (int hop = 0; hop < MaxHops; hop++)
        {
            Block exit = ExitOf(current);
            if (exit == null) return false;

            if (exit.FlipH) cdx = -cdx;
            if (Modded.FlipV(exit)) cdy = -cdy;

            Level parent = exit.OuterLevel;
            int px = exit.xpos + cdx;
            int py = exit.ypos + cdy;
            Modded.WrapTargetPos(parent, ref px, ref py);
            if (parent.InBounds(px, py))
            {
                Block beyond = parent.blocks[px, py];
                if (beyond == null || beyond.SubLevel == null || beyond.SubLevel.FilledWithWalls) return false;

                bool glued = (GlueDataPatch.GetGlue(parent, exit.xpos, exit.ypos) & FromVector(cdx, cdy)) != 0 ||
                             (GlueDataPatch.GetGlue(parent, px, py) & FromVector(-cdx, -cdy)) != 0;
                if (!glued) return false;

                targetLevel = parent;
                return true;
            }

            current = parent;
        }
        return false;
    }

    private static bool SlideWithoutTransfer(Block block, int dx, int dy)
    {
        bool added = _transferTried.Add(block);
        bool previous = _retrying;
        _retrying = true;
        try
        {
            return SlideNatively(block, dx, dy);
        }
        finally
        {
            _retrying = previous;
            if (added) _transferTried.Remove(block);
        }
    }

    private static void PostfixCore(Block block, int dx, int dy, ref bool result, SlideState state)
    {
        try
        {
            if (state.Transfer != null)
            {
                Unforce(state.Transfer);
                if (!result)
                {
                    Restore(state.TransferSnap);
                    result = SlideWithoutTransfer(block, dx, dy);
                    return;
                }
            }

            if (state.Group == null) return;
            Snapshot snap = state.Snap;

            if (!result || Modded.Nudge)
            {
                ReleaseClaims(snap.ClaimMark);
                return;
            }

            Block solid = FindSolidMember(state.Group, block);
            if (solid != null && InnerPushAllowed(solid.OuterLevel))
            {
                Claim solidClaim = FindClaim(solid);
                int solidDx = solidClaim != null ? solidClaim.Dx : dx;
                int solidDy = solidClaim != null ? solidClaim.Dy : dy;

                Restore(snap);
                if (SlideAsInnerPush(solid, solidDx, solidDy))
                {
                    result = true;
                    return;
                }

                result = RetryWithSnapped(block, dx, dy, snap, state.Group);
                return;
            }

            HashSet<Block> carried = state.CrossLevel ? FindCarried(state.Group, snap.MoveCount) : new HashSet<Block>();

            if (!TryMoveRemainingMembers(state.Group, carried))
            {
                result = RetryWithSnapped(block, dx, dy, snap, state.Group);
                return;
            }

            if (state.CrossLevel && ContainerMoved(state.Group, snap.MoveCount, carried))
            {
                result = RetryWithSnapped(block, dx, dy, snap, state.Group);
                return;
            }

            Conflict conflict = FindConflict(state.Group);
            if (conflict == null) return;

            if (conflict.Loser == block)
            {
                Restore(snap);
                result = false;
            }
            else if (state.Group.Contains(conflict.Loser))
            {
                result = RetryWithSnapped(block, dx, dy, snap, new List<Block> { conflict.Loser });
            }
            else
            {
                result = RetryWithSnapped(block, dx, dy, snap, state.Group);
            }
        }
        finally
        {
            if (state.TopLevel)
            {
                RestoreAllForced();
                _claims.Clear();
                _snapped.Clear();
            }
        }
    }

    private static bool RetryWithSnapped(Block leader, int dx, int dy, Snapshot snap, IEnumerable<Block> toSnap)
    {
        Restore(snap);

        var added = new List<Block>();
        foreach (Block b in toSnap)
        {
            if (_snapped.Add(b)) added.Add(b);
        }
        if (added.Count == 0) return false;

        bool previous = _retrying;
        _retrying = true;
        try
        {
            if (SlideNatively(leader, dx, dy)) return true;
        }
        finally
        {
            _retrying = previous;
        }

        foreach (Block b in added) _snapped.Remove(b);
        return false;
    }

    private static bool TryMoveRemainingMembers(List<Block> group, HashSet<Block> carried)
    {
        foreach (Block member in group)
        {
            int index = FirstMoveIndex(member);
            if (index < 0) continue;

            DirOf(member, out int memberDx, out int memberDy);
            Movement.Move first = Movement.moves[index];
            if (first.moveType != Movement.MoveType.Slide || first.dx != memberDx || first.dy != memberDy) return false;
        }

        var groupSet = new HashSet<Block>(group);
        Level leaderLevel = group[0].OuterLevel;

        List<Block> pending = group
            .Where(m => FirstMoveIndex(m) < 0 && !carried.Contains(m))
            .OrderBy(m => m.OuterLevel == leaderLevel ? 0 : 1)
            .ThenByDescending(m => LeadingEdge(m))
            .ToList();

        foreach (Block member in pending)
        {
            if (FirstMoveIndex(member) >= 0) continue;
            if (IsAnchored(member)) return false;

            DirOf(member, out int memberDx, out int memberDy);

            bool movesIntoGroup = TargetIsGroupMember(member, memberDx, memberDy, groupSet);
            bool ordinaryBlock = member.SubLevel != null && !Compat.IsPinned(member);

            bool ok = movesIntoGroup && ordinaryBlock
                ? ResolveInternalSlide(member, memberDx, memberDy)
                : SlideMember(member, memberDx, memberDy, groupSet);
            if (!ok) return false;
        }

        return true;
    }

    private static void DirOf(Block member, out int dx, out int dy)
    {
        Claim claim = FindClaim(member);
        dx = claim != null ? claim.Dx : 0;
        dy = claim != null ? claim.Dy : 0;
    }

    private static int LeadingEdge(Block member)
    {
        DirOf(member, out int dx, out int dy);
        return member.xpos * dx + member.ypos * dy;
    }

    private static Block FindSolidMember(List<Block> group, Block leader)
    {
        foreach (Block member in group)
        {
            if (member == leader || member.IsPlayer || member == World.dummyBlock) continue;
            if (member.SubLevel == null || Compat.IsPinned(member)) return member;
        }
        return null;
    }

    private static bool InnerPushAllowed(Level level)
    {
        if (level == null) return false;
        bool? local = Compat.Get<bool?>(level, typeof(Level), "localInnerPush", null);
        return local ?? Compat.Get<bool>(null, typeof(World), "innerPushEnabled", false);
    }

    private static bool SlideAsInnerPush(Block solid, int dx, int dy)
    {
        bool previous = _retrying;
        _retrying = true;
        try
        {
            return SlideNatively(solid, dx, dy);
        }
        finally
        {
            _retrying = previous;
        }
    }

    private static bool SlideMember(Block member, int dx, int dy, HashSet<Block> groupSet)
    {
        bool nudgeBefore = Modded.Nudge;
        bool possessBefore = Movement.Possess;
        object interloperBefore = InterloperField?.GetValue(null);

        ForcedOrder forced = null;
        if (NeedsEnterFirst(member, dx, dy, groupSet, out Level target))
            forced = ForceEnter(target);

        try
        {
            return SlideNatively(member, dx, dy);
        }
        finally
        {
            Unforce(forced);
            Modded.Nudge = nudgeBefore;
            Movement.Possess = possessBefore;
            InterloperField?.SetValue(null, interloperBefore);
        }
    }

    private static bool SlideNatively(Block member, int dx, int dy)
    {
        if (AttemptToSlideMethod == null) return false;
        object result = AttemptToSlideMethod.Invoke(null, new object[] { member, dx, dy });
        return result is bool moved && moved;
    }

    private static bool TargetIsGroupMember(Block member, int dx, int dy, HashSet<Block> groupSet)
    {
        Level level = member.OuterLevel;
        if (level == null) return false;

        int tx = member.xpos + dx;
        int ty = member.ypos + dy;
        Modded.WrapTargetPos(level, ref tx, ref ty);
        if (!level.InBounds(tx, ty)) return false;

        Block atTarget = level.blocks[tx, ty];
        return atTarget != null && groupSet.Contains(atTarget);
    }

    private static bool ResolveInternalSlide(Block member, int dx, int dy)
    {
        if (member.ContainsWeight(member)) return false;

        Level level = member.OuterLevel;
        int tx = member.xpos + dx;
        int ty = member.ypos + dy;
        Modded.WrapTargetPos(level, ref tx, ref ty);

        Movement.Move entry = default(Movement.Move);
        entry.block = member;
        entry.moveType = Movement.MoveType.Slide;
        entry.fromLevel = level;
        entry.fromLevelBlock = level.GetExitBlock();
        entry.fromX = member.xpos;
        entry.fromY = member.ypos;
        entry.toLevel = level;
        entry.toLevelBlock = level.GetExitBlock();
        entry.toX = tx;
        entry.toY = ty;
        entry.dx = dx;
        entry.dy = dy;
        Movement.moves.Add(entry);

        Movement.ResolveMove(member, level, tx, ty, dx, dy);
        return true;
    }

    private static int FirstMoveIndex(Block block)
    {
        List<Movement.Move> moves = Movement.moves;
        for (int i = 0; i < moves.Count; i++)
        {
            if (moves[i].block == block) return i;
        }
        return -1;
    }

    private static bool HasCrossLevelMember(IEnumerable<Block> group, Level leaderLevel)
    {
        foreach (Block member in group)
        {
            if (member.OuterLevel != leaderLevel) return true;
        }
        return false;
    }

    private static Block ExitOf(Level level)
    {
        if (level == null || level.InfZone) return null;
        if (level.BlocksWithThisAsTheirSubLevel.Count == 0) return null;

        Block exit = level.GetExitBlock();
        if (exit == null || exit.OuterLevel == null || exit.GeneratedInf) return null;
        return exit;
    }

    private static bool IsInside(Level level, HashSet<Block> containers, int depth)
    {
        if (level == null || depth <= 0) return false;

        foreach (Block instance in level.BlocksWithThisAsTheirSubLevel)
        {
            if (containers.Contains(instance)) return true;
            if (instance.OuterLevel != null && IsInside(instance.OuterLevel, containers, depth - 1)) return true;
        }
        return false;
    }

    private static bool ContainerConflict(List<GroupEntry> group)
    {
        var members = new HashSet<Block>(group.Select(e => e.Block));
        foreach (GroupEntry entry in group)
        {
            if (IsInside(entry.Block.OuterLevel, members, MaxHops + MaxDepth)) return true;
        }
        return false;
    }

    private static HashSet<Block> FindCarried(List<Block> group, int fromIndex)
    {
        var carried = new HashSet<Block>();
        var members = new HashSet<Block>(group);
        List<Movement.Move> moves = Movement.moves;

        for (int i = fromIndex; i < moves.Count; i++)
        {
            Block mover = moves[i].block;
            if (mover == null || mover.SubLevel == null || members.Contains(mover)) continue;

            var single = new HashSet<Block> { mover };
            for (int j = 1; j < group.Count; j++)
            {
                Block member = group[j];
                if (FirstMoveIndex(member) < 0 && IsInside(member.OuterLevel, single, MaxHops + MaxDepth)) carried.Add(member);
            }
        }
        return carried;
    }

    private static bool ContainerMoved(List<Block> group, int fromIndex, HashSet<Block> carried)
    {
        var members = new HashSet<Block>(group);
        List<Movement.Move> moves = Movement.moves;

        for (int i = fromIndex; i < moves.Count; i++)
        {
            Block mover = moves[i].block;
            if (mover == null || mover.SubLevel == null || members.Contains(mover)) continue;

            var single = new HashSet<Block> { mover };
            foreach (Block member in group)
            {
                if (carried.Contains(member)) continue;
                if (IsInside(member.OuterLevel, single, MaxHops + MaxDepth)) return true;
            }
        }
        return false;
    }

    private static bool NeedsEnterFirst(Block member, int dx, int dy, HashSet<Block> groupSet, out Level targetLevel)
    {
        targetLevel = null;
        Level level = member.OuterLevel;
        if (level == null) return false;

        int tx = member.xpos + dx;
        int ty = member.ypos + dy;
        Modded.WrapTargetPos(level, ref tx, ref ty);
        if (level.InBounds(tx, ty)) return false;

        int cdx = dx;
        int cdy = dy;
        Level current = level;
        for (int hop = 0; hop < MaxHops; hop++)
        {
            Block exit = ExitOf(current);
            if (exit == null) return false;

            if (exit.FlipH) cdx = -cdx;
            if (Modded.FlipV(exit)) cdy = -cdy;

            Level parent = exit.OuterLevel;
            int px = exit.xpos + cdx;
            int py = exit.ypos + cdy;
            Modded.WrapTargetPos(parent, ref px, ref py);
            if (parent.InBounds(px, py))
            {
                Block beyond = parent.blocks[px, py];
                if (beyond == null || beyond.SubLevel == null) return false;

                foreach (Block other in groupSet)
                {
                    if (other.OuterLevel == beyond.SubLevel)
                    {
                        targetLevel = parent;
                        return true;
                    }
                }
                return false;
            }

            current = parent;
        }
        return false;
    }

    private static ForcedOrder ForceEnter(Level level)
    {
        if (LocalAttemptOrderField == null || level == null) return null;

        var forced = new ForcedOrder { Level = level, Previous = LocalAttemptOrderField.GetValue(level) };
        LocalAttemptOrderField.SetValue(level, new List<World.Attempt> { World.Attempt.Enter });
        _forced.Add(forced);
        return forced;
    }

    private static void Unforce(ForcedOrder forced)
    {
        if (forced == null) return;
        if (_forced.Remove(forced)) LocalAttemptOrderField?.SetValue(forced.Level, forced.Previous);
    }

    private static void RestoreAllForced()
    {
        for (int i = _forced.Count - 1; i >= 0; i--) Unforce(_forced[i]);
    }

    private static int Rank(Block block)
    {
        if (block.IsPlayer) return 3;
        Claim claim = FindClaim(block);
        if (claim == null) return 0;
        return claim.Leader ? 2 : 1;
    }

    private static Conflict FindConflict(List<Block> group)
    {
        List<Movement.Move> moves = Movement.moves;

        var lastIndex = new Dictionary<Block, int>();
        var order = new List<Block>();
        for (int i = 0; i < moves.Count; i++)
        {
            Block mover = moves[i].block;
            if (mover == null) continue;
            if (!lastIndex.ContainsKey(mover)) order.Add(mover);
            lastIndex[mover] = i;
        }

        var byTile = new Dictionary<(Level, int, int), List<Block>>();
        var tiles = new List<(Level, int, int)>();
        foreach (Block mover in order)
        {
            Movement.Move last = moves[lastIndex[mover]];
            if (last.toLevel == null) continue;

            var tile = (last.toLevel, last.toX, last.toY);
            if (!byTile.TryGetValue(tile, out List<Block> occupants))
            {
                occupants = new List<Block>();
                byTile[tile] = occupants;
                tiles.Add(tile);
            }
            occupants.Add(mover);
        }

        var members = new HashSet<Block>(group);
        foreach (var tile in tiles)
        {
            List<Block> occupants = byTile[tile];
            if (occupants.Count < 2 || !occupants.Any(o => members.Contains(o))) continue;

            occupants.Sort((a, b) =>
            {
                int byRank = Rank(b).CompareTo(Rank(a));
                return byRank != 0 ? byRank : lastIndex[a].CompareTo(lastIndex[b]);
            });

            return new Conflict { Winner = occupants[0], Loser = occupants[occupants.Count - 1] };
        }

        return null;
    }

    private static Claim FindClaim(Block block)
    {
        for (int i = _claims.Count - 1; i >= 0; i--)
        {
            if (_claims[i].Block == block) return _claims[i];
        }
        return null;
    }

    private static void ReleaseClaims(int mark)
    {
        if (_claims.Count > mark) _claims.RemoveRange(mark, _claims.Count - mark);
    }

    private static Snapshot TakeSnapshot(int claimMark)
    {
        UndoManager.Turn turn = UndoManager.CurrentTurn;
        var snap = new Snapshot
        {
            ClaimMark = claimMark,
            MoveCount = Movement.moves.Count,
            TurnMoveCount = turn.moves.Count,
            TurnSwitchCount = turn.playerSwitches.Count,
            AnimLength = turn.AnimLength,
            CamX = turn.CamX,
            CamY = turn.CamY,
            CamXS = turn.CamXS,
            CamYS = turn.CamYS,
            WentToInfZoneChanged = turn.WentToInfZoneChanged,
            ToCameraFlipH = turn.ToCameraFlipH,
            ToCameraFlipV = Modded.ToCameraFlipV(turn),
            CameraMovedThisTurn = Draw.CameraMovedThisTurn,
            Nudge = Modded.Nudge,
            Possess = Movement.Possess,
            Interloper = InterloperField?.GetValue(null),
            PhantomCounts = new Dictionary<Level, int>(),
            Blocks = new List<BlockTemp>(World.blocks.Count)
        };

        foreach (Level level in World.levels) snap.PhantomCounts[level] = level.phantoms.Count;

        foreach (Block b in World.blocks)
        {
            snap.Blocks.Add(new BlockTemp
            {
                Target = b,
                TempFlipH = b.TempFlipH,
                TempFlipV = Modded.TempFlipV(b),
                TempInnerPush = b.TempInnerPush,
                JustInfEntered = b.justInfEntered,
                JustEnteredArray = b.justEnteredArray
            });
        }

        return snap;
    }

    private static void Restore(Snapshot snap)
    {
        if (Movement.moves.Count > snap.MoveCount)
            Movement.moves.RemoveRange(snap.MoveCount, Movement.moves.Count - snap.MoveCount);

        UndoManager.Turn turn = UndoManager.CurrentTurn;
        if (turn.moves.Count > snap.TurnMoveCount)
            turn.moves.RemoveRange(snap.TurnMoveCount, turn.moves.Count - snap.TurnMoveCount);
        if (turn.playerSwitches.Count > snap.TurnSwitchCount)
            turn.playerSwitches.RemoveRange(snap.TurnSwitchCount, turn.playerSwitches.Count - snap.TurnSwitchCount);

        turn.AnimLength = snap.AnimLength;
        turn.CamX = snap.CamX;
        turn.CamY = snap.CamY;
        turn.CamXS = snap.CamXS;
        turn.CamYS = snap.CamYS;
        turn.WentToInfZoneChanged = snap.WentToInfZoneChanged;
        turn.ToCameraFlipH = snap.ToCameraFlipH;
        Modded.SetToCameraFlipV(turn, snap.ToCameraFlipV);

        Draw.CameraMovedThisTurn = snap.CameraMovedThisTurn;
        Modded.Nudge = snap.Nudge;
        Movement.Possess = snap.Possess;
        InterloperField?.SetValue(null, snap.Interloper);

        foreach (Level level in World.levels)
        {
            if (snap.PhantomCounts.TryGetValue(level, out int count))
            {
                if (level.phantoms.Count > count)
                    level.phantoms.RemoveRange(count, level.phantoms.Count - count);
            }
            else
            {
                level.phantoms.Clear();
            }
        }

        foreach (BlockTemp t in snap.Blocks)
        {
            t.Target.TempFlipH = t.TempFlipH;
            Modded.SetTempFlipV(t.Target, t.TempFlipV);
            t.Target.TempInnerPush = t.TempInnerPush;
            t.Target.justInfEntered = t.JustInfEntered;
            t.Target.justEnteredArray = t.JustEnteredArray;
        }

        ReleaseClaims(snap.ClaimMark);
    }

    private static bool IsAnchored(Block block)
    {
        return block != null && (IsStuckToFloor(block) || IsStuckToWall(block));
    }

    private static bool IsStuckToWall(Block block)
    {
        Level level = block.OuterLevel;
        if (level == null) return false;
        int x = block.xpos;
        int y = block.ypos;

        if (IsBondedToWall(level, x, y, x, y + 1, GlueDir.Up, GlueDir.Down)) return true;
        if (IsBondedToWall(level, x, y, x, y - 1, GlueDir.Down, GlueDir.Up)) return true;
        if (IsBondedToWall(level, x, y, x - 1, y, GlueDir.Left, GlueDir.Right)) return true;
        if (IsBondedToWall(level, x, y, x + 1, y, GlueDir.Right, GlueDir.Left)) return true;
        return false;
    }

    private const GlueDir AnyDirection = GlueDir.Up | GlueDir.Down | GlueDir.Left | GlueDir.Right;

    private static bool IsBondedToWall(Level level, int bx, int by, int wx, int wy, GlueDir blockDir, GlueDir wallDir)
    {
        if (!level.InBounds(wx, wy)) return false;

        GlueDataPatch.TileGlues.TryGetValue((level, wx, wy), out GlueDir wallGlue);
        GlueDir blockGlue = GlueDataPatch.GetGlue(level, bx, by);

        bool tileHasWallGlue = (wallGlue & AnyDirection) != 0;

        return (wallGlue & wallDir) != 0 ||
               (level.blocks[wx, wy] == null && (blockGlue & blockDir) != 0 && tileHasWallGlue);
    }

    private static bool IsStuckToFloor(Block block)
    {
        Level level = block.OuterLevel;
        if (level == null) return false;
        GlueDir glue = GlueDataPatch.GetGlue(level, block.xpos, block.ypos);
        return (glue & GlueDir.Floor) != 0;
    }

    private static readonly GlueDir[] Directions = { GlueDir.Up, GlueDir.Down, GlueDir.Left, GlueDir.Right };

    private static void Vector(GlueDir dir, out int vx, out int vy)
    {
        vx = dir == GlueDir.Right ? 1 : dir == GlueDir.Left ? -1 : 0;
        vy = dir == GlueDir.Up ? 1 : dir == GlueDir.Down ? -1 : 0;
    }

    private static GlueDir FromVector(int vx, int vy)
    {
        if (vx > 0) return GlueDir.Right;
        if (vx < 0) return GlueDir.Left;
        return vy > 0 ? GlueDir.Up : GlueDir.Down;
    }

    private static GlueDir Opposite(GlueDir dir)
    {
        return dir == GlueDir.Up ? GlueDir.Down
             : dir == GlueDir.Down ? GlueDir.Up
             : dir == GlueDir.Left ? GlueDir.Right
             : GlueDir.Left;
    }

    public static List<Block> GetGluedGroup(Block block)
    {
        return BuildGroup(block, 1, 0, null).Select(e => e.Block).ToList();
    }

    private static List<GroupEntry> BuildGroup(Block leader, int dx, int dy, HashSet<Block> skip)
    {
        List<GroupEntry> group = Traverse(leader, dx, dy, skip, true);

        if (group.Count > 1 &&
            HasCrossLevelMember(group.Select(e => e.Block), leader.OuterLevel) &&
            ContainerConflict(group))
        {
            group = Traverse(leader, dx, dy, skip, false);
        }
        return group;
    }

    private static List<GroupEntry> Traverse(Block leader, int dx, int dy, HashSet<Block> skip, bool cross)
    {
        var result = new List<GroupEntry>();
        var visited = new HashSet<Block> { leader };
        var queue = new Queue<GroupEntry>();
        queue.Enqueue(new GroupEntry { Block = leader, Dx = dx, Dy = dy });
        var neighbors = new List<GroupEntry>();

        while (queue.Count > 0)
        {
            GroupEntry current = queue.Dequeue();
            result.Add(current);
            if (result.Count >= MaxGroupSize) break;

            neighbors.Clear();
            CollectNeighbors(current, cross, neighbors);
            foreach (GroupEntry neighbor in neighbors)
            {
                if (neighbor.Block == null) continue;
                if (skip != null && skip.Contains(neighbor.Block)) continue;
                if (visited.Add(neighbor.Block)) queue.Enqueue(neighbor);
            }
        }
        return result;
    }

    private static void CollectNeighbors(GroupEntry current, bool cross, List<GroupEntry> output)
    {
        Block block = current.Block;
        Level level = block.OuterLevel;
        if (level == null) return;

        GlueDir ownGlue = GlueDataPatch.GetGlue(level, block.xpos, block.ypos);

        foreach (GlueDir dir in Directions)
        {
            Vector(dir, out int vx, out int vy);

            int nx = block.xpos + vx;
            int ny = block.ypos + vy;
            Modded.WrapTargetPos(level, ref nx, ref ny);
            if (level.InBounds(nx, ny))
            {
                Block neighbor = level.blocks[nx, ny];
                if (neighbor == null || neighbor == block) continue;

                GlueDir neighborGlue = GlueDataPatch.GetGlue(level, nx, ny);
                if ((ownGlue & dir) != 0 || (neighborGlue & Opposite(dir)) != 0)
                    output.Add(new GroupEntry { Block = neighbor, Dx = current.Dx, Dy = current.Dy });

                if (cross && neighbor.SubLevel != null)
                    CollectBeyond(neighbor, vx, vy, current.Dx, current.Dy, 0.0, 1.0, vx != 0, dir, ownGlue, false, false, false, 0, output);
                continue;
            }

            if (cross) CollectAcross(current, dir, vx, vy, ownGlue, output);
        }
    }

    private static void CollectAcross(GroupEntry current, GlueDir dir, int vx, int vy, GlueDir ownGlue, List<GroupEntry> output)
    {
        Block block = current.Block;
        Level level = block.OuterLevel;

        bool horizontal = vx != 0;
        double size = horizontal ? level.height : level.width;
        double index = horizontal ? block.ypos : block.xpos;
        double lo = index / size;
        double hi = (index + 1.0) / size;

        int cvx = vx, cvy = vy;
        int cdx = current.Dx, cdy = current.Dy;
        Level currentLevel = level;

        for (int hop = 0; hop < MaxHops; hop++)
        {
            Block exit = ExitOf(currentLevel);
            if (exit == null) return;

            if (exit.FlipH) { cvx = -cvx; cdx = -cdx; }
            if (Modded.FlipV(exit)) { cvy = -cvy; cdy = -cdy; }
            bool mirrorsSpan = horizontal ? Modded.FlipV(exit) : exit.FlipH;
            if (mirrorsSpan)
            {
                double old = lo;
                lo = 1.0 - hi;
                hi = 1.0 - old;
            }

            Level parent = exit.OuterLevel;
            GlueDir exitGlue = GlueDataPatch.GetGlue(parent, exit.xpos, exit.ypos);
            if ((exitGlue & FromVector(cvx, cvy)) != 0) ownGlue |= dir;

            int px = exit.xpos + cvx;
            int py = exit.ypos + cvy;
            Modded.WrapTargetPos(parent, ref px, ref py);
            if (parent.InBounds(px, py))
            {
                CollectBeyond(parent.blocks[px, py], cvx, cvy, cdx, cdy, lo, hi, horizontal, dir, ownGlue, true, true, true, 0, output);
                return;
            }

            double parentSize = horizontal ? parent.height : parent.width;
            double parentBase = horizontal ? exit.ypos : exit.xpos;
            lo = (parentBase + lo) / parentSize;
            hi = (parentBase + hi) / parentSize;
            currentLevel = parent;
        }
    }

    private static void CollectBeyond(Block n, int vx, int vy, int cdx, int cdy, double lo, double hi, bool horizontal,
                                      GlueDir sourceDir, GlueDir sourceGlue, bool sourceCounts, bool addSelf, bool inherit, int depth,
                                      List<GroupEntry> output)
    {
        if (n == null) return;

        GlueDir nGlue = GlueDataPatch.GetGlue(n.OuterLevel, n.xpos, n.ypos);
        GlueDir towardSource = FromVector(-vx, -vy);
        if (inherit && (nGlue & towardSource) != 0)
        {
            sourceGlue |= sourceDir;
            sourceCounts = true;
        }

        bool touchedInside = false;
        Level sub = n.SubLevel;

        if (sub != null && !sub.FilledWithWalls && depth < MaxDepth && sub.width > 0 && sub.height > 0)
        {
            int svx = vx, svy = vy, sdx = cdx, sdy = cdy;
            if (n.FlipH) { svx = -svx; sdx = -sdx; }
            if (Modded.FlipV(n)) { svy = -svy; sdy = -sdy; }
            bool mirrorsSpan = horizontal ? Modded.FlipV(n) : n.FlipH;
            double a = mirrorsSpan ? 1.0 - hi : lo;
            double b = mirrorsSpan ? 1.0 - lo : hi;

            int count = horizontal ? sub.height : sub.width;
            for (int k = 0; k < count; k++)
            {
                double segLo = Math.Max(a, k / (double)count);
                double segHi = Math.Min(b, (k + 1) / (double)count);
                if (segHi - segLo <= 1e-6) continue;

                int cx = horizontal ? (svx > 0 ? 0 : sub.width - 1) : k;
                int cy = horizontal ? k : (svy > 0 ? 0 : sub.height - 1);
                Block inner = sub.blocks[cx, cy];
                if (inner == null) continue;

                touchedInside = true;
                CollectBeyond(inner, svx, svy, sdx, sdy, segLo * count - k, segHi * count - k, horizontal,
                              sourceDir, sourceGlue, sourceCounts, true, inherit, depth + 1, output);
            }
        }

        if (touchedInside || !addSelf) return;

        if (n.SubLevel == null && !n.IsPlayer) return;

        bool bonded = (sourceCounts && (sourceGlue & sourceDir) != 0) || (nGlue & towardSource) != 0;
        if (bonded) output.Add(new GroupEntry { Block = n, Dx = cdx, Dy = cdy });
    }
}

internal static class GlueTransfer
{
    public static void MirrorForFlips(UndoManager.Turn turn)
    {
        if (turn == null || turn.moves == null) return;

        foreach (UndoManager.Move move in turn.moves)
        {
            if (move.block == null) continue;

            bool flippedH = move.toFlipH != move.fromFlipH;
            bool flippedV = Modded.MoveToFlipV(move) != Modded.MoveFromFlipV(move);
            if (!flippedH && !flippedV) continue;

            if (!GlueDataPatch.BlockGlues.TryGetValue(move.block, out GlueDir glue)) continue;

            if (flippedH) glue = GlueShapes.MirrorHorizontal(glue);
            if (flippedV) glue = GlueShapes.MirrorVertical(glue);
            GlueDataPatch.BlockGlues[move.block] = glue;
        }
    }
}

[HarmonyPatch]
public class GlueTransferRedoPatch
{
    public static bool Prepare()
    {
        return AccessTools.Method(typeof(UndoManager), "DoRedo") != null;
    }

    public static MethodBase TargetMethod()
    {
        return AccessTools.Method(typeof(UndoManager), "DoRedo");
    }

    public static void Postfix(UndoManager.Turn t)
    {
        try { GlueTransfer.MirrorForFlips(t); }
        catch (Exception e) { Plugin.Log?.LogError($"[Glue] Glue transfer (apply) failed: {e}"); }
    }
}

[HarmonyPatch]
public class GlueTransferUndoPatch
{
    public static bool Prepare()
    {
        return AccessTools.Method(typeof(UndoManager), "DoUndo") != null;
    }

    public static MethodBase TargetMethod()
    {
        return AccessTools.Method(typeof(UndoManager), "DoUndo");
    }

    public static void Postfix(UndoManager.Turn t)
    {
        try { GlueTransfer.MirrorForFlips(t); }
        catch (Exception e) { Plugin.Log?.LogError($"[Glue] Glue transfer (undo) failed: {e}"); }
    }
}