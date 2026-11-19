using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using FMODUnity;
using HarmonyLib;
using UnityEngine;

namespace GlueMod;

[HarmonyPatch]
public static class PortalMovementPatch
{
    public static bool TeleportPlayers = true;

    private const float TeleportAnimLength = 0.15f;
    private const float ZoomAnimLength = 0.25f;
    private const int MaxFlipHops = 16;

    private struct Traveler
    {
        public Block Block;
        public PortalInfo Entry;
        public PortalInfo Exit;
        public bool NullRef;
    }

    private static readonly MethodInfo SlideMethod = AccessTools.Method(typeof(Movement), "AttemptToSlide");
    private static readonly Queue<int> PendingTurns = new Queue<int>();
    private static readonly HashSet<Block> TeleportedThisTurn = new HashSet<Block>();
    private static readonly HashSet<Block> RootBlocks = new HashSet<Block>();

    internal static readonly Dictionary<Block, float[]> Eyes = new Dictionary<Block, float[]>();

    internal static bool Flushing;

    private static int _gateSignature;
    private static bool _gateSeen;

    private static int _slideDepth;
    private static int _suppressDepth;
    private static int _teleportTurn = -1;

    public static void BeginSuppress()
    {
        _suppressDepth++;
        ClearPending();
    }

    public static void EndSuppress()
    {
        if (_suppressDepth > 0) _suppressDepth--;
    }

    public static void ClearPending()
    {
        PendingTurns.Clear();
        TeleportedThisTurn.Clear();
        _gateSeen = false;
        Eyes.Clear();
        _teleportTurn = -1;
        PortalAudio.Clear();
    }

    public static bool Prepare()
    {
        GateDataPatch.ButtonToggled -= OnButtonToggled;
        GateDataPatch.ButtonToggled += OnButtonToggled;
        return SlideMethod != null;
    }

    private static void OnButtonToggled(GateButton button, bool pressed)
    {
        if (_suppressDepth > 0 || PortalDataPatch.TilePortals.Count == 0) return;

        int turn = World.MoveCount;
        if (!PendingTurns.Contains(turn)) PendingTurns.Enqueue(turn);
    }

    public static MethodBase TargetMethod() => SlideMethod;

    [HarmonyPriority(Priority.First)]
    public static void Prefix() => _slideDepth++;

    [HarmonyPriority(Priority.Last)]
    public static void Postfix(int dx, int dy, bool __result)
    {
        if (_slideDepth != 1 || _suppressDepth > 0 || !__result || World.Transitioning) return;
        if (PortalDataPatch.TilePortals.Count == 0) return;
        if ((dx != 0 || dy != 0) && Modded.Nudge) return;

        int turn = World.MoveCount;
        if (!PendingTurns.Contains(turn)) PendingTurns.Enqueue(turn);
    }

    public static void Finalizer()
    {
        if (_slideDepth > 0) _slideDepth--;
    }

    private static void CheckGateChange()
    {
        if (GateDataPatch.Boxes.Count == 0 || PortalDataPatch.TilePortals.Count == 0) return;
        if (World.AnyBlockMoving || World.Transitioning || _suppressDepth > 0) return;

        GateDataPatch.Refresh();

        int signature = 17;
        foreach (GateBox box in GateDataPatch.Boxes.Values)
        {
            if (box != null) signature = signature * 31 + (box.Open ? 2 : 1);
        }

        bool changed = _gateSeen && signature != _gateSignature;
        _gateSignature = signature;
        _gateSeen = true;
        if (!changed) return;

        int turn = World.MoveCount;
        if (!PendingTurns.Contains(turn)) PendingTurns.Enqueue(turn);
    }

    public static void ProcessPendingPulse()
    {
        CheckGateChange();
        if (PendingTurns.Count == 0 || World.AnyBlockMoving || World.Transitioning || _suppressDepth > 0) return;

        if (RunPending(PendingTurns.Dequeue()))
            World.AnyBlockMoving = true;
    }

    public static void FlushPendingPulses()
    {
        if (PendingTurns.Count == 0 || _suppressDepth > 0 || World.Transitioning || ConveyorMovementPatch.Chaining) return;

        bool prevSkip = Movement.SkipSounds;
        Movement.SkipSounds = true;
        Flushing = true;
        bool any = false;
        try
        {
            while (PendingTurns.Count > 0)
                any |= RunPending(PendingTurns.Dequeue());
        }
        finally
        {
            Movement.SkipSounds = prevSkip;
            Flushing = false;
        }

        if (any) UndoManager.StopAnimations();
    }

    internal static bool ChainPulses()
    {
        while (PendingTurns.Count > 0)
        {
            if (World.Transitioning) return false;

            int turn = PendingTurns.Peek();
            if (turn != _teleportTurn)
            {
                TeleportedThisTurn.Clear();
                _teleportTurn = turn;
            }

            foreach (Traveler t in Collect())
            {
                if (ConveyorMovementPatch.MovedThisChain(t.Block)) return false;
            }

            if (RunPending(PendingTurns.Dequeue())) World.AnyBlockMoving = true;
        }
        return true;
    }

    private static bool RunPending(int turn)
    {
        int moveCount = World.MoveCount;
        try
        {
            World.MoveCount = turn;
            return Teleport(turn);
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

    private static bool Teleport(int turn)
    {
        if (turn != _teleportTurn)
        {
            TeleportedThisTurn.Clear();
            _teleportTurn = turn;
        }

        List<Traveler> travelers = Collect();
        DropBlocked(travelers);
        if (travelers.Count == 0) return false;

        Block follow = World.FindPlayerBlock();
        bool camFlipH = false;
        bool camFlipV = false;
        bool zoom = false;
        float zoomXS = 1f;
        float zoomYS = 1f;
        float zoomX = 0f;
        float zoomY = 0f;
        var moves = new List<UndoManager.Move>(travelers.Count);

        foreach (Traveler t in travelers)
        {
            Block block = t.Block;
            if (block.IsPlayer) Eyes[block] = new[] { block.eyeXOffset, block.eyeYOffset, block.eyeXOffsetTo, block.eyeYOffsetTo, Time.unscaledTime + ZoomAnimLength + 0.05f };

            Flips(t.Entry.Level, out bool fromH, out bool fromV);
            Flips(t.Exit.Level, out bool toH, out bool toV);
            bool deltaH = fromH != toH;
            bool deltaV = fromV != toV;

            var move = new UndoManager.Move
            {
                block = block,
                fromLevel = t.Entry.Level,
                fromX = t.Entry.X,
                fromY = t.Entry.Y,
                fromFlipH = block.FlipH,
                toLevel = t.Exit.Level,
                toX = t.Exit.X,
                toY = t.Exit.Y,
                toFlipH = block.FlipH != deltaH,
                dx = 0,
                dy = 0,
                AnimXScale = 1f,
                AnimYScale = 1f,
                MovedSinceRestart = block.MovedSinceRestart
            };
            bool blockFlipV = Modded.FlipV(block);
            Modded.SetMoveFlipV(ref move, blockFlipV, blockFlipV != deltaV);
            moves.Add(move);

            if (block == follow)
            {
                camFlipH = deltaH;
                camFlipV = deltaV;

                int fromDepth = Depth(t.Entry.Level);
                int toDepth = Depth(t.Exit.Level);
                if (fromDepth != toDepth)
                    zoom = TryZoom(block, t.Entry.Level, t.Exit.Level, toDepth > fromDepth, out zoomXS, out zoomYS, out zoomX, out zoomY);
            }
        }

        UndoManager.Turn current = UndoManager.CurrentTurn;
        int start = current.moves.Count;
        try
        {
            foreach (UndoManager.Move move in moves) UndoManager.RegisterMove(move);
            UndoManager.RegisterAnimLength(zoom ? ZoomAnimLength : TeleportAnimLength);
            if (zoom)
            {
                current.CamX = zoomX;
                current.CamY = zoomY;
                current.CamXS = zoomXS;
                current.CamYS = zoomYS;
                Draw.CameraMovedThisTurn = true;
            }
            current.FromCameraFlipH = Draw.FlipH;
            current.ToCameraFlipH = Draw.FlipH != camFlipH;
            Modded.SyncCameraFlipV(current, camFlipV);
            UndoManager.TurnCompleted();
        }
        catch
        {
            if (ReferenceEquals(UndoManager.CurrentTurn, current) && current.moves.Count > start)
                current.moves.RemoveRange(start, current.moves.Count - start);
            throw;
        }

        foreach (Traveler t in travelers)
        {
            TeleportedThisTurn.Add(t.Block);
            PortalAudio.Teleported(t.Entry, t.Exit, t.NullRef);
        }

        UndoManager.CheckWinCondition();
        return true;
    }

    private static List<Traveler> Collect()
    {
        PortalDataPatch.EnsureBuilt();

        var travelers = new List<Traveler>();
        foreach (PortalInfo entry in PortalDataPatch.TilePortals.Values)
        {
            Level level = entry.Level;
            if (level == null || !level.InBounds(entry.X, entry.Y)) continue;

            Block block = level.blocks[entry.X, entry.Y];
            if (!CanTeleport(block) || TeleportedThisTurn.Contains(block)) continue;
            if (!PortalDataPatch.TryGetExit(level, entry.X, entry.Y, out PortalInfo exit)) continue;

            bool nullRef = false;
            if (block.IsPlayer && Compat.Has(typeof(Level), "nullRefBlock") && IsBanished(exit.Level))
            {
                exit = NullRefLanding(exit);
                if (exit == null) continue;
                nullRef = true;
            }

            travelers.Add(new Traveler { Block = block, Entry = entry, Exit = exit, NullRef = nullRef });
        }

        travelers.Sort((a, b) => a.Entry.Sequence.CompareTo(b.Entry.Sequence));
        return travelers;
    }

    private static void DropBlocked(List<Traveler> travelers)
    {
        bool changed = true;
        while (changed && travelers.Count > 0)
        {
            changed = false;

            var leaving = new HashSet<Block>();
            foreach (Traveler t in travelers) leaving.Add(t.Block);

            for (int i = travelers.Count - 1; i >= 0; i--)
            {
                if (CanLand(travelers[i].Exit, leaving)) continue;
                travelers.RemoveAt(i);
                changed = true;
            }
        }
    }

    private static bool CanLand(PortalInfo exit, HashSet<Block> leaving)
    {
        Level level = exit.Level;
        if (level == null || !level.InBounds(exit.X, exit.Y)) return false;
        if (GateDataPatch.IsBlocked(level, exit.X, exit.Y)) return false;

        Block at = level.blocks[exit.X, exit.Y];
        return at == null || ReferenceEquals(at, World.dummyBlock) || leaving.Contains(at);
    }

    private static bool CanTeleport(Block block)
    {
        if (block == null || ReferenceEquals(block, World.dummyBlock) || block.OuterLevel == null) return false;
        if (block.IsPlayer) return TeleportPlayers;
        return block.SubLevel != null && !Compat.IsPinned(block);
    }

    internal static void SnapshotRoots()
    {
        RootBlocks.Clear();

        foreach (Block block in World.blocks)
        {
            if (block != null && block.OuterLevel == null && !ReferenceEquals(block, World.dummyBlock)) RootBlocks.Add(block);
        }
    }

    private static bool IsBanished(Level level)
    {
        if (level == null || level.InfZone || RootBlocks.Count == 0) return false;

        Block exit = level.GetExitBlock();
        if (exit == null || ReferenceEquals(exit, World.dummyBlock) || exit.OuterLevel != null) return false;
        if (RootBlocks.Contains(exit)) return false;

        return true;
    }

    private static PortalInfo NullRefLanding(PortalInfo exit)
    {
        Level zone = Compat.EnsureNullRefBlock(exit.Level)?.SubLevel;
        if (zone == null) return null;

        return new PortalInfo
        {
            Level = zone,
            X = zone.width / 2,
            Y = zone.height / 2,
            Id = exit.Id,
            Order = exit.Order,
            Sequence = exit.Sequence,
            H = exit.H,
            S = exit.S,
            V = exit.V
        };
    }

    private static Block ExitOf(Level level)
    {
        if (level == null || level.InfZone) return null;
        if (level.BlocksWithThisAsTheirSubLevel.Count == 0) return null;

        Block exit = level.GetExitBlock();
        if (exit == null || exit.OuterLevel == null || exit.GeneratedInf) return null;
        return exit;
    }

    private static Block FindLink(Level container, Level inner)
    {
        if (container == null || container.blocks == null) return null;

        for (int y = 0; y < container.height; y++)
        {
            for (int x = 0; x < container.width; x++)
            {
                Block block = container.blocks[x, y];
                if (block != null && !ReferenceEquals(block, World.dummyBlock) && block.SubLevel == inner) return block;
            }
        }
        return null;
    }

    private static bool TryZoom(Block player, Level from, Level to, bool deeper, out float xs, out float ys, out float x, out float y)
    {
        xs = 1f;
        ys = 1f;
        x = 0f;
        y = 0f;
        if (player == null || from == null || to == null) return false;

        Block link = deeper ? FindLink(from, to) : FindLink(to, from);
        if (link == null)
        {
            if (deeper)
            {
                xs = 1f / from.width;
                ys = 1f / from.height;
            }
            else
            {
                xs = to.width;
                ys = to.height;
            }
            return true;
        }

        var move = new Movement.Move
        {
            block = player,
            moveType = deeper ? Movement.MoveType.Enter : Movement.MoveType.Exit,
            fromLevel = from,
            toLevel = to,
            fromLevelBlock = deeper ? null : link,
            toLevelBlock = deeper ? link : null,
            infEnterNum = -1,
            infExitNum = -1
        };

        var saved = new List<Movement.Move>(Movement.moves);
        Movement.moves.Clear();
        Movement.moves.Add(move);
        try
        {
            Projection.ComputeProjectionParent(player, out xs, out ys, out x, out y);
        }
        finally
        {
            Movement.moves.Clear();
            Movement.moves.AddRange(saved);
        }
        return true;
    }

    internal static int Depth(Level level)
    {
        int depth = 0;
        for (int hop = 0; hop < MaxFlipHops && level != null; hop++)
        {
            Block exit = ExitOf(level);
            if (exit == null) break;

            depth++;
            level = exit.OuterLevel;
        }
        return depth;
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
            if (Modded.FlipV(exit)) flipV = !flipV;
            level = exit.OuterLevel;
        }
    }
}

[HarmonyPatch]
public static class PortalBumpFixPatch
{
    public static bool Prepare() => AccessTools.Method(typeof(Block), "UpdateAnimation") != null;

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(Block), "UpdateAnimation");

    public static void Prefix(Block __instance, bool increment)
    {
        if (!__instance.Moving || !__instance.IsPlayer) return;
        if (__instance.DrawXOffsetStart != 0f || __instance.DrawYOffsetStart != 0f) return;
        if (__instance.Anim != Block.AnimType.NORMAL && __instance.Anim != Block.AnimType.ENTER_EXIT && __instance.Anim != Block.AnimType.JUMP_OUT) return;

        float next = __instance.AnimT + (increment ? Time.deltaTime : 0f);
        if (next > __instance.AnimLength) __instance.Anim = Block.AnimType.STILL;
    }
}

[HarmonyPatch]
public static class PortalEyePatch
{
    public static bool Prepare() => AccessTools.Method(typeof(Block), "UpdateAnimation") != null;

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(Block), "UpdateAnimation");

    [HarmonyPriority(Priority.Last)]
    public static void Postfix(Block __instance)
    {
        if (!PortalMovementPatch.Eyes.TryGetValue(__instance, out float[] e)) return;

        bool realMove = __instance.DrawXOffsetStart != 0f || __instance.DrawYOffsetStart != 0f;
        if (!__instance.Moving || realMove || Time.unscaledTime > e[4])
        {
            PortalMovementPatch.Eyes.Remove(__instance);
            return;
        }

        __instance.eyeXOffset = e[0];
        __instance.eyeYOffset = e[1];
        __instance.eyeXOffsetTo = e[2];
        __instance.eyeYOffsetTo = e[3];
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

[HarmonyPatch]
public class PortalAudioTickPatch
{
    public static bool Prepare()
    {
        bool found = AccessTools.Method(typeof(World), "Update") != null;
        PortalAudio.Scheduling = found;
        return found;
    }

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(World), "Update");

    public static void Prefix() => PortalAudio.Tick();
}

internal static class PortalAudio
{
    public static bool Enabled = true;
    public static bool Scheduling;

    private const string SfxBus = "bus:/SFXSettingsMenu";
    private const float Volume = 1f;
    private const float TargetPeak = 0.2f;
    private const float FadeInSeconds = 0.004f;
    private const float FadeOutSeconds = 0.02f;
    private const float Cooldown = 0.05f;
    private const float StartDelay = 0.05f;
    private const int MaxErrors = 5;
    private const int EnterBase = 1;
    private const int ExitBase = 4;
    private const int InvalidBase = 7;
    private const int Variants = 3;

    private enum Cue { Normal = 0, Enter1 = 1, Enter2 = 2, Enter3 = 3, Exit1 = 4, Exit2 = 5, Exit3 = 6, Invalid1 = 7, Invalid2 = 8, Invalid3 = 9 }

    private struct Scheduled
    {
        public Cue Cue;
        public float Due;
    }

    private static readonly string[] Files =
    {
        "PortalNormal.ogg",
        "PortalEnter1.ogg",
        "PortalEnter2.ogg",
        "PortalEnter3.ogg",
        "PortalExit1.ogg",
        "PortalExit2.ogg",
        "PortalExit3.ogg",
        "PortalInvalid1.ogg",
        "PortalInvalid2.ogg",
        "PortalInvalid3.ogg"
    };

    private static readonly List<Scheduled> Pending = new List<Scheduled>();
    private static readonly FMOD.Sound[] Sounds = new FMOD.Sound[Files.Length];
    private static readonly bool[] Loaded = new bool[Files.Length];
    private static readonly bool[] Failed = new bool[Files.Length];
    private static readonly float[] LastPlayed = { -10f, -10f, -10f, -10f, -10f, -10f, -10f, -10f, -10f, -10f };

    private static readonly int[] _lastVariant = { -1, -1, -1 };

    private static FMOD.System _core;
    private static FMOD.ChannelGroup _group;
    private static bool _ready;
    private static int _errors;

    public static void Clear() => Pending.Clear();

    public static void Teleported(PortalInfo entry, PortalInfo exit, bool nullRef)
    {
        if (!Enabled || (Movement.SkipSounds && !PortalMovementPatch.Flushing)) return;

        if (nullRef)
        {
            Queue(Variant(InvalidBase, 2));
            return;
        }

        int from = PortalMovementPatch.Depth(entry.Level);
        int to = PortalMovementPatch.Depth(exit.Level);

        if (to > from) Queue(Variant(EnterBase, 0));
        else if (to < from) Queue(Variant(ExitBase, 1));
        else Queue(Cue.Normal);
    }

    private static Cue Variant(int baseIndex, int slot)
    {
        int pick = UnityEngine.Random.Range(0, Variants);
        if (pick == _lastVariant[slot]) pick = (pick + 1 + UnityEngine.Random.Range(0, Variants - 1)) % Variants;
        _lastVariant[slot] = pick;
        return (Cue)(baseIndex + pick);
    }

    private static void Queue(Cue cue)
    {
        float delay = Scheduling ? StartDelay : 0f;
        if (delay <= 0.01f) Play(cue);
        else Pending.Add(new Scheduled { Cue = cue, Due = Time.unscaledTime + delay });
    }

    private static bool _preloaded;

    private static void Preload()
    {
        if (!Enabled || _errors >= MaxErrors)
        {
            _preloaded = true;
            return;
        }

        try
        {
            if (!EnsureReady()) return;

            for (int i = 0; i < Files.Length; i++) Load(i);
            _preloaded = true;
        }
        catch (Exception e)
        {
            _errors++;
            _ready = false;
            Plugin.Log?.LogWarning($"[Portal] audio preload error {_errors}/{MaxErrors}: {e.Message}");
        }
    }

    public static void Tick()
    {
        if (!_preloaded) Preload();
        if (Pending.Count == 0) return;

        float now = Time.unscaledTime;
        for (int i = 0; i < Pending.Count;)
        {
            if (Pending[i].Due > now)
            {
                i++;
                continue;
            }

            Cue cue = Pending[i].Cue;
            Pending.RemoveAt(i);
            Play(cue);
        }
    }

    private static void Play(Cue cue)
    {
        if (!Enabled || _errors >= MaxErrors) return;

        try
        {
            int index = (int)cue;
            float now = Time.unscaledTime;
            if (now - LastPlayed[index] < Cooldown) return;
            if (!EnsureReady() || !Load(index)) return;

            Check(_core.playSound(Sounds[index], _group, true, out FMOD.Channel channel), "playSound");
            channel.setVolume(Volume);
            channel.setPaused(false);
            LastPlayed[index] = now;
        }
        catch (Exception e)
        {
            _errors++;
            _ready = false;
            Plugin.Log?.LogWarning($"[Portal] audio error {_errors}/{MaxErrors}: {e.Message}");
            if (_errors >= MaxErrors) Plugin.Log?.LogWarning("[Portal] portal sounds disabled after repeated errors.");
        }
    }

    private static bool EnsureReady()
    {
        if (_ready) return true;

        FMOD.Studio.System studio = RuntimeManager.StudioSystem;
        if (!studio.isValid()) return false;

        Check(studio.getCoreSystem(out _core), "getCoreSystem");

        FMOD.Studio.Bus bus = RuntimeManager.GetBus(SfxBus);
        FMOD.RESULT lockResult = bus.lockChannelGroup();
        if (lockResult != FMOD.RESULT.ERR_ALREADY_LOCKED) Check(lockResult, "lockChannelGroup");
        Check(studio.flushCommands(), "flushCommands");
        Check(bus.getChannelGroup(out _group), "getChannelGroup");

        _ready = true;
        return true;
    }

    private static bool Load(int index)
    {
        if (Loaded[index]) return true;
        if (Failed[index]) return false;

        Failed[index] = true;

        byte[] data = ReadEmbedded(Files[index]);
        if (data == null) return false;

        FMOD.CREATESOUNDEXINFO info = new FMOD.CREATESOUNDEXINFO();
        info.cbsize = Marshal.SizeOf(typeof(FMOD.CREATESOUNDEXINFO));
        info.length = (uint)data.Length;

        FMOD.RESULT result = _core.createSound(
            data,
            FMOD.MODE.OPENMEMORY | FMOD.MODE.CREATESAMPLE | FMOD.MODE._2D | FMOD.MODE.LOOP_OFF,
            ref info,
            out Sounds[index]);
        if (result != FMOD.RESULT.OK)
        {
            Plugin.Log?.LogWarning($"[Portal] FMOD could not load {Files[index]}: {result}");
            return false;
        }

        Shape(index);
        Loaded[index] = true;
        Failed[index] = false;
        return true;
    }

    private static void Shape(int index)
    {
        FMOD.Sound sound = Sounds[index];

        try
        {
            if (sound.getFormat(out _, out FMOD.SOUND_FORMAT format, out int channels, out _) != FMOD.RESULT.OK) return;
            if (format != FMOD.SOUND_FORMAT.PCM16 && format != FMOD.SOUND_FORMAT.PCMFLOAT) return;
            if (channels <= 0) return;
            if (sound.getDefaults(out float frequency, out _) != FMOD.RESULT.OK || frequency <= 0f) frequency = 44100f;
            if (sound.getLength(out uint bytes, FMOD.TIMEUNIT.PCMBYTES) != FMOD.RESULT.OK || bytes == 0) return;
            if (sound.@lock(0, bytes, out IntPtr ptr1, out IntPtr ptr2, out uint len1, out uint len2) != FMOD.RESULT.OK) return;

            try
            {
                float[] samples = ReadSamples(ptr1, len1, format);
                Envelope(samples, channels, frequency);
                WriteSamples(ptr1, samples, format);
            }
            finally
            {
                sound.unlock(ptr1, ptr2, len1, len2);
            }
        }
        catch (Exception e)
        {
            Plugin.Log?.LogWarning($"[Portal] could not prepare {Files[index]}: {e.Message}");
        }
    }

    private static void Envelope(float[] samples, int channels, float frequency)
    {
        int frames = samples.Length / channels;
        if (frames < 2) return;

        float peak = 0f;
        foreach (float sample in samples) peak = Math.Max(peak, Math.Abs(sample));
        float gain = peak > 0.0001f ? Mathf.Clamp(TargetPeak / peak, 0.05f, 4f) : 1f;

        int fadeIn = Math.Max(1, Math.Min((int)(frequency * FadeInSeconds), frames / 4));
        int fadeOut = Math.Max(1, Math.Min((int)(frequency * FadeOutSeconds), frames / 2));

        for (int frame = 0; frame < frames; frame++)
        {
            float envelope = 1f;
            if (frame < fadeIn) envelope = Smooth(frame / (float)fadeIn);
            else if (frame >= frames - fadeOut) envelope = Smooth((frames - 1 - frame) / (float)fadeOut);

            float scale = gain * envelope;
            for (int channel = 0; channel < channels; channel++)
            {
                int i = frame * channels + channel;
                samples[i] = Mathf.Clamp(samples[i] * scale, -1f, 1f);
            }
        }
    }

    private static float Smooth(float t)
    {
        return 0.5f - 0.5f * Mathf.Cos(Mathf.Clamp01(t) * Mathf.PI);
    }

    private static float[] ReadSamples(IntPtr data, uint bytes, FMOD.SOUND_FORMAT format)
    {
        if (format == FMOD.SOUND_FORMAT.PCM16)
        {
            short[] raw = new short[bytes / 2];
            Marshal.Copy(data, raw, 0, raw.Length);
            float[] result = new float[raw.Length];
            for (int i = 0; i < raw.Length; i++) result[i] = raw[i] / 32768f;
            return result;
        }

        float[] floats = new float[bytes / 4];
        Marshal.Copy(data, floats, 0, floats.Length);
        return floats;
    }

    private static void WriteSamples(IntPtr data, float[] samples, FMOD.SOUND_FORMAT format)
    {
        if (format == FMOD.SOUND_FORMAT.PCM16)
        {
            short[] raw = new short[samples.Length];
            for (int i = 0; i < raw.Length; i++) raw[i] = (short)Mathf.Clamp(Mathf.RoundToInt(samples[i] * 32768f), -32768, 32767);
            Marshal.Copy(raw, 0, data, raw.Length);
            return;
        }

        Marshal.Copy(samples, 0, data, samples.Length);
    }

    private static byte[] ReadEmbedded(string fileName)
    {
        Assembly assembly = typeof(PortalAudio).Assembly;
        string[] names = assembly.GetManifestResourceNames();

        string match = null;
        foreach (string name in names)
        {
            if (name.Equals(fileName, StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("." + fileName, StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("/" + fileName, StringComparison.OrdinalIgnoreCase))
            {
                match = name;
                break;
            }
        }

        if (match == null)
        {
            Plugin.Log?.LogWarning($"[Portal] {fileName} is not embedded in the plugin. Embedded resources: " + string.Join(", ", names));
            return null;
        }

        using Stream stream = assembly.GetManifestResourceStream(match);
        if (stream == null) return null;

        using MemoryStream copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static void Check(FMOD.RESULT result, string what)
    {
        if (result != FMOD.RESULT.OK) throw new InvalidOperationException(what + ": " + result);
    }
}