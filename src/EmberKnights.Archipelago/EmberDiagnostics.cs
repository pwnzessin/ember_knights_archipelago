using System.Text;
using HarmonyLib;
using UnityEngine;

namespace EmberKnights.Archipelago;

/// <summary>
/// Read-only logging for the plan to give Archipelago Coins their own balance instead of overwriting the game's Ember.
/// It records, around the Ember Tree screen, which game calls read or change the Ember balance and in what order, and it
/// dumps the layout of the top-left HUD so a coin readout can be placed beside the Ember one.
/// None of the patches below change game behavior. Gated by the same switch as the relic diagnostics.
/// </summary>
internal static class EmberDiagnostics
{
    private static int counter;
    private static bool hudDumped;

    public static bool Enabled => ArchipelagoPlugin.Instance?.RelicDiagnosticsEnabled?.Value ?? false;

    public static void Log(string message) =>
        ArchipelagoPlugin.LogSource.LogInfo($"[EmberDiag] #{++counter} {message}");

    /// <summary>The save's Ember balance and the mod's own counters, so each line shows what the game would read.</summary>
    public static string Balances()
    {
        try
        {
            var slot = GameCode.Game?.LocalSaveSlot;
            var service = ArchipelagoPlugin.Instance?.Service;
            // The HUD's Ember label is what the player reads. Logging its text beside the save's value shows whether the
            // label follows numShards (and so shows coins while the tree is open) or counts on its own.
            var hudEmber = GameCode.Game?.g_UI?.Hud?.Refs?.EmberLabel?.text;
            return $"numShards={slot?.numShards} shardsSpent={slot?.shardsSpent} hudEmberLabel='{hudEmber}' " +
                   $"upgrades={slot?.GetNumberOfEmberTreeUpgrades()} coinsReceived={service?.ArchipelagoCoinsReceived} " +
                   $"coinsAvailable={service?.AvailableArchipelagoCoins}";
        }
        catch (Exception exception)
        {
            return $"balances unavailable ({exception.Message})";
        }
    }

    /// <summary>Walks a transform's children and writes their names, positions, sizes and text/image components.</summary>
    public static void DumpTree(Transform? root, int maxDepth)
    {
        if (root is null)
            return;
        var text = new StringBuilder();
        Walk(root, 0, maxDepth, text);
        Log($"HUD layout under '{root.name}':\n{text}");
    }

    private static void Walk(Transform node, int depth, int maxDepth, StringBuilder text)
    {
        var rect = node.GetComponent<RectTransform>();
        text.Append(new string(' ', depth * 2)).Append(node.name);
        text.Append(node.gameObject.activeSelf ? "" : " [inactive]");
        if (rect is not null)
        {
            text.Append($" pos=({rect.anchoredPosition.x:0.#},{rect.anchoredPosition.y:0.#}) size=({rect.sizeDelta.x:0.#},{rect.sizeDelta.y:0.#})");
            text.Append($" anchors=({rect.anchorMin.x:0.##},{rect.anchorMin.y:0.##})-({rect.anchorMax.x:0.##},{rect.anchorMax.y:0.##})");
        }
        var label = node.GetComponent<UITinyText>();
        if (label is not null)
            text.Append($" text='{label.text}'");
        var image = node.GetComponent<UITinyImage>();
        if (image is not null)
            text.Append(" <UITinyImage>");
        text.Append('\n');
        if (depth >= maxDepth)
            return;
        for (var i = 0; i < node.childCount; i++)
            Walk(node.GetChild(i), depth + 1, maxDepth, text);
    }

    public static void DumpHudOnce(GameCode.UIHud hud)
    {
        if (hudDumped)
            return;
        hudDumped = true;
        var refs = hud.Refs;
        var container = refs?.EmberContainerRT;
        Log($"top-left currencies: emberContainer={(container is null ? "null" : container.name)} " +
            $"parent={(container?.parent is null ? "null" : container.parent.name)} {Balances()}");
        // The parent holds every currency in the top-left; one level up shows how they are stacked.
        DumpTree(container?.parent, 3);
    }
}

[HarmonyPatch(typeof(GameCode.UIEmberTree), nameof(GameCode.UIEmberTree.BeginOpenTransition))]
internal static class EmberTreeOpenDiagPatch
{
    [HarmonyPrefix]
    private static void Prefix()
    {
        if (EmberDiagnostics.Enabled)
            EmberDiagnostics.Log($"UIEmberTree open (old tree). {EmberDiagnostics.Balances()}");
    }
}

[HarmonyPatch(typeof(GameCode.UIEmberTree), nameof(GameCode.UIEmberTree.BeginCloseTransition))]
internal static class EmberTreeCloseDiagPatch
{
    [HarmonyPrefix]
    private static void Prefix()
    {
        if (EmberDiagnostics.Enabled)
            EmberDiagnostics.Log($"UIEmberTree close (old tree). {EmberDiagnostics.Balances()}");
    }
}

[HarmonyPatch(typeof(GameCode.UIEmberTreeNew), nameof(GameCode.UIEmberTreeNew.BeginOpenTransition))]
internal static class EmberTreeNewOpenDiagPatch
{
    [HarmonyPrefix]
    private static void Prefix()
    {
        if (EmberDiagnostics.Enabled)
            EmberDiagnostics.Log($"UIEmberTreeNew open. {EmberDiagnostics.Balances()}");
    }
}

/// <summary>
/// One-time dump of the Ember Tree's cost widgets, so a coin icon can be placed on real data. The tree prints its Ember
/// icon as a sprite tag inside text, so the raw text of each widget is what shows how it is written.
/// </summary>
[HarmonyPatch(typeof(GameCode.UIEmberTreeNew), nameof(GameCode.UIEmberTreeNew.RefreshInfoSectionWithNode))]
internal static class EmberTreeNewLayoutDiagPatch
{
    private static bool dumped;

    [HarmonyPostfix]
    private static void Postfix(GameCode.UIEmberTreeNew __instance)
    {
        try
        {
            if (dumped || !EmberDiagnostics.Enabled)
                return;
            var refs = __instance.Refs;
            if (refs is null)
                return;
            dumped = true;
            EmberDiagnostics.Log(
                $"Ember Tree widgets: UpgradeCost='{refs.UpgradeCost?.text}' UpgradeIcon='{refs.UpgradeIcon?.text}' " +
                $"CurrentEmbersLabel='{refs.CurrentEmbersLabel?.text}' TitleText='{refs.TitleText?.text}'");
            EmberDiagnostics.DumpTree(refs.UpgradeContainerRT, 3);
            EmberDiagnostics.DumpTree(refs.CurrentEmbersLabel?.transform?.parent, 2);
        }
        catch (Exception exception)
        {
            PatchSafety.Report("UIEmberTreeNew.RefreshInfoSectionWithNode (diag)", exception);
        }
    }
}

[HarmonyPatch(typeof(GameCode.UIEmberTreeNew), nameof(GameCode.UIEmberTreeNew.BeginCloseTransition))]
internal static class EmberTreeNewCloseDiagPatch
{
    [HarmonyPrefix]
    private static void Prefix()
    {
        if (EmberDiagnostics.Enabled)
            EmberDiagnostics.Log($"UIEmberTreeNew close. {EmberDiagnostics.Balances()}");
    }
}

[HarmonyPatch(typeof(GameCode.UIEmberTreeNew), nameof(GameCode.UIEmberTreeNew.UpgradeEmberTreeNode))]
internal static class EmberTreeNewUpgradeDiagPatch
{
    [HarmonyPrefix]
    private static void Prefix(int NodeDefId)
    {
        if (EmberDiagnostics.Enabled)
            EmberDiagnostics.Log($"UIEmberTreeNew.UpgradeEmberTreeNode({NodeDefId}) BEFORE. {EmberDiagnostics.Balances()}");
    }

    [HarmonyPostfix]
    private static void Postfix(int NodeDefId)
    {
        if (EmberDiagnostics.Enabled)
            EmberDiagnostics.Log($"UIEmberTreeNew.UpgradeEmberTreeNode({NodeDefId}) AFTER. {EmberDiagnostics.Balances()}");
    }
}

[HarmonyPatch(typeof(GameCode.UIEmberTree), nameof(GameCode.UIEmberTree.UpgradeEmberTreeNode))]
internal static class EmberTreeUpgradeDiagPatch
{
    [HarmonyPrefix]
    private static void Prefix(int NodeDefId)
    {
        if (EmberDiagnostics.Enabled)
            EmberDiagnostics.Log($"UIEmberTree.UpgradeEmberTreeNode({NodeDefId}) BEFORE. {EmberDiagnostics.Balances()}");
    }

    [HarmonyPostfix]
    private static void Postfix(int NodeDefId)
    {
        if (EmberDiagnostics.Enabled)
            EmberDiagnostics.Log($"UIEmberTree.UpgradeEmberTreeNode({NodeDefId}) AFTER. {EmberDiagnostics.Balances()}");
    }
}

[HarmonyPatch(typeof(GameCode.UIEmberTreeNew), nameof(GameCode.UIEmberTreeNew.NotEnoughEmberFX))]
internal static class EmberTreeNewNotEnoughDiagPatch
{
    [HarmonyPrefix]
    private static void Prefix()
    {
        if (EmberDiagnostics.Enabled)
            EmberDiagnostics.Log($"UIEmberTreeNew.NotEnoughEmberFX (the tree judged the node unaffordable). {EmberDiagnostics.Balances()}");
    }
}

[HarmonyPatch(typeof(GameCode.UIEmberTree), nameof(GameCode.UIEmberTree.NotEnoughEmberFX))]
internal static class EmberTreeNotEnoughDiagPatch
{
    [HarmonyPrefix]
    private static void Prefix()
    {
        if (EmberDiagnostics.Enabled)
            EmberDiagnostics.Log($"UIEmberTree.NotEnoughEmberFX (the tree judged the node unaffordable). {EmberDiagnostics.Balances()}");
    }
}

[HarmonyPatch(typeof(GameCode.SavedPlayerSlot), nameof(GameCode.SavedPlayerSlot.SpendShards))]
internal static class SpendShardsDiagPatch
{
    // Runs before the coin patch's postfix, so this is exactly what the game's own SpendShards left behind.
    [HarmonyPriority(HarmonyLib.Priority.First)]
    [HarmonyPrefix]
    private static void Prefix(int Amount)
    {
        if (EmberDiagnostics.Enabled)
            EmberDiagnostics.Log($"SpendShards({Amount}) BEFORE. {EmberDiagnostics.Balances()}");
    }

    [HarmonyPriority(HarmonyLib.Priority.First)]
    [HarmonyPostfix]
    private static void Postfix(int Amount)
    {
        if (EmberDiagnostics.Enabled)
            EmberDiagnostics.Log($"SpendShards({Amount}) AFTER the game's own call (before the coin sync). {EmberDiagnostics.Balances()}");
    }
}

[HarmonyPatch(typeof(GameCode.UIHud), nameof(GameCode.UIHud.RefreshTopLeftCurrencies))]
internal static class TopLeftCurrenciesDiagPatch
{
    [HarmonyPostfix]
    private static void Postfix(GameCode.UIHud __instance)
    {
        try
        {
            if (EmberDiagnostics.Enabled)
                EmberDiagnostics.DumpHudOnce(__instance);
        }
        catch (Exception exception)
        {
            PatchSafety.Report("UIHud.RefreshTopLeftCurrencies (diag)", exception);
        }
    }
}

[HarmonyPatch(typeof(GameCode.UIHud), nameof(GameCode.UIHud.CountEmberUp))]
internal static class CountEmberUpDiagPatch
{
    [HarmonyPrefix]
    private static void Prefix(int CurrentAmount, int TargetAmount)
    {
        if (EmberDiagnostics.Enabled)
            EmberDiagnostics.Log($"UIHud.CountEmberUp({CurrentAmount} -> {TargetAmount}). {EmberDiagnostics.Balances()}");
    }
}
