using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using FMODUnity;
using HarmonyLib;
using UnityEngine;

namespace GlueMod;

[HarmonyPatch(typeof(Movement), "AttemptToMoveToSpot")]
public class GateMovementPatch
{
    private static Action popMove;

    public static bool Prepare()
    {
        GateAudio.Hook();

        MethodInfo target = AccessTools.Method(typeof(Movement), "AttemptToMoveToSpot");
        MethodInfo pop = AccessTools.Method(typeof(Movement), "PopMove");
        if (target == null || pop == null)
        {
            Plugin.Log?.LogError("[Gate] Movement.AttemptToMoveToSpot/PopMove not found - button gates are disabled.");
            return false;
        }

        popMove = (Action)Delegate.CreateDelegate(typeof(Action), pop);
        return true;
    }

    public static bool Prefix(Block block, Level targetLevel, int targetX, int targetY, ref bool __result)
    {
        if (GateDataPatch.Boxes.Count == 0 || targetLevel == null || !IsMover(block)) return true;

        try
        {
            Modded.WrapTargetPos(targetLevel, ref targetX, ref targetY);
            if (!GateDataPatch.IsBlocked(targetLevel, targetX, targetY)) return true;

            if (Movement.moves.Count > 0) popMove();
            __result = false;
            return false;
        }
        catch (Exception e)
        {
            Plugin.Log?.LogError($"[Gate] movement check failed: {e}");
            return true;
        }
    }

    public static bool CanEnterTile(Block block, Level level, int x, int y)
    {
        if (GateDataPatch.Boxes.Count == 0 || level == null || !IsMover(block)) return true;

        try
        {
            return !GateDataPatch.IsBlocked(level, x, y);
        }
        catch (Exception e)
        {
            Plugin.Log?.LogError($"[Gate] tile check failed: {e}");
            return true;
        }
    }

    private static bool IsMover(Block block)
    {
        if (block == null || ReferenceEquals(block, World.dummyBlock)) return false;
        return block.IsPlayer || (block.SubLevel != null && !Compat.IsPinned(block));
    }
}

[HarmonyPatch]
public class GateUndoPatch
{
    private static readonly string[] Names =
    {
        "Undo", "Redo", "TurnCompleted", "TurnCompletedDontPerform", "RestartLevel"
    };

    public static bool Prepare()
    {
        foreach (string name in Names)
        {
            if (AccessTools.Method(typeof(UndoManager), name) != null) return true;
        }

        Plugin.Log?.LogError("[Gate] UndoManager methods not found - button sounds are disabled.");
        return false;
    }

    public static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (string name in Names)
        {
            MethodBase method = AccessTools.Method(typeof(UndoManager), name);
            if (method != null) yield return method;
            else Plugin.Log?.LogWarning($"[Gate] UndoManager.{name} not found - its button sounds are skipped.");
        }
    }

    public static void Postfix(MethodBase __originalMethod)
    {
        try
        {
            string name = __originalMethod.Name;
            GateAudio.Settle(name == "Undo", name == "RestartLevel");
        }
        catch (Exception e)
        {
            Plugin.Log?.LogError($"[Gate] button sound check failed: {e}");
        }
    }
}

[HarmonyPatch]
public class GateAudioTickPatch
{
    public static bool Prepare()
    {
        bool found = AccessTools.Method(typeof(World), "Update") != null;
        GateAudio.Scheduling = found;
        return found;
    }

    public static MethodBase TargetMethod() => AccessTools.Method(typeof(World), "Update");

    public static void Prefix() => GateAudio.Tick();
}

internal static class GateAudio
{
    public static bool Enabled = true;

    private const string SfxBus = "bus:/SFXSettingsMenu";
    private const float Volume = 1f;
    private static readonly float[] TargetPeaks = { 0.4f, 0.4f, 0.2f, 0.2f };
    private const float FadeInSeconds = 0.004f;
    private const float FadeOutSeconds = 0.02f;
    private const float Cooldown = 0.05f;
    private const int MaxErrors = 5;

    private static readonly bool UndoNamedByUndoneAction = true;

    private enum Cue { Press = 0, Release = 1, PressUndo = 2, ReleaseUndo = 3 }

    private enum Origin { Move, Undo }

    private struct Scheduled
    {
        public Cue Cue;
        public float Due;
    }

    public static bool Scheduling;

    public static bool Undoing => _origin == Origin.Undo;

    private const float StartDelay = 0.08f;

    private static readonly List<Scheduled> Pending = new List<Scheduled>();

    private static readonly string[] Files =
    {
        "ButtonPress.ogg",
        "ButtonRelease.ogg",
        "ButtonPressUndo.ogg",
        "ButtonReleaseUndo.ogg"
    };

    private static readonly FMOD.Sound[] Sounds = new FMOD.Sound[4];
    private static readonly bool[] Loaded = new bool[4];
    private static readonly bool[] Failed = new bool[4];
    private static readonly float[] LastPlayed = { -10f, -10f, -10f, -10f };

    private static FMOD.System _core;
    private static FMOD.ChannelGroup _group;
    private static bool _ready;
    private static bool _hooked;
    private static int _errors;
    private static Origin _origin = Origin.Move;
    private static bool _silent;

    public static void Hook()
    {
        if (_hooked) return;
        _hooked = true;
        GateDataPatch.ButtonToggled += OnButtonToggled;
    }

    public static void Settle(bool undo, bool silent)
    {
        if (undo || silent) Pending.Clear();
        if (silent) GateDataPatch.ResetLatches();

        _origin = undo ? Origin.Undo : Origin.Move;
        _silent = silent || Movement.SkipSounds;
        try { GateDataPatch.AnnounceChanges(); }
        finally
        {
            _origin = Origin.Move;
            _silent = false;
        }
    }

    private static void OnButtonToggled(GateButton button, bool pressed)
    {
        if (_silent) return;

        bool undo = _origin == Origin.Undo;

        Cue cue;
        if (!undo) cue = pressed ? Cue.Press : Cue.Release;
        else if (UndoNamedByUndoneAction) cue = pressed ? Cue.ReleaseUndo : Cue.PressUndo;
        else cue = pressed ? Cue.PressUndo : Cue.ReleaseUndo;

        float delay = Scheduling ? StartDelay : 0f;
        if (delay <= 0.01f) Play(cue);
        else Pending.Add(new Scheduled { Cue = cue, Due = Time.unscaledTime + delay });
    }

    public static void Tick()
    {
        if (Pending.Count == 0) return;

        float now = Time.unscaledTime;
        for (int i = 0; i < Pending.Count;)
        {
            if (Pending[i].Due > now)
            {
                i++;
                continue;
            }

            Cue cue = Pending[i].Cue;
            Pending.RemoveAt(i);
            Play(cue);
        }
    }

    private static void Play(Cue cue)
    {
        if (!Enabled || _errors >= MaxErrors) return;

        try
        {
            int index = (int)cue;
            float now = Time.unscaledTime;
            if (now - LastPlayed[index] < Cooldown) return;
            if (!EnsureReady() || !Load(index)) return;

            Check(_core.playSound(Sounds[index], _group, true, out FMOD.Channel channel), "playSound");
            channel.setVolume(Volume);
            channel.setPaused(false);
            LastPlayed[index] = now;
        }
        catch (Exception e)
        {
            _errors++;
            _ready = false;
            Plugin.Log?.LogWarning($"[Gate] audio error {_errors}/{MaxErrors}: {e.Message}");
            if (_errors >= MaxErrors) Plugin.Log?.LogWarning("[Gate] gate sounds disabled after repeated errors.");
        }
    }

    private static bool EnsureReady()
    {
        if (_ready) return true;

        FMOD.Studio.System studio = RuntimeManager.StudioSystem;
        if (!studio.isValid()) return false;

        Check(studio.getCoreSystem(out _core), "getCoreSystem");

        FMOD.Studio.Bus bus = RuntimeManager.GetBus(SfxBus);
        FMOD.RESULT lockResult = bus.lockChannelGroup();
        if (lockResult != FMOD.RESULT.ERR_ALREADY_LOCKED) Check(lockResult, "lockChannelGroup");
        Check(studio.flushCommands(), "flushCommands");
        Check(bus.getChannelGroup(out _group), "getChannelGroup");

        _ready = true;
        return true;
    }

    private static bool Load(int index)
    {
        if (Loaded[index]) return true;
        if (Failed[index]) return false;

        Failed[index] = true;

        byte[] data = ReadEmbedded(Files[index]);
        if (data == null) return false;

        FMOD.CREATESOUNDEXINFO info = new FMOD.CREATESOUNDEXINFO();
        info.cbsize = Marshal.SizeOf(typeof(FMOD.CREATESOUNDEXINFO));
        info.length = (uint)data.Length;

        FMOD.RESULT result = _core.createSound(
            data,
            FMOD.MODE.OPENMEMORY | FMOD.MODE.CREATESAMPLE | FMOD.MODE._2D | FMOD.MODE.LOOP_OFF,
            ref info,
            out Sounds[index]);
        if (result != FMOD.RESULT.OK)
        {
            Plugin.Log?.LogWarning($"[Gate] FMOD could not load {Files[index]}: {result}");
            return false;
        }

        Prepare(index);
        Loaded[index] = true;
        Failed[index] = false;
        return true;
    }

    private static void Prepare(int index)
    {
        FMOD.Sound sound = Sounds[index];

        try
        {
            if (sound.getFormat(out _, out FMOD.SOUND_FORMAT format, out int channels, out _) != FMOD.RESULT.OK) return;
            if (!IsSupported(format) || channels <= 0) return;
            if (sound.getDefaults(out float frequency, out _) != FMOD.RESULT.OK || frequency <= 0f) frequency = 44100f;
            if (sound.getLength(out uint bytes, FMOD.TIMEUNIT.PCMBYTES) != FMOD.RESULT.OK || bytes == 0) return;
            if (sound.@lock(0, bytes, out IntPtr ptr1, out IntPtr ptr2, out uint len1, out uint len2) != FMOD.RESULT.OK) return;

            try
            {
                float[] samples = ReadSamples(ptr1, len1, format);
                Shape(samples, channels, frequency, TargetPeaks[index]);
                WriteSamples(ptr1, samples, format);
            }
            finally
            {
                sound.unlock(ptr1, ptr2, len1, len2);
            }
        }
        catch (Exception e)
        {
            Plugin.Log?.LogWarning($"[Gate] could not prepare {Files[index]}: {e.Message}");
        }
    }

    private static bool IsSupported(FMOD.SOUND_FORMAT format)
    {
        return format == FMOD.SOUND_FORMAT.PCM8 || format == FMOD.SOUND_FORMAT.PCM16 || format == FMOD.SOUND_FORMAT.PCM24 ||
               format == FMOD.SOUND_FORMAT.PCM32 || format == FMOD.SOUND_FORMAT.PCMFLOAT;
    }

    private static void Shape(float[] samples, int channels, float frequency, float targetPeak)
    {
        int frames = samples.Length / channels;
        if (frames < 2) return;

        float peak = 0f;
        foreach (float sample in samples) peak = Math.Max(peak, Math.Abs(sample));
        float gain = peak > 0.0001f ? Mathf.Clamp(targetPeak / peak, 0.05f, 4f) : 1f;

        int fadeIn = Math.Max(1, Math.Min((int)(frequency * FadeInSeconds), frames / 4));
        int fadeOut = Math.Max(1, Math.Min((int)(frequency * FadeOutSeconds), frames / 2));

        for (int frame = 0; frame < frames; frame++)
        {
            float envelope = 1f;
            if (frame < fadeIn) envelope = Smooth(frame / (float)fadeIn);
            else if (frame >= frames - fadeOut) envelope = Smooth((frames - 1 - frame) / (float)fadeOut);

            float scale = gain * envelope;
            for (int channel = 0; channel < channels; channel++)
            {
                int i = frame * channels + channel;
                samples[i] = Mathf.Clamp(samples[i] * scale, -1f, 1f);
            }
        }
    }

    private static float Smooth(float t)
    {
        return 0.5f - 0.5f * Mathf.Cos(Mathf.Clamp01(t) * Mathf.PI);
    }

    private static float[] ReadSamples(IntPtr data, uint bytes, FMOD.SOUND_FORMAT format)
    {
        switch (format)
        {
            case FMOD.SOUND_FORMAT.PCM8:
                {
                    byte[] raw = new byte[bytes];
                    Marshal.Copy(data, raw, 0, raw.Length);
                    float[] result = new float[raw.Length];
                    for (int i = 0; i < raw.Length; i++) result[i] = (raw[i] - 128) / 128f;
                    return result;
                }
            case FMOD.SOUND_FORMAT.PCM16:
                {
                    short[] raw = new short[bytes / 2];
                    Marshal.Copy(data, raw, 0, raw.Length);
                    float[] result = new float[raw.Length];
                    for (int i = 0; i < raw.Length; i++) result[i] = raw[i] / 32768f;
                    return result;
                }
            case FMOD.SOUND_FORMAT.PCM24:
                {
                    byte[] raw = new byte[bytes - bytes % 3];
                    Marshal.Copy(data, raw, 0, raw.Length);
                    float[] result = new float[raw.Length / 3];
                    for (int i = 0; i < result.Length; i++)
                    {
                        int value = raw[i * 3] | (raw[i * 3 + 1] << 8) | (raw[i * 3 + 2] << 16);
                        if ((value & 0x800000) != 0) value |= unchecked((int)0xFF000000);
                        result[i] = value / 8388608f;
                    }
                    return result;
                }
            case FMOD.SOUND_FORMAT.PCM32:
                {
                    int[] raw = new int[bytes / 4];
                    Marshal.Copy(data, raw, 0, raw.Length);
                    float[] result = new float[raw.Length];
                    for (int i = 0; i < raw.Length; i++) result[i] = raw[i] / 2147483648f;
                    return result;
                }
            default:
                {
                    float[] result = new float[bytes / 4];
                    Marshal.Copy(data, result, 0, result.Length);
                    return result;
                }
        }
    }

    private static void WriteSamples(IntPtr data, float[] samples, FMOD.SOUND_FORMAT format)
    {
        switch (format)
        {
            case FMOD.SOUND_FORMAT.PCM8:
                {
                    byte[] raw = new byte[samples.Length];
                    for (int i = 0; i < raw.Length; i++) raw[i] = (byte)Mathf.Clamp(Mathf.RoundToInt(samples[i] * 128f) + 128, 0, 255);
                    Marshal.Copy(raw, 0, data, raw.Length);
                    break;
                }
            case FMOD.SOUND_FORMAT.PCM16:
                {
                    short[] raw = new short[samples.Length];
                    for (int i = 0; i < raw.Length; i++) raw[i] = (short)Mathf.Clamp(Mathf.RoundToInt(samples[i] * 32768f), -32768, 32767);
                    Marshal.Copy(raw, 0, data, raw.Length);
                    break;
                }
            case FMOD.SOUND_FORMAT.PCM24:
                {
                    byte[] raw = new byte[samples.Length * 3];
                    for (int i = 0; i < samples.Length; i++)
                    {
                        int value = (int)Math.Max(-8388608.0, Math.Min(8388607.0, Math.Round(samples[i] * 8388608.0)));
                        raw[i * 3] = (byte)(value & 0xFF);
                        raw[i * 3 + 1] = (byte)((value >> 8) & 0xFF);
                        raw[i * 3 + 2] = (byte)((value >> 16) & 0xFF);
                    }
                    Marshal.Copy(raw, 0, data, raw.Length);
                    break;
                }
            case FMOD.SOUND_FORMAT.PCM32:
                {
                    int[] raw = new int[samples.Length];
                    for (int i = 0; i < raw.Length; i++) raw[i] = (int)Math.Max(-2147483648.0, Math.Min(2147483647.0, Math.Round(samples[i] * 2147483648.0)));
                    Marshal.Copy(raw, 0, data, raw.Length);
                    break;
                }
            default:
                Marshal.Copy(samples, 0, data, samples.Length);
                break;
        }
    }

    private static byte[] ReadEmbedded(string fileName)
    {
        Assembly assembly = typeof(GateAudio).Assembly;
        string[] names = assembly.GetManifestResourceNames();

        string match = null;
        foreach (string name in names)
        {
            if (name.Equals(fileName, StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("." + fileName, StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("/" + fileName, StringComparison.OrdinalIgnoreCase))
            {
                match = name;
                break;
            }
        }

        if (match == null)
        {
            Plugin.Log?.LogWarning($"[Gate] {fileName} is not embedded in the plugin. Embedded resources: " + string.Join(", ", names));
            return null;
        }

        using Stream stream = assembly.GetManifestResourceStream(match);
        if (stream == null) return null;

        using MemoryStream copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static void Check(FMOD.RESULT result, string what)
    {
        if (result != FMOD.RESULT.OK) throw new InvalidOperationException(what + ": " + result);
    }
}