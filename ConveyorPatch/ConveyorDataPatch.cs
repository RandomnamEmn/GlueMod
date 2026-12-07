using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace GlueMod;

public enum ConveyorDir
{
    None = 0,
    Up = 1,
    Down = 2,
    Left = 3,
    Right = 4,
}

public struct ConveyorLink
{
    public int? Id;
    public bool Inverse, All;
}

public static class ConveyorDataPatch
{
    public static Dictionary<(Level, int, int), ConveyorDir> TileConveyors =
        new Dictionary<(Level, int, int), ConveyorDir>();

    public static Dictionary<(Level, int, int), ConveyorLink> Links =
        new Dictionary<(Level, int, int), ConveyorLink>();

    public static void Register()
    {
        LevelTags.Register(ConveyorTagHandler.Instance);
    }

    public static ConveyorDir ParseTag(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return ConveyorDir.None;

        string clean = tag.StartsWith("!C", StringComparison.Ordinal) ? tag.Substring(2) : tag;
        foreach (char c in clean)
        {
            switch (char.ToUpperInvariant(c))
            {
                case 'U': return ConveyorDir.Up;
                case 'D': return ConveyorDir.Down;
                case 'L': return ConveyorDir.Left;
                case 'R': return ConveyorDir.Right;
            }
        }
        return ConveyorDir.None;
    }

    public static ConveyorLink ParseLink(string tag)
    {
        string up = (tag ?? "").ToUpperInvariant();
        Match m = Regex.Match(up, @"\d+");
        return new ConveyorLink
        {
            Id = m.Success && int.TryParse(m.Value, out int id) ? id : (int?)null,
            Inverse = up.IndexOf('I') >= 0,
            All = up.IndexOf('A') >= 0
        };
    }

    public static string BuildTag(ConveyorDir dir)
    {
        switch (dir)
        {
            case ConveyorDir.Up: return "!CU";
            case ConveyorDir.Down: return "!CD";
            case ConveyorDir.Left: return "!CL";
            case ConveyorDir.Right: return "!CR";
            default: return "!C";
        }
    }

    public static string BuildTag(ConveyorDir dir, ConveyorLink link)
    {
        string tag = BuildTag(dir);
        if (!link.Id.HasValue) return tag;
        return tag + link.Id.Value + (link.Inverse ? "I" : "") + (link.All ? "A" : "");
    }

    public static (int dx, int dy) Delta(ConveyorDir dir)
    {
        switch (dir)
        {
            case ConveyorDir.Up: return (0, 1);
            case ConveyorDir.Down: return (0, -1);
            case ConveyorDir.Left: return (-1, 0);
            case ConveyorDir.Right: return (1, 0);
            default: return (0, 0);
        }
    }

    public static ConveyorDir FromDelta(int dx, int dy)
    {
        if (dy > 0) return ConveyorDir.Up;
        if (dy < 0) return ConveyorDir.Down;
        if (dx < 0) return ConveyorDir.Left;
        if (dx > 0) return ConveyorDir.Right;
        return ConveyorDir.None;
    }

    public static void ApplyToTile(Level level, int x, int y, string tag)
    {
        if (level == null) return;
        ConveyorDir dir = ParseTag(tag);
        if (dir == ConveyorDir.None) return;
        TileConveyors[(level, x, y)] = dir;

        ConveyorLink link = ParseLink(tag);
        if (link.Id.HasValue) Links[(level, x, y)] = link;
        else Links.Remove((level, x, y));
    }

    public static ConveyorDir Get(Level level, int x, int y)
    {
        if (level == null || !level.InBounds(x, y)) return ConveyorDir.None;
        return TileConveyors.TryGetValue((level, x, y), out ConveyorDir dir) ? dir : ConveyorDir.None;
    }

    public static bool IsOn(Level level, int x, int y)
    {
        return !Links.TryGetValue((level, x, y), out ConveyorLink link) || GateDataPatch.LinkOn(link.Id.Value, link.Inverse, link.All);
    }

    public static UnityEngine.Color? TintAt(Level level, int x, int y)
    {
        if (!Links.TryGetValue((level, x, y), out ConveyorLink link) || !link.Id.HasValue) return null;
        return GateDataPatch.TryGetLinkTint(link.Id.Value, out UnityEngine.Color tint) ? tint : (UnityEngine.Color?)null;
    }

    public static void Clear()
    {
        TileConveyors.Clear();
        Links.Clear();
    }
}

public sealed class ConveyorTagHandler : ILevelTagHandler
{
    public static readonly ConveyorTagHandler Instance = new ConveyorTagHandler();

    public string Prefix => "!C";

    public void ApplyToBlock(Block block, string tag) { }

    public void ApplyToTile(Level level, int x, int y, string tag)
        => ConveyorDataPatch.ApplyToTile(level, x, y, tag);

    public void Clear() => ConveyorDataPatch.Clear();

    public string TransformTag(string tag, LevelTransform transform)
    {
        if (!transform.Active) return tag;

        ConveyorDir dir = ConveyorDataPatch.ParseTag(tag);
        if (dir == ConveyorDir.None) return tag;

        (int dx, int dy) = ConveyorDataPatch.Delta(dir);
        (dx, dy) = transform.Apply(dx, dy);
        ConveyorDir rotated = ConveyorDataPatch.FromDelta(dx, dy);
        return rotated == ConveyorDir.None ? tag : ConveyorDataPatch.BuildTag(rotated, ConveyorDataPatch.ParseLink(tag));
    }
}