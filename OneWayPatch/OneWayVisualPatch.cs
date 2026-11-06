using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace GlueMod;

internal static class OneWayTileIndex
{
    public struct Entry
    {
        public int X, Y;
        public Passage Passage;
    }

    private static readonly Dictionary<Level, List<Entry>> ByLevel = new Dictionary<Level, List<Entry>>();
    private static int _frame = -1;

    public static List<Entry> For(Level level)
    {
        if (level == null) return null;
        if (_frame != Time.frameCount) Rebuild();
        return ByLevel.TryGetValue(level, out List<Entry> list) ? list : null;
    }

    public static bool Has(Level level)
    {
        List<Entry> list = For(level);
        return list != null && list.Count > 0;
    }

    private static void Rebuild()
    {
        _frame = Time.frameCount;
        OneWayPlayerColor.Tick();
        foreach (List<Entry> list in ByLevel.Values) list.Clear();

        foreach (KeyValuePair<(Level, int, int), Passage> pair in OneWayDataPatch.TilePassage)
        {
            Level level = pair.Key.Item1;
            if (level == null || pair.Value == Passage.None) continue;

            if (!ByLevel.TryGetValue(level, out List<Entry> list))
            {
                list = new List<Entry>();
                ByLevel[level] = list;
            }
            list.Add(new Entry { X = pair.Key.Item2, Y = pair.Key.Item3, Passage = pair.Value });
        }
    }
}

internal static class OneWayShapes
{
    public struct Style
    {
        public float Thickness, OutlineAlpha, FillAlpha;
    }

    public static readonly Style Floor = new Style { Thickness = 0.04f, OutlineAlpha = 0.7f, FillAlpha = 0.2f };
    public static readonly Style Reference = new Style { Thickness = 0.03f, OutlineAlpha = 0.4f, FillAlpha = 0.1f };

    public static Color ColorOf(Passage passage)
    {
        switch (passage)
        {
            case Passage.PlayersOnly: return OneWayPlayerColor.Current;
            case Passage.BoxesOnly: return new Color(1f, 0.55f, 0.15f);
            default: return new Color(0.75f, 0.45f, 1f);
        }
    }

    public static void Outline(int x0, int y0, int x1, int y1, ClipBox clip, Color baseColor, Style style)
    {
        int w = x1 - x0;
        int h = y1 - y0;
        if (w <= 0 || h <= 0) return;

        Color color = new Color(baseColor.r, baseColor.g, baseColor.b, style.OutlineAlpha);
        int t = Math.Max(1, Mathf.RoundToInt(Math.Min(w, h) * style.Thickness));

        Fill(x0, y0, x1, y0 + t, clip, color);
        Fill(x0, y1 - t, x1, y1, clip, color);
        Fill(x0, y0 + t, x0 + t, y1 - t, clip, color);
        Fill(x1 - t, y0 + t, x1, y1 - t, clip, color);

        Color wash = new Color(baseColor.r, baseColor.g, baseColor.b, style.FillAlpha);
        Fill(x0 + t, y0 + t, x1 - t, y1 - t, clip, wash);
    }

    public static void Fill(int x0, int y0, int x1, int y1, ClipBox clip, Color color)
    {
        x0 = Math.Max(x0, 0);
        y0 = Math.Max(y0, 0);
        x1 = Math.Min(x1, Screen.width);
        y1 = Math.Min(y1, Screen.height);
        if (clip.Enabled)
        {
            x0 = Math.Max(x0, clip.X0);
            y0 = Math.Max(y0, clip.Y0);
            x1 = Math.Min(x1, clip.X1);
            y1 = Math.Min(y1, clip.Y1);
        }
        if (x1 <= x0 || y1 <= y0) return;

        Color previous = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(new Rect(x0, y0, x1 - x0, y1 - y0), Texture2D.whiteTexture);
        GUI.color = previous;
    }
}

[HarmonyPatch]
public class OneWayDrawBlockPatch
{
    public static bool Prepare() => DrawBridge.Init();

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(Draw), "DrawBlock");

    public static void Postfix(object __0)
    {
        if (!DrawBridge.Ready) return;

        try
        {
            Block block = DrawBridge.BlockOf(__0);
            if (block == null) return;
            if (!OneWayDataPatch.BlockPassage.ContainsKey(block) && !OneWayTileIndex.Has(block.SubLevel)) return;
            if (GlueDataPatch.BlockGlues.ContainsKey(block) || TileGlueIndex.Has(block.SubLevel)) return;

            DrawBridge.EnqueueLate(__0);
        }
        catch (Exception e)
        {
            DrawBridge.Error(e);
        }
    }
}

[HarmonyPatch]
public class OneWayDrawTicketPatch
{
    public static bool Prepare() => DrawBridge.Init();

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(Draw), "DrawThisTicket");

    public static void Postfix(object __0)
    {
        if (!DrawBridge.Ready) return;

        try
        {
            if (!DrawBridge.IsLateTicket(__0)) return;

            DrawOnlyTicket(__0);
        }
        catch (Exception e)
        {
            DrawBridge.Error(e);
        }
    }

    private static void DrawOnlyTicket(object ticket)
    {
        DrawBridge.Geom g = DrawBridge.Read(ticket);
        Block block = g.Block;
        if (block == null) return;

        double aw = Math.Abs(g.W);
        double ah = Math.Abs(g.H);
        double left = g.X - aw / 2.0;
        double top = g.Y - ah / 2.0;
        int x0 = (int)left;
        int y0 = (int)top;
        int x1 = (int)(left + aw);
        int y1 = (int)(top + ah);
        if (x1 <= x0 || y1 <= y0) return;

        ClipBox clip = DrawBridge.CurrentClip();

        if (OneWayDataPatch.BlockPassage.TryGetValue(block, out Passage blockGate) && blockGate != Passage.None)
        {
            OneWayShapes.Outline(x0, y0, x1, y1, clip, OneWayShapes.ColorOf(blockGate), OneWayShapes.Reference);

            if (blockGate == Passage.PlayersOnly)
                OneWayEyesTex.Draw(g.X, g.Y, aw, ah, clip, OneWayShapes.Reference.OutlineAlpha);
        }

        Level sub = block.SubLevel;
        List<OneWayTileIndex.Entry> tiles = OneWayTileIndex.For(sub);
        if (tiles == null || tiles.Count == 0 || sub.width <= 0 || sub.height <= 0) return;

        double cellW = (x1 - x0) / (double)sub.width;
        double cellH = (y1 - y0) / (double)sub.height;
        if (cellW < 2.0 && cellH < 2.0) return;

        foreach (OneWayTileIndex.Entry tile in tiles)
        {
            if (tile.X < 0 || tile.Y < 0 || tile.X >= sub.width || tile.Y >= sub.height) continue;

            int col = g.FlipH ? sub.width - 1 - tile.X : tile.X;
            int row = g.FlipV ? tile.Y : sub.height - 1 - tile.Y;
            int cx0 = x0 + (int)Math.Round(col * cellW);
            int cx1 = x0 + (int)Math.Round((col + 1) * cellW);
            int cy0 = y0 + (int)Math.Round(row * cellH);
            int cy1 = y0 + (int)Math.Round((row + 1) * cellH);

            OneWayShapes.Outline(cx0, cy0, cx1, cy1, clip, OneWayShapes.ColorOf(tile.Passage), OneWayShapes.Floor);

            if (tile.Passage == Passage.PlayersOnly)
                OneWayEyesTex.Draw((cx0 + cx1) / 2.0, (cy0 + cy1) / 2.0, cx1 - cx0, cy1 - cy0, clip, OneWayShapes.Floor.OutlineAlpha);
        }
    }
}

[HarmonyPatch]
public class OneWayDrawWallPatch
{
    public static bool Prepare() => DrawBridge.Init();

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(Draw), "DrawWall");

    public static void Postfix(double x, double y, double w, double h, Block block, bool wallFlipH, bool wallFlipV)
    {
        if (!DrawBridge.Ready) return;

        try
        {
            if (block == null) return;
            if (!OneWayDataPatch.BlockPassage.TryGetValue(block, out Passage gate) || gate == Passage.None) return;

            double aw = Math.Abs(w);
            double ah = Math.Abs(h);
            int x0 = (int)(x - aw / 2.0);
            int y0 = (int)(y - ah / 2.0);
            int x1 = (int)(x - aw / 2.0 + aw);
            int y1 = (int)(y - ah / 2.0 + ah);

            OneWayShapes.Outline(x0, y0, x1, y1, DrawBridge.CurrentClip(), OneWayShapes.ColorOf(gate), OneWayShapes.Reference);

            if (gate == Passage.PlayersOnly)
                OneWayEyesTex.Draw(x, y, aw, ah, DrawBridge.CurrentClip(), OneWayShapes.Reference.OutlineAlpha);
        }
        catch (Exception e)
        {
            DrawBridge.Error(e);
        }
    }
}

internal static class OneWayPlayerColor
{
    private const float FadeSpeed = 6f;

    public static readonly Color Fallback = new Color(0.25f, 0.85f, 1f);

    private static Color _smoothed = Fallback;
    private static Color? _observed;

    public static Color Current => _smoothed;

    public static void Tick()
    {
        Color target = _observed ?? Fallback;
        float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0.0001f, 0.1f);
        float k = 1f - Mathf.Exp(-FadeSpeed * dt);
        _smoothed = Color.Lerp(_smoothed, target, k);
    }

    public static void Observe(Block block)
    {
        if (block == null) return;

        Color c = Color.HSVToRGB(block.hue, block.sat, block.val);
        c.a = 1f;
        if (Usable(c)) _observed = c;
    }

    private static bool Usable(Color c)
    {
        if (c.a < 0.05f) return false;
        if (c.r > 0.94f && c.g > 0.94f && c.b > 0.94f) return false;
        return true;
    }
}

internal static class OneWayEyesTex
{
    private const double BigWidth = 200.0;
    private const double MinSize = 10.0;

    private static bool _resolved;
    private static FieldInfo _instanceField;
    private static PropertyInfo _instanceProp;
    private static FieldInfo _bigField, _smallField;
    private static Texture _big, _small;

    private static void Resolve()
    {
        _resolved = true;
        try
        {
            const BindingFlags staticAny = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            const BindingFlags any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            _instanceField = typeof(Draw).GetField("instance", staticAny);
            if (_instanceField == null) _instanceProp = typeof(Draw).GetProperty("instance", staticAny);
            _bigField = typeof(Draw).GetField("PlayerButtonOnlyEyesTex", any);
            _smallField = typeof(Draw).GetField("PlayerButtonOnlyEyesSmallTex", any);

            if (_bigField == null && _smallField == null)
                Plugin.Log?.LogWarning("[OneWay] PlayerButtonOnlyEyesTex / PlayerButtonOnlyEyesSmallTex not found on Draw - no eyes on players-only gates.");
            else if (_instanceField == null && _instanceProp == null &&
                     ((_bigField != null && !_bigField.IsStatic) || (_smallField != null && !_smallField.IsStatic)))
                Plugin.Log?.LogWarning("[OneWay] Draw.instance not found - no eyes on players-only gates.");
        }
        catch (Exception e)
        {
            Plugin.Log?.LogWarning("[OneWay] eyes texture lookup failed: " + e.Message);
        }
    }

    private static object DrawInstance()
    {
        if (_instanceField != null) return _instanceField.GetValue(null);
        if (_instanceProp != null) return _instanceProp.GetValue(null, null);
        return null;
    }

    private static Texture Read(FieldInfo field, ref Texture cache)
    {
        if (cache != null) return cache;
        if (field == null) return null;
        try
        {
            object owner = field.IsStatic ? null : DrawInstance();
            if (!field.IsStatic && owner == null) return null;
            cache = field.GetValue(owner) as Texture;
        }
        catch { }
        return cache;
    }

    public static bool Draw(double cx, double cy, double w, double h, ClipBox clip, float alpha)
    {
        if (!_resolved) Resolve();
        if (w < MinSize || h < MinSize) return false;

        Texture tex = Math.Min(w, h) > BigWidth ? Read(_bigField, ref _big) : Read(_smallField, ref _small);
        if (tex == null || tex.width <= 0 || tex.height <= 0) return false;

        double aspect = tex.width / (double)tex.height;
        double dw, dh;
        if (w / h > aspect) { dh = h; dw = h * aspect; }
        else { dw = w; dh = w / aspect; }
        if (dw < MinSize || dh < MinSize) return false;

        double left = cx - dw / 2.0;
        double top = cy - dh / 2.0;

        double x0 = Math.Max(left, 0);
        double y0 = Math.Max(top, 0);
        double x1 = Math.Min(left + dw, Screen.width);
        double y1 = Math.Min(top + dh, Screen.height);
        if (clip.Enabled)
        {
            x0 = Math.Max(x0, clip.X0);
            y0 = Math.Max(y0, clip.Y0);
            x1 = Math.Min(x1, clip.X1);
            y1 = Math.Min(y1, clip.Y1);
        }
        if (x1 <= x0 || y1 <= y0) return true;

        Rect screen = new Rect((float)x0, (float)y0, (float)(x1 - x0), (float)(y1 - y0));
        Rect uv = new Rect(
            (float)((x0 - left) / dw),
            (float)(1.0 - (y1 - top) / dh),
            (float)((x1 - x0) / dw),
            (float)((y1 - y0) / dh));

        Color previous = GUI.color;
        Color eyes = OneWayPlayerColor.Current;
        eyes.a = alpha;
        GUI.color = eyes;
        GUI.DrawTextureWithTexCoords(screen, tex, uv);
        GUI.color = previous;
        return true;
    }
}

[HarmonyPatch]
public class OneWayColorWatchPatch
{
    public static bool Prepare() => DrawBridge.Init();

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(Draw), "DrawBlock");

    public static void Prefix(object __0)
    {
        if (!DrawBridge.Ready) return;

        try
        {
            Block block = DrawBridge.BlockOf(__0);
            if (block == null || !block.IsPlayer) return;
            OneWayPlayerColor.Observe(block);
        }
        catch (Exception e)
        {
            DrawBridge.Error(e);
        }
    }
}