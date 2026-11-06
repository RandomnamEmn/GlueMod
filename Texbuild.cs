using System;
using UnityEngine;

namespace GlueMod;

internal static class TexBuild
{
    private const double TierFill = 0.85;
    private const float MipBias = -1f;

    private static Color[] _scratch;

    public static int TierFor(int[] tiers, double pixels)
    {
        int tier = 0;
        while (tier < tiers.Length - 1 && pixels > tiers[tier] * TierFill) tier++;
        return tier;
    }

    public static Texture2D Build(string name, int width, int height, bool mipmaps, Func<double, double, float> alpha)
    {
        try
        {
            Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, mipmaps)
            {
                name = name,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                mipMapBias = mipmaps ? MipBias : 0f
            };

            int count = width * height;
            if (_scratch == null || _scratch.Length != count) _scratch = new Color[count];
            Color[] pixels = _scratch;
            for (int y = 0; y < height; y++)
            {
                double py = y + 0.5;
                for (int x = 0; x < width; x++)
                {
                    pixels[y * width + x] = new Color(1f, 1f, 1f, alpha(x + 0.5, py));
                }
            }

            texture.SetPixels(pixels);
            texture.Apply(mipmaps, true);
            return texture;
        }
        catch (Exception e)
        {
            Plugin.Log?.LogWarning("[Tex] " + name + " build failed, art degraded: " + e.Message);
            return Texture2D.whiteTexture;
        }
    }

    public static void ReleaseScratch()
    {
        _scratch = null;
    }
}