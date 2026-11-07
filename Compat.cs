using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace GlueMod;

public static class Compat
{
    private static readonly Dictionary<(Type, string), MemberInfo> Cache = new Dictionary<(Type, string), MemberInfo>();
    private static readonly Dictionary<(Type, string), bool> MethodCache = new Dictionary<(Type, string), bool>();
    private static MethodInfo _createNullRefZone;
    private static bool _createResolved;
    private static bool _reported;

    private static readonly (string label, Type type, string name)[] Known =
    {
        ("?IFZ", typeof(World), "wInfZSensitivity"),
        ("?IZE", typeof(World), "infzoneEatFix"),
        ("?PCF", typeof(Level), "CameraFollow"),
        ("?AIE", typeof(Block), "AllowInfBlockEnter"),
        ("?WEI", typeof(Movement), "WeightPushed"),
        ("?ANT", typeof(Block), "Anti"),
        ("?PIN", typeof(Block), "Pinned"),
        ("?AUT", typeof(Block), "IsAuto"),
        ("?FLV", typeof(Block), "FlipV"),
        ("?WRP", typeof(Level), "wrapNum"),
        ("?NLR", typeof(Level), "nullRefBlock"),
        ("?LSH", typeof(Level), "localShed"),
        ("?LIP", typeof(Level), "localInnerPush"),
        ("?LAO", typeof(Level), "localAttemptOrder"),
        ("banish_fix", typeof(World), "banishFix"),
    };

    public static bool MethodExists(Type type, string name)
    {
        if (type == null || string.IsNullOrEmpty(name)) return false;

        var key = (type, name);
        lock (MethodCache)
        {
            if (MethodCache.TryGetValue(key, out bool cached)) return cached;

            bool exists;
            try { exists = AccessTools.Method(type, name) != null; }
            catch { exists = false; }

            MethodCache[key] = exists;
            return exists;
        }
    }

    public static bool MethodHasParam(Type type, string method, string param)
    {
        try
        {
            MethodInfo info = AccessTools.Method(type, method);
            if (info == null) return false;
            foreach (ParameterInfo p in info.GetParameters())
                if (p.Name == param) return true;
        }
        catch
        {
        }
        return false;
    }

    private static MemberInfo Find(Type type, string name)
    {
        if (type == null || string.IsNullOrEmpty(name)) return null;

        var key = (type, name);
        lock (Cache)
        {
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
    }

    public static bool Has(Type type, string name)
    {
        return Find(type, name) != null;
    }

    public static bool Has<T>(string name)
    {
        return Find(typeof(T), name) != null;
    }

    public static bool All(params (Type type, string name)[] required)
    {
        foreach (var (type, name) in required)
            if (!Has(type, name)) return false;
        return true;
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

            if (value is T typed) return typed;
            if (value == null) return fallback;

            Type want = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
            if (want.IsEnum) return (T)Enum.ToObject(want, value);
            if (value is IConvertible && typeof(IConvertible).IsAssignableFrom(want))
                return (T)Convert.ChangeType(value, want);
            return fallback;
        }
        catch
        {
            return fallback;
        }
    }

    public static T Get<T>(object target, string name, T fallback = default(T))
    {
        return target == null ? fallback : Get(target, target.GetType(), name, fallback);
    }

    public static bool Set(object target, Type type, string name, object value)
    {
        try
        {
            switch (Find(type, name))
            {
                case FieldInfo field:
                    field.SetValue(field.IsStatic ? null : target, value);
                    return true;
                case PropertyInfo property when property.CanWrite:
                    bool isStatic = property.SetMethod != null && property.SetMethod.IsStatic;
                    property.SetValue(isStatic ? null : target, value, null);
                    return true;
                default:
                    return false;
            }
        }
        catch
        {
            return false;
        }
    }

    public static bool IsPinned(Block block)
    {
        return block != null && Get(block, typeof(Block), "Pinned", false);
    }

    public static bool FlipV(Block block)
    {
        return block != null && Get(block, typeof(Block), "FlipV", false);
    }

    public static bool TicketFlipV(object ticket)
    {
        return ticket != null && Get(ticket, ticket.GetType(), "flipV", false);
    }

    public static Block EnsureNullRefBlock(Level level)
    {
        if (level == null || !Has(typeof(Level), "nullRefBlock")) return null;

        Block existing = Get<Block>(level, typeof(Level), "nullRefBlock");
        if (existing != null) return existing;

        if (!_createResolved)
        {
            _createResolved = true;
            try { _createNullRefZone = AccessTools.Method(typeof(LoadLevel), "CreateNullRefZone"); }
            catch { }
        }

        if (_createNullRefZone == null) return null;

        try { _createNullRefZone.Invoke(null, new object[] { level }); }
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