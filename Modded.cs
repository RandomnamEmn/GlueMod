using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace GlueMod;

internal static class Modded
{
    private static readonly FieldInfo NudgeField = AccessTools.Field(typeof(Movement), "Nudge");
    private static MethodInfo _sounds;
    private static bool _soundsResolved;

    public static void IceBegin()
    {
        if (Needs.Ice) IceBeginImpl();
    }

    public static void IceEnd()
    {
        if (Needs.Ice) IceEndImpl();
    }

    public static void UndoIfIceMoveInf()
    {
        if (Needs.Ice) UndoIfIceMoveInfImpl();
    }

    public static bool Nudge
    {
        get { return NudgeField != null && (bool)NudgeField.GetValue(null); }
        set { NudgeField?.SetValue(null, value); }
    }

    public static bool FlipV(Block b)
    {
        return b != null && Needs.FlipV && FlipVImpl(b);
    }

    public static bool FadeFlipV(Block b)
    {
        return b != null && Needs.FlipV && FadeFlipVImpl(b);
    }

    public static bool TempFlipV(Block b)
    {
        return b != null && Needs.FlipV && TempFlipVImpl(b);
    }

    public static void SetTempFlipV(Block b, bool value)
    {
        if (b != null && Needs.FlipV) SetTempFlipVImpl(b, value);
    }

    public static bool ToCameraFlipV(UndoManager.Turn t)
    {
        return Needs.FlipV && ToCameraFlipVImpl(t);
    }

    public static void SetToCameraFlipV(UndoManager.Turn t, bool value)
    {
        if (Needs.FlipV) SetToCameraFlipVImpl(t, value);
    }

    public static bool MoveFromFlipV(UndoManager.Move m)
    {
        return Needs.FlipV && MoveFromFlipVImpl(m);
    }

    public static bool MoveToFlipV(UndoManager.Move m)
    {
        return Needs.FlipV && MoveToFlipVImpl(m);
    }

    public static bool InBoundsHole(Level level, int x, int y)
    {
        return Needs.Hole ? InBoundsHoleImpl(level, x, y) : level.InBounds(x, y);
    }

    public static void SyncCameraFlipV(UndoManager.Turn t, bool delta = false)
    {
        if (t != null && Needs.FlipV) SyncCameraFlipVImpl(t, delta);
    }

    public static void SetMoveFlipV(ref UndoManager.Move m, bool from, bool to)
    {
        if (Needs.FlipV) SetMoveFlipVImpl(ref m, from, to);
    }

    public static void ImpulseMovedSounds(Block block, float animLength)
    {
        if (!_soundsResolved)
        {
            _soundsResolved = true;
            try { _sounds = AccessTools.Method(typeof(FMODSquare), "DoImpulseMovedSounds"); }
            catch { }
        }
        if (_sounds == null) return;

        try
        {
            object[] args = _sounds.GetParameters().Length >= 3
                ? new object[] { block, animLength, false }
                : new object[] { block, animLength };
            _sounds.Invoke(null, args);
        }
        catch
        {
        }
    }

    public static void WrapTargetPos(Level level, ref int x, ref int y)
    {
        if (Needs.WrapPos) WrapTargetPosImpl(level, ref x, ref y);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool FlipVImpl(Block b) { return b.FlipV; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool FadeFlipVImpl(Block b) { return b.FadeFlipV; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TempFlipVImpl(Block b) { return b.TempFlipV; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SetTempFlipVImpl(Block b, bool value) { b.TempFlipV = value; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ToCameraFlipVImpl(UndoManager.Turn t) { return t.ToCameraFlipV; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SetToCameraFlipVImpl(UndoManager.Turn t, bool value) { t.ToCameraFlipV = value; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool MoveFromFlipVImpl(UndoManager.Move m) { return m.fromFlipV; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool MoveToFlipVImpl(UndoManager.Move m) { return m.toFlipV; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void WrapTargetPosImpl(Level level, ref int x, ref int y) { Movement.wrapTargetPos(level, ref x, ref y); }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool InBoundsHoleImpl(Level level, int x, int y) { return level.InBoundsHole(x, y); }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SyncCameraFlipVImpl(UndoManager.Turn t, bool delta)
    {
        t.FromCameraFlipV = Draw.FlipV;
        t.ToCameraFlipV = Draw.FlipV != delta;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SetMoveFlipVImpl(ref UndoManager.Move m, bool from, bool to)
    {
        m.fromFlipV = from;
        m.toFlipV = to;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void IceBeginImpl()
    {
        Movement.IceMoveInf = false;
        Movement.IceLimit = true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void IceEndImpl()
    {
        Movement.IceLimit = false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void UndoIfIceMoveInfImpl()
    {
        if (Movement.IceMoveInf) UndoManager.Undo(noRedo: true);
    }
}