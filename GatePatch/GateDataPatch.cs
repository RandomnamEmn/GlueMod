using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace GlueMod;

public abstract class GateTile<T> where T : GateTile<T>
{
    public Level Level;
    public int X, Y;
    public int LinkId;
    public bool Inverse;
    public bool Connected;
    public T Root;
    public int Mask;

    public abstract void CopyFrom(T source);
}

public sealed class GateButton : GateTile<GateButton>
{
    public float Hue = 0.55f;
    public float Sat = 0.85f;
    public float Val = 1f;
    public bool Partial;
    public bool Toggle;
    public bool Latched;
    public bool Pressed;
    public bool? AnnouncedPressed;

    public Color Tint => Color.HSVToRGB(Mathf.Clamp01(Hue), Mathf.Clamp01(Sat), Mathf.Clamp01(Val));

    public override void CopyFrom(GateButton source)
    {
        LinkId = source.LinkId;
        Hue = source.Hue;
        Sat = source.Sat;
        Val = source.Val;
        Inverse = source.Inverse;
        Partial = source.Partial;
        Toggle = source.Toggle;
    }
}

public sealed class GateBox : GateTile<GateBox>
{
    public bool RequireAll;
    public bool Open;
    public float Openness = -1f;

    public Color Tint => GateDataPatch.TintFor(LinkId);

    public override void CopyFrom(GateBox source)
    {
        LinkId = source.LinkId;
        Inverse = source.Inverse;
        RequireAll = source.RequireAll;
    }
}

public static class GateDataPatch
{
    private const float MinValue = 0.05f;

    private static readonly Color UnlinkedTint = new Color(0.72f, 0.72f, 0.78f);

    private static readonly Dictionary<int, Color> LinkTints = new();

    private struct LinkState
    {
        public bool AnySatisfied;
        public bool AnyPartialSatisfied;
        public bool AnyHardUnsatisfied;
        public int HardCount;

        public void Add(GateButton button)
        {
            bool satisfied = (button.Toggle ? button.Latched : button.Pressed) != button.Inverse;
            if (button.Partial)
            {
                AnyPartialSatisfied |= satisfied;
                return;
            }

            HardCount++;
            AnySatisfied |= satisfied;
            AnyHardUnsatisfied |= !satisfied;
        }

        public readonly bool Resolve(GateBox box) => Resolve(box.RequireAll, box.Inverse);

        public readonly bool Resolve(bool all, bool inverse)
        {
            bool condition = all
                ? (HardCount > 0 && !AnyHardUnsatisfied) || AnyPartialSatisfied
                : AnySatisfied || AnyPartialSatisfied;

            return inverse ? !condition : condition;
        }
    }

    public static readonly Dictionary<(Level, int, int), GateButton> Buttons = new();

    public static readonly Dictionary<(Level, int, int), GateBox> Boxes = new();

    internal static readonly List<(Level level, int x, int y, string[] rest)> PendingLines = new();

    public static event Action<GateButton, bool> ButtonToggled;

    private static readonly Dictionary<int, LinkState> LinkStates = new();

    private static readonly HashSet<GateBox> HeldRoots = new();

    private static readonly (int dx, int dy, int bit)[] Directions = { (1, 0, 1), (-1, 0, 2), (0, 1, 4), (0, -1, 8) };

    private static bool _dirty;

    public static void Register()
    {
        LevelTags.Register(GateTagHandler.Instance);
    }

    internal static GateButton ParseButton(Level level, int x, int y, string[] rest)
    {
        int id = ParseId(rest, "BU", out bool connected);
        GateButton button = new GateButton { Level = level, X = x, Y = y, LinkId = id, Connected = connected };

        float[] hsv = { button.Hue, button.Sat, button.Val };
        int next = 2;
        for (int k = 0; k < hsv.Length && next < rest.Length; k++)
        {
            if (!TryFloat(rest[next], out float value)) break;
            hsv[k] = value;
            next++;
        }

        float brightness = Clamp01(hsv[2]);
        button.Hue = Clamp01(hsv[0]);
        button.Sat = Clamp01(hsv[1]);
        button.Val = brightness <= 0f ? MinValue : brightness;

        for (int i = next; i < rest.Length; i++)
        {
            string token = rest[i].Trim();
            if (token.Length == 1) ApplyButtonFlags(button, token.ToUpperInvariant());
        }

        Normalize(button);
        return button;
    }

    internal static GateBox ParseBox(Level level, int x, int y, string[] rest)
    {
        int id = ParseId(rest, "BO", out bool connected);
        GateBox box = new GateBox { Level = level, X = x, Y = y, LinkId = id, Connected = connected };

        int next = 2;
        for (int k = 0; k < 3 && next < rest.Length; k++)
        {
            if (!TryFloat(rest[next], out _)) break;
            next++;
        }

        for (int i = next; i < rest.Length; i++)
        {
            string token = rest[i].Trim();
            if (token.Length == 1) ApplyBoxFlags(box, token.ToUpperInvariant());
        }

        Normalize(box);
        return box;
    }

    public static void ApplyCompactTag(Level level, int x, int y, string tag)
    {
        if (level == null) return;

        string body = tag ?? "";
        if (body.StartsWith("!D", StringComparison.Ordinal)) body = body.Substring(2);
        if (body.Length < 2)
        {
            Plugin.Log?.LogWarning($"[Gate] unrecognized !D tag '{tag}' ignored.");
            return;
        }

        string kind = body.Substring(0, 2).ToUpperInvariant();

        int digits = 0;
        while (2 + digits < body.Length && char.IsDigit(body[2 + digits])) digits++;

        int id = 0;
        if (digits > 0) int.TryParse(body.Substring(2, digits), out id);

        string flags = body.Substring(2 + digits).ToUpperInvariant();

        switch (kind)
        {
            case "BU":
                GateButton button = new GateButton { Level = level, X = x, Y = y, LinkId = id };
                ApplyButtonFlags(button, flags);
                Normalize(button);
                AddButton(button);
                break;

            case "BO":
                GateBox box = new GateBox { Level = level, X = x, Y = y, LinkId = id };
                ApplyBoxFlags(box, flags);
                Normalize(box);
                AddBox(box);
                break;

            default:
                Plugin.Log?.LogWarning($"[Gate] unrecognized !D tag '{tag}' ignored.");
                break;
        }
    }

    private static int ParseId(string[] rest, string kind, out bool connected)
    {
        connected = false;

        if (rest.Length > 1)
        {
            string token = rest[1].Trim();
            if (token.Equals("C", StringComparison.OrdinalIgnoreCase))
            {
                connected = true;
                return 0;
            }
            if (int.TryParse(token, out int id)) return id;
        }

        Plugin.Log?.LogWarning($"[Gate] !D {kind} line without a usable id - defaulting to 0.");
        return 0;
    }

    private static void ApplyButtonFlags(GateButton button, string flags)
    {
        if (flags.IndexOf('I') >= 0) button.Inverse = true;
        if (flags.IndexOf('P') >= 0) button.Partial = true;
        if (flags.IndexOf('T') >= 0) button.Toggle = true;
        if (flags.IndexOf('C') >= 0) button.Connected = true;
    }

    private static void ApplyBoxFlags(GateBox box, string flags)
    {
        if (flags.IndexOf('I') >= 0) box.Inverse = true;
        if (flags.IndexOf('R') >= 0) box.RequireAll = true;
        if (flags.IndexOf('C') >= 0) box.Connected = true;
    }

    private static void Normalize(GateButton button)
    {
        if (!button.Connected) return;

        button.Inverse = false;
        button.Partial = false;
        button.Toggle = false;
    }

    private static void Normalize(GateBox box)
    {
        if (!box.Connected) return;

        box.Inverse = false;
        box.RequireAll = false;
    }

    private static bool TryFloat(string token, out float value)
    {
        value = 0f;
        if (string.IsNullOrEmpty(token)) return false;

        token = token.Trim();
        return float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            || float.TryParse(token, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
    }

    private static float Clamp01(float value)
    {
        if (float.IsNaN(value)) return 0f;
        return value < 0f ? 0f : (value > 1f ? 1f : value);
    }

    public static void AddButton(GateButton button)
    {
        if (button == null || button.Level == null) return;

        (Level, int, int) key = (button.Level, button.X, button.Y);

        Buttons[key] = button;
        _dirty = true;
    }

    public static void AddBox(GateBox box)
    {
        if (box == null || box.Level == null) return;

        (Level, int, int) key = (box.Level, box.X, box.Y);

        Boxes[key] = box;
        _dirty = true;
    }

    private static string LevelTag(Level level)
    {
        return level == null ? "none" : $"#{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(level)} ({level.width}x{level.height})";
    }

    public static bool IsPressed(Level level, int x, int y)
    {
        return level != null && level.blocks != null && level.InBounds(x, y) && level.blocks[x, y] != null;
    }

    public static bool EvaluateOpen(GateBox box)
    {
        if (box == null) return false;

        EnsureResolved();

        LinkState state = default;
        foreach (GateButton button in Buttons.Values)
        {
            if (button != null && ReferenceEquals(button.Root, button) && button.LinkId == box.LinkId) state.Add(button);
        }
        return state.Resolve(box);
    }

    public static bool LinkOn(int id, bool inverse, bool all)
    {
        LinkState state = default;
        foreach (GateButton button in Buttons.Values)
        {
            if (button != null && ReferenceEquals(button.Root, button) && button.LinkId == id) state.Add(button);
        }
        return state.Resolve(all, inverse);
    }

    public static Color TintFor(int id)
    {
        EnsureResolved();
        return LinkTints.TryGetValue(id, out Color tint) ? tint : UnlinkedTint;
    }

    public static bool TryGetLinkTint(int id, out Color tint)
    {
        EnsureResolved();
        return LinkTints.TryGetValue(id, out tint);
    }

    public static bool Active => Boxes.Count > 0 || PendingLines.Count > 0;

    internal static void AnnounceChanges()
    {
        if (Buttons.Count == 0) return;

        UpdatePressed();

        foreach (GateButton button in Buttons.Values)
        {
            if (button == null || !ReferenceEquals(button.Root, button)) continue;

            bool pressed = button.Pressed;
            bool changed = button.AnnouncedPressed.HasValue && button.AnnouncedPressed.Value != pressed;
            button.AnnouncedPressed = pressed;
            if (!changed) continue;

            bool announced = pressed;
            if (button.Toggle)
            {
                if (pressed == GateAudio.Undoing) continue;

                button.Latched = !button.Latched;
                announced = button.Latched;
            }

            try { ButtonToggled?.Invoke(button, announced); }
            catch (Exception e) { Plugin.Log?.LogError($"[Gate] button listener failed: {e}"); }
        }
    }

    private static void FlushPending()
    {
        try { Flush(); }
        catch (Exception e) { Plugin.Log?.LogError($"[Gate] late !D flush failed: {e}"); }
    }

    private static void EnsureResolved()
    {
        if (!_dirty) return;
        _dirty = false;

        ResolveGroups(Buttons);
        ResolveGroups(Boxes);

        LinkTints.Clear();
        foreach (GateButton button in Buttons.Values)
        {
            if (button == null || !ReferenceEquals(button.Root, button)) continue;
            if (!LinkTints.ContainsKey(button.LinkId)) LinkTints[button.LinkId] = button.Tint;
        }
    }

    private static void ResolveGroups<T>(Dictionary<(Level, int, int), T> map) where T : GateTile<T>
    {
        Queue<T> queue = new Queue<T>();
        foreach (T tile in map.Values)
        {
            if (tile == null) continue;

            tile.Mask = 0;
            if (tile.Connected)
            {
                tile.Root = null;
            }
            else
            {
                tile.Root = tile;
                queue.Enqueue(tile);
            }
        }

        while (queue.Count > 0)
        {
            T current = queue.Dequeue();
            foreach (var (dx, dy, _) in Directions)
            {
                if (!map.TryGetValue((current.Level, current.X + dx, current.Y + dy), out T neighbor)) continue;
                if (neighbor == null || !neighbor.Connected || neighbor.Root != null) continue;

                neighbor.Root = current.Root;
                neighbor.CopyFrom(current.Root);
                queue.Enqueue(neighbor);
            }
        }

        foreach (T tile in map.Values)
        {
            if (tile == null) continue;

            if (tile.Root == null)
            {
                Plugin.Log?.LogWarning($"[Gate] connected tile at ({tile.X}, {tile.Y}) has no adjacent tile to copy - ignored.");
                continue;
            }

            foreach (var (dx, dy, bit) in Directions)
            {
                if (map.TryGetValue((tile.Level, tile.X + dx, tile.Y + dy), out T neighbor)
                    && neighbor != null
                    && ReferenceEquals(neighbor.Root, tile.Root))
                {
                    tile.Mask |= bit;
                }
            }
        }
    }

    private static void UpdatePressed()
    {
        EnsureResolved();

        foreach (GateButton button in Buttons.Values)
        {
            if (button != null && button.Root != null) button.Root.Pressed = false;
        }

        foreach (GateButton button in Buttons.Values)
        {
            if (button != null && button.Root != null && IsPressed(button.Level, button.X, button.Y))
                button.Root.Pressed = true;
        }

        foreach (GateButton button in Buttons.Values)
        {
            if (button == null) continue;
            button.Pressed = button.Root != null && button.Root.Pressed;
        }
    }

    public static void Refresh()
    {
        if (PendingLines.Count > 0) FlushPending();

        UpdatePressed();
        if (Boxes.Count == 0) return;

        LinkStates.Clear();
        foreach (GateButton button in Buttons.Values)
        {
            if (button == null || !ReferenceEquals(button.Root, button)) continue;

            LinkStates.TryGetValue(button.LinkId, out LinkState state);
            state.Add(button);
            LinkStates[button.LinkId] = state;
        }

        HeldRoots.Clear();
        foreach (GateBox box in Boxes.Values)
        {
            if (box == null || box.Root == null) continue;

            LinkStates.TryGetValue(box.LinkId, out LinkState state);
            box.Open = state.Resolve(box);
            if (IsPressed(box.Level, box.X, box.Y)) HeldRoots.Add(box.Root);
        }

        foreach (GateBox box in Boxes.Values)
        {
            if (box == null) continue;
            if (box.Root == null || HeldRoots.Contains(box.Root)) box.Open = true;
        }
    }

    public static bool IsBlocked(Level level, int x, int y)
    {
        if (PendingLines.Count > 0) FlushPending();
        if (level == null || !Boxes.TryGetValue((level, x, y), out GateBox box) || box == null) return false;

        Refresh();
        return box.Root != null && !box.Open;
    }

    private static void PurgeStale()
    {
        if (Buttons.Count == 0 && Boxes.Count == 0) return;

        HashSet<Level> live = new HashSet<Level>(World.levels);
        PurgeStale(Buttons, live);
        PurgeStale(Boxes, live);
    }

    private static void PurgeStale<T>(Dictionary<(Level, int, int), T> map, HashSet<Level> live)
    {
        List<(Level, int, int)> stale = null;
        foreach ((Level, int, int) key in map.Keys)
        {
            if (live.Contains(key.Item1)) continue;
            (stale ??= new List<(Level, int, int)>()).Add(key);
        }

        if (stale == null) return;
        foreach ((Level, int, int) key in stale) map.Remove(key);
        _dirty = true;
    }

    internal static void Flush()
    {
        if (PendingLines.Count == 0) return;
        PurgeStale();

        var pending = PendingLines.ToArray();
        PendingLines.Clear();

        Level outer = null;
        bool outerResolved = false;

        foreach (var (level, x, y, rest) in pending)
        {
            if (rest == null || rest.Length == 0) continue;

            Level target = level;
            int tx = x, ty = y;

            if (target == null)
            {
                if (!outerResolved)
                {
                    outer = FindOuterLevel();
                    outerResolved = true;
                }

                if (outer == null)
                {
                    Plugin.Log?.LogWarning("[Gate] no outer level found - one top-level !D line ignored.");
                    continue;
                }

                target = outer;
                GateLinePatch.TransformPos(ref tx, ref ty, outer);
            }

            switch (rest[0].Trim().ToUpperInvariant())
            {
                case "BU":
                    AddButton(ParseButton(target, tx, ty, rest));
                    break;

                case "BO":
                    AddBox(ParseBox(target, tx, ty, rest));
                    break;

                default:
                    Plugin.Log?.LogWarning($"[Gate] unknown !D kind '{rest[0]}' - line ignored.");
                    break;
            }
        }
    }

    private static Level FindOuterLevel()
    {
        foreach (Block block in World.blocks)
        {
            if (block != null && block.OuterLevel != null) return block.OuterLevel;
        }
        return null;
    }

    internal static void ResetLatches()
    {
        foreach (GateButton button in Buttons.Values)
        {
            if (button == null) continue;

            button.Latched = false;
            button.AnnouncedPressed = null;
        }
    }

    public static void Clear()
    {
        Buttons.Clear();
        Boxes.Clear();
        PendingLines.Clear();
        LinkStates.Clear();
        LinkTints.Clear();
        HeldRoots.Clear();
        _dirty = false;
    }
}

public sealed class GateTagHandler : ILevelTagHandler
{
    public static readonly GateTagHandler Instance = new GateTagHandler();

    public string Prefix => "!D";

    public string TransformTag(string tag, LevelTransform transform) => tag;

    public void ApplyToBlock(Block block, string tag) { }

    public void ApplyToTile(Level level, int x, int y, string tag) => GateDataPatch.ApplyCompactTag(level, x, y, tag);

    public void Clear() => GateDataPatch.Clear();
}

[HarmonyPatch(typeof(LoadLevel), "ParseLine")]
[HarmonyPriority(Priority.First)]
public class GateLinePatch
{
    private static FieldInfo _blockStackField;
    private static FieldInfo _randomizeField;
    private static FieldInfo _flipHField;
    private static FieldInfo _rotationField;
    private static MethodInfo _transformMethod;

    private static bool Randomizing => _randomizeField != null && (bool)_randomizeField.GetValue(null);

    public static bool Prepare()
    {
        if (AccessTools.Method(typeof(LoadLevel), "ParseLine") == null)
        {
            Plugin.Log?.LogError("[Gate] LoadLevel.ParseLine not found - !D lines are ignored.");
            return false;
        }

        _blockStackField = AccessTools.Field(typeof(LoadLevel), "blockStack");
        _randomizeField = AccessTools.Field(typeof(LoadLevel), "randomize");
        _flipHField = AccessTools.Field(typeof(LoadLevel), "transformFlipH");
        _rotationField = AccessTools.Field(typeof(LoadLevel), "transformRotation");
        _transformMethod = AccessTools.Method(typeof(LoadLevel), "Transform");

        if (_blockStackField == null)
            Plugin.Log?.LogWarning("[Gate] LoadLevel.blockStack not found - nested !D lines cannot find their level.");

        if (_randomizeField == null || _flipHField == null || _rotationField == null || _transformMethod == null)
            Plugin.Log?.LogWarning("[Gate] LoadLevel randomize transform not found - !D tiles are not transformed in Randomize mode.");

        return true;
    }

    public static bool Prefix(string[] args)
    {
        if (args == null || args.Length < 4) return true;

        try
        {
            if (args[0].TrimStart('\t') != "!D") return true;
            if (!int.TryParse(args[1], out int x) || !int.TryParse(args[2], out int y)) return true;

            Level level = ParentForLine(args[0])?.SubLevel;
            if (level != null) TransformPos(ref x, ref y, level);

            string[] rest = new string[args.Length - 3];
            for (int i = 0; i < rest.Length; i++) rest[i] = args[i + 3].TrimStart('\t');

            GateDataPatch.PendingLines.Add((level, x, y, rest));
            return false;
        }
        catch (Exception e)
        {
            Plugin.Log?.LogError($"[Gate] !D line failed: {e}");
            return true;
        }
    }

    internal static void TransformPos(ref int x, ref int y, Level level)
    {
        if (level == null || _transformMethod == null || !Randomizing) return;

        object[] invokeArgs = { x, y, level.width, level.height, 0 };
        _transformMethod.Invoke(null, invokeArgs);
        x = (int)invokeArgs[0];
        y = (int)invokeArgs[1];
    }

    private static Block ParentForLine(string firstArg)
    {
        Stack<Block> stack = _blockStackField?.GetValue(null) as Stack<Block>;
        if (stack == null || stack.Count == 0) return null;

        int depth = 0;
        while (depth < firstArg.Length && firstArg[depth] == '\t') depth++;
        if (depth == 0) return null;

        int skip = stack.Count - Math.Min(depth, stack.Count);
        foreach (Block block in stack)
        {
            if (skip-- == 0) return block;
        }
        return null;
    }
}

[HarmonyPatch]
public class GateLoadPatch
{
    private static readonly string[] Names = { "Load", "LoadWithFailsafe" };
    private static int _depth;

    private static IEnumerable<MethodBase> Targets()
    {
        foreach (MethodInfo method in AccessTools.GetDeclaredMethods(typeof(LoadLevel)))
        {
            if (Array.IndexOf(Names, method.Name) >= 0) yield return method;
        }
    }

    public static bool Prepare()
    {
        foreach (MethodBase _ in Targets()) return true;
        Plugin.Log?.LogError("[Gate] LoadLevel.Load not found - gates will not reset on level load.");
        return false;
    }

    public static IEnumerable<MethodBase> TargetMethods() => Targets();

    public static void Prefix()
    {
        if (_depth < 0) _depth = 0;
        if (_depth++ > 0) return;

        GateDataPatch.Clear();
        GateScreen.Reset();
        GateTileIndex.Reset();
    }

    public static void Finalizer(Exception __exception)
    {
        if (--_depth > 0) return;
        _depth = 0;
        if (__exception != null) return;

        try
        {
            GateDataPatch.Flush();
            GateDataPatch.Refresh();
        }
        catch (Exception e)
        {
            Plugin.Log?.LogError($"[Gate] !D flush failed: {e}");
        }
    }
}