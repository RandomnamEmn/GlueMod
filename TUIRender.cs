using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace GlueMod;

public enum FrameKind { Flash, Persistent, Slot }

public struct TuiFrame
{
    public string Text;
    public Color Color;
    public bool HasColor;
    public FrameKind Kind;
    public int Slot;

    public TuiFrame(string text, Color? color = null, FrameKind kind = FrameKind.Flash, int slot = 0)
    {
        Text = text;
        Color = color ?? default(Color);
        HasColor = color.HasValue;
        Kind = kind;
        Slot = slot;
    }

    public static TuiFrame Always(string text, Color? color = null) => new TuiFrame(text, color, FrameKind.Persistent);

    public static TuiFrame AtSlot(int slot, string text) => new TuiFrame(text, null, FrameKind.Slot, slot);
}

public interface ITuiOverlay
{
    void CollectFrames(Level level, int x, int y, Block block, List<TuiFrame> frames);
}

public static class TuiOverlays
{
    public static readonly List<ITuiOverlay> All = new List<ITuiOverlay>
    {
        new GlueTuiOverlay(),
        new OneWayTuiOverlay(),
        new ConveyorTuiOverlay(),
        new GateTuiOverlay(),
        new PortalTuiOverlay(),
    };

    private static readonly List<TuiFrame> Scratch = new List<TuiFrame>(8);

    public static List<TuiFrame> Collect(Level level, int x, int y, Block block)
    {
        Scratch.Clear();
        foreach (ITuiOverlay overlay in All) overlay.CollectFrames(level, x, y, block, Scratch);
        return Scratch;
    }
}

public sealed class GlueTuiOverlay : ITuiOverlay
{
    private static readonly string[] H = { "\u2190", "\u2192", "\u2194" };
    private static readonly string[] V = { "\u2191", "\u2193", "\u2195" };

    public void CollectFrames(Level level, int x, int y, Block block, List<TuiFrame> frames)
    {
        GlueDataPatch.TileGlues.TryGetValue((level, x, y), out GlueDir tile);
        if ((tile & GlueDir.Floor) != 0)
            frames.Add(block == null ? TuiFrame.Always("*") : new TuiFrame("*"));
        if (block == null) return;

        GlueDataPatch.BlockGlues.TryGetValue(block, out GlueDir glue);
        if (block.SubLevel == null && !block.IsPlayer) glue |= tile;

        bool u = (glue & GlueDir.Up) != 0, d = (glue & GlueDir.Down) != 0;
        bool l = (glue & GlueDir.Left) != 0, r = (glue & GlueDir.Right) != 0;
        int v = u && d ? 2 : u ? 0 : d ? 1 : -1;
        int h = l && r ? 2 : l ? 0 : r ? 1 : -1;

        if (v >= 0) frames.Add(TuiFrame.AtSlot(2, V[v]));
        if (h >= 0) frames.Add(TuiFrame.AtSlot(3, H[h]));
    }
}

public sealed class OneWayTuiOverlay : ITuiOverlay
{
    private static readonly Color BoxesColor = new Color(1.00f, 0.63f, 0.20f, 1f);
    private static readonly Color BothColor = new Color(1.00f, 0.30f, 0.30f, 1f);
    private static readonly Func<Level, Color> LevelColor = BindLevelColor();

    private static Func<Level, Color> BindLevelColor()
    {
        try
        {
            MethodInfo mi = AccessTools.Method(typeof(Draw), "TUILevelColor");
            if (mi != null) return (Func<Level, Color>)Delegate.CreateDelegate(typeof(Func<Level, Color>), mi);
        }
        catch (Exception e)
        {
            Plugin.Log?.LogWarning($"[TUI] Could not bind Draw.TUILevelColor: {e.Message}");
        }
        return null;
    }

    private static Color GateColor(Passage p)
    {
        if (p == (Passage.PlayersOnly | Passage.BoxesOnly)) return BothColor;
        if ((p & Passage.PlayersOnly) == 0) return BoxesColor;
        Block player = World.FindPlayerBlock();
        return player?.SubLevel == null || LevelColor == null ? Color.white : LevelColor(player.SubLevel);
    }

    public void CollectFrames(Level level, int x, int y, Block block, List<TuiFrame> frames)
    {
        Passage tile = OneWayDataPatch.GetTile(level, x, y);
        if (tile != Passage.None)
        {
            Color c = GateColor(tile);
            frames.Add(block == null ? TuiFrame.Always("g", c) : new TuiFrame("g", c));
        }

        Passage p = OneWayDataPatch.GetBlock(block);
        if (p != Passage.None) frames.Add(new TuiFrame("g", GateColor(p)));
    }
}

public sealed class ConveyorTuiOverlay : ITuiOverlay
{
    private static readonly Color ArrowColor = new Color(0.30f, 0.85f, 1.00f, 1f);
    private const string Arrows = "\u2191\u2193\u2190\u2192";

    public void CollectFrames(Level level, int x, int y, Block block, List<TuiFrame> frames)
    {
        ConveyorDir dir = ConveyorDataPatch.Get(level, x, y);
        if (dir == ConveyorDir.None) return;

        string arrow = Arrows[(int)dir - 1].ToString();
        if (block == null)
        {
            frames.Add(TuiFrame.Always(arrow, ArrowColor));
            return;
        }

        frames.Add(TuiFrame.AtSlot(1, arrow));
        frames.Add(TuiFrame.AtSlot(3, arrow));
    }
}

public sealed class GateTuiOverlay : ITuiOverlay
{
    private static int _refreshedFrame = -1;

    public void CollectFrames(Level level, int x, int y, Block block, List<TuiFrame> frames)
    {
        if (level == null) return;

        if (_refreshedFrame != Time.frameCount)
        {
            _refreshedFrame = Time.frameCount;
            GateDataPatch.Refresh();
        }

        if (GateDataPatch.Boxes.TryGetValue((level, x, y), out GateBox box) && box != null && box.Root != null)
        {
            string text = box.Open ? "." : "X";
            Color c = box.Root.Tint;
            frames.Add(block == null ? TuiFrame.Always(text, c) : new TuiFrame(text, c));
        }

        if (GateDataPatch.Buttons.TryGetValue((level, x, y), out GateButton button) && button != null && button.Root != null)
        {
            Color? c = LinkColor(button.Root.LinkId);
            frames.Add(block == null ? TuiFrame.Always("o", c) : new TuiFrame("o", c));
        }
    }

    private static Color? LinkColor(int linkId)
    {
        foreach (GateBox box in GateDataPatch.Boxes.Values)
        {
            if (box != null && box.Root != null && box.LinkId == linkId) return box.Root.Tint;
        }
        return null;
    }
}

public sealed class PortalTuiOverlay : ITuiOverlay
{
    public void CollectFrames(Level level, int x, int y, Block block, List<TuiFrame> frames)
    {
        PortalInfo portal = PortalDataPatch.Get(level, x, y);
        if (portal == null) return;

        Color c = Color.HSVToRGB(Mathf.Clamp01(portal.H), Mathf.Clamp01(portal.S), Mathf.Clamp01(portal.V));
        frames.Add(block == null ? TuiFrame.Always("\u25A1", c) : new TuiFrame("\u25A1", c));
    }
}

[HarmonyPatch(typeof(Draw), "TUIDrawLevel")]
static class TuiOverlayPatch
{
    static readonly FieldInfo AnimT = AccessTools.Field(typeof(Draw), "tuiAnimT");
    static int step;
    static bool pendingColor;
    static Color pendingColorValue;

    static void Prefix()
    {
        if (AnimT?.GetValue(null) is float t) step = (int)Mathf.Floor(t * 2f);
    }

    static bool IsOp(CodeInstruction c, string name) => c.opcode.Name.StartsWith(name) && !c.opcode.Name.StartsWith(name + "a");

    static bool ShortForm(CodeInstruction c) => char.IsDigit(c.opcode.Name[c.opcode.Name.Length - 1]);

    static int LocalIdx(CodeInstruction c)
    {
        if (ShortForm(c)) return c.opcode.Name[c.opcode.Name.Length - 1] - '0';
        return c.operand is LocalBuilder lb ? lb.LocalIndex
             : c.operand is LocalVariableInfo lvi ? lvi.LocalIndex
             : Convert.ToInt32(c.operand);
    }

    static CodeInstruction Copy(CodeInstruction c) => new CodeInstruction(c.opcode, c.operand);

    static CodeInstruction LoadFromStore(CodeInstruction st)
    {
        OpCode[] loads = { OpCodes.Ldloc_0, OpCodes.Ldloc_1, OpCodes.Ldloc_2, OpCodes.Ldloc_3 };
        if (ShortForm(st)) return new CodeInstruction(loads[LocalIdx(st)]);
        return new CodeInstruction(st.opcode.Name.EndsWith(".s") ? OpCodes.Ldloc_S : OpCodes.Ldloc, st.operand);
    }

    static IEnumerable<CodeInstruction> Transpiler(MethodBase original, IEnumerable<CodeInstruction> instructions)
    {
        var list = instructions.ToList();
        var locals = original.GetMethodBody().LocalVariables;

        int get = list.FindIndex(c => (c.opcode == OpCodes.Call || c.opcode == OpCodes.Callvirt)
                                      && c.operand is MethodBase m && m.Name == "Get" && m.DeclaringType == typeof(Block[,]));
        int draw = list.FindIndex(c => c.opcode == OpCodes.Call && c.operand is MethodInfo m && m.Name == "DrawText");

        if (get < 2 || draw <= get || get + 1 >= list.Count
            || !IsOp(list[get - 1], "ldloc") || !IsOp(list[get - 2], "ldloc") || !IsOp(list[get + 1], "stloc"))
        {
            Plugin.Log?.LogWarning("[TUI] Unexpected TUIDrawLevel IL - overlays are disabled.");
            return list;
        }

        for (int k = draw - 1; k > get && k > draw - 12; k--)
        {
            if (!IsOp(list[k], "ldloc") || !IsOp(list[k + 1], "ldloc")) continue;
            if (locals[LocalIdx(list[k])].LocalType != typeof(string)) continue;
            if (locals[LocalIdx(list[k + 1])].LocalType != typeof(Color)) continue;

            list.Insert(k + 2, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(TuiOverlayPatch), nameof(ApplyColor))));
            list.InsertRange(k + 1, new[]
            {
                new CodeInstruction(OpCodes.Ldarg_0),
                Copy(list[get - 2]),
                Copy(list[get - 1]),
                LoadFromStore(list[get + 1]),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(TuiOverlayPatch), nameof(ApplyText))),
            });
            return list;
        }

        Plugin.Log?.LogWarning("[TUI] Could not find the DrawText arguments in TUIDrawLevel - overlays are disabled.");
        return list;
    }

    public static string ApplyText(string text, Level level, int x, int y, Block block)
    {
        pendingColor = false;

        List<TuiFrame> frames = TuiOverlays.Collect(level, x, y, block);
        int slot = step % 4, flashN = 0, persistN = 0, slotIdx = -1;
        for (int i = 0; i < frames.Count; i++)
        {
            if (frames[i].Kind == FrameKind.Flash) flashN++;
            else if (frames[i].Kind == FrameKind.Persistent) persistN++;
            else if (slotIdx < 0 && frames[i].Slot == slot) slotIdx = i;
        }

        int pick = slot == 0 && flashN > 0 ? Nth(frames, FrameKind.Flash, step / 4 % flashN)
                 : slotIdx >= 0 ? slotIdx
                 : persistN > 0 ? Nth(frames, FrameKind.Persistent, step / 4 % persistN)
                 : -1;
        if (pick < 0) return text;

        TuiFrame chosen = frames[pick];
        if (chosen.HasColor && Draw.DrawStyle == Draw.DS.TUI_COLOR)
        {
            pendingColor = true;
            pendingColorValue = chosen.Color;
        }
        return chosen.Text;
    }

    static int Nth(List<TuiFrame> frames, FrameKind kind, int n)
    {
        for (int i = 0; i < frames.Count; i++)
            if (frames[i].Kind == kind && n-- == 0) return i;
        return -1;
    }

    public static Color ApplyColor(Color color)
    {
        if (!pendingColor) return color;
        pendingColor = false;
        return pendingColorValue;
    }
}