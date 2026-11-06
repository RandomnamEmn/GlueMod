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
    private const int TextureSize = 512;
    private const float BaseInset = 0.08f;
    private const float ActiveInset = 0.04f;
    private const float PulseInset = 0.025f;
    private const float PulseSpeed = 2.5f;
    private const float LinkedAlpha = 0.85f;
    private const float ActiveAlpha = 1f;
    private const float UnlinkedAlpha = 0.3f;

    private static Texture2D _ring;

    private static Texture2D Ring
    {
        get
        {
            if (_ring == null) _ring = BuildRing();
            return _ring;
        }
    }

    private static Texture2D BuildRing()
    {
        var tex = new Texture2D(TextureSize, TextureSize, TextureFormat.RGBA32, true);
        var pixels = new Color32[TextureSize * TextureSize];
        float c = (TextureSize - 1) / 2f;

        for (int y = 0; y < TextureSize; y++)
        {
            for (int x = 0; x < TextureSize; x++)
            {
                float dx = (x - c) / c;
                float dy = (y - c) / c;
                float d = Mathf.Sqrt(dx * dx + dy * dy);

                float ring = Mathf.Clamp01(Mathf.Min((d - 0.58f) / 0.04f, (0.88f - d) / 0.04f));
                float dot = Mathf.Clamp01((0.24f - d) / 0.04f) * 0.7f;
                float fill = d < 0.58f ? 0.12f : 0f;

                float alpha = Mathf.Max(Mathf.Max(ring, dot), fill);
                pixels[y * TextureSize + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
            }
        }

        tex.SetPixels32(pixels);
        tex.filterMode = FilterMode.Trilinear;
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.hideFlags = HideFlags.HideAndDontSave;
        tex.Apply(true);
        return tex;
    }

    public static void DrawTicket(object ticket)
    {
        DrawBridge.Geom g = DrawBridge.Read(ticket);
        Block block = g.Block;
        if (block == null) return;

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
            bool linked = PortalDataPatch.IsLinked(info);

            float inset = (active ? ActiveInset : BaseInset) + PulseInset * Mathf.Sin(Time.time * PulseSpeed + info.Id);
            int pad = Math.Max(0, Mathf.RoundToInt(Math.Min(cx1 - cx0, cy1 - cy0) * inset));

            Color color = Color.HSVToRGB(Mathf.Repeat(info.H, 1f), Mathf.Clamp01(info.S), Mathf.Clamp01(info.V));
            color.a = !linked ? UnlinkedAlpha : active ? ActiveAlpha : LinkedAlpha;

            DrawTexture(cx0 + pad, cy0 + pad, cx1 - pad, cy1 - pad, clip, color);
        }
    }

    private static void DrawTexture(int x0, int y0, int x1, int y1, ClipBox clip, Color color)
    {
        float w = x1 - x0;
        float h = y1 - y0;
        if (w <= 0f || h <= 0f) return;

        int cx0 = Math.Max(x0, 0);
        int cy0 = Math.Max(y0, 0);
        int cx1 = Math.Min(x1, Screen.width);
        int cy1 = Math.Min(y1, Screen.height);
        if (clip.Enabled)
        {
            cx0 = Math.Max(cx0, clip.X0);
            cy0 = Math.Max(cy0, clip.Y0);
            cx1 = Math.Min(cx1, clip.X1);
            cy1 = Math.Min(cy1, clip.Y1);
        }
        if (cx1 <= cx0 || cy1 <= cy0) return;

        var uv = new Rect((cx0 - x0) / w, 1f - (cy1 - y0) / h, (cx1 - cx0) / w, (cy1 - cy0) / h);

        Color previous = GUI.color;
        GUI.color = color;
        GUI.DrawTextureWithTexCoords(new Rect(cx0, cy0, cx1 - cx0, cy1 - cy0), Ring, uv);
        GUI.color = previous;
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
