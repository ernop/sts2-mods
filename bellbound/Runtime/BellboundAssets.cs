using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Godot;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Logging;

namespace Bellbound.Runtime;

internal static class BellboundAssets
{
    private static readonly Dictionary<string, string> _resourceMap = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, ImageTexture> _textureCache = new(StringComparer.OrdinalIgnoreCase);
    private static bool _indexed;
    private static ShaderMaterial? _cardFrameMaterial;

    private static void EnsureIndexed()
    {
        if (_indexed) return;
        _indexed = true;
        Assembly asm = typeof(BellboundAssets).Assembly;
        foreach (string fullName in asm.GetManifestResourceNames())
        {
            int idx = fullName.IndexOf("Assets.", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                string key = fullName.Substring(idx);
                _resourceMap[key] = fullName;
            }
        }
    }

    internal static ImageTexture? GetTexture(string assetSubpath)
    {
        // assetSubpath example: "hero_bellbound.png", "cards/plunge.png", "relics/brass_bell.png"
        string key = "Assets." + assetSubpath.Replace('/', '.').Replace('\\', '.');
        if (_textureCache.TryGetValue(key, out ImageTexture? cached) && GodotObject.IsInstanceValid(cached))
            return cached;

        EnsureIndexed();
        if (!_resourceMap.TryGetValue(key, out string? manifestName))
        {
            Log.Warn($"[Bellbound] Missing embedded asset: {key}");
            return null;
        }

        using Stream? stream = typeof(BellboundAssets).Assembly.GetManifestResourceStream(manifestName);
        if (stream == null)
            return null;

        byte[] bytes = new byte[stream.Length];
        int offset = 0;
        while (offset < bytes.Length)
        {
            int read = stream.Read(bytes, offset, bytes.Length - offset);
            if (read == 0) break;
            offset += read;
        }

        var img = new Image();
        Error err = img.LoadPngFromBuffer(bytes);
        if (err != Error.Ok)
        {
            Log.Error($"[Bellbound] Failed to decode PNG '{manifestName}': {err}");
            return null;
        }

        ImageTexture tex = ImageTexture.CreateFromImage(img);
        _textureCache[key] = tex;
        return tex;
    }

    internal static Texture2D GetCardPortrait(string entryLower) =>
        GetTexture($"cards/{entryLower}.png")
        ?? GetTexture("cards/plunge.png")!;

    internal static Texture2D GetRelicIcon(string entryLower, bool outline = false) =>
        GetTexture(outline ? $"relics/{entryLower}_outline.png" : $"relics/{entryLower}.png")
        ?? GetTexture("relics/brass_bell.png")!;

    internal static Texture2D GetPotionIcon(string entryLower, bool outline = false) =>
        GetTexture(outline ? $"potions/{entryLower}_outline.png" : $"potions/{entryLower}.png")
        ?? GetTexture("potions/brine_vial.png")!;

    internal static Texture2D GetPowerIcon(string entryLower) =>
        GetTexture($"powers/{entryLower}.png")
        ?? GetTexture("powers/brine_power.png")!;

    internal static Material? GetCardFrameMaterial()
    {
        if (_cardFrameMaterial != null && GodotObject.IsInstanceValid(_cardFrameMaterial))
            return _cardFrameMaterial;

        try
        {
            Material baseMat = PreloadManager.Cache.GetMaterial("res://materials/cards/frames/card_frame_blue_mat.tres");
            if (baseMat is ShaderMaterial shaderMat)
            {
                var dup = shaderMat.Duplicate() as ShaderMaterial;
                if (dup != null)
                {
                    // Shift Defect sapphire blue toward Verdigris Teal (#1EA896)
                    Variant hVal = dup.GetShaderParameter("h");
                    if (hVal.VariantType == Variant.Type.Float || hVal.VariantType == Variant.Type.Int)
                    {
                        float h = hVal.AsSingle();
                        dup.SetShaderParameter("h", (h + 0.90f) % 1.0f);
                    }
                    else
                    {
                        dup.SetShaderParameter("h", 0.48f);
                    }
                    _cardFrameMaterial = dup;
                    return _cardFrameMaterial;
                }
            }
            return baseMat;
        }
        catch (Exception ex)
        {
            Log.Warn($"[Bellbound] Could not tint card frame material: {ex.Message}");
            return null;
        }
    }
}
