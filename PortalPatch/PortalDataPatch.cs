using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;

namespace GlueMod;

public sealed class PortalInfo
{
    public Level Level;
    public int X, Y;
    public int Id;
    public int Order;
    public int Sequence = -1;
    public float H, S, V;
}

public static class PortalDataPatch
{
    public static Dictionary<(Level, int, int), PortalInfo> TilePortals =
        new Dictionary<(Level, int, int), PortalInfo>();

    internal static readonly List<(Level level, int x, int y, string[] rest)> PendingLines =
        new List<(Level level, int x, int y, string[] rest)>();

    private static Dictionary<int, List<PortalInfo>> _links;

    public static void Register()
    {
        LevelTags.Register(PortalTagHandler.Instance);
    }

    public static bool TryParse(string tag, out int id, out float h, out float s, out float v, out int order)
    {
        if (string.IsNullOrEmpty(tag))
        {
            id = 0;
            h = 0f;
            s = 0.6f;
            v = 0.9f;
            order = 0;
            return false;
        }

        string body = tag.StartsWith("!P", StringComparison.Ordinal) ? tag.Substring(2) : tag;
        return TryParse(body.Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries), out id, out h, out s, out v, out order);
    }

    internal static bool TryParse(string[] parts, out int id, out float h, out float s, out float v, out int order)
    {
        id = 0;
        h = 0f;
        s = 0.6f;
        v = 0.9f;
        order = 0;

        if (parts == null || parts.Length == 0) return false;
        if (!int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out id)) return false;

        h = (id * 0.17f) % 1f;
        if (h < 0f) h += 1f;

        float[] hsv = { h, s, v };
        int next = 1;
        for (int k = 0; k < hsv.Length && next < parts.Length; k++)
        {
            if (!float.TryParse(parts[next].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value)) break;
            hsv[k] = value;
            next++;
        }

        h = hsv[0];
        s = hsv[1];
        v = hsv[2];

        if (next == 4 && next < parts.Length)
            int.TryParse(parts[next].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out order);

        return true;
    }

    public static string BuildTag(PortalInfo info)
    {
        string hsv = info.H.ToString("0.###", CultureInfo.InvariantCulture) + " "
            + info.S.ToString("0.###", CultureInfo.InvariantCulture) + " "
            + info.V.ToString("0.###", CultureInfo.InvariantCulture);
        string tag = "!P " + info.Id + " " + hsv;
        return info.Order > 0 ? tag + " " + info.Order : tag;
    }

    public static void ApplyToTile(Level level, int x, int y, string tag)
    {
        if (level == null) return;
        if (!TryParse(tag, out int id, out float h, out float s, out float v, out int order)) return;

        Add(level, x, y, id, h, s, v, order);
    }

    private static void Add(Level level, int x, int y, int id, float h, float s, float v, int order)
    {
        TilePortals[(level, x, y)] = new PortalInfo
        {
            Level = level,
            X = x,
            Y = y,
            Id = id,
            Order = order,
            H = h,
            S = s,
            V = v
        };
        _links = null;
    }

    internal static void Flush()
    {
        if (PendingLines.Count == 0) return;

        var pending = PendingLines.ToArray();
        PendingLines.Clear();

        Level outer = null;
        bool outerResolved = false;

        foreach (var (level, x, y, rest) in pending)
        {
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
                    Plugin.Log?.LogWarning("[Portal] no outer level found - one top-level !P line ignored.");
                    continue;
                }

                target = outer;
                PortalLinePatch.TransformPos(ref tx, ref ty, outer);
            }

            if (!TryParse(rest, out int id, out float h, out float s, out float v, out int order))
            {
                Plugin.Log?.LogWarning($"[Portal] !P line at ({tx}, {ty}) needs an id - ignored.");
                continue;
            }

            Add(target, tx, ty, id, h, s, v, order);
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

    public static PortalInfo Get(Level level, int x, int y)
    {
        if (level == null) return null;
        return TilePortals.TryGetValue((level, x, y), out PortalInfo info) ? info : null;
    }

    public static void Clear()
    {
        TilePortals.Clear();
        PendingLines.Clear();
        _links = null;
    }

    public static void EnsureBuilt()
    {
        if (_links != null) return;

        var links = new Dictionary<int, List<PortalInfo>>();
        _links = links;
        if (TilePortals.Count == 0) return;

        foreach (PortalInfo info in TilePortals.Values) info.Sequence = -1;

        int counter = 0;
        var seen = new HashSet<Level>();
        if (World.levels != null)
        {
            foreach (Level level in World.levels) Scan(level, seen, ref counter);
        }

        foreach (PortalInfo info in TilePortals.Values)
        {
            if (info.Sequence < 0) info.Sequence = counter++;
        }

        foreach (PortalInfo info in TilePortals.Values)
        {
            if (!links.TryGetValue(info.Id, out List<PortalInfo> group))
            {
                group = new List<PortalInfo>();
                links[info.Id] = group;
            }
            group.Add(info);
        }

        foreach (List<PortalInfo> group in links.Values) group.Sort(CompareOrder);
    }

    private static void Scan(Level level, HashSet<Level> seen, ref int counter)
    {
        if (level == null || level.blocks == null || !seen.Add(level)) return;

        int width = level.blocks.GetLength(0);
        int height = level.blocks.GetLength(1);

        for (int y = height - 1; y >= 0; y--)
        {
            for (int x = 0; x < width; x++)
            {
                if (TilePortals.TryGetValue((level, x, y), out PortalInfo info) && info.Sequence < 0)
                    info.Sequence = counter++;

                Block block = level.blocks[x, y];
                if (block != null && !ReferenceEquals(block, World.dummyBlock) && block.SubLevel != null)
                    Scan(block.SubLevel, seen, ref counter);
            }
        }
    }

    private static int CompareOrder(PortalInfo a, PortalInfo b)
    {
        bool aSet = a.Order > 0;
        bool bSet = b.Order > 0;
        if (aSet != bSet) return aSet ? -1 : 1;
        if (aSet)
        {
            int c = a.Order.CompareTo(b.Order);
            if (c != 0) return c;
        }
        return a.Sequence.CompareTo(b.Sequence);
    }

    public static bool IsLinked(PortalInfo info)
    {
        if (info == null) return false;

        EnsureBuilt();
        return _links.TryGetValue(info.Id, out List<PortalInfo> group) && group.Count > 1;
    }

    public static bool TryGetExit(Level level, int x, int y, out PortalInfo exit)
    {
        exit = null;
        PortalInfo entry = Get(level, x, y);
        if (entry == null) return false;

        EnsureBuilt();
        if (!_links.TryGetValue(entry.Id, out List<PortalInfo> group) || group.Count < 2) return false;

        int index = group.IndexOf(entry);
        if (index < 0) return false;

        exit = group[(index + 1) % group.Count];
        return true;
    }
}

public sealed class PortalTagHandler : ILevelTagHandler
{
    public static readonly PortalTagHandler Instance = new PortalTagHandler();

    public string Prefix => "!P";

    public void ApplyToBlock(Block block, string tag) { }

    public void ApplyToTile(Level level, int x, int y, string tag)
        => PortalDataPatch.ApplyToTile(level, x, y, tag);

    public void Clear() => PortalDataPatch.Clear();

    public string TransformTag(string tag, LevelTransform transform) => tag;
}

[HarmonyPatch(typeof(LoadLevel), "ParseLine")]
[HarmonyPriority(Priority.First)]
public class PortalLinePatch
{
    private static FieldInfo _blockStackField;
    private static FieldInfo _randomizeField;
    private static MethodInfo _transformMethod;

    private static bool Randomizing => _randomizeField != null && (bool)_randomizeField.GetValue(null);

    public static bool Prepare()
    {
        if (AccessTools.Method(typeof(LoadLevel), "ParseLine") == null)
        {
            Plugin.Log?.LogError("[Portal] LoadLevel.ParseLine not found - !P lines are ignored.");
            return false;
        }

        _blockStackField = AccessTools.Field(typeof(LoadLevel), "blockStack");
        _randomizeField = AccessTools.Field(typeof(LoadLevel), "randomize");
        _transformMethod = AccessTools.Method(typeof(LoadLevel), "Transform");

        if (_blockStackField == null)
            Plugin.Log?.LogWarning("[Portal] LoadLevel.blockStack not found - nested !P lines cannot find their level.");

        if (_randomizeField == null || _transformMethod == null)
            Plugin.Log?.LogWarning("[Portal] LoadLevel randomize transform not found - !P tiles are not transformed in Randomize mode.");

        return true;
    }

    public static bool Prefix(string[] args)
    {
        if (args == null || args.Length < 4) return true;

        try
        {
            if (args[0].TrimStart('\t') != "!P") return true;
            if (!int.TryParse(args[1], out int x) || !int.TryParse(args[2], out int y)) return true;

            Level level = ParentForLine(args[0])?.SubLevel;
            if (level != null) TransformPos(ref x, ref y, level);

            string[] rest = new string[args.Length - 3];
            for (int i = 0; i < rest.Length; i++) rest[i] = args[i + 3].TrimStart('\t');

            PortalDataPatch.PendingLines.Add((level, x, y, rest));
            return false;
        }
        catch (Exception e)
        {
            Plugin.Log?.LogError($"[Portal] !P line failed: {e}");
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
public class PortalLoadPatch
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
        Plugin.Log?.LogError("[Portal] LoadLevel.Load not found - portals will not reset on level load.");
        return false;
    }

    public static IEnumerable<MethodBase> TargetMethods() => Targets();

    public static void Prefix()
    {
        if (_depth < 0) _depth = 0;
        if (_depth++ > 0) return;

        PortalDataPatch.Clear();
    }

    public static void Finalizer(Exception __exception)
    {
        if (--_depth > 0) return;
        _depth = 0;
        if (__exception != null) return;

        try
        {
            PortalDataPatch.Flush();
            PortalMovementPatch.SnapshotRoots();
        }
        catch (Exception e)
        {
            Plugin.Log?.LogError($"[Portal] !P flush failed: {e}");
        }
    }
}