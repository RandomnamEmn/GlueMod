using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace GlueMod;

internal static class Modded
{
    public static readonly bool HasVoid = Compat.Has(typeof(World), "wInfZSensitivity");
    public static readonly bool HasVoidEatFix = Compat.Has(typeof(World), "infzoneEatFix");
    public static readonly bool HasWeight = Compat.Has(typeof(Movement), "WeightPushed");
    public static readonly bool HasCamera = Compat.Has(typeof(Level), "CameraFollow");
    public static readonly bool HasInfEnter = Compat.Has(typeof(Block), "AllowInfBlockEnter");
    public static readonly bool HasAnti = Compat.Has(typeof(Block), "Anti");
    public static readonly bool HasPinned = Compat.Has(typeof(Block), "Pinned");
    public static readonly bool HasAuto = Compat.Has(typeof(Block), "IsAuto");
    public static readonly bool HasFlipV = Compat.Has(typeof(Block), "FlipV");
    public static readonly bool IsVanilla = !HasFlipV;
    public static readonly bool HasWrap = Compat.Has(typeof(Level), "wrapNum");
    public static readonly bool HasNullRef = Compat.Has(typeof(Level), "nullRefBlock") && Compat.MethodExists(typeof(LoadLevel), "CreateNullRefZone");
    public static readonly bool HasLocalOrder = Compat.All(
        (typeof(Level), "localShed"),
        (typeof(Level), "localInnerPush"),
        (typeof(Level), "localAttemptOrder"));
    public static readonly bool HasBanish = Compat.Has(typeof(World), "banishFix");
    public static readonly bool HasIce = Compat.Has(typeof(Movement), "IceLimit") && Compat.Has(typeof(Movement), "IceMoveInf");
    public static readonly bool HasHole = Compat.MethodExists(typeof(Level), "InBoundsHole");
    public static readonly bool HasWrapPos = Compat.MethodExists(typeof(Movement), "wrapTargetPos");
    public static readonly bool HasWallFlipV = Compat.MethodHasParam(typeof(Draw), "DrawWall", "wallFlipV");

    private static readonly FieldInfo NudgeField = AccessTools.Field(typeof(Movement), "Nudge");
    private static MethodInfo _sounds;
    private static bool _soundsResolved;

    public static void IceBegin()
    {
        if (HasIce) IceBeginImpl();
    }

    public static void IceEnd()
    {
        if (HasIce) IceEndImpl();
    }

    public static void UndoIfIceMoveInf()
    {
        if (HasIce) UndoIfIceMoveInfImpl();
    }

    public static bool Nudge
    {
        get { return NudgeField != null && (bool)NudgeField.GetValue(null); }
        set { NudgeField?.SetValue(null, value); }
    }

    public static bool FlipV(Block b)
    {
        return b != null && HasFlipV && FlipVImpl(b);
    }

    public static bool FadeFlipV(Block b)
    {
        return b != null && HasFlipV && FadeFlipVImpl(b);
    }

    public static bool TempFlipV(Block b)
    {
        return b != null && HasFlipV && TempFlipVImpl(b);
    }

    public static void SetTempFlipV(Block b, bool value)
    {
        if (b != null && HasFlipV) SetTempFlipVImpl(b, value);
    }

    public static bool ToCameraFlipV(UndoManager.Turn t)
    {
        return HasFlipV && ToCameraFlipVImpl(t);
    }

    public static void SetToCameraFlipV(UndoManager.Turn t, bool value)
    {
        if (HasFlipV) SetToCameraFlipVImpl(t, value);
    }

    public static bool MoveFromFlipV(UndoManager.Move m)
    {
        return HasFlipV && MoveFromFlipVImpl(m);
    }

    public static bool MoveToFlipV(UndoManager.Move m)
    {
        return HasFlipV && MoveToFlipVImpl(m);
    }

    public static bool InBoundsHole(Level level, int x, int y)
    {
        return HasHole ? InBoundsHoleImpl(level, x, y) : level.InBounds(x, y);
    }

    public static void SyncCameraFlipV(UndoManager.Turn t, bool delta = false)
    {
        if (t != null && HasFlipV) SyncCameraFlipVImpl(t, delta);
    }

    public static void SetMoveFlipV(ref UndoManager.Move m, bool from, bool to)
    {
        if (HasFlipV) SetMoveFlipVImpl(ref m, from, to);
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
        if (HasWrapPos) WrapTargetPosImpl(level, ref x, ref y);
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