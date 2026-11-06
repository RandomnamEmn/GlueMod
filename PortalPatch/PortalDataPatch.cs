using System;
using System.Collections.Generic;
using System.Globalization;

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

    private static Dictionary<int, List<PortalInfo>> _links;

    public static void Register()
    {
        LevelTags.Register(PortalTagHandler.Instance);
    }

    public static bool TryParse(string tag, out int id, out float h, out float s, out float v, out int order)
    {
        id = 0;
        h = 0f;
        s = 0.6f;
        v = 0.9f;
        order = 0;

        if (string.IsNullOrEmpty(tag)) return false;

        string body = tag.StartsWith("!P", StringComparison.Ordinal) ? tag.Substring(2) : tag;
        string[] parts = body.Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        int start = parts.Length == 3 || parts.Length >= 6 ? 2 : 0;
        int count = parts.Length - start;
        if (count < 1) return false;

        if (!int.TryParse(parts[start], NumberStyles.Integer, CultureInfo.InvariantCulture, out id)) return false;

        h = (id * 0.17f) % 1f;
        if (h < 0f) h += 1f;

        if (count >= 4)
        {
            float.TryParse(parts[start + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out h);
            float.TryParse(parts[start + 2], NumberStyles.Float, CultureInfo.InvariantCulture, out s);
            float.TryParse(parts[start + 3], NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }

        if (count >= 5)
        {
            int.TryParse(parts[start + 4], NumberStyles.Integer, CultureInfo.InvariantCulture, out order);
        }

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

    public static PortalInfo Get(Level level, int x, int y)
    {
        if (level == null) return null;
        return TilePortals.TryGetValue((level, x, y), out PortalInfo info) ? info : null;
    }

    public static void Clear()
    {
        TilePortals.Clear();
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
