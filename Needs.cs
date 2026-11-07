namespace GlueMod;

internal static class Needs
{
    public static readonly bool Void = Compat.Has(typeof(World), "wInfZSensitivity");
    public static readonly bool VoidEatFix = Compat.Has(typeof(World), "infzoneEatFix");
    public static readonly bool Weight = Compat.Has(typeof(Movement), "WeightPushed");
    public static readonly bool Camera = Compat.Has(typeof(Level), "CameraFollow");
    public static readonly bool InfEnter = Compat.Has(typeof(Block), "AllowInfBlockEnter");
    public static readonly bool Anti = Compat.Has(typeof(Block), "Anti");
    public static readonly bool Pinned = Compat.Has(typeof(Block), "Pinned");
    public static readonly bool Auto = Compat.Has(typeof(Block), "IsAuto");
    public static readonly bool FlipV = Compat.Has(typeof(Block), "FlipV");
    public static readonly bool Wrap = Compat.Has(typeof(Level), "wrapNum");
    public static readonly bool NullRef = Compat.Has(typeof(Level), "nullRefBlock") && Compat.MethodExists(typeof(LoadLevel), "CreateNullRefZone");
    public static readonly bool LocalOrder = Compat.All(
        (typeof(Level), "localShed"),
        (typeof(Level), "localInnerPush"),
        (typeof(Level), "localAttemptOrder"));
    public static readonly bool Banish = Compat.Has(typeof(World), "banishFix");
    public static readonly bool Hole = Compat.MethodExists(typeof(Level), "InBoundsHole");
    public static readonly bool Ice = Compat.Has(typeof(Movement), "IceLimit") && Compat.Has(typeof(Movement), "IceMoveInf");
    public static readonly bool WrapPos = Compat.MethodExists(typeof(Movement), "wrapTargetPos");
    public static readonly bool WallFlipV = Compat.MethodHasParam(typeof(Draw), "DrawWall", "wallFlipV");
}