using HarmonyLib;
using UnityEngine;

namespace EmberKnights.Archipelago;

/// <summary>
/// Turns the card on Esper's "identified" screen into an Archipelago card when an orb held something that is not one of
/// this game's relics. The game has no card for that, so a placeholder relic takes the slot and is redrawn here.
/// </summary>
internal static class EsperCards
{
    private sealed record Card(int PlaceholderDefId, string Item, string Line);

    private static readonly List<Card> pending = new();
    private static readonly List<GameObject> hidden = new();
    private static Sprite? icon;

    public static void Clear() => pending.Clear();

    public static void Add(int placeholderDefId, ScoutedOrb scouted) => pending.Add(new Card(
        placeholderDefId,
        scouted.ItemName,
        scouted.IsOwnPlayer ? "Found for you" : $"Sent to {scouted.PlayerName}"));

    /// <summary>The screen is reused, so anything hidden for an Archipelago card is shown again before it is refilled.</summary>
    public static void Restore()
    {
        foreach (var element in hidden)
        {
            if (element != null)
                element.SetActive(true);
        }
        hidden.Clear();
    }

    public static void Apply(GameCode.UIItemsUnlocked screen)
    {
        var relics = screen.Content?.Relics;
        var slots = screen.Refs?.RelicSlots;
        if (pending.Count == 0 || relics is null || slots is null)
            return;

        var open = new List<Card>(pending);
        var drawn = 0;
        for (var i = 0; i < relics.Count && i < slots.Count; i++)
        {
            var relic = relics[i];
            var index = relic is null ? -1 : open.FindIndex(card => card.PlaceholderDefId == relic.id);
            if (index < 0)
                continue;
            Draw(slots[i], open[index]);
            open.RemoveAt(index);
            drawn++;
        }
        ArchipelagoPlugin.LogSource.LogInfo(
            $"[EsperCard] drew {drawn} of {pending.Count} Archipelago card(s); {relics.Count} relic(s), {slots.Count} slot(s).");
    }

    private static void Draw(UIItemSelectSlotRefs slot, Card card)
    {
        ArchipelagoPlugin.LogSource.LogInfo($"[EsperCard] '{slot.Name?.text}' becomes '{card.Item}'.");
        if (slot.ItemIcon != null && Icon() is { } sprite)
        {
            slot.ItemIcon.sprite = sprite;
            slot.ItemIcon.preserveAspect = true;
        }
        // noparse: item and player names come from other games and must not be read as formatting tags.
        if (slot.Name != null)
            slot.Name.text = $"<noparse>{card.Item}</noparse>";
        if (slot.Desc != null)
            slot.Desc.text = $"<noparse>{card.Line}</noparse>";
        if (slot.TypeInfo != null)
            slot.TypeInfo.text = "Archipelago";
        Hide(slot.RelicDetails);
        Hide(slot.Charges);
        Hide(slot.Damage);
        Hide(slot.PerfectDescLabel);
        Hide(slot.NewLabel);
    }

    private static void Hide(Component? element)
    {
        if (element == null || !element.gameObject.activeSelf)
            return;
        element.gameObject.SetActive(false);
        hidden.Add(element.gameObject);
    }

    private static Sprite? Icon()
    {
        if (icon != null)
            return icon;
        using var stream = System.Reflection.Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("EmberKnights.Archipelago.archipelago_card_256.png");
        if (stream is null)
            return null;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        if (!ImageConversion.LoadImage(texture, (Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<byte>)memory.ToArray()))
            return null;
        texture.filterMode = FilterMode.Bilinear;
        texture.hideFlags = HideFlags.HideAndDontSave;
        icon = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f));
        icon.hideFlags = HideFlags.HideAndDontSave;
        return icon;
    }
}

[HarmonyPatch(typeof(GameCode.UIItemsUnlocked), nameof(GameCode.UIItemsUnlocked.SetContent))]
internal static class EsperCardScreenPatch
{
    [HarmonyPrefix]
    private static void Prefix()
    {
        try
        {
            EsperCards.Restore();
        }
        catch (Exception exception)
        {
            PatchSafety.Report("UIItemsUnlocked.SetContent(pre)", exception);
        }
    }

    [HarmonyPostfix]
    private static void Postfix(GameCode.UIItemsUnlocked __instance)
    {
        try
        {
            EsperCards.Apply(__instance);
        }
        catch (Exception exception)
        {
            PatchSafety.Report("UIItemsUnlocked.SetContent", exception);
        }
    }
}

[HarmonyPatch(typeof(GameCode.UIItemsUnlocked), nameof(GameCode.UIItemsUnlocked.BeginCloseTransition))]
internal static class EsperCardClosePatch
{
    // Forget the cards once the screen closes, so a later unlock screen is never redrawn.
    [HarmonyPostfix]
    private static void Postfix() => EsperCards.Clear();
}
