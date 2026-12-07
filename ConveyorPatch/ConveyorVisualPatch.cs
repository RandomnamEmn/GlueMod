using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace GlueMod;

internal static class ConveyorTileIndex
{
    public struct Entry
    {
        public int X, Y;
        public ConveyorDir Dir;
        public bool On;
        public Color? Tint;
    }

    private static readonly Dictionary<Level, List<Entry>> ByLevel = new Dictionary<Level, List<Entry>>();
    private static readonly Stack<List<Entry>> Pool = new Stack<List<Entry>>();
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

        foreach (List<Entry> list in ByLevel.Values)
        {
            list.Clear();
            Pool.Push(list);
        }
        ByLevel.Clear();

        if (ConveyorDataPatch.Links.Count > 0) GateDataPatch.Refresh();

        foreach (KeyValuePair<(Level, int, int), ConveyorDir> pair in ConveyorDataPatch.TileConveyors)
        {
            (Level level, int x, int y) = pair.Key;
            if (level == null || pair.Value == ConveyorDir.None) continue;

            if (!ByLevel.TryGetValue(level, out List<Entry> list))
            {
                list = Pool.Count > 0 ? Pool.Pop() : new List<Entry>();
                ByLevel[level] = list;
            }
            list.Add(new Entry { X = x, Y = y, Dir = pair.Value, On = ConveyorDataPatch.IsOn(level, x, y), Tint = ConveyorDataPatch.TintAt(level, x, y) });
        }
    }
}

internal static class ConveyorArrow
{
    private const float Alpha = 0.55f;
    private const float OffAlpha = 0.18f;
    private const float SizeFrac = 0.62f;
    private const float Units = 64f;

    private static readonly int[] Tiers = { 64, 128, 256, 512 };
    private static readonly Texture2D[][] Textures = NewCache();
    private static bool _preloaded;

    private static Texture2D[][] NewCache()
    {
        Texture2D[][] cache = new Texture2D[Tiers.Length][];
        for (int i = 0; i < cache.Length; i++) cache[i] = new Texture2D[5];
        return cache;
    }

    public static void Preload()
    {
        if (_preloaded) return;
        _preloaded = true;

        for (int tier = 0; tier < Tiers.Length; tier++)
        {
            for (int d = 1; d <= 4; d++) TextureAt(tier, (ConveyorDir)d);
        }

        TexBuild.ReleaseScratch();
    }

    private static Texture2D TextureAt(int tier, ConveyorDir dir)
    {
        Texture2D[] cache = Textures[tier];
        int key = (int)dir;
        if (cache[key] == null) cache[key] = BuildFor(Tiers[tier], dir);
        return cache[key];
    }

    private static Texture2D BuildFor(int size, ConveyorDir dir)
    {
        float scale = size / Units;
        return TexBuild.Build("ConveyorArrowTex_" + dir + "_" + size, size, size, true, (px, py) =>
        {
            Rotate(dir, (float)px / scale, (float)py / scale, out float u, out float v);
            float shaft = BoxDist(u, v, 10f, 26f, 38f, 38f);
            float head = TriangleDist(u, v, 34f, 14f, 34f, 50f, 57f, 32f);
            return Mathf.Clamp01(0.5f - Mathf.Min(shaft, head) * scale);
        });
    }

    private static void Rotate(ConveyorDir dir, float px, float py, out float u, out float v)
    {
        switch (dir)
        {
            case ConveyorDir.Left: u = Units - px; v = py; break;
            case ConveyorDir.Up: u = py; v = px; break;
            case ConveyorDir.Down: u = Units - py; v = px; break;
            default: u = px; v = py; break;
        }
    }

    private static float BoxDist(float px, float py, float x0, float y0, float x1, float y1)
    {
        float cx = (x0 + x1) * 0.5f, cy = (y0 + y1) * 0.5f;
        float bx = (x1 - x0) * 0.5f, by = (y1 - y0) * 0.5f;
        float dx = Mathf.Abs(px - cx) - bx;
        float dy = Mathf.Abs(py - cy) - by;
        return Mathf.Max(dx, dy) + Mathf.Min(Mathf.Max(dx, dy), 0f);
    }

    private static float TriangleDist(float px, float py, float ax, float ay, float bx, float by, float cx, float cy)
    {
        float d1 = Cross(px, py, ax, ay, bx, by);
        float d2 = Cross(px, py, bx, by, cx, cy);
        float d3 = Cross(px, py, cx, cy, ax, ay);
        bool inside = !((d1 < 0f || d2 < 0f || d3 < 0f) && (d1 > 0f || d2 > 0f || d3 > 0f));

        float edge = Mathf.Min(Mathf.Min(SegDist(px, py, ax, ay, bx, by), SegDist(px, py, bx, by, cx, cy)), SegDist(px, py, cx, cy, ax, ay));
        return inside ? -edge : edge;
    }

    private static float Cross(float px, float py, float ax, float ay, float bx, float by)
    {
        return (bx - ax) * (py - ay) - (by - ay) * (px - ax);
    }

    private static float SegDist(float px, float py, float ax, float ay, float bx, float by)
    {
        float abx = bx - ax, aby = by - ay;
        float apx = px - ax, apy = py - ay;
        float lenSq = abx * abx + aby * aby;
        float t = lenSq > 0f ? Mathf.Clamp01((apx * abx + apy * aby) / lenSq) : 0f;
        float qx = ax + abx * t - px;
        float qy = ay + aby * t - py;
        return Mathf.Sqrt(qx * qx + qy * qy);
    }

    public static ConveyorDir MirrorFor(ConveyorDir dir, bool flipH, bool flipV)
    {
        if (flipH) dir = dir == ConveyorDir.Left ? ConveyorDir.Right : dir == ConveyorDir.Right ? ConveyorDir.Left : dir;
        if (flipV) dir = dir == ConveyorDir.Up ? ConveyorDir.Down : dir == ConveyorDir.Down ? ConveyorDir.Up : dir;
        return dir;
    }

    public static void Draw(double cx, double cy, double w, double h, ConveyorDir dir, bool on, Color? tint, ClipBox clip)
    {
        if (dir == ConveyorDir.None) return;
        double side = Math.Min(w, h) * SizeFrac;
        if (side < 6.0) return;

        Texture2D tex = TextureAt(TexBuild.TierFor(Tiers, side), dir);
        if (tex == null) return;

        double left = cx - side / 2.0;
        double top = cy - side / 2.0;

        double x0 = Math.Max(left, 0);
        double y0 = Math.Max(top, 0);
        double x1 = Math.Min(left + side, Screen.width);
        double y1 = Math.Min(top + side, Screen.height);
        if (clip.Enabled)
        {
            x0 = Math.Max(x0, clip.X0);
            y0 = Math.Max(y0, clip.Y0);
            x1 = Math.Min(x1, clip.X1);
            y1 = Math.Min(y1, clip.Y1);
        }
        if (x1 <= x0 || y1 <= y0) return;

        Rect screen = new Rect((float)x0, (float)y0, (float)(x1 - x0), (float)(y1 - y0));
        Rect uv = new Rect(
            (float)((x0 - left) / side),
            (float)(1.0 - (y1 - top) / side),
            (float)((x1 - x0) / side),
            (float)((y1 - y0) / side));

        Color previous = GUI.color;
        Color baseColor = tint ?? Color.white;
        GUI.color = new Color(baseColor.r, baseColor.g, baseColor.b, on ? Alpha : OffAlpha);
        GUI.DrawTextureWithTexCoords(screen, tex, uv);
        GUI.color = previous;
    }
}

[HarmonyPatch]
public class ConveyorDrawBlockPatch
{
    public static bool Prepare()
    {
        if (!DrawBridge.Init()) return false;

        ConveyorArrow.Preload();
        return true;
    }

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(Draw), "DrawBlock");
    public static void Postfix(object __0)
    {
        if (!DrawBridge.Ready) return;

        try
        {
            DrawConveyorTiles(__0);
        }
        catch (Exception e)
        {
            DrawBridge.Error(e);
        }
    }

    private static void DrawConveyorTiles(object ticket)
    {
        DrawBridge.Geom g = DrawBridge.Read(ticket);
        Block block = g.Block;
        if (block == null) return;

        Level sub = block.SubLevel;
        List<ConveyorTileIndex.Entry> tiles = ConveyorTileIndex.For(sub);
        if (tiles == null || tiles.Count == 0 || sub.width <= 0 || sub.height <= 0) return;

        double aw = Math.Abs(g.W);
        double ah = Math.Abs(g.H);
        double left = g.X - aw / 2.0;
        double top = g.Y - ah / 2.0;
        int x0 = (int)left;
        int y0 = (int)top;
        int x1 = (int)(left + aw);
        int y1 = (int)(top + ah);
        if (x1 <= x0 || y1 <= y0) return;

        double cellW = (x1 - x0) / (double)sub.width;
        double cellH = (y1 - y0) / (double)sub.height;
        if (cellW < 2.0 && cellH < 2.0) return;

        ClipBox clip = DrawBridge.CurrentClip();

        foreach (ConveyorTileIndex.Entry tile in tiles)
        {
            if (tile.X < 0 || tile.Y < 0 || tile.X >= sub.width || tile.Y >= sub.height) continue;

            int col = g.FlipH ? sub.width - 1 - tile.X : tile.X;
            int row = g.FlipV ? tile.Y : sub.height - 1 - tile.Y;
            int cx0 = x0 + (int)Math.Round(col * cellW);
            int cx1 = x0 + (int)Math.Round((col + 1) * cellW);
            int cy0 = y0 + (int)Math.Round(row * cellH);
            int cy1 = y0 + (int)Math.Round((row + 1) * cellH);

            ConveyorDir dir = ConveyorArrow.MirrorFor(tile.Dir, g.FlipH, g.FlipV);
            ConveyorArrow.Draw((cx0 + cx1) / 2.0, (cy0 + cy1) / 2.0, cx1 - cx0, cy1 - cy0, dir, tile.On, tile.Tint, clip);
        }
    }
}