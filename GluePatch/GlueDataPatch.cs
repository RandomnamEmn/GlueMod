using System.Collections.Generic;

namespace GlueMod;

public enum GlueDir
{
    None = 0,
    Up = 1,
    Down = 2,
    Left = 4,
    Right = 8,
    Floor = 16
}

public static class GlueDataPatch
{
    public static Dictionary<Block, GlueDir> BlockGlues = new Dictionary<Block, GlueDir>();
    public static Dictionary<(Level, int, int), GlueDir> TileGlues = new Dictionary<(Level, int, int), GlueDir>();

    public static void Register()
    {
        LevelTags.Register(GlueTagHandler.Instance);
    }

    public static GlueDir ParseTag(string tag)
    {
        string cleanTag = tag.StartsWith("!G") ? tag.Substring(2) : tag;
        if (string.IsNullOrEmpty(cleanTag)) return GlueDir.Floor;

        GlueDir combined = GlueDir.None;
        foreach (char c in cleanTag)
        {
            GlueDir dir = c switch
            {
                'U' => GlueDir.Up,
                'D' => GlueDir.Down,
                'L' => GlueDir.Left,
                'R' => GlueDir.Right,
                _ => GlueDir.None
            };
            if (dir != GlueDir.None) combined |= dir;
        }
        return combined;
    }

    public static string BuildTag(GlueDir glue)
    {
        string letters = "";
        if ((glue & GlueDir.Up) != 0) letters += "U";
        if ((glue & GlueDir.Down) != 0) letters += "D";
        if ((glue & GlueDir.Left) != 0) letters += "L";
        if ((glue & GlueDir.Right) != 0) letters += "R";
        return "!G" + letters;
    }

    public static void ApplyGlueToBlock(Block b, string tag)
    {
        if (b == null) return;
        GlueDir combined = ParseTag(tag);
        if (combined == GlueDir.None) return;

        BlockGlues.TryGetValue(b, out GlueDir existing);
        BlockGlues[b] = existing | combined;
    }

    public static void ApplyGlueToTile(Level level, int x, int y, string tag)
    {
        if (level == null) return;
        GlueDir combined = ParseTag(tag);
        if (combined == GlueDir.None) return;

        var key = (level, x, y);
        TileGlues.TryGetValue(key, out GlueDir existing);
        TileGlues[key] = existing | combined;
    }

    public static GlueDir GetGlue(Level level, int x, int y)
    {
        if (level == null || level.blocks == null || !level.InBounds(x, y))
            return GlueDir.None;

        GlueDir total = GlueDir.None;

        TileGlues.TryGetValue((level, x, y), out GlueDir tileGlue);
        total |= tileGlue;

        Block b = level.blocks[x, y];
        if (b != null)
        {
            BlockGlues.TryGetValue(b, out GlueDir blockGlue);
            total |= blockGlue;
        }

        return total;
    }

    public static void Clear()
    {
        BlockGlues.Clear();
        TileGlues.Clear();
    }
}

public sealed class GlueTagHandler : ILevelTagHandler
{
    public static readonly GlueTagHandler Instance = new GlueTagHandler();

    public string Prefix => "!G";

    public void ApplyToBlock(Block block, string tag) => GlueDataPatch.ApplyGlueToBlock(block, tag);

    public void ApplyToTile(Level level, int x, int y, string tag) => GlueDataPatch.ApplyGlueToTile(level, x, y, tag);

    public void Clear() => GlueDataPatch.Clear();

    public string TransformTag(string tag, LevelTransform transform)
    {
        if (!transform.Active) return tag;

        GlueDir transformed = TransformFlags(GlueDataPatch.ParseTag(tag), transform);
        return transformed == GlueDir.None ? tag : GlueDataPatch.BuildTag(transformed);
    }

    private static GlueDir TransformFlags(GlueDir glue, LevelTransform transform)
    {
        GlueDir result = glue & GlueDir.Floor;
        if ((glue & GlueDir.Up) != 0) result |= FromDelta(transform.Apply(0, 1));
        if ((glue & GlueDir.Down) != 0) result |= FromDelta(transform.Apply(0, -1));
        if ((glue & GlueDir.Left) != 0) result |= FromDelta(transform.Apply(-1, 0));
        if ((glue & GlueDir.Right) != 0) result |= FromDelta(transform.Apply(1, 0));
        return result;
    }

    private static GlueDir FromDelta((int dx, int dy) d)
    {
        if (d.dy > 0) return GlueDir.Up;
        if (d.dy < 0) return GlueDir.Down;
        return d.dx < 0 ? GlueDir.Left : GlueDir.Right;
    }
}