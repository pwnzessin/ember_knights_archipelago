using System.Reflection;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore;

namespace EmberKnights.Archipelago;

/// <summary>
/// Shows the Archipelago coin instead of the Ember drop in the Ember Tree's cost line and its "you have" line, while the
/// tree is open and paying in coins.
///
/// The tree writes its Ember icon as a sprite tag inside text (<c>&lt;sprite name=Ember&gt;</c>), and the sprite lives in the
/// game's shared sprite sheet, which cannot be written to at runtime. So the coin gets a sprite asset of its own, built from
/// the embedded picture and a texture the mod creates, and the tag in those two labels is rewritten to name the coin. The
/// game's sheet and the HUD's Ember icon are never touched.
///
/// The labels are rewritten by the game at moments that cannot be seen from outside, so the swap runs every frame while the
/// tree is open and only does work when the text still holds the Ember tag. Everything is verified before it changes
/// anything, every failure is logged once and turns the feature off for the session, and the game is left as it was.
/// </summary>
internal static class TreeCoinIcon
{
    public const string TagName = "ArchipelagoCoin";
    private const string ResourceName = "EmberKnights.Archipelago.archipelago_coin_32.png";
    private const string EmberTag = "<sprite name=Ember>";
    private const string CoinTag = "<sprite name=" + TagName + ">";

    private static TMP_SpriteAsset? coinAsset;
    private static Texture2D? coinTexture;
    private static bool failed;
    private static bool logged;
    private static int swaps;

    /// <summary>The label texts as they were written by the game, so the Ember tag can be put back when the tree closes.</summary>
    public static void Tick(GameCode.UIEmberTreeNew? tree)
    {
        if (failed || tree?.Refs is not { } refs)
            return;
        try
        {
            var asset = EnsureAsset();
            if (asset is null)
                return;
            Swap(refs.UpgradeCost, asset);
            Swap(refs.UpgradeIcon, asset);
            Swap(refs.CurrentEmbersLabel, asset);
        }
        catch (Exception exception)
        {
            failed = true;
            ArchipelagoPlugin.LogSource.LogWarning(
                $"[TreeCoin] the coin icon in the Ember Tree failed and was turned off for this session: {exception.Message}");
        }
    }

    /// <summary>Puts the Ember tag back in the labels so the tree looks vanilla when the multiworld is off.</summary>
    public static void Restore(GameCode.UIEmberTreeNew? tree)
    {
        if (failed || tree?.Refs is not { } refs)
            return;
        try
        {
            Unswap(refs.UpgradeCost);
            Unswap(refs.UpgradeIcon);
            Unswap(refs.CurrentEmbersLabel);
        }
        catch (Exception exception)
        {
            ArchipelagoPlugin.LogSource.LogWarning($"[TreeCoin] could not put the Ember icon back: {exception.Message}");
        }
    }

    private static void Swap(UITinyText? label, TMP_SpriteAsset asset)
    {
        var text = label?.text;
        if (label is null || string.IsNullOrEmpty(text) || !text.Contains(EmberTag, StringComparison.Ordinal))
            return;

        // The text component must know the coin sprite asset, or the tag finds nothing and prints as plain text.
        var tmp = label.TMPText;
        if (tmp is not null && !ReferenceEquals(tmp.spriteAsset, asset))
            tmp.spriteAsset = asset;

        label.text = text.Replace(EmberTag, CoinTag, StringComparison.Ordinal);
        swaps++;
        if (!logged)
        {
            logged = true;
            ArchipelagoPlugin.LogSource.LogInfo($"[TreeCoin] first swap: '{text}' -> '{label.text}'.");
        }
    }

    private static void Unswap(UITinyText? label)
    {
        var text = label?.text;
        if (label is null || string.IsNullOrEmpty(text) || !text.Contains(CoinTag, StringComparison.Ordinal))
            return;
        label.text = text.Replace(CoinTag, EmberTag, StringComparison.Ordinal);
    }

    private static TMP_SpriteAsset? EnsureAsset()
    {
        if (coinAsset != null)
            return coinAsset;

        var texture = LoadTexture();
        if (texture is null)
        {
            failed = true;
            return null;
        }

        // Borrow the material of the game's own sprite asset (the one that holds the Ember glyph), so the coin is drawn with
        // the shader the game's sprites use. Only the main texture of a copy is changed; the original is left alone.
        var donor = FindDonorAsset();
        if (donor is null || donor.material is null)
        {
            failed = true;
            ArchipelagoPlugin.LogSource.LogWarning("[TreeCoin] no sprite asset with the Ember glyph was found; the tree keeps its icon.");
            return null;
        }

        var material = new Material(donor.material) { name = "ArchipelagoCoinSpriteMaterial" };
        material.mainTexture = texture;
        material.hideFlags = HideFlags.HideAndDontSave;

        var asset = ScriptableObject.CreateInstance<TMP_SpriteAsset>();
        asset.name = TagName;
        asset.hideFlags = HideFlags.HideAndDontSave;
        asset.spriteSheet = texture;
        asset.material = material;

        var metrics = EmberGlyphMetrics(donor, out var scale);
        // One glyph, one character with the tag's name, covering the whole 32x32 texture.
        var glyph = new TMP_SpriteGlyph(0, metrics, new GlyphRect(0, 0, texture.width, texture.height), scale, 0);
        var character = new TMP_SpriteCharacter(0xFFFE, asset, glyph) { name = TagName };

        // A freshly created asset has no tables at all. The public table properties rebuild the lookups when read, and that
        // rebuild fails on the missing lists, which is what stopped the first attempt. So the lists are filled and assigned
        // to the underlying fields first, and only then is anything read through the public properties.
        var glyphs = new Il2CppSystem.Collections.Generic.List<TMP_SpriteGlyph>();
        glyphs.Add(glyph);
        var characters = new Il2CppSystem.Collections.Generic.List<TMP_SpriteCharacter>();
        characters.Add(character);
        asset.m_SpriteGlyphTable = glyphs;
        asset.m_SpriteCharacterTable = characters;
        asset.m_SpriteGlyphLookup = new Il2CppSystem.Collections.Generic.Dictionary<uint, TMP_SpriteGlyph>();
        asset.m_SpriteCharacterLookup = new Il2CppSystem.Collections.Generic.Dictionary<uint, TMP_SpriteCharacter>();
        asset.m_NameLookup = new Il2CppSystem.Collections.Generic.Dictionary<int, int>();
        asset.m_GlyphIndexLookup = new Il2CppSystem.Collections.Generic.Dictionary<uint, int>();
        asset.fallbackSpriteAssets = new Il2CppSystem.Collections.Generic.List<TMP_SpriteAsset>();
        asset.m_Version = "1.1.0"; // current format, so UpgradeSpriteAsset has nothing to convert
        asset.m_IsSpriteAssetLookupTablesDirty = true;
        Stage("fields assigned");
        asset.UpdateLookupTables();
        Stage("lookup tables built");
        var found = asset.GetSpriteIndexFromName(TagName);
        Stage($"the tag '{TagName}' resolves to sprite index {found}");
        if (found < 0)
        {
            failed = true;
            ArchipelagoPlugin.LogSource.LogWarning("[TreeCoin] the new sprite asset does not resolve its own tag; the tree keeps its icon.");
            return null;
        }
        coinAsset = asset;
        ArchipelagoPlugin.LogSource.LogInfo(
            $"[TreeCoin] coin sprite asset '{TagName}' created ({texture.width}x{texture.height}, glyph {metrics.width}x{metrics.height}, " +
            $"material from '{donor.name}').");
        return coinAsset;
    }

    /// <summary>One line per construction step, so a failure inside the game's native code shows which step it was.</summary>
    private static void Stage(string what) => ArchipelagoPlugin.LogSource.LogInfo($"[TreeCoin] {what}.");

    /// <summary>Size the coin like the Ember drop so the line keeps its height and the text beside it barely moves.</summary>
    private static GlyphMetrics EmberGlyphMetrics(TMP_SpriteAsset donor, out float scale)
    {
        scale = 1f;
        var characters = donor.spriteCharacterTable;
        var glyphs = donor.spriteGlyphTable;
        for (var i = 0; i < characters.Count; i++)
        {
            var entry = characters[i];
            if (entry is null || !string.Equals(entry.name, "Ember", StringComparison.Ordinal))
                continue;
            var index = (int)entry.glyphIndex;
            for (var g = 0; g < glyphs.Count; g++)
            {
                var glyph = glyphs[g];
                if (glyph is null || glyph.index != index)
                    continue;
                scale = glyph.scale;
                var m = glyph.metrics;
                // The drop is taller than it is wide; the coin is round, so it takes the height for both sides.
                var side = m.height;
                return new GlyphMetrics(side, side, m.horizontalBearingX, m.horizontalBearingY, side + (m.horizontalAdvance - m.width));
            }
        }
        return new GlyphMetrics(32f, 32f, 0f, 28f, 32f);
    }

    private static TMP_SpriteAsset? FindDonorAsset()
    {
        var all = Resources.FindObjectsOfTypeAll<TMP_SpriteAsset>();
        if (all is null)
            return null;
        foreach (var candidate in all)
        {
            var characters = candidate?.spriteCharacterTable;
            if (characters is null)
                continue;
            for (var i = 0; i < characters.Count; i++)
            {
                if (characters[i] is { } entry && string.Equals(entry.name, "Ember", StringComparison.Ordinal))
                    return candidate;
            }
        }
        return null;
    }

    private static Texture2D? LoadTexture()
    {
        if (coinTexture != null)
            return coinTexture;
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName);
        if (stream is null)
        {
            ArchipelagoPlugin.LogSource.LogWarning("[TreeCoin] the embedded coin image is missing.");
            return null;
        }
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        if (!ImageConversion.LoadImage(texture, (Il2CppStructArray<byte>)memory.ToArray()))
        {
            ArchipelagoPlugin.LogSource.LogWarning("[TreeCoin] the coin image could not be decoded.");
            return null;
        }
        texture.filterMode = FilterMode.Bilinear;
        texture.hideFlags = HideFlags.HideAndDontSave;
        coinTexture = texture;
        return coinTexture;
    }
}
