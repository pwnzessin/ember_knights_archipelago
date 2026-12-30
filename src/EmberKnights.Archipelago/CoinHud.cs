using System.Reflection;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace EmberKnights.Archipelago;

/// <summary>
/// The Archipelago Coin readout in the top-left corner of the HUD, as a row of its own under the Ember and Ash rows.
///
/// It is built at runtime as a sibling of the game's own currency rows (inside <c>UpperLeftContainer</c>), copying their
/// size and label placement from the live objects so it lines up with them. The icon is an ordinary UI image made from
/// the embedded coin picture, so no game asset is edited. The row is drawn only while the multiworld is active.
/// </summary>
internal static class CoinHud
{
    private const string RowName = "ArchipelagoCoinContainer";
    private const string ResourceName = "EmberKnights.Archipelago.archipelago_coin_32.png";

    // Used only when a measurement from the game's own Ash row is not available. Values are from a real log of the HUD.
    private const float FallbackRowHeight = 34f;
    private const float FallbackIconSize = 30f;
    private const float FallbackIconCentreX = 38f;
    private const float FallbackLabelX = 57f;
    private const float FallbackLabelY = 6.1f;

    private static GameObject? row;
    private static TextMeshProUGUI? label;
    private static Texture2D? coinTexture;
    private static Sprite? coinSprite;
    private static bool failed;
    private static string rendered = "";
    private static bool loggedBuild;
    private static bool loggedMissing;
    private static CanvasGroup? group;
    private static int lastCoins = -1;
    // In a run the game shows a currency only for a moment after it is received; the coin row does the same.
    private const float RunHoldSeconds = 4f;
    private static readonly FocusFade runFade = new(RunHoldSeconds, 0.25f, 0.6f);

    public static void Tick()
    {
        if (failed)
            return;
        try
        {
            var service = ArchipelagoPlugin.Instance?.Service;
            var active = service is { IsActive: true };

            // Unity destroys the canvas objects on scene changes; notice and rebuild rather than touch a dead object.
            if (row != null && !row.activeInHierarchy && !active)
                return;
            if (row == null)
            {
                row = null;
                label = null;
                if (!active)
                    return;
                Build();
                if (row == null)
                    return;
            }

            row.SetActive(active);
            if (!active || label == null)
                return;

            var coins = service!.AvailableArchipelagoCoins;
            var now = Time.realtimeSinceStartup;
            if (coins != lastCoins)
            {
                lastCoins = coins;
                runFade.Poke(now);
            }
            var fadeAlpha = runFade.Tick(now);
            var area = (int)(GameCode.Game?.World?.currentArea?.areaName ?? 0);
            if (group != null)
                group.alpha = DlcPolicy.IsRunWorld(area, dlcActive: true) ? fadeAlpha : 1f;

            var text = coins.ToString();
            if (!string.Equals(text, rendered, StringComparison.Ordinal))
            {
                rendered = text;
                label.text = text;
            }
        }
        catch (Exception exception)
        {
            failed = true;
            ArchipelagoPlugin.LogSource.LogWarning(
                $"[CoinHud] the coin readout failed and was turned off for this session: {exception.Message}");
        }
    }

    private static void Build()
    {
        var hud = GameCode.Game?.g_UI?.Hud;
        var refs = hud?.Refs;
        var emberRow = refs?.EmberContainerRT;
        var ashRow = refs?.ModEnergyContainerRT;
        // The interop types .parent and Find() as Transform, so a C# "as" cast can come back null for a RectTransform.
        var parent = emberRow?.parent?.TryCast<RectTransform>();
        if (refs is null || emberRow is null || ashRow is null || parent is null)
        {
            // Normal while the HUD is not up yet. With the HUD present it means the row can never be built, so say so once.
            if (refs is not null && !loggedMissing)
            {
                loggedMissing = true;
                ArchipelagoPlugin.LogSource.LogWarning(
                    $"[CoinHud] HUD parts not found yet: ember={emberRow is not null}, ash={ashRow is not null}, parent={parent is not null}.");
            }
            return;
        }

        var font = refs.EmberLabel?.font;
        if (font is null)
        {
            var fonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
            font = fonts is { Length: > 0 } ? fonts[0] : null;
        }
        if (font is null)
            return;

        var sprite = LoadCoinSprite();
        if (sprite is null)
        {
            failed = true;
            return;
        }

        // The rows are stacked downward from the Ember row. The step between two rows is measured from the game's own
        // Ember and Ash rows so the coin row continues the same rhythm, then the coin row goes one step below Ash.
        var step = Math.Abs(ashRow.anchoredPosition.y - emberRow.anchoredPosition.y);
        if (step < 1f)
            step = FallbackRowHeight;

        row = new GameObject(RowName);
        var rowRect = row.AddComponent<RectTransform>();
        rowRect.SetParent(parent, false);
        rowRect.anchorMin = ashRow.anchorMin;
        rowRect.anchorMax = ashRow.anchorMax;
        rowRect.pivot = ashRow.pivot;
        rowRect.sizeDelta = ashRow.sizeDelta;
        rowRect.anchoredPosition = new Vector2(ashRow.anchoredPosition.x, ashRow.anchoredPosition.y - step);
        rowRect.localScale = Vector3.one;
        group = row.AddComponent<CanvasGroup>();
        group.interactable = false;
        group.blocksRaycasts = false;

        // Icon. The game's Ember icon is an image anchored to the CENTRE of its row, so its position is measured from the
        // row's middle, while this row's icon is anchored to the left edge. The coin is placed over the Ember icon's own
        // column: its centre measured from the left edge is (half the row width + the icon's offset from the middle).
        var emberIcon = emberRow.Find("EmberIcon")?.TryCast<RectTransform>();
        var rowWidth = emberRow.sizeDelta.x > 1f ? emberRow.sizeDelta.x : 100f;
        var iconHeight = emberIcon is not null && emberIcon.sizeDelta.y > 8f ? emberIcon.sizeDelta.y : FallbackIconSize;
        // The coin is square and is kept a little smaller than the tall Ember drop so it sits at the same visual weight.
        var iconSize = Math.Min(iconHeight, FallbackIconSize) * 0.9f;
        var iconCentreX = emberIcon is not null
            ? rowWidth * emberIcon.anchorMin.x + emberIcon.anchoredPosition.x
            : FallbackIconCentreX;
        var iconCentreY = emberIcon is not null ? emberIcon.anchoredPosition.y : 0f;

        var iconObject = new GameObject("CoinIcon");
        var iconRect = iconObject.AddComponent<RectTransform>();
        iconRect.SetParent(rowRect, false);
        iconRect.anchorMin = new Vector2(0f, 0.5f);
        iconRect.anchorMax = new Vector2(0f, 0.5f);
        iconRect.pivot = new Vector2(0.5f, 0.5f);
        iconRect.sizeDelta = new Vector2(iconSize, iconSize);
        iconRect.anchoredPosition = new Vector2(iconCentreX, iconCentreY);
        var icon = iconObject.AddComponent<Image>();
        icon.sprite = sprite;
        icon.preserveAspect = true;
        icon.raycastTarget = false;
        // The number, placed exactly where the Ash row places its own number.
        var ashLabel = refs.ModEnergyLabel;
        // The game's label wraps a TextMeshPro text; its font size, colour and alignment are read from that.
        var ashText = ashLabel?.TMPText;
        var labelObject = new GameObject("CoinLabel");
        var labelRect = labelObject.AddComponent<RectTransform>();
        labelRect.SetParent(rowRect, false);
        var source = ashText?.GetComponent<RectTransform>();
        if (source is not null)
        {
            labelRect.anchorMin = source.anchorMin;
            labelRect.anchorMax = source.anchorMax;
            labelRect.pivot = source.pivot;
            labelRect.sizeDelta = source.sizeDelta;
            labelRect.anchoredPosition = source.anchoredPosition;
        }
        else
        {
            labelRect.anchorMin = new Vector2(0f, 0.5f);
            labelRect.anchorMax = new Vector2(0f, 0.5f);
            labelRect.pivot = new Vector2(0f, 0.5f);
            labelRect.sizeDelta = new Vector2(92f, 32f);
            labelRect.anchoredPosition = new Vector2(FallbackLabelX, FallbackLabelY);
        }

        label = labelObject.AddComponent<TextMeshProUGUI>();
        label.font = font;
        label.richText = true;
        label.enableWordWrapping = false;
        label.raycastTarget = false;
        if (ashText is not null)
        {
            // Match the game's own number style so the three rows read as one set. The font comes from the text the
            // game actually draws, and its material carries the outline and shadow.
            if (ashText.font != null)
            {
                label.font = ashText.font;
                label.fontSharedMaterial = ashText.fontSharedMaterial;
            }
            ArchipelagoPlugin.LogSource.LogInfo(
                $"[CoinHud] number style: font '{label.font?.name}', material '{label.fontSharedMaterial?.name}', style {ashText.fontStyle}.");
            label.fontSize = ashText.fontSize;
            label.color = ashText.color;
            label.alignment = ashText.alignment;
            label.fontStyle = ashText.fontStyle;
        }
        else
        {
            label.fontSize = 24f;
            label.color = Color.white;
            label.alignment = TextAlignmentOptions.MidlineLeft;
        }
        rendered = "";

        if (!loggedBuild)
        {
            loggedBuild = true;
            ArchipelagoPlugin.LogSource.LogInfo(
                $"[CoinHud] Coin row created under '{parent.name}' at ({rowRect.anchoredPosition.x:0.#},{rowRect.anchoredPosition.y:0.#}), " +
                $"step {step:0.#}, icon {iconSize:0.#}px at x={iconCentreX:0.#} y={iconCentreY:0.#}, label font size {label.fontSize:0.#}.");
        }
    }

    private static Sprite? LoadCoinSprite()
    {
        if (coinSprite != null)
            return coinSprite;
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName);
        if (stream is null)
        {
            ArchipelagoPlugin.LogSource.LogWarning("[CoinHud] the embedded coin image is missing.");
            return null;
        }
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        coinTexture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        if (!ImageConversion.LoadImage(coinTexture, (Il2CppStructArray<byte>)memory.ToArray()))
        {
            ArchipelagoPlugin.LogSource.LogWarning("[CoinHud] the coin image could not be decoded.");
            return null;
        }
        coinTexture.filterMode = FilterMode.Bilinear;
        coinTexture.hideFlags = HideFlags.HideAndDontSave;
        coinSprite = Sprite.Create(
            coinTexture, new Rect(0f, 0f, coinTexture.width, coinTexture.height), new Vector2(0.5f, 0.5f), 100f);
        coinSprite.hideFlags = HideFlags.HideAndDontSave;
        return coinSprite;
    }
}

/// <summary>
/// The game redraws its top-left currencies whenever Ember or Ash changes; the coin row follows on the same beat so a coin
/// received during a run shows up immediately instead of waiting for the next frame tick.
/// </summary>
[HarmonyPatch(typeof(GameCode.UIHud), nameof(GameCode.UIHud.RefreshTopLeftCurrencies))]
internal static class CoinHudRefreshPatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        try
        {
            CoinHud.Tick();
        }
        catch (Exception exception)
        {
            PatchSafety.Report("UIHud.RefreshTopLeftCurrencies (coin row)", exception);
        }
    }
}
