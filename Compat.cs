using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace GlueMod;

public static class Compat
{
    private static readonly Dictionary<(Type, string), MemberInfo> Cache = new Dictionary<(Type, string), MemberInfo>();
    private static bool _reported;

    private static readonly (string label, Type type, string name)[] Known =
    {
        ("?IFZ", typeof(Level), "InfZone"),
        ("?PCF", typeof(Level), "CameraFollow"),
        ("?AIE", typeof(Block), "AllowInfBlockEnter"),
        ("?WEI", typeof(Block), "Weight"),
        ("?ANT", typeof(Block), "Anti"),
        ("?PIN", typeof(Block), "Pinned"),
        ("?AUT", typeof(Block), "IsAuto"),
        ("?WRP", typeof(Level), "wrapNum"),
        ("?NLR", typeof(Level), "nullRefBlock"),
        ("?LSH", typeof(Level), "localShed"),
        ("?LIP", typeof(Level), "localInnerPush"),
        ("?LAO", typeof(Level), "localAttemptOrder"),
        ("banish_fix", typeof(World), "banishFix"),
    };

    public static bool MethodExists(Type type, string name)
    {
        try { return AccessTools.Method(type, name) != null; }
        catch { return false; }
    }

    private static MemberInfo Find(Type type, string name)
    {
        if (type == null || string.IsNullOrEmpty(name)) return null;

        var key = (type, name);
        if (Cache.TryGetValue(key, out MemberInfo cached)) return cached;

        MemberInfo found = null;
        try
        {
            found = AccessTools.Field(type, name);
            if (found == null) found = AccessTools.Property(type, name);
        }
        catch
        {
        }

        Cache[key] = found;
        return found;
    }

    public static bool Has(Type type, string name)
    {
        return Find(type, name) != null;
    }

    public static T Get<T>(object target, Type type, string name, T fallback = default(T))
    {
        try
        {
            object value;
            switch (Find(type, name))
            {
                case FieldInfo field:
                    value = field.GetValue(field.IsStatic ? null : target);
                    break;
                case PropertyInfo property:
                    bool isStatic = property.GetMethod != null && property.GetMethod.IsStatic;
                    value = property.GetValue(isStatic ? null : target, null);
                    break;
                default:
                    return fallback;
            }
            return value is T typed ? typed : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    public static bool IsPinned(Block block)
    {
        return block != null && Get(block, typeof(Block), "Pinned", false);
    }

    public static Block EnsureNullRefBlock(Level level)
    {
        if (level == null) return null;

        Block existing = Get<Block>(level, typeof(Level), "nullRefBlock");
        if (existing != null) return existing;

        try { AccessTools.Method(typeof(LoadLevel), "CreateNullRefZone")?.Invoke(null, new object[] { level }); }
        catch { }

        return Get<Block>(level, typeof(Level), "nullRefBlock");
    }

    public static void Report(Action<string> log)
    {
        if (_reported || log == null) return;
        _reported = true;

        foreach (var (label, type, name) in Known)
        {
            bool present = Has(type, name);
            log($"[Glue] {label} ({type.Name}.{name}): {(present ? "present" : "missing - ignored")}");
        }
    }
}