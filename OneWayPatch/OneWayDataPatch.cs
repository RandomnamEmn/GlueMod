using System.Collections.Generic;

namespace GlueMod;
public enum Passage
{
    None = 0,
    PlayersOnly = 1,
    BoxesOnly = 2,
}

public static class OneWayDataPatch
{
    public static Dictionary<(Level, int, int), Passage> TilePassage = new Dictionary<(Level, int, int), Passage>();

    public static Dictionary<Block, Passage> BlockPassage = new Dictionary<Block, Passage>();

    public static void Register()
    {
        LevelTags.Register(OneWayTagHandler.Instance);
    }

    public static Passage ParseTag(string tag)
    {
        string clean = tag.StartsWith("!O") ? tag.Substring(2) : tag;
        Passage combined = Passage.None;
        foreach (char c in clean)
        {
            switch (char.ToUpperInvariant(c))
            {
                case 'P': combined |= Passage.PlayersOnly; break;
                case 'B': combined |= Passage.BoxesOnly; break;
            }
        }
        return combined;
    }

    public static string BuildTag(Passage passage)
    {
        string letters = "";
        if ((passage & Passage.PlayersOnly) != 0) letters += "P";
        if ((passage & Passage.BoxesOnly) != 0) letters += "B";
        return "!O" + letters;
    }

    public static void ApplyToBlock(Block block, string tag)
    {
        if (block == null) return;
        Passage passage = ParseTag(tag);
        if (passage == Passage.None) return;

        BlockPassage.TryGetValue(block, out Passage existing);
        BlockPassage[block] = existing | passage;
    }

    public static void ApplyToTile(Level level, int x, int y, string tag)
    {
        if (level == null) return;
        Passage passage = ParseTag(tag);
        if (passage == Passage.None) return;

        var key = (level, x, y);
        TilePassage.TryGetValue(key, out Passage existing);
        TilePassage[key] = existing | passage;
    }
    public static Passage Get(Level level, int x, int y)
    {
        if (level == null || level.blocks == null || !level.InBounds(x, y))
            return Passage.None;

        Passage total = Passage.None;

        TilePassage.TryGetValue((level, x, y), out Passage tile);
        total |= tile;

        Block occupant = level.blocks[x, y];
        if (occupant != null)
        {
            BlockPassage.TryGetValue(occupant, out Passage block);
            total |= block;
        }

        return total;
    }

    public static Passage GetTile(Level level, int x, int y)
    {
        if (level == null) return Passage.None;
        TilePassage.TryGetValue((level, x, y), out Passage tile);
        return tile;
    }

    public static Passage GetBlock(Block block)
    {
        if (block == null) return Passage.None;
        BlockPassage.TryGetValue(block, out Passage passage);
        return passage;
    }

    public static void Clear()
    {
        TilePassage.Clear();
        BlockPassage.Clear();
    }
}

public sealed class OneWayTagHandler : ILevelTagHandler
{
    public static readonly OneWayTagHandler Instance = new OneWayTagHandler();

    public string Prefix => "!O";
    
    public string TransformTag(string tag, LevelTransform transform) => tag;

    public void ApplyToBlock(Block block, string tag) => OneWayDataPatch.ApplyToBlock(block, tag);

    public void ApplyToTile(Level level, int x, int y, string tag) => OneWayDataPatch.ApplyToTile(level, x, y, tag);

    public void Clear() => OneWayDataPatch.Clear();
}