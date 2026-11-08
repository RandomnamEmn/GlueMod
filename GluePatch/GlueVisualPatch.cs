using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace GlueMod;

internal static class GlueDraw
{
    public static void DrawGlueTicket(object ticket)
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

        bool parentH = g.Phantom ? g.FlipH != (block.FlipH != block.FadeFlipH) : g.FlipH != block.FlipH;
        bool parentV = g.Phantom ? g.FlipV != (Modded.FlipV(block) != Modded.FadeFlipV(block)) : g.FlipV != Modded.FlipV(block);

        if (GlueDataPatch.BlockGlues.TryGetValue(block, out GlueDir blockGlue) && blockGlue != GlueDir.None)
        {
            GlueDir glue = blockGlue;
            if (g.Phantom)
            {
                if (block.FadeFlipH) glue = GlueShapes.MirrorHorizontal(glue);
                if (Modded.FadeFlipV(block)) glue = GlueShapes.MirrorVertical(glue);
            }
            if (parentH) glue = GlueShapes.MirrorHorizontal(glue);
            if (parentV) glue = GlueShapes.MirrorVertical(glue);
            if (g.W < 0.0 && !parentH) glue = GlueShapes.MirrorHorizontal(glue);
            if (g.H < 0.0 && !parentV) glue = GlueShapes.MirrorVertical(glue);
            GlueShapes.Draw(x0, y0, x1, y1, glue, clip);
        }

        Level sub = block.SubLevel;
        List<TileGlueIndex.Entry> tiles = TileGlueIndex.For(sub);
        if (tiles == null || tiles.Count == 0 || sub.width <= 0 || sub.height <= 0) return;

        double cellW = (x1 - x0) / (double)sub.width;
        double cellH = (y1 - y0) / (double)sub.height;
        if (cellW < 2.0 && cellH < 2.0) return;

        foreach (TileGlueIndex.Entry tile in tiles)
        {
            if (tile.X < 0 || tile.Y < 0 || tile.X >= sub.width || tile.Y >= sub.height) continue;

            int col = g.FlipH ? sub.width - 1 - tile.X : tile.X;
            int row = g.FlipV ? tile.Y : sub.height - 1 - tile.Y;
            int cx0 = x0 + (int)Math.Round(col * cellW);
            int cx1 = x0 + (int)Math.Round((col + 1) * cellW);
            int cy0 = y0 + (int)Math.Round(row * cellH);
            int cy1 = y0 + (int)Math.Round((row + 1) * cellH);

            GlueDir glue = tile.Glue;
            if (g.FlipH) glue = GlueShapes.MirrorHorizontal(glue);
            if (g.FlipV) glue = GlueShapes.MirrorVertical(glue);
            GlueShapes.Draw(cx0, cy0, cx1, cy1, glue, clip);
        }
    }

    public static void DrawWallGlue(double x, double y, double w, double h, Block block, bool flipH, bool flipV)
    {
        if (block == null) return;
        if (!GlueDataPatch.BlockGlues.TryGetValue(block, out GlueDir glue) || glue == GlueDir.None) return;

        double aw = Math.Abs(w);
        double ah = Math.Abs(h);
        int x0 = (int)(x - aw / 2.0);
        int y0 = (int)(y - ah / 2.0);
        int x1 = (int)(x - aw / 2.0 + aw);
        int y1 = (int)(y - ah / 2.0 + ah);

        if (flipH) glue = GlueShapes.MirrorHorizontal(glue);
        if (flipV) glue = GlueShapes.MirrorVertical(glue);
        GlueShapes.Draw(x0, y0, x1, y1, glue, DrawBridge.CurrentClip());
    }
}

internal static class TileGlueIndex
{
    public struct Entry
    {
        public int X, Y;
        public GlueDir Glue;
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
        foreach (List<Entry> list in ByLevel.Values) list.Clear();

        foreach (KeyValuePair<(Level, int, int), GlueDir> pair in GlueDataPatch.TileGlues)
        {
            Level level = pair.Key.Item1;
            if (level == null || pair.Value == GlueDir.None) continue;

            if (!ByLevel.TryGetValue(level, out List<Entry> list))
            {
                list = new List<Entry>();
                ByLevel[level] = list;
            }
            list.Add(new Entry { X = pair.Key.Item2, Y = pair.Key.Item3, Glue = pair.Value });
        }
    }
}

internal static class GlueShapes
{
    private static readonly Color GlueColor = new Color(0.2f, 1f, 0.35f, 0.8f);
    private const float FaceThickness = 0.1f;
    private const float OutlineThickness = 0.07f;

    public static GlueDir MirrorHorizontal(GlueDir glue)
    {
        bool left = (glue & GlueDir.Left) != 0;
        bool right = (glue & GlueDir.Right) != 0;
        glue &= ~(GlueDir.Left | GlueDir.Right);
        if (left) glue |= GlueDir.Right;
        if (right) glue |= GlueDir.Left;
        return glue;
    }

    public static GlueDir MirrorVertical(GlueDir glue)
    {
        bool up = (glue & GlueDir.Up) != 0;
        bool down = (glue & GlueDir.Down) != 0;
        glue &= ~(GlueDir.Up | GlueDir.Down);
        if (up) glue |= GlueDir.Down;
        if (down) glue |= GlueDir.Up;
        return glue;
    }

    public static void Draw(int x0, int y0, int x1, int y1, GlueDir glue, ClipBox clip)
    {
        int w = x1 - x0;
        int h = y1 - y0;
        if (w <= 0 || h <= 0 || glue == GlueDir.None) return;

        Color color = GlueColor;

        if ((glue & GlueDir.Floor) != 0)
        {
            int o = Math.Max(1, Mathf.RoundToInt(Math.Min(w, h) * OutlineThickness));
            Fill(x0, y0, x1, y0 + o, clip, color);
            Fill(x0, y1 - o, x1, y1, clip, color);
            Fill(x0, y0 + o, x0 + o, y1 - o, clip, color);
            Fill(x1 - o, y0 + o, x1, y1 - o, clip, color);
            return;
        }

        int t = Math.Max(1, Mathf.RoundToInt(Math.Min(w, h) * FaceThickness));
        bool up = (glue & GlueDir.Up) != 0;
        bool down = (glue & GlueDir.Down) != 0;
        bool left = (glue & GlueDir.Left) != 0;
        bool right = (glue & GlueDir.Right) != 0;

        if (up) Fill(x0, y0, x1, y0 + t, clip, color);
        if (down) Fill(x0, y1 - t, x1, y1, clip, color);

        int sideY0 = y0 + (up ? t : 0);
        int sideY1 = y1 - (down ? t : 0);
        if (sideY1 > sideY0)
        {
            if (left) Fill(x0, sideY0, x0 + t, sideY1, clip, color);
            if (right) Fill(x1 - t, sideY0, x1, sideY1, clip, color);
        }
    }

    private static void Fill(int x0, int y0, int x1, int y1, ClipBox clip, Color color)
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
public class GlueDrawBlockPatch
{
    public static bool Prepare()
    {
        return DrawBridge.Init();
    }

    public static MethodBase TargetMethod()
    {
        return AccessTools.Method(typeof(Draw), "DrawBlock");
    }

    public static void Postfix(object __0)
    {
        if (!DrawBridge.Ready) return;

        try
        {
            Block block = DrawBridge.BlockOf(__0);
            if (block == null) return;
            if (!GlueDataPatch.BlockGlues.ContainsKey(block) && !TileGlueIndex.Has(block.SubLevel)) return;

            DrawBridge.EnqueueLate(__0);
        }
        catch (Exception e)
        {
            DrawBridge.Error(e);
        }
    }
}

[HarmonyPatch]
public class GlueDrawTicketPatch
{
    public static bool Prepare()
    {
        return DrawBridge.Init();
    }

    public static MethodBase TargetMethod()
    {
        return AccessTools.Method(typeof(Draw), "DrawThisTicket");
    }

    public static void Postfix(object __0)
    {
        if (!DrawBridge.Ready) return;

        try
        {
            if (DrawBridge.IsLateTicket(__0)) GlueDraw.DrawGlueTicket(__0);
        }
        catch (Exception e)
        {
            DrawBridge.Error(e);
        }
    }
}

[HarmonyPatch]
public class GlueDrawWallPatch
{
    public static bool Prepare()
    {
        return DrawBridge.Init() && Modded.HasWallFlipV;
    }

    public static MethodBase TargetMethod()
    {
        return AccessTools.Method(typeof(Draw), "DrawWall");
    }

    public static void Postfix(double x, double y, double w, double h, Block block, bool wallFlipH, bool wallFlipV)
    {
        if (!DrawBridge.Ready) return;

        try
        {
            GlueDraw.DrawWallGlue(x, y, w, h, block, wallFlipH, wallFlipV);
        }
        catch (Exception e)
        {
            DrawBridge.Error(e);
        }
    }
}

[HarmonyPatch(typeof(Block), "UpdateAnimation")]
public class GlueAnimationPatch
{
    private const float Epsilon = 0.001f;
    private const int MaxErrors = 5;

    private static int _errors;
    private static bool _disabled;

    public static bool Prepare()
    {
        return Compat.MethodExists(typeof(Block), "UpdateAnimation");
    }

    public static void Postfix(Block __instance, bool increment)
    {
        if (_disabled) return;

        try
        {
            if (!__instance.Moving) return;
            if (__instance.Anim != Block.AnimType.NORMAL) return;

            foreach (Block neighbor in GlueMovementPatch.GetGluedGroup(__instance))
            {
                if (neighbor == __instance) continue;
                if (!neighbor.Moving) continue;
                if (neighbor.Anim != Block.AnimType.NORMAL) continue;
                if (!SameMotion(__instance, neighbor)) continue;

                neighbor.DrawXOffset = __instance.DrawXOffset;
                neighbor.DrawYOffset = __instance.DrawYOffset;
                neighbor.DrawXScale = __instance.DrawXScale;
                neighbor.DrawYScale = __instance.DrawYScale;
            }
        }
        catch (Exception e)
        {
            if (++_errors >= MaxErrors)
            {
                _disabled = true;
                Plugin.Log?.LogWarning("[Glue] Animation sync disabled after repeated errors.");
            }
            Plugin.Log?.LogDebug($"Glue animation sync skipped: {e.Message}");
        }
    }

    private static bool SameMotion(Block a, Block b)
    {
        if (a.OuterLevel != b.OuterLevel) return false;

        return Near(a.AnimLength, b.AnimLength)
            && Near(a.DrawXOffsetStart, b.DrawXOffsetStart)
            && Near(a.DrawYOffsetStart, b.DrawYOffsetStart)
            && Near(a.DrawXOffsetTo, b.DrawXOffsetTo)
            && Near(a.DrawYOffsetTo, b.DrawYOffsetTo)
            && Near(a.DrawXScaleStart, b.DrawXScaleStart)
            && Near(a.DrawYScaleStart, b.DrawYScaleStart);
    }

    private static bool Near(float a, float b)
    {
        return Mathf.Abs(a - b) <= Epsilon;
    }
}

[HarmonyPatch]
public class GlueDrawWallVanillaPatch
{
    public static bool Prepare()
    {
        return DrawBridge.Init() && !Modded.HasWallFlipV;
    }

    public static MethodBase TargetMethod()
    {
        return AccessTools.Method(typeof(Draw), "DrawWall");
    }

    public static void Postfix(double x, double y, double w, double h, Block block, bool wallFlipH)
    {
        if (!DrawBridge.Ready) return;

        try
        {
            GlueDraw.DrawWallGlue(x, y, w, h, block, wallFlipH, false);
        }
        catch (Exception e)
        {
            DrawBridge.Error(e);
        }
    }
}