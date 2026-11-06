using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace GlueMod;

internal static class GateLists
{
    public static List<T> Get<TKey, T>(Dictionary<TKey, List<T>> map, TKey key)
    {
        if (!map.TryGetValue(key, out List<T> list))
        {
            list = new List<T>();
            map[key] = list;
        }
        return list;
    }
}

internal static class GateTileIndex
{
    public struct ButtonEntry
    {
        public int X, Y;
        public int LinkId;
        public Color Color;
        public bool Pressed;
        public int Mask;
        public GateButton Root;
    }

    private static readonly Color DanglingButton = new Color(0.72f, 0.72f, 0.78f);

    private static readonly Dictionary<Level, List<ButtonEntry>> ButtonsByLevel = new();
    private static readonly Dictionary<Level, List<GateBox>> BoxesByLevel = new();
    private static readonly Dictionary<int, Color> LinkColors = new();
    private static int _frame = -1;

    public static List<ButtonEntry> ButtonsFor(Level level)
    {
        if (level == null) return null;

        EnsureFresh();
        return ButtonsByLevel.TryGetValue(level, out List<ButtonEntry> list) ? list : null;
    }

    public static List<GateBox> BoxesFor(Level level)
    {
        if (level == null) return null;

        EnsureFresh();
        return BoxesByLevel.TryGetValue(level, out List<GateBox> list) ? list : null;
    }

    public static bool HasBoxes(Level level)
    {
        if (level == null) return false;

        EnsureFresh();
        return BoxesByLevel.TryGetValue(level, out List<GateBox> boxes) && boxes.Count > 0;
    }

    public static void Reset()
    {
        ButtonsByLevel.Clear();
        BoxesByLevel.Clear();
        LinkColors.Clear();
        _frame = -1;
    }

    private static void EnsureFresh()
    {
        if (_frame == Time.frameCount) return;
        _frame = Time.frameCount;

        GateDataPatch.Refresh();
        GateDataPatch.AnnounceChanges();

        foreach (List<ButtonEntry> list in ButtonsByLevel.Values) list.Clear();
        foreach (List<GateBox> list in BoxesByLevel.Values) list.Clear();
        LinkColors.Clear();

        foreach (GateBox box in GateDataPatch.Boxes.Values)
        {
            if (box == null || box.Level == null || box.Root == null) continue;

            box.Openness = box.Open ? 1f : 0f;

            if (!LinkColors.ContainsKey(box.LinkId)) LinkColors[box.LinkId] = box.Tint;

            GateLists.Get(BoxesByLevel, box.Level).Add(box);
        }

        foreach (GateButton button in GateDataPatch.Buttons.Values)
        {
            if (button == null || button.Level == null || button.Root == null) continue;

            Color color = LinkColors.TryGetValue(button.LinkId, out Color linked) ? linked : DanglingButton;
            GateLists.Get(ButtonsByLevel, button.Level).Add(
                new ButtonEntry
                {
                    X = button.X,
                    Y = button.Y,
                    LinkId = button.LinkId,
                    Color = color,
                    Pressed = button.Pressed,
                    Mask = button.Mask,
                    Root = button.Root
                });
        }
    }
}

internal static class GateScreen
{
    private sealed class PositionBuffer
    {
        private readonly Dictionary<int, List<(double cx, double cy)>> _byLink = new();
        private int _frame = -1;

        public void Record(int linkId, double cx, double cy)
        {
            if (_frame != Time.frameCount)
            {
                _frame = Time.frameCount;
                foreach (List<(double cx, double cy)> list in _byLink.Values) list.Clear();
            }
            GateLists.Get(_byLink, linkId).Add((cx, cy));
        }

        public List<(double cx, double cy)> Get(int linkId)
        {
            if (_frame < Time.frameCount - 1) return null;
            return _byLink.TryGetValue(linkId, out List<(double cx, double cy)> list) ? list : null;
        }

        public void Reset()
        {
            _byLink.Clear();
            _frame = -1;
        }
    }

    private static readonly PositionBuffer ButtonPositions = new();
    private static readonly PositionBuffer BoxPositions = new();

    public static void RecordButton(int linkId, double cx, double cy) => ButtonPositions.Record(linkId, cx, cy);

    public static void RecordBox(int linkId, double cx, double cy) => BoxPositions.Record(linkId, cx, cy);

    public static List<(double cx, double cy)> ButtonsFor(int linkId) => ButtonPositions.Get(linkId);

    public static void Reset()
    {
        ButtonPositions.Reset();
        BoxPositions.Reset();
    }
}

internal static class GateTex
{
    public const int Up = 1;
    public const int Down = 2;
    public const int Left = 4;
    public const int Right = 8;

    public const double BoxCorner = 15.0 / 32.0;
    public const double BoxRadius = 18.0 / 32.0;
    public const double DiscRadius = 13.5 / 32.0;
    public const double RingOuter = 15.0 / 32.0;
    public const double RingInner = 9.0 / 32.0;

    private const int CurveSize = 1024;
    private const int StripWidth = 4;
    private const int StripHeight = 64;

    private static Texture2D _corner;
    private static Texture2D _disc;
    private static Texture2D _ring;
    private static Texture2D _strip;
    private static bool _preloaded;

    public static Texture2D Corner
    {
        get { if (_corner == null) _corner = TexBuild.Build("GateCorner", CurveSize, CurveSize, true, CornerAlpha); return _corner; }
    }

    public static Texture2D Disc
    {
        get { if (_disc == null) _disc = TexBuild.Build("GateDisc", CurveSize, CurveSize, true, DiscAlpha); return _disc; }
    }

    public static Texture2D Ring
    {
        get { if (_ring == null) _ring = TexBuild.Build("GateRing", CurveSize, CurveSize, true, RingAlpha); return _ring; }
    }

    public static Texture2D Strip
    {
        get { if (_strip == null) _strip = TexBuild.Build("GateStrip", StripWidth, StripHeight, false, StripAlpha); return _strip; }
    }

    public static void Preload()
    {
        if (_preloaded) return;
        _preloaded = true;

        _ = Corner;
        _ = Disc;
        _ = Ring;
        _ = Strip;
        TexBuild.ReleaseScratch();
    }

    private static float Coverage(double signedDistance)
    {
        double value = 0.5 - signedDistance;
        return (float)(value < 0.0 ? 0.0 : (value > 1.0 ? 1.0 : value));
    }

    private static float CornerAlpha(double px, double py)
    {
        double center = CurveSize * BoxCorner;
        double radius = CurveSize * BoxRadius;

        if (px > center && py > center)
        {
            double dx = px - center;
            double dy = py - center;
            return Coverage(Math.Sqrt(dx * dx + dy * dy) - radius);
        }

        return Coverage(Math.Max(px, py) - (center + radius));
    }

    private static float DiscAlpha(double px, double py)
    {
        double distance = Math.Sqrt(px * px + py * py);
        return Coverage(distance - CurveSize);
    }

    private static float RingAlpha(double px, double py)
    {
        double distance = Math.Sqrt(px * px + py * py);
        double inner = CurveSize * (RingInner / RingOuter);
        return Coverage(distance - CurveSize) * (1f - Coverage(distance - inner));
    }

    private static float StripAlpha(double px, double py)
    {
        double edge = Math.Abs(py / StripHeight - 0.5) * 2.0;
        double t = Math.Min(Math.Max((edge - 0.45) / 0.55, 0.0), 1.0);
        return (float)(1.0 - t * t * (3.0 - 2.0 * t));
    }
}

internal static class GateShapes
{
    private const float PressedShade = 0.55f;
    private const double MinBoxSide = 4.0;
    private const double MinMarkerSide = 5.0;

    public static void Line(double x0, double y0, double x1, double y1, double thickness, Color color, ClipBox clip)
    {
        double dx = x1 - x0, dy = y1 - y0;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1.0) return;
        if (clip.Enabled && (!Inside(clip, x0, y0) || !Inside(clip, x1, y1))) return;

        Texture2D strip = GateTex.Strip;
        if (strip == null) return;

        float angle = (float)(Math.Atan2(dy, dx) * 180.0 / Math.PI);
        double midX = (x0 + x1) / 2.0, midY = (y0 + y1) / 2.0;

        Color previousColor = GUI.color;
        Matrix4x4 previousMatrix = GUI.matrix;
        try
        {
            GUI.color = color;
            GUIUtility.RotateAroundPivot(angle, new Vector2((float)midX, (float)midY));
            GUI.DrawTexture(
                new Rect((float)(midX - length / 2.0), (float)(midY - thickness / 2.0), (float)length, (float)thickness),
                strip);
        }
        finally
        {
            GUI.matrix = previousMatrix;
            GUI.color = previousColor;
        }
    }

    public static void BoxArt(double cx, double cy, double w, double h, int mask, Color color, float alpha, ClipBox clip)
    {
        if (Math.Min(w, h) < MinBoxSide) return;

        color.a = alpha;
        Texture2D curve = GateTex.Corner;

        for (int i = 0; i < 4; i++)
        {
            Quad quad = new Quad(cx, cy, w / 2.0, h / 2.0, i, mask, clip);
            if (quad.XLinked || quad.YLinked)
            {
                quad.Fill(0.0, 1.0, 0.0, 1.0, color);
                continue;
            }

            quad.Curve(0.0, 1.0, 0.0, 1.0, curve, color);
        }
    }

    public static void ButtonMarker(double cx, double cy, double w, double h, int mask, Color color, bool pressed, ClipBox clip)
    {
        if (Math.Min(w, h) * 0.5 < MinMarkerSide) return;

        Color tint = pressed
            ? new Color(color.r * PressedShade, color.g * PressedShade, color.b * PressedShade, 0.95f)
            : new Color(color.r, color.g, color.b, 0.8f);

        for (int i = 0; i < 4; i++)
        {
            Quad quad = new Quad(cx, cy, w / 2.0, h / 2.0, i, mask, clip);
            if (pressed) DrawDisc(quad, tint);
            else DrawRing(quad, tint);
        }
    }

    private static void DrawDisc(Quad quad, Color tint)
    {
        double radius = GateTex.DiscRadius;

        if (quad.XLinked && quad.YLinked) quad.Fill(0.0, 1.0, 0.0, 1.0, tint);
        else if (quad.XLinked) quad.Fill(0.0, 1.0, 0.0, radius, tint);
        else if (quad.YLinked) quad.Fill(0.0, radius, 0.0, 1.0, tint);
        else quad.Curve(0.0, radius, 0.0, radius, GateTex.Disc, tint);
    }

    private static void DrawRing(Quad quad, Color tint)
    {
        double outer = GateTex.RingOuter;
        double inner = GateTex.RingInner;

        if (quad.XLinked && quad.YLinked) return;

        if (quad.XLinked) quad.Fill(0.0, 1.0, inner, outer, tint);
        else if (quad.YLinked) quad.Fill(inner, outer, 0.0, 1.0, tint);
        else quad.Curve(0.0, outer, 0.0, outer, GateTex.Ring, tint);
    }

    private static bool Inside(ClipBox clip, double x, double y)
    {
        return x >= clip.X0 && x <= clip.X1 && y >= clip.Y0 && y <= clip.Y1;
    }

    private static void Blit(
        double left, double top, double width, double height,
        double boundX0, double boundY0, double boundX1, double boundY1,
        Texture texture, bool flipX, bool flipY, Color tint, ClipBox clip)
    {
        if (width <= 0.0 || height <= 0.0) return;

        double x0 = Math.Max(Math.Max(left, boundX0), 0);
        double y0 = Math.Max(Math.Max(top, boundY0), 0);
        double x1 = Math.Min(Math.Min(left + width, boundX1), Screen.width);
        double y1 = Math.Min(Math.Min(top + height, boundY1), Screen.height);

        if (clip.Enabled)
        {
            x0 = Math.Max(x0, clip.X0);
            y0 = Math.Max(y0, clip.Y0);
            x1 = Math.Min(x1, clip.X1);
            y1 = Math.Min(y1, clip.Y1);
        }
        if (x1 <= x0 || y1 <= y0) return;

        double fx0 = (x0 - left) / width;
        double fx1 = (x1 - left) / width;
        double fy0 = (y0 - top) / height;
        double fy1 = (y1 - top) / height;

        Rect screen = new Rect((float)x0, (float)y0, (float)(x1 - x0), (float)(y1 - y0));
        Rect uv = new Rect(
            (float)(flipX ? 1.0 - fx0 : fx0),
            (float)(flipY ? fy1 : 1.0 - fy1),
            (float)(flipX ? fx0 - fx1 : fx1 - fx0),
            (float)(flipY ? fy0 - fy1 : fy1 - fy0));

        Color previous = GUI.color;
        GUI.color = tint;
        GUI.DrawTextureWithTexCoords(screen, texture, uv);
        GUI.color = previous;
    }

    private readonly struct Quad
    {
        private readonly double _ox, _oy, _hw, _hh;
        private readonly int _sx, _sy;
        private readonly ClipBox _clip;

        public readonly bool XLinked;
        public readonly bool YLinked;

        public Quad(double ox, double oy, double hw, double hh, int index, int mask, ClipBox clip)
        {
            _ox = ox;
            _oy = oy;
            _hw = hw;
            _hh = hh;
            _clip = clip;

            bool right = (index & 1) == 0;
            bool up = (index & 2) == 0;
            _sx = right ? 1 : -1;
            _sy = up ? 1 : -1;

            XLinked = (mask & (right ? GateTex.Right : GateTex.Left)) != 0;
            YLinked = (mask & (up ? GateTex.Up : GateTex.Down)) != 0;
        }

        public void Fill(double u0, double u1, double v0, double v1, Color tint)
        {
            Piece(u0, u1, v0, v1, Texture2D.whiteTexture, tint);
        }

        public void Curve(double u0, double u1, double v0, double v1, Texture texture, Color tint)
        {
            Piece(u0, u1, v0, v1, texture, tint);
        }

        private void Piece(double u0, double u1, double v0, double v1, Texture texture, Color tint)
        {
            double left, right, top, bottom;
            if (_sx > 0) { left = _ox + u0 * _hw; right = _ox + u1 * _hw; }
            else { left = _ox - u1 * _hw; right = _ox - u0 * _hw; }
            if (_sy > 0) { top = _oy - v1 * _hh; bottom = _oy - v0 * _hh; }
            else { top = _oy + v0 * _hh; bottom = _oy + v1 * _hh; }

            left = Snap(left);
            right = Snap(right);
            top = Snap(top);
            bottom = Snap(bottom);

            double boundX0 = _sx > 0 ? _ox : _ox - _hw;
            double boundX1 = _sx > 0 ? _ox + _hw : _ox;
            double boundY0 = _sy > 0 ? _oy - _hh : _oy;
            double boundY1 = _sy > 0 ? _oy : _oy + _hh;

            Blit(left, top, right - left, bottom - top, Snap(boundX0), Snap(boundY0), Snap(boundX1), Snap(boundY1), texture, _sx < 0, _sy < 0, tint, _clip);
        }

        private static double Snap(double value)
        {
            return Math.Floor(value + 0.5);
        }
    }
}

internal static class GateDraw
{
    private const float OpenAlpha = 0.22f;
    private const float LineClosedAlpha = 0.3f;
    private const float LineOpenAlpha = 0.6f;
    private const double LineThickness = 7.0;

    public static void Tile(GateBox gate, double cx, double cy, double w, double h, int mask, ClipBox clip)
    {
        GateShapes.BoxArt(cx, cy, w, h, mask, gate.Tint, Mathf.Lerp(1f, OpenAlpha, OpenAmount(gate)), clip);
    }

    public static bool IsActive(GateBox gate) => OpenAmount(gate) > 0f;

    public static void Links(GateBox gate, double cx, double cy, ClipBox clip)
    {
        GateScreen.RecordBox(gate.LinkId, cx, cy);

        List<(double cx, double cy)> buttons = GateScreen.ButtonsFor(gate.LinkId);
        if (buttons == null) return;

        Color color = gate.Tint;
        color.a = Mathf.Lerp(LineClosedAlpha, LineOpenAlpha, OpenAmount(gate));
        foreach ((double bx, double by) in buttons)
        {
            GateShapes.Line(cx, cy, bx, by, LineThickness, color, clip);
        }
    }

    private static float OpenAmount(GateBox gate)
    {
        return Mathf.Clamp01(gate.Openness < 0f ? (gate.Open ? 1f : 0f) : gate.Openness);
    }
}

[HarmonyPatch]
public class GateDrawBlockPatch
{
    public static bool Prepare() => DrawBridge.Init();

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(Draw), "DrawBlock");

    public static void Postfix(object __0)
    {
        if (!DrawBridge.Ready) return;

        try
        {
            Block block = DrawBridge.BlockOf(__0);
            if (block == null || !GateTileIndex.HasBoxes(block.SubLevel)) return;

            if (GlueDataPatch.BlockGlues.ContainsKey(block) || TileGlueIndex.Has(block.SubLevel)) return;
            if (OneWayDataPatch.BlockPassage.ContainsKey(block) || OneWayTileIndex.Has(block.SubLevel)) return;

            DrawBridge.EnqueueLate(__0);
        }
        catch (Exception e)
        {
            DrawBridge.Error(e);
        }
    }
}

[HarmonyPatch]
public class GateDrawTicketPatch
{
    internal readonly struct CellMap
    {
        private readonly int _left, _top;
        private readonly int _width, _height;
        private readonly double _cellW, _cellH;
        private readonly bool _flipH, _flipV;

        private CellMap(int left, int top, int width, int height, double cellW, double cellH, bool flipH, bool flipV)
        {
            _left = left;
            _top = top;
            _width = width;
            _height = height;
            _cellW = cellW;
            _cellH = cellH;
            _flipH = flipH;
            _flipV = flipV;
        }

        public static bool TryCreate(DrawBridge.Geom geom, Level level, out CellMap map)
        {
            map = default;

            double width = Math.Abs(geom.W);
            double height = Math.Abs(geom.H);
            double left = geom.X - width / 2.0;
            double top = geom.Y - height / 2.0;

            int x0 = (int)left;
            int y0 = (int)top;
            int x1 = (int)(left + width);
            int y1 = (int)(top + height);
            if (x1 <= x0 || y1 <= y0) return false;

            double cellW = (x1 - x0) / (double)level.width;
            double cellH = (y1 - y0) / (double)level.height;
            if (cellW < 2.0 && cellH < 2.0) return false;

            map = new CellMap(x0, y0, level.width, level.height, cellW, cellH, geom.FlipH, geom.FlipV);
            return true;
        }

        public int ScreenMask(int logical)
        {
            int right = _flipH ? 2 : 1;
            int left = _flipH ? 1 : 2;
            int up = _flipV ? 8 : 4;
            int down = _flipV ? 4 : 8;

            int mask = 0;
            if ((logical & up) != 0) mask |= GateTex.Up;
            if ((logical & down) != 0) mask |= GateTex.Down;
            if ((logical & left) != 0) mask |= GateTex.Left;
            if ((logical & right) != 0) mask |= GateTex.Right;
            return mask;
        }

        public bool Contains(int x, int y)
        {
            return x >= 0 && y >= 0 && x < _width && y < _height;
        }

        public void Locate(int x, int y, out double cx, out double cy, out int w, out int h)
        {
            int col = _flipH ? _width - 1 - x : x;
            int row = _flipV ? y : _height - 1 - y;

            int cellLeft = _left + (int)Math.Round(col * _cellW);
            int cellRight = _left + (int)Math.Round((col + 1) * _cellW);
            int cellTop = _top + (int)Math.Round(row * _cellH);
            int cellBottom = _top + (int)Math.Round((row + 1) * _cellH);

            cx = (cellLeft + cellRight) / 2.0;
            cy = (cellTop + cellBottom) / 2.0;
            w = cellRight - cellLeft;
            h = cellBottom - cellTop;
        }
    }

    public static bool Prepare() => DrawBridge.Init();

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(Draw), "DrawThisTicket");

    public static void Postfix(object __0)
    {
        if (!DrawBridge.Ready) return;

        try
        {
            if (DrawBridge.IsLateTicket(__0)) Replay(__0);
        }
        catch (Exception e)
        {
            DrawBridge.Error(e);
        }
    }

    private static void Replay(object ticket)
    {
        DrawBridge.Geom geom = DrawBridge.Read(ticket);
        Block block = geom.Block;
        if (block == null) return;

        Level sub = block.SubLevel;
        if (sub == null || sub.width <= 0 || sub.height <= 0 || !GateTileIndex.HasBoxes(sub)) return;
        if (!CellMap.TryCreate(geom, sub, out CellMap cells)) return;

        ClipBox clip = DrawBridge.CurrentClip();
        DrawGateTiles(sub, cells, clip, false);
    }

    private static readonly Dictionary<GateButton, (double sx, double sy, int n)> ButtonSums = new();
    private static readonly Dictionary<GateBox, (double sx, double sy, int n)> GateSums = new();

    internal static void CollectButtons(Level sub, CellMap cells)
    {
        ButtonSums.Clear();

        List<GateTileIndex.ButtonEntry> buttons = GateTileIndex.ButtonsFor(sub);
        if (buttons == null) return;

        foreach (GateTileIndex.ButtonEntry entry in buttons)
        {
            if (!cells.Contains(entry.X, entry.Y)) continue;

            cells.Locate(entry.X, entry.Y, out double cx, out double cy, out int w, out int h);
            ButtonSums.TryGetValue(entry.Root, out var sum);
            ButtonSums[entry.Root] = (sum.sx + cx, sum.sy + cy, sum.n + 1);
        }

        foreach (KeyValuePair<GateButton, (double sx, double sy, int n)> group in ButtonSums)
        {
            GateScreen.RecordButton(group.Key.LinkId, group.Value.sx / group.Value.n, group.Value.sy / group.Value.n);
        }
    }

    internal static void CollectGates(Level sub, CellMap cells)
    {
        GateSums.Clear();

        List<GateBox> gates = GateTileIndex.BoxesFor(sub);
        if (gates == null) return;

        foreach (GateBox gate in gates)
        {
            if (!cells.Contains(gate.X, gate.Y)) continue;

            cells.Locate(gate.X, gate.Y, out double cx, out double cy, out int w, out int h);
            GateSums.TryGetValue(gate.Root, out var sum);
            GateSums[gate.Root] = (sum.sx + cx, sum.sy + cy, sum.n + 1);
        }
    }

    internal static void DrawButtons(Level sub, CellMap cells, ClipBox clip)
    {
        List<GateTileIndex.ButtonEntry> buttons = GateTileIndex.ButtonsFor(sub);
        if (buttons == null) return;

        foreach (GateTileIndex.ButtonEntry entry in buttons)
        {
            if (!cells.Contains(entry.X, entry.Y)) continue;

            cells.Locate(entry.X, entry.Y, out double cx, out double cy, out int w, out int h);
            GateShapes.ButtonMarker(cx, cy, w, h, cells.ScreenMask(entry.Mask), entry.Color, entry.Pressed, clip);
        }
    }

    internal static void DrawGateTiles(Level sub, CellMap cells, ClipBox clip, bool active)
    {
        List<GateBox> gates = GateTileIndex.BoxesFor(sub);
        if (gates == null) return;

        foreach (GateBox gate in gates)
        {
            if (GateDraw.IsActive(gate) != active) continue;
            if (!cells.Contains(gate.X, gate.Y)) continue;

            cells.Locate(gate.X, gate.Y, out double cx, out double cy, out int w, out int h);
            GateDraw.Tile(gate, cx, cy, w, h, cells.ScreenMask(gate.Mask), clip);
        }
    }

    internal static void DrawGateLinks(ClipBox clip)
    {
        foreach (KeyValuePair<GateBox, (double sx, double sy, int n)> group in GateSums)
        {
            GateDraw.Links(group.Key, group.Value.sx / group.Value.n, group.Value.sy / group.Value.n, clip);
        }
    }
}

[HarmonyPatch]
public class GateButtonLayerPatch
{
    public static bool Prepare()
    {
        if (!DrawBridge.Init()) return false;

        GateTex.Preload();
        return true;
    }

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(Draw), "DrawBlock");

    public static void Postfix(object __0)
    {
        if (!DrawBridge.Ready) return;

        try
        {
            DrawBridge.Geom geom = DrawBridge.Read(__0);
            Block block = geom.Block;
            if (block == null) return;

            Level sub = block.SubLevel;
            if (sub == null || sub.width <= 0 || sub.height <= 0) return;

            List<GateTileIndex.ButtonEntry> buttons = GateTileIndex.ButtonsFor(sub);
            bool hasButtons = buttons != null && buttons.Count > 0;
            if (!hasButtons && !GateTileIndex.HasBoxes(sub)) return;
            if (!GateDrawTicketPatch.CellMap.TryCreate(geom, sub, out GateDrawTicketPatch.CellMap cells)) return;

            ClipBox clip = DrawBridge.CurrentClip();
            GateDrawTicketPatch.CollectButtons(sub, cells);
            GateDrawTicketPatch.CollectGates(sub, cells);
            GateDrawTicketPatch.DrawGateLinks(clip);
            GateDrawTicketPatch.DrawGateTiles(sub, cells, clip, true);
            GateDrawTicketPatch.DrawButtons(sub, cells, clip);
        }
        catch (Exception e)
        {
            DrawBridge.Error(e);
        }
    }
}