using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace GlueMod;

internal struct ClipBox
{
    public bool Enabled;
    public int X0, Y0, X1, Y1;
}

internal static class DrawBridge
{
    public struct Geom
    {
        public Block Block;
        public double X, Y, W, H;
        public bool FlipH, FlipV;
        public bool Phantom;
    }

    private const int MaxErrors = 8;

    private static bool _tried;
    private static bool _ready;
    private static int _errors;

    private static Type _ticketType;
    private static Type _ticketEnum;
    private static FieldInfo _fType, _fBlock, _fX, _fY, _fW, _fH, _fFlipH, _fFlipV, _fPhantom;
    private static FieldInfo _fQShine, _fClamp, _fClampRect;
    private static MethodInfo _copy, _clone, _enqueue;
    private static object _lateTypeValue;
    private static int _lateTypeInt;

    public static bool Ready
    {
        get { return _ready && _errors < MaxErrors; }
    }

    public static bool Init()
    {
        if (_tried) return _ready;
        _tried = true;

        try
        {
            const BindingFlags any = BindingFlags.NonPublic | BindingFlags.Public;
            _ticketType = typeof(Draw).GetNestedType("DrawTicket", any);
            _ticketEnum = typeof(Draw).GetNestedType("DrawTicketType", any);
            if (_ticketType == null || _ticketEnum == null)
                throw new MissingMemberException("Draw.DrawTicket / Draw.DrawTicketType");

            _lateTypeValue = Enum.Parse(_ticketEnum, "CloneShine");
            _lateTypeInt = Convert.ToInt32(_lateTypeValue);

            _fType = Need(_ticketType, "type");
            _fBlock = Need(_ticketType, "block");
            _fX = Need(_ticketType, "x");
            _fY = Need(_ticketType, "y");
            _fW = Need(_ticketType, "width");
            _fH = Need(_ticketType, "height");
            _fFlipH = Need(_ticketType, "flipH");
            _fFlipV = Compat.Field(_ticketType, "flipV");
            if (_fFlipV == null) Plugin.Log?.LogInfo("[Draw] DrawTicket.flipV: function not found - vertical flips ignored.");
            _fPhantom = Need(_ticketType, "phantom");

            _copy = Compat.Method(_ticketType, "copy");
            if (_copy == null) Plugin.Log?.LogInfo("[Draw] DrawTicket.copy: function not found - cloning tickets instead.");
            _clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);
            if (_copy == null && _clone == null) throw new MissingMethodException("DrawTicket.copy");

            _fQShine = Need(typeof(Draw), "qShine");
            _fClamp = Need(typeof(Draw), "clamp");
            _fClampRect = Need(typeof(Draw), "clampRect");

            object queue = _fQShine.GetValue(null);
            _enqueue = queue?.GetType().GetMethod("Enqueue");
            if (_enqueue == null) throw new MissingMethodException("qShine.Enqueue");

            foreach (string name in new[] { "DrawBlock", "DrawThisTicket", "DrawWall" })
            {
                if (AccessTools.Method(typeof(Draw), name) == null)
                    throw new MissingMethodException("Draw." + name);
            }

            _ready = true;
        }
        catch (Exception e)
        {
            _ready = false;
            Plugin.Log?.LogError("[Draw] Draw pipeline hooks unavailable - custom visuals disabled: " + e.Message);
        }

        return _ready;
    }

    private static FieldInfo Need(Type type, string name)
    {
        FieldInfo field = AccessTools.Field(type, name);
        if (field == null) throw new MissingFieldException(type.Name, name);
        return field;
    }

    public static void Error(Exception e)
    {
        _errors++;
        Plugin.Log?.LogDebug("[Draw] Visual error " + _errors + "/" + MaxErrors + ": " + e.Message);
        if (_errors >= MaxErrors) Plugin.Log?.LogWarning("[Draw] Custom visuals disabled after repeated errors.");
    }

    public static Block BlockOf(object ticket)
    {
        return _fBlock.GetValue(ticket) as Block;
    }

    public static bool IsLateTicket(object ticket)
    {
        return Convert.ToInt32(_fType.GetValue(ticket)) == _lateTypeInt;
    }

    private static int _lastFrame = -1;
    private static Block _lastBlock;
    private static double _lastX, _lastY, _lastW, _lastH;
    private static bool _lastFlipH, _lastFlipV, _lastPhantom;

    public static void EnqueueLate(object ticket)
    {
        Geom g = Read(ticket);
        int frame = Time.frameCount;
        if (_lastFrame == frame && ReferenceEquals(_lastBlock, g.Block) &&
            _lastX == g.X && _lastY == g.Y && _lastW == g.W && _lastH == g.H &&
            _lastFlipH == g.FlipH && _lastFlipV == g.FlipV && _lastPhantom == g.Phantom)
            return;

        _lastFrame = frame;
        _lastBlock = g.Block;
        _lastX = g.X; _lastY = g.Y; _lastW = g.W; _lastH = g.H;
        _lastFlipH = g.FlipH; _lastFlipV = g.FlipV; _lastPhantom = g.Phantom;

        object copy = (_copy ?? _clone).Invoke(ticket, null);
        _fType.SetValue(copy, _lateTypeValue);
        _enqueue.Invoke(_fQShine.GetValue(null), new object[] { copy });
    }

    public static Geom Read(object ticket)
    {
        return new Geom
        {
            Block = _fBlock.GetValue(ticket) as Block,
            X = (double)_fX.GetValue(ticket),
            Y = (double)_fY.GetValue(ticket),
            W = (double)_fW.GetValue(ticket),
            H = (double)_fH.GetValue(ticket),
            FlipH = (bool)_fFlipH.GetValue(ticket),
            FlipV = _fFlipV != null && (bool)_fFlipV.GetValue(ticket),
            Phantom = (bool)_fPhantom.GetValue(ticket)
        };
    }

    public static ClipBox CurrentClip()
    {
        var clip = new ClipBox();
        if (!(bool)_fClamp.GetValue(null)) return clip;

        Rect r = (Rect)_fClampRect.GetValue(null);
        clip.Enabled = true;
        clip.X0 = (int)r.xMin;
        clip.Y0 = (int)r.yMin;
        clip.X1 = (int)r.xMax;
        clip.Y1 = (int)r.yMax;
        return clip;
    }
}