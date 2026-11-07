using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace GlueMod;

internal static class PortalTileIndex
{
    private static readonly Dictionary<Level, List<PortalInfo>> ByLevel = new Dictionary<Level, List<PortalInfo>>();
    private static int _frame = -1;

    public static List<PortalInfo> For(Level level)
    {
        if (level == null) return null;
        if (_frame != Time.frameCount) Rebuild();
        return ByLevel.TryGetValue(level, out List<PortalInfo> list) ? list : null;
    }

    public static bool Has(Level level)
    {
        List<PortalInfo> list = For(level);
        return list != null && list.Count > 0;
    }

    private static void Rebuild()
    {
        _frame = Time.frameCount;
        PortalDataPatch.EnsureBuilt();
        foreach (List<PortalInfo> list in ByLevel.Values) list.Clear();

        foreach (PortalInfo info in PortalDataPatch.TilePortals.Values)
        {
            if (info.Level == null) continue;

            if (!ByLevel.TryGetValue(info.Level, out List<PortalInfo> list))
            {
                list = new List<PortalInfo>();
                ByLevel[info.Level] = list;
            }
            list.Add(info);
        }
    }
}

internal static class PortalDraw
{
    private const float BaseInset = 0.08f;
    private const float ActiveInset = 0.04f;
    private const float PulseInset = 0.025f;
    private const float PulseSpeed = 2.5f;
    private const float LinkedAlpha = 0.85f;
    private const float ActiveAlpha = 1f;
    private const float UnlinkedAlpha = 0.3f;
    private const float OneLayerUpFade = 0.5f;
    private const float FillAlpha = 0.30f;
    private const float RingOuter = 0.88f;
    private const float RingInner = 0.58f;

    private static FieldInfo _depthField;
    private static int _gateFrame = -1;

    private static int DepthOf(object ticket)
    {
        if (_depthField == null) _depthField = AccessTools.Field(ticket.GetType(), "depth");
        return _depthField == null ? 0 : (int)_depthField.GetValue(ticket);
    }

    private static float LayerFade(int depth)
    {
        if (depth >= 0) return 1f;
        return depth == -1 ? OneLayerUpFade : 0f;
    }

    private static bool GateClosed(Level level, int x, int y)
    {
        if (level == null || GateDataPatch.Boxes.Count == 0) return false;

        if (_gateFrame != Time.frameCount)
        {
            _gateFrame = Time.frameCount;
            GateDataPatch.Refresh();
        }

        return GateDataPatch.Boxes.TryGetValue((level, x, y), out GateBox box) && box != null && box.Root != null && !box.Open;
    }

    private static bool Blocked(PortalInfo info)
    {
        if (GateClosed(info.Level, info.X, info.Y)) return true;
        return PortalDataPatch.TryGetExit(info.Level, info.X, info.Y, out PortalInfo exit) && GateClosed(exit.Level, exit.X, exit.Y);
    }

    public static void DrawTicket(object ticket)
    {
        DrawBridge.Geom g = DrawBridge.Read(ticket);
        Block block = g.Block;
        if (block == null) return;

        float fade = LayerFade(DepthOf(ticket));
        if (fade <= 0f) return;

        Level sub = block.SubLevel;
        List<PortalInfo> portals = PortalTileIndex.For(sub);
        if (portals == null || portals.Count == 0 || sub.width <= 0 || sub.height <= 0) return;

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

        foreach (PortalInfo info in portals)
        {
            if (info.X < 0 || info.Y < 0 || info.X >= sub.width || info.Y >= sub.height) continue;

            int col = g.FlipH ? sub.width - 1 - info.X : info.X;
            int row = g.FlipV ? info.Y : sub.height - 1 - info.Y;
            int cx0 = x0 + (int)Math.Round(col * cellW);
            int cx1 = x0 + (int)Math.Round((col + 1) * cellW);
            int cy0 = y0 + (int)Math.Round(row * cellH);
            int cy1 = y0 + (int)Math.Round((row + 1) * cellH);

            Block occupant = sub.blocks[info.X, info.Y];
            bool active = occupant != null && !ReferenceEquals(occupant, World.dummyBlock);
            bool linked = PortalDataPatch.IsLinked(info) && !Blocked(info);

            float inset = (active ? ActiveInset : BaseInset) + PulseInset * Mathf.Sin(Time.time * PulseSpeed + info.Id);
            int pad = Math.Max(0, Mathf.RoundToInt(Math.Min(cx1 - cx0, cy1 - cy0) * inset));

            Color color = Color.HSVToRGB(Mathf.Repeat(info.H, 1f), Mathf.Clamp01(info.S), Mathf.Clamp01(info.V));
            color.a = (!linked ? UnlinkedAlpha : active ? ActiveAlpha : LinkedAlpha) * fade;

            DrawPortal(cx0 + pad, cy0 + pad, cx1 - pad, cy1 - pad, clip, color);
        }
    }

    private static void DrawPortal(int x0, int y0, int x1, int y1, ClipBox clip, Color color)
    {
        float w = x1 - x0;
        float h = y1 - y0;
        if (w <= 0f || h <= 0f) return;

        float cx = (x0 + x1) / 2f;
        float cy = (y0 + y1) / 2f;
        float hw = w / 2f;
        float hh = h / 2f;

        float ox0 = cx - hw * RingOuter;
        float ox1 = cx + hw * RingOuter;
        float oy0 = cy - hh * RingOuter;
        float oy1 = cy + hh * RingOuter;
        float ix0 = cx - hw * RingInner;
        float ix1 = cx + hw * RingInner;
        float iy0 = cy - hh * RingInner;
        float iy1 = cy + hh * RingInner;

        Color fill = color;
        fill.a = color.a * FillAlpha;

        Color previous = GUI.color;
        FillRect(ix0, iy0, ix1, iy1, clip, fill);
        FillRect(ox0, oy0, ox1, iy0, clip, color);
        FillRect(ox0, iy1, ox1, oy1, clip, color);
        FillRect(ox0, iy0, ix0, iy1, clip, color);
        FillRect(ix1, iy0, ox1, iy1, clip, color);
        GUI.color = previous;
    }

    private static void FillRect(float x0, float y0, float x1, float y1, ClipBox clip, Color color)
    {
        int cx0 = Math.Max(Mathf.RoundToInt(x0), 0);
        int cy0 = Math.Max(Mathf.RoundToInt(y0), 0);
        int cx1 = Math.Min(Mathf.RoundToInt(x1), Screen.width);
        int cy1 = Math.Min(Mathf.RoundToInt(y1), Screen.height);
        if (clip.Enabled)
        {
            cx0 = Math.Max(cx0, clip.X0);
            cy0 = Math.Max(cy0, clip.Y0);
            cx1 = Math.Min(cx1, clip.X1);
            cy1 = Math.Min(cy1, clip.Y1);
        }
        if (cx1 <= cx0 || cy1 <= cy0) return;

        GUI.color = color;
        GUI.DrawTexture(new Rect(cx0, cy0, cx1 - cx0, cy1 - cy0), Texture2D.whiteTexture);
    }
}

[HarmonyPatch]
public class PortalDrawBlockPatch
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
            if (block == null || !PortalTileIndex.Has(block.SubLevel)) return;

            DrawBridge.EnqueueLate(__0);
        }
        catch (Exception e)
        {
            DrawBridge.Error(e);
        }
    }
}

[HarmonyPatch]
public class PortalDrawTicketPatch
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
            if (DrawBridge.IsLateTicket(__0)) PortalDraw.DrawTicket(__0);
        }
        catch (Exception e)
        {
            DrawBridge.Error(e);
        }
    }
}