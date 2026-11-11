using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;

namespace GlueMod;

public readonly struct LevelTransform
{
    public readonly bool Active;
    public readonly bool FlipH;
    public readonly int Rotation;

    public LevelTransform(bool active, bool flipH, int rotation)
    {
        Active = active;
        FlipH = flipH;
        Rotation = rotation & 3;
    }

    public (int dx, int dy) Apply(int dx, int dy)
    {
        if (!Active) return (dx, dy);
        if (FlipH) dx = -dx;
        switch (Rotation)
        {
            case 1: return (dy, -dx);
            case 2: return (-dx, -dy);
            case 3: return (-dy, dx);
            default: return (dx, dy);
        }
    }
}

public interface ILevelTagHandler
{
    string Prefix { get; }
    string TransformTag(string tag, LevelTransform transform);
    void ApplyToBlock(Block block, string tag);
    void ApplyToTile(Level level, int x, int y, string tag);
    void Clear();
}

public static class LevelTags
{
    private static readonly List<ILevelTagHandler> Handlers = new List<ILevelTagHandler>();

    public static void Register(ILevelTagHandler handler)
    {
        if (handler == null || Handlers.Contains(handler)) return;
        Handlers.Add(handler);
    }

    internal static ILevelTagHandler Find(string token)
    {
        ILevelTagHandler best = null;
        for (int i = 0; i < Handlers.Count; i++)
        {
            ILevelTagHandler h = Handlers[i];
            if (token.StartsWith(h.Prefix, StringComparison.Ordinal) &&
                (best == null || h.Prefix.Length > best.Prefix.Length))
                best = h;
        }
        return best;
    }

    internal static ILevelTagHandler FindExact(string token)
    {
        for (int i = 0; i < Handlers.Count; i++)
            if (token == Handlers[i].Prefix) return Handlers[i];
        return null;
    }

    internal static void ClearAll()
    {
        for (int i = 0; i < Handlers.Count; i++)
        {
            try { Handlers[i].Clear(); }
            catch (Exception e) { Plugin.Log?.LogError($"[LineParsing] Clear failed for '{Handlers[i].Prefix}': {e}"); }
        }
    }
}

[HarmonyPatch(typeof(LoadLevel), "ParseLine")]
public class ParseLinePatch
{
    private static FieldInfo _blockStackField;
    private static FieldInfo _randomizeField;
    private static FieldInfo _flipHField;
    private static FieldInfo _rotationField;
    private static MethodInfo _transformMethod;

    private static readonly List<string> _pendingTags = new List<string>();
    private static string _pendingType = "";
    private static int _pendingX, _pendingY;
    private static int _idBefore;
    private static int _floorsBefore;

    private static readonly (string line, int slot, int bits)[] UsefulModBits =
    {
        ("Block", 14, 2),
        ("Ref", 13, 2),
    };

    private static readonly (string line, int slot, string value)[] UsefulModLines =
    {
        ("Floor", 3, "LaunchPad"),
        ("Floor", 3, "LandingPad"),
        ("Floor", 3, "Buttont"),
        ("Floor", 3, "PlayerButtont"),
    };

    private static bool _usefulModNoted;

    private static int _refLineCount;
    internal static readonly Dictionary<int, List<string>> RefGlueByIndex = new Dictionary<int, List<string>>();
    internal static readonly List<(int x, int y, string tag)> PendingTopTiles =
        new List<(int x, int y, string tag)>();

    public static bool Prepare()
    {
        if (AccessTools.Method(typeof(LoadLevel), "ParseLine") == null)
        {
            Plugin.Log?.LogError("[LineParsing] LoadLevel.ParseLine not found - glue tags in level files are ignored.");
            return false;
        }

        _blockStackField = AccessTools.Field(typeof(LoadLevel), "blockStack");
        _randomizeField = AccessTools.Field(typeof(LoadLevel), "randomize");
        _flipHField = AccessTools.Field(typeof(LoadLevel), "transformFlipH");
        _rotationField = AccessTools.Field(typeof(LoadLevel), "transformRotation");
        _transformMethod = AccessTools.Method(typeof(LoadLevel), "Transform");
        if (_blockStackField == null)
            Plugin.Log?.LogWarning("[LineParsing] LoadLevel.blockStack not found - inline glue tags cannot be placed.");
        if (_randomizeField == null || _flipHField == null || _rotationField == null || _transformMethod == null)
            Plugin.Log?.LogWarning("[LineParsing] LoadLevel randomize transform not found - glue is not transformed in Randomize mode.");
        return true;
    }

    private static bool StripUsefulModTags(string first, string[] args)
    {
        foreach (var (line, slot, value) in UsefulModLines)
        {
            if (line != first || args.Length <= slot || args[slot] != value) continue;
            NoteUsefulMod();
            return true;
        }

        foreach (var (line, slot, bits) in UsefulModBits)
        {
            if (line != first || args.Length <= slot) continue;
            if (!int.TryParse(args[slot], NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)) continue;
            if ((number & bits) == 0) continue;

            args[slot] = (number & ~bits).ToString(CultureInfo.InvariantCulture);
            NoteUsefulMod();
        }

        return false;
    }

    private static void NoteUsefulMod()
    {
        if (_usefulModNoted) return;
        _usefulModNoted = true;
        Plugin.Log?.LogInfo("[LineParsing] Vanilla build: ignoring UsefulMod-only level tags.");
    }

    internal static void ResetForLoad()
    {
        _pendingTags.Clear();
        _pendingType = "";
        _refLineCount = 0;
        RefGlueByIndex.Clear();
        PendingTopTiles.Clear();
    }

    public static bool Prefix(ref string[] args)
    {
        _pendingTags.Clear();
        _pendingType = "";

        if (args == null || args.Length == 0) return true;

        try
        {
            string first = args[0].TrimStart('\t');

            if (Modded.IsVanilla && StripUsefulModTags(first, args)) return false;

            int refIndex = first == "Ref" ? _refLineCount++ : -1;

            ILevelTagHandler standalone = LevelTags.FindExact(first);
            if (standalone != null)
            {
                if (args.Length >= 3 && int.TryParse(args[1], out int x) && int.TryParse(args[2], out int y))
                {
                    Level level = ParentForLine(args[0])?.SubLevel;
                    if (level != null)
                    {
                        TransformPos(ref x, ref y, level);
                        string payload = args.Length > 3 ? args[3].TrimStart('\t') : "";
                        ApplyToTile(level, x, y, standalone.Prefix + payload);
                    }
                    else if (!args[0].StartsWith("\t"))
                    {
                        string payload = args.Length > 3 ? args[3].TrimStart('\t') : "";
                        PendingTopTiles.Add((x, y, standalone.Prefix + payload));
                    }
                    return false;
                }
                return true;
            }

            List<string> kept = null;
            for (int i = 1; i < args.Length; i++)
            {
                string token = args[i].TrimStart('\t');

                if (LevelTags.Find(token) == null)
                {
                    kept?.Add(args[i]);
                    continue;
                }

                if (kept == null)
                {
                    kept = new List<string>(args.Length);
                    for (int j = 0; j < i; j++) kept.Add(args[j]);
                }
                _pendingTags.Add(token);
            }
            if (_pendingTags.Count == 0) return true;

            args = kept.ToArray();

            if (refIndex >= 0)
            {
                RefGlueByIndex[refIndex] = new List<string>(_pendingTags);
                _pendingTags.Clear();
                return true;
            }

            _pendingType = first;
            _pendingX = 0;
            _pendingY = 0;
            if (args.Length >= 3)
            {
                int.TryParse(args[1], out _pendingX);
                int.TryParse(args[2], out _pendingY);
            }
            _idBefore = Block.DebugIDCounter;
            _floorsBefore = World.floors.Count;
        }
        catch (Exception e)
        {
            _pendingTags.Clear();
            Plugin.Log?.LogError($"[LineParsing] ParseLine prefix failed: {e}");
        }

        return true;
    }

    public static void Postfix()
    {
        if (_pendingTags.Count == 0) return;

        string[] tags = _pendingTags.ToArray();
        string type = _pendingType;
        _pendingTags.Clear();

        try
        {
            Stack<Block> stack = GetBlockStack();

            switch (type)
            {
                case "Block":
                    if (stack != null && stack.Count > 0)
                    {
                        Block block = stack.Peek();
                        foreach (string tag in tags) ApplyToBlock(block, tag);
                    }
                    break;

                case "Wall":
                    {
                        Block wall = FindBlockById(_idBefore);
                        if (wall != null && wall.OuterLevel != null)
                        {
                            foreach (string tag in tags) ApplyToTile(wall.OuterLevel, wall.xpos, wall.ypos, tag);
                        }
                        break;
                    }

                case "Floor":
                    {
                        Level level = (stack != null && stack.Count > 0) ? stack.Peek().SubLevel : null;
                        if (level == null) break;

                        int fx = _pendingX;
                        int fy = _pendingY;
                        if (World.floors.Count > _floorsBefore)
                        {
                            Floor created = World.floors[_floorsBefore];
                            fx = created.xpos;
                            fy = created.ypos;
                        }
                        else
                        {
                            TransformPos(ref fx, ref fy, level);
                        }
                        foreach (string tag in tags) ApplyToTile(level, fx, fy, tag);
                        break;
                    }
            }
        }
        catch (Exception e)
        {
            Plugin.Log?.LogError($"[LineParsing] ParseLine glue apply failed: {e}");
        }
    }

    internal static void ApplyToBlock(Block block, string tag)
    {
        ILevelTagHandler handler = LevelTags.Find(tag);
        if (handler == null || block == null) return;

        try { handler.ApplyToBlock(block, TransformedTag(handler, tag)); }
        catch (Exception e) { Plugin.Log?.LogError($"[LineParsing] '{handler.Prefix}' block apply failed: {e}"); }
    }

    internal static void ApplyToTile(Level level, int x, int y, string tag)
    {
        ILevelTagHandler handler = LevelTags.Find(tag);
        if (handler == null || level == null) return;

        try { handler.ApplyToTile(level, x, y, TransformedTag(handler, tag)); }
        catch (Exception e) { Plugin.Log?.LogError($"[LineParsing] '{handler.Prefix}' tile apply failed: {e}"); }
    }

    internal static Block FindBlockById(int debugId)
    {
        List<Block> blocks = World.blocks;
        for (int i = blocks.Count - 1; i >= 0 && i >= blocks.Count - 64; i--)
        {
            if (blocks[i].DebugID == debugId) return blocks[i];
        }
        for (int i = 0; i < blocks.Count; i++)
        {
            if (blocks[i].DebugID == debugId) return blocks[i];
        }
        return null;
    }

    internal static void FlushPendingTopTiles()
    {
        if (PendingTopTiles.Count == 0) return;

        List<(int x, int y, string tag)> pending = new List<(int x, int y, string tag)>(PendingTopTiles);
        PendingTopTiles.Clear();

        Level outer = null;
        List<Block> blocks = World.blocks;
        for (int i = 0; i < blocks.Count; i++)
        {
            Block block = blocks[i];
            if (block != null && block.OuterLevel != null)
            {
                outer = block.OuterLevel;
                break;
            }
        }
        if (outer == null)
        {
            Plugin.Log?.LogWarning($"[LineParsing] No outer level found - {pending.Count} top-level tag line(s) ignored.");
            return;
        }

        foreach ((int x, int y, string tag) in pending)
        {
            int tx = x, ty = y;
            TransformPos(ref tx, ref ty, outer);
            ApplyToTile(outer, tx, ty, tag);
        }
    }

    private static Stack<Block> GetBlockStack()
    {
        return _blockStackField?.GetValue(null) as Stack<Block>;
    }

    private static Block ParentForLine(string firstArg)
    {
        Stack<Block> stack = GetBlockStack();
        if (stack == null || stack.Count == 0) return null;

        int depth = 0;
        while (depth < firstArg.Length && firstArg[depth] == '\t') depth++;
        if (depth == 0) return null;

        Block[] topFirst = stack.ToArray();
        int keep = Math.Min(depth, topFirst.Length);
        return topFirst[topFirst.Length - keep];
    }

    private static bool Randomizing
    {
        get { return _randomizeField != null && (bool)_randomizeField.GetValue(null); }
    }

    internal static LevelTransform CurrentTransform
    {
        get
        {
            if (!Randomizing || _flipHField == null || _rotationField == null)
                return new LevelTransform(false, false, 0);
            return new LevelTransform(true, (bool)_flipHField.GetValue(null), (int)_rotationField.GetValue(null));
        }
    }

    private static void TransformPos(ref int x, ref int y, Level level)
    {
        if (!Randomizing || _transformMethod == null || level == null) return;

        object[] args = { x, y, level.width, level.height, 0 };
        _transformMethod.Invoke(null, args);
        x = (int)args[0];
        y = (int)args[1];
    }

    private static string TransformedTag(ILevelTagHandler handler, string tag)
    {
        return handler.TransformTag(tag, CurrentTransform);
    }
}

[HarmonyPatch]
public class ProcessRefLinePatch
{
    private static int _processed;
    private static List<string> _tags;
    private static int _idBefore;

    internal static void Reset()
    {
        _processed = 0;
        _tags = null;
    }

    public static bool Prepare()
    {
        if (AccessTools.Method(typeof(LoadLevel), "ProcessRefLine") == null)
        {
            Plugin.Log?.LogError("[LineParsing] LoadLevel.ProcessRefLine not found - glue on references is ignored.");
            return false;
        }
        return true;
    }

    public static MethodBase TargetMethod()
    {
        return AccessTools.Method(typeof(LoadLevel), "ProcessRefLine");
    }

    public static void Prefix()
    {
        int index = _processed++;
        _tags = ParseLinePatch.RefGlueByIndex.TryGetValue(index, out List<string> tags) ? tags : null;
        _idBefore = Block.DebugIDCounter;
    }

    public static void Postfix()
    {
        if (_tags == null) return;

        List<string> tags = _tags;
        _tags = null;

        try
        {
            Block reference = ParseLinePatch.FindBlockById(_idBefore);
            if (reference != null)
            {
                foreach (string tag in tags) ParseLinePatch.ApplyToBlock(reference, tag);
            }
            else
                Plugin.Log?.LogWarning("[LineParsing] Could not find the reference block for a glued Ref line.");
        }
        catch (Exception e)
        {
            Plugin.Log?.LogError($"[LineParsing] Ref glue apply failed: {e}");
        }
    }
}

[HarmonyPatch(typeof(LoadLevel), "Load")]
public class LoadLevelResetPatch
{
    public static bool Prepare()
    {
        try { return AccessTools.Method(typeof(LoadLevel), "Load") != null; }
        catch { return false; }
    }

    public static void Prefix()
    {
        LevelTags.ClearAll();
        ParseLinePatch.ResetForLoad();
        ProcessRefLinePatch.Reset();
    }

    public static void Postfix()
    {
        ParseLinePatch.FlushPendingTopTiles();
    }
}