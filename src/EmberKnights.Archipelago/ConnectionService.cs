using System.Collections.Concurrent;
using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.BounceFeatures.DeathLink;
using Archipelago.MultiClient.Net.Enums;
using Archipelago.MultiClient.Net.Models;
using BepInEx;
using UnityEngine;

namespace EmberKnights.Archipelago;

public sealed class ConnectionService
{
    private readonly ArchipelagoPlugin plugin;
    private readonly SessionStateStore stateStore;
    private readonly ConcurrentQueue<Action> mainThreadActions = new();
    private readonly HashSet<long> pendingChecks = new();
    private readonly HashSet<int> ownedAbilities = new();
    private readonly HashSet<int> startingWeapons = new() { 1 };
    /// <summary>Standard skills this seed starts with, or null when the seed does not gate standard skills.</summary>
    /// <summary>What the seed says about starting skills; see <see cref="StartingSkillPolicy"/>. Default means nothing is gated.</summary>
    private StartingSkillPolicy.Mode skillMode = new(null, false);    /// <summary>Relics this seed starts with, or null when the seed does not gate the 43 default relics.</summary>
    private HashSet<int>? startingRelics;
    private readonly HashSet<int> ownedWeapons = new() { 1 };
    private readonly HashSet<int> ownedRelics = new();
    private readonly List<int> receivedRelicOrder = new();
    private readonly Dictionary<long, ScoutedEntry> scoutedItems = new();
    private readonly string connectionUuid = Guid.NewGuid().ToString();

    private ArchipelagoSession? session;
    private DeathLinkService? deathLinkService;
    private SessionState? state;
    private bool connecting;
    private bool loggedIn;
    private bool itemsDirty;
    private float nextItemSyncAt;
    private float nextProgressionScanAt;
    private string? lastScanError;
    private readonly RoomProgressTracker roomProgress = new();
    private int heatRunSeed;
    private bool wasInRunWorld;
    private bool rerollHeatEachRun = true;
    private DateTime lastDeathSentAt = DateTime.MinValue;
    private DateTime suppressDeathUntil = DateTime.MinValue;
    private bool disposed;

    public ConnectionService(ArchipelagoPlugin plugin)
    {
        this.plugin = plugin;
        stateStore = new SessionStateStore(Path.Combine(Paths.PluginPath, "EmberKnights.Archipelago"));
    }

    private readonly List<string> recentMessages = new(5)
    {
        "Configure the connection in BepInEx/config/com.emberknights.archipelago.cfg",
    };
    private string lastMessage = "Not set up yet: run Install.bat, or set slot_name in BepInEx/config/com.emberknights.archipelago.cfg";

    public bool IsActive { get; private set; }

    /// <summary>
    /// True when the connected seed was generated with the Wrath of the Architect DLC option on. Every DLC behavior in
    /// this class is behind this flag, and it is false for any seed from before the option existed, so those seeds run
    /// exactly the code they always did.
    /// </summary>
    public bool DlcActive { get; private set; }
    public bool IsConnected => loggedIn && session is not null;
    public string StatusText { get; private set; } = "Disconnected";
    public IReadOnlyList<string> RecentMessages => recentMessages;

    /// <summary>Receives every line that reaches the log, for the HUD window to keep its own longer history.</summary>
    public Action<string>? LogSink { get; set; }

    public string LastMessage
    {
        get => lastMessage;
        private set
        {
            if (string.IsNullOrWhiteSpace(value))
                return;
            lastMessage = value;
            LogSink?.Invoke(value);
            if (recentMessages.Count > 0 && string.Equals(recentMessages[^1], value, StringComparison.Ordinal))
                return;
            if (recentMessages.Count >= 5)
                recentMessages.RemoveAt(0);
            recentMessages.Add(value);
        }
    }
    public string Goal { get; private set; } = "praxis";

    /// <summary>
    /// The goal as shown on screen. A combined goal also says how far along it is, such as "Praxis + Architect (Praxis done,
    /// Architect to go)", so a player can see which fight is left.
    /// </summary>
    public string GoalLabel
    {
        get
        {
            var name = GoalPolicy.Describe(Goal);
            if (state is null || !GoalPolicy.IsCombined(Goal))
                return name;
            return $"{name} ({GoalPolicy.Progress(Goal, state.PraxisSideDone, state.ArchitectSideDone)})";
        }
    }
    public bool DeathLinkEnabled { get; private set; }

    /// <summary>
    /// When a DeathLink is sent: on every death of the local player (the default, and what seeds without the option do) or only
    /// when the run is lost. See <see cref="DeathLinkPolicy"/>.
    /// </summary>
    public string DeathLinkMode { get; private set; } = DeathLinkPolicy.EveryDeath;
    public bool DlcHeatModifiers { get; private set; }
    public bool ChaosModifier { get; private set; }
    /// <summary>"normal", "at_start" or "multiworld". Seeds without the key are "normal".</summary>
    public string SkillConvergenceMode { get; private set; } = "normal";
    private bool conduitGemReceived;
    public bool WithholdsConduitGem => IsActive && SkillConvergenceMode == "multiworld" && !conduitGemReceived;
    public int StartHeat { get; private set; }
    public int MinimumHeat { get; private set; }
    public int HeatReductionPerItem { get; private set; } = 1;
    public int HeatReductionsReceived { get; private set; }
    public bool RandomHeatAssortment { get; private set; } = true;
    public bool CuratedHeatDifficulty { get; private set; }
    /// <summary>Ash given by each Ash item; null means the seed predates the option and the catalog amount applies.</summary>
    public int? AshFillerAmount { get; private set; }

    /// <summary>
    /// True when the seed lets the Enemy Ambush Trap draw enemies from any world (<c>trap_enemies_any_world</c>). A seed
    /// from before the option existed leaves it false, and trap enemies then come from the world the player is in.
    /// </summary>
    public bool TrapEnemiesAnyWorld { get; private set; }
    public int ActiveHeat => HeatSolver.EffectiveHeat(StartHeat, MinimumHeat, HeatReductionPerItem, HeatReductionsReceived, DlcHeatModifiers, ChaosModifier);
    public int StartingArchipelagoCoins { get; private set; } = 1;

    /// <summary>
    /// The Archipelago Coin balance. It is its own number and never the game's Ember: the save's Ember is left to the game,
    /// and the Ember Tree only sees the coins while its screen is open (see <see cref="CoinLedger"/>).
    /// </summary>
    public CoinLedger Coins { get; } = new();

    public int ArchipelagoCoinsReceived => Coins.Received;
    public int AvailableArchipelagoCoins => Coins.Available;
    public int ReceivedItemCount { get; private set; }
    public int PendingCheckCount => pendingChecks.Count;

    public void Connect()
    {
        if (disposed || connecting || IsConnected)
            return;
        if (ConnectionSetup.IsSlotMissing(plugin.SlotName.Value))
        {
            LastMessage = ConnectionSetup.MissingSlotMessage(plugin.Config.ConfigFilePath);
            return;
        }

        DisconnectSessionOnly();
        connecting = true;
        StatusText = $"Connecting to {plugin.Host.Value}:{plugin.Port.Value}...";

        ArchipelagoSession newSession;
        try
        {
            newSession = ArchipelagoSessionFactory.CreateSession(plugin.Host.Value.Trim(), plugin.Port.Value);
            session = newSession;
            RegisterSessionEvents(newSession);
        }
        catch (Exception exception)
        {
            connecting = false;
            StatusText = "Connection setup failed";
            LastMessage = exception.Message;
            ArchipelagoPlugin.LogSource.LogError(exception);
            return;
        }

        Task.Run(() =>
        {
            LoginResult result;
            try
            {
                result = newSession.TryConnectAndLogin(
                    "Ember Knights",
                    plugin.SlotName.Value.Trim(),
                    ItemsHandlingFlags.AllItems,
                    tags: Array.Empty<string>(),
                    uuid: connectionUuid,
                    password: string.IsNullOrEmpty(plugin.Password.Value) ? null : plugin.Password.Value,
                    requestSlotData: true);
            }
            catch (Exception exception)
            {
                mainThreadActions.Enqueue(() => ConnectionFailed(newSession, exception.Message));
                return;
            }

            mainThreadActions.Enqueue(() => CompleteConnection(newSession, result));
        });
    }

    public void Disconnect()
    {
        SaveState();
        DisconnectSessionOnly();
        IsActive = false;
        connecting = false;
        state = null;
        pendingChecks.Clear();
        ownedAbilities.Clear();
        startingWeapons.Clear();
        startingWeapons.Add(1);
        skillMode = new(null, false);
        startingRelics = null;
        DlcActive = false;
        TrapEnemiesAnyWorld = false;
        ownedWeapons.Clear();
        ownedWeapons.Add(1);
        ownedRelics.Clear();
        receivedRelicOrder.Clear();
        scoutedItems.Clear();
        roomProgress.Reset();
        RelicOrbPickupPatch.Reset();
        wasInRunWorld = false;
        DlcHeatModifiers = false;
        ChaosModifier = false;
        SkillConvergenceMode = "normal";
        conduitGemReceived = false;
        StartHeat = 0;
        MinimumHeat = 0;
        HeatReductionPerItem = 1;
        HeatReductionsReceived = 0;
        StartingArchipelagoCoins = 1;
        // A disconnect while the tree is open must give the player's Ember back before the coin state is dropped.
        GameActions.RestoreEmberAfterTree(Coins);
        Coins.Reset();
        ReceivedItemCount = 0;
        DeathLinkEnabled = false;
        DeathLinkMode = DeathLinkPolicy.EveryDeath;
        deathLinkReceivedThisRun = false;
        GameActions.RestoreVanillaEmberTreeCosts();
        GameActions.RestoreVanillaFirstShop();
        GameActions.ClearPendingTrapSpawns();
        StatusText = "Disconnected";
        LastMessage = "AP mode disabled; vanilla unlock behavior restored.";
    }

    public void Dispose()
    {
        if (disposed)
            return;
        Disconnect();
        disposed = true;
    }

    public void PumpMainThread()
    {
        while (mainThreadActions.TryDequeue(out var action))
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                ArchipelagoPlugin.LogSource.LogError($"Archipelago main-thread action failed: {exception}");
            }
        }

        if (!IsConnected || !IsActive || state is null)
            return;

        ScanProgressionUnlocks();
        FlushPendingChecks();
        TrySendGoal();
        if (itemsDirty && Time.realtimeSinceStartup >= nextItemSyncAt)
        {
            itemsDirty = false;
            nextItemSyncAt = Time.realtimeSinceStartup + 0.5f;
            SyncItems();
        }
    }

    public bool OwnsAbility(int abilityId) => ownedAbilities.Contains(abilityId);

    public bool ResolveAbilityUnlocked(int abilityId, bool vanillaResult)
    {
        if (!IsActive)
            return vanillaResult;
        var kind = ClassifySkill(abilityId);
        if (!StartingSkillPolicy.IsControlled(kind.IsTablet, kind.IsStandard, kind.IsDlcSkill, DlcActive, skillMode))
            return vanillaResult;
        // A DLC skill only reaches here when the seed uses the DLC, so a DLC-off seed leaves the game to decide.
        return StartingSkillPolicy.IsUnlocked(abilityId, kind.IsTablet || kind.IsDlcSkill, kind.IsStandard, skillMode, ownedAbilities);
    }

    private static (bool IsTablet, bool IsStandard, bool IsDlcSkill) ClassifySkill(int abilityId) => (
        GameCatalog.Data.SkillForAbility(abilityId) is not null,
        GameCatalog.Data.StandardSkillForAbility(abilityId) is not null,
        GameCatalog.Data.DlcSkillForAbility(abilityId) is not null);

    public bool ShouldSuppressAbilityGrant(int abilityId)
    {
        if (!IsActive)
            return false;
        var kind = ClassifySkill(abilityId);
        return StartingSkillPolicy.IsControlled(kind.IsTablet, kind.IsStandard, kind.IsDlcSkill, DlcActive, skillMode);
    }

    public bool OwnsWeapon(int weaponId) => weaponId == 1 || ownedWeapons.Contains(weaponId);

    public bool ResolveWeaponUnlocked(int weaponId, bool vanillaResult)
    {
        if (!IsActive)
            return vanillaResult;
        if (weaponId == 1)
            return true;
        if (!IsManagedWeapon(weaponId))
            return vanillaResult;
        return OwnsWeapon(weaponId);
    }

    public bool ShouldSuppressWeaponGrant(int weaponId) =>
        IsActive && !GameActions.ApplyingWeapons && IsManagedWeapon(weaponId);

    /// <summary>
    /// A base weapon is managed whenever the plugin is active. A DLC weapon (Hyper Gloves, Ember Buster) is managed only
    /// when the seed uses the DLC, so a seed without it never adds those weapons to or removes them from the save.
    /// </summary>
    public bool IsManagedWeapon(int weaponId) => DlcPolicy.IsManagedWeapon(
        GameCatalog.Data.IsRandomizedWeapon(weaponId), GameCatalog.Data.IsDlcWeapon(weaponId), DlcActive);

    /// <summary>The weapons the plugin must reconcile with the save: the base ones, plus the DLC ones with the DLC on.</summary>
    public IEnumerable<int> ManagedWeaponIds() =>
        GameCatalog.Data.Weapons.Select(weapon => weapon.WeaponId)
            .Concat(DlcActive ? GameCatalog.Data.Dlc.Weapons.Select(weapon => weapon.WeaponId) : Enumerable.Empty<int>());

    public bool OwnsRelic(int relicDefId) =>
        StartingRelicPolicy.IsUnlocked(relicDefId, startingRelics, ownedRelics);

    /// <summary>How many starting relics the seed lists, or -1 for a seed that does not gate the default relics. For diagnostics.</summary>
    public int StartingRelicCount => startingRelics?.Count ?? -1;

    /// <summary>How many relics the multiworld has delivered so far. For diagnostics.</summary>
    public int OwnedRelicCount => ownedRelics.Count;

    /// <summary>
    /// The 53 base orb relics are always controlled by the multiworld, and so are the 43 default relics when the seed
    /// gates them (starting_relic_ids is in the slot data). Every other relic stays vanilla.
    /// </summary>
    public bool ResolveRelicUnlocked(int relicDefId, bool vanillaResult)
    {
        if (!IsActive || !IsManagedRelic(relicDefId))
            return vanillaResult;
        return OwnsRelic(relicDefId);
    }

    /// <summary>
    /// Blocks the base game from unlocking an orb relic (<c>AddRelicUnlockId</c>, <c>AddNewRelic</c>); the multiworld
    /// item is the only source of those relics.
    /// </summary>
    public bool ShouldSuppressRelicGrant(int relicDefId) =>
        IsActive && IsManagedRelic(relicDefId);

    /// <summary>
    /// A base orb relic is managed whenever the plugin is active; a DLC orb relic only with the DLC on; a default relic
    /// only when the seed gates them.
    /// </summary>
    public bool IsManagedRelic(int relicDefId) =>
        DlcPolicy.IsManagedRelic(
            GameCatalog.Data.IsOrbRelic(relicDefId), GameCatalog.Data.IsDlcOrbRelic(relicDefId), DlcActive) ||
        StartingRelicPolicy.IsGated(GameCatalog.Data.IsDefaultRelic(relicDefId), startingRelics);

    /// <summary>
    /// Picks what Esper's reveal shows for the orbs being handed in (see <see cref="RelicOrbPolicy.ChooseReveals"/>)
    /// and records them as shown. Returns one entry per orb, or <c>null</c> when the game should play its own reveal.
    /// </summary>
    internal OrbReveal[]? TakeOrbReveals(int orbsHandedIn, out ScoutedOrb?[] items)
    {
        items = Array.Empty<ScoutedOrb?>();
        if (!IsActive || state is null || orbsHandedIn <= 0)
            return null;
        var pending = PendingOrbReveals();
        var chosen = RelicOrbPolicy.ChooseReveals(0, orbsHandedIn, pending.Count, slot => ScoutedOrbAt(pending[slot - 1]));
        // Orbs are identified in the order they were picked up, including ones whose item could not be shown.
        var shown = Math.Min(orbsHandedIn, pending.Count);
        items = new ScoutedOrb?[chosen.Length];
        for (var i = 0; i < shown; i++)
            items[i] = ScoutedOrbAt(pending[i]);
        pending.RemoveRange(0, shown);
        state.RelicsRevealed += shown;
        SaveState();
        return chosen;
    }

    /// <summary>A base orb, or a DLC orb when the seed uses the DLC. Other relics keep the game's own behavior.</summary>
    public bool IsRandomizedOrbRelic(int relicDefId) =>
        GameCatalog.Data.IsOrbRelic(relicDefId) || (DlcActive && GameCatalog.Data.IsDlcOrbRelic(relicDefId));

    private List<int> PendingOrbReveals() =>
        state!.PendingOrbReveals ??= Enumerable.Range(
            state.RelicsRevealed + 1, Math.Max(0, state.OrbsCollected - state.RelicsRevealed)).ToList();

    private long? LocationForOrb(int order)
    {
        var catalog = GameCatalog.Data;
        if (order <= catalog.RelicOrbs.Count)
            return catalog.LocationForRelicOrb(order);
        return DlcActive ? catalog.LocationForDlcRelicOrb(order - catalog.RelicOrbs.Count) : null;
    }

    /// <summary>
    /// Records that the player picked up a relic orb and reports the next "Relic Orb N" check straight away. With the
    /// DLC, base and DLC orbs count in one sequence. The orb stays pending in the save so Esper can identify it later.
    /// </summary>
    public void CollectRelicOrb()
    {
        if (!IsActive || state is null)
            return;

        var order = DlcPolicy.NextOrbOrder(
            state.OrbsCollected, state.DlcOrbsCollected, GameCatalog.Data.RelicOrbs.Count);
        if (LocationForOrb(order) is not { } locationId)
        {
            ArchipelagoPlugin.LogSource.LogInfo($"Relic orb #{order} is beyond the randomized orbs; ignored.");
            return;
        }

        var pending = PendingOrbReveals();
        state.OrbsCollected = order;
        pending.Add(order);
        SaveState();
        ArchipelagoPlugin.LogSource.LogInfo($"Relic orb #{order} collected.");
        CheckLocation(locationId);
    }

    /// <summary>What the multiworld holds at "Relic Orb <paramref name="order"/>", or null if it was not scouted.</summary>
    internal ScoutedOrb? ScoutedOrbAt(int order)
    {
        if (LocationForOrb(order) is not { } locationId ||
            !scoutedItems.TryGetValue(locationId, out var item))
            return null;
        int? relicDefId = null;
        if (item.IsOwnPlayer)
        {
            if (GameCatalog.Data.RelicForItem(item.ItemId) is { } relic)
                relicDefId = relic.DefId;
            else if (GameCatalog.Data.DefaultRelicForItem(item.ItemId) is { } defaultRelic)
                relicDefId = defaultRelic.DefId;
            else if (DlcActive && GameCatalog.Data.DlcRelicForItem(item.ItemId) is { } dlcRelic)
                relicDefId = dlcRelic.DefId;
        }
        return new ScoutedOrb
        {
            Order = order,
            ItemName = item.ItemName,
            PlayerName = item.PlayerName,
            IsOwnPlayer = item.IsOwnPlayer,
            RelicDefId = relicDefId,
        };
    }

    /// <summary>What the multiworld holds at an Ember Tree node's check, or null if not scouted.</summary>
    internal ScoutedItem? ScoutedItemForEmberTreeNode(int defId) =>
        GameCatalog.Data.LocationForEmberTreeNode(defId) is { } id ? ScoutedItemAt(id) : null;

    /// <summary>What the multiworld holds at a weapon mod's check, or null if not scouted.</summary>
    internal ScoutedItem? ScoutedItemForWeaponMod(int defId) =>
        GameCatalog.Data.LocationForWeaponMod(defId) is { } id ? ScoutedItemAt(id) : null;

    private ScoutedItem? ScoutedItemAt(long locationId) =>
        scoutedItems.TryGetValue(locationId, out var item)
            ? new ScoutedItem { ItemName = item.ItemName, PlayerName = item.PlayerName, IsOwnPlayer = item.IsOwnPlayer }
            : null;

    /// <summary>
    /// True once the location has been reported, so a tooltip can read "(sent)". A check that is queued and waiting for
    /// the server counts as sent too: it has been recorded and is delivered on the next flush, and the tooltip is redrawn
    /// right after a purchase, before the server's confirmation arrives.
    /// </summary>
    public bool IsLocationSent(long locationId)
    {
        if (pendingChecks.Contains(locationId))
            return true;
        try
        {
            return IsConnected && session is not null && session.Locations.AllLocationsChecked.Contains(locationId);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Shows a line in the overlay and the log, used by Esper's reveal for items that are not relics.</summary>
    public void ShowEsperMessage(string text)
    {
        LastMessage = text;
        ArchipelagoPlugin.LogSource.LogInfo(text);
    }

    private sealed record ScoutedEntry(long ItemId, string ItemName, string PlayerName, bool IsOwnPlayer);

    /// <summary>
    /// Looks up the item behind every relic orb, Ember Tree and weapon mod location once per connection. This is a
    /// silent scout: it never creates hints, so it does not reveal anything to the rest of the room.
    /// </summary>
    private void ScoutUpgradeLocations(ArchipelagoSession currentSession)
    {
        var catalog = GameCatalog.Data;
        var locationIds = catalog.RelicOrbs.Select(orb => catalog.RelicOrbLocationId(orb.Order - 1))
            .Concat(DlcActive
                ? catalog.Dlc.RelicOrbs.Select((_, index) => catalog.DlcRelicOrbLocationId(index))
                : Enumerable.Empty<long>())
            .Concat(catalog.EmberTree.Select((_, index) => catalog.EmberTreeLocationId(index)))
            .Concat(catalog.WeaponMods.Select((_, index) => catalog.WeaponModLocationId(index)))
            .ToArray();
        if (locationIds.Length == 0)
            return;

        Task.Run(async () =>
        {
            try
            {
                var scouted = await currentSession.Locations.ScoutLocationsAsync(HintCreationPolicy.None, locationIds);
                var found = new Dictionary<long, ScoutedEntry>();
                foreach (var locationId in locationIds)
                {
                    if (!scouted.TryGetValue(locationId, out var info))
                        continue;
                    var playerName = string.IsNullOrEmpty(info.Player.Alias)
                        ? (info.Player.Name ?? $"player {info.Player.Slot}")
                        : info.Player.Alias;
                    found[locationId] = new ScoutedEntry(
                        info.ItemId,
                        info.ItemName ?? $"item {info.ItemId}",
                        playerName,
                        info.Player.Slot == currentSession.ConnectionInfo.Slot);
                }
                mainThreadActions.Enqueue(() =>
                {
                    if (!ReferenceEquals(session, currentSession))
                        return;
                    scoutedItems.Clear();
                    foreach (var pair in found)
                        scoutedItems[pair.Key] = pair.Value;
                    ArchipelagoPlugin.LogSource.LogInfo(
                        $"Scouted {found.Count} of {locationIds.Length} upgrade/orb locations for tooltips and Esper's reveal.");
                });
            }
            catch (Exception exception)
            {
                ArchipelagoPlugin.LogSource.LogWarning($"Could not scout upgrade locations: {exception.Message}");
            }
        });
    }
    public void CheckSkillTablet(int abilityId)
    {
        if (DlcActive && GameCatalog.Data.DlcSkillForAbility(abilityId) is { } dlcSkill)
        {
            CheckLocation(GameCatalog.Data.LocationForDlcSkill(dlcSkill));
            return;
        }
        var skill = GameCatalog.Data.SkillForAbility(abilityId);
        if (skill is null)
        {
            ArchipelagoPlugin.LogSource.LogWarning($"Unmapped skill tablet ability ID {abilityId}; AP location was not sent.");
            return;
        }
        CheckLocation(GameCatalog.Data.LocationForSkill(skill));
    }

    public void CheckMiniboss(int enemyId)
    {
        var encounter = GameCatalog.Data.MinibossForEnemy(enemyId);
        if (encounter is not null)
            CheckLocation(GameCatalog.Data.LocationForMiniboss(encounter));
        if (DlcActive && GameCatalog.Data.DlcMinibossForEnemy(enemyId) is { } dlcEncounter)
            CheckLocation(GameCatalog.Data.LocationForDlcMiniboss(dlcEncounter));
    }

    public void CheckBoss(int enemyId)
    {
        // An Architect kill is the one event a combined goal depends on and has not been seen in a real run, so it is always
        // logged, before any condition below can hide it. Only these two enemy ids ever write this line.
        if (GoalPolicy.ArchitectFightFor(enemyId) is { } architectFight)
            ArchipelagoPlugin.LogSource.LogInfo(
                $"[Goal] Kill event for {architectFight} (enemy {enemyId}); dlc={DlcActive} goal={Goal} " +
                $"praxisSideDone={state?.PraxisSideDone} architectSideDone={state?.ArchitectSideDone}.");

        var encounter = GameCatalog.Data.BossForEnemy(enemyId);
        if (encounter is not null)
            CheckLocation(GameCatalog.Data.LocationForBoss(encounter));
        if (DlcActive && GameCatalog.Data.DlcBossForEnemy(enemyId) is { } dlcEncounter)
        {
            CheckLocation(GameCatalog.Data.LocationForDlcBoss(dlcEncounter));
            // The Architect is the DLC's final boss. Its kill is the same event as its check, so it also counts toward a
            // combined goal. Only the two Architect enemy ids ever count; every other DLC boss is just a check.
            if (GoalPolicy.ArchitectFightFor(enemyId) is { } fight)
                ReportArchitectFight(fight);
        }
    }

    public void ReportFinalBoss(string goal)
    {
        var encounter = GameCatalog.Data.FinalBoss(goal);
        if (encounter is null)
            return;
        CheckLocation(GameCatalog.Data.LocationForBoss(encounter));
        // Arch Praxis also completes a Praxis goal: with minimum heat 15 or higher only the Arch Praxis fight is ever offered.
        if (GoalPolicy.Completes(goal, Goal) && state is not null)
        {
            state.GoalPending = true;
            SaveState();
            TrySendGoal();
            return;
        }

        // A combined goal needs a Praxis fight and an Architect fight, so this fight only counts toward its own side.
        NoteCombinedGoalFight(goal);
    }

    /// <summary>
    /// Reports that a fight on the Architect side of a combined goal was won. The game also calls the final boss hook for the
    /// Architect fight, and the Architect's own kill is already a normal boss check, so this only records progress toward the goal.
    /// </summary>
    public void ReportArchitectFight(string fight)
    {
        NoteCombinedGoalFight(fight);
    }

    /// <summary>
    /// Records a won fight on its side of a combined goal and completes the goal once both sides are done. Does nothing for a
    /// single-boss goal, and ignores a fight that does not count for this seed's goal (for example The Architect when the goal
    /// needs The Architect Reborn). The progress is saved, so the two fights can be won in different play sessions.
    /// </summary>
    private void NoteCombinedGoalFight(string fight)
    {
        if (state is null || !GoalPolicy.IsCombined(Goal))
            return;

        var changed = false;
        if (GoalPolicy.CountsAsPraxisSide(fight, Goal) && !state.PraxisSideDone)
        {
            state.PraxisSideDone = true;
            changed = true;
        }
        if (GoalPolicy.CountsAsArchitectSide(fight, Goal) && !state.ArchitectSideDone)
        {
            state.ArchitectSideDone = true;
            changed = true;
        }
        if (!changed)
        {
            // Say why nothing moved: the fight does not count for this goal, or its side was already done.
            var counts = GoalPolicy.CountsAsPraxisSide(fight, Goal) || GoalPolicy.CountsAsArchitectSide(fight, Goal);
            ArchipelagoPlugin.LogSource.LogInfo(
                $"[Goal] {fight} changed nothing for the {GoalPolicy.Describe(Goal)} goal: " +
                $"{(counts ? "that side was already done" : "this fight does not count for that goal")}.");
            return;
        }

        ArchipelagoPlugin.LogSource.LogInfo(
            $"Goal progress ({GoalPolicy.Describe(Goal)}): {GoalPolicy.Progress(Goal, state.PraxisSideDone, state.ArchitectSideDone)}.");
        if (GoalPolicy.IsComplete(Goal, state.PraxisSideDone, state.ArchitectSideDone))
            state.GoalPending = true;
        SaveState();
        TrySendGoal();
    }

    public void CheckEmberTreeNode(int defId)
    {
        if (GameCatalog.Data.LocationForEmberTreeNode(defId) is { } locationId)
            CheckLocation(locationId);
    }

    /// <summary>
    /// Reports the check of an Ember Tree node the player just bought. Called from the game's purchase method, so it
    /// is a purchase by definition: no baseline decides it. A node bought while the mod was not connected is not
    /// reported here; the once-a-second scan catches those up (see <see cref="ScanSaveUnlocksNow"/>).
    /// </summary>
    public void ReportEmberTreePurchase(int defId)
    {
        if (!IsActive || state is null)
            return;
        CheckEmberTreeNode(defId);
    }

    public void CheckWeaponMod(int defId)
    {
        if (GameCatalog.Data.LocationForWeaponMod(defId) is { } locationId)
            CheckLocation(locationId);
    }

    public void CheckDlcWeaponMod(int defId)
    {
        if (DlcActive && GameCatalog.Data.LocationForDlcWeaponMod(defId) is { } locationId)
            CheckLocation(locationId);
    }

    /// <summary>
    /// Records entering a room and reports every world-progress milestone reached so far in this run.
    /// </summary>
    public void NotifyRoomEntered(int areaName, int roomInstanceId, int roomType)
    {
        if (!IsActive)
            return;

        if (DlcPolicy.IsRunWorld(areaName, DlcActive))
        {
            wasInRunWorld = true;
        }
        else if (areaName == RoomProgressTracker.NexusArea && wasInRunWorld)
        {
            wasInRunWorld = false;
            // In "once" mode the assortment is rolled a single time for the whole seed, so the seed never moves.
            if (rerollHeatEachRun)
            {
                unchecked
                {
                    heatRunSeed += (int)0x9E3779B9;
                }
            }
        }

        var depth = roomProgress.Enter(areaName, roomInstanceId, roomType, DlcActive);
        EnforceHeat();
        EnforceArchipelagoCoins();
        EnforceWeapons();
        ArchipelagoPlugin.LogSource.LogInfo(
            $"Room entered: area {areaName}, room instance {roomInstanceId}, type {roomType} -> depth {depth}.");
        foreach (var milestone in GameCatalog.Data.MilestonesFor(areaName, depth))
            CheckLocation(GameCatalog.Data.LocationForRoomMilestone(milestone));
        if (DlcActive)
        {
            foreach (var milestone in GameCatalog.Data.DlcMilestonesFor(areaName, depth))
                CheckLocation(GameCatalog.Data.LocationForDlcRoomMilestone(milestone));
        }
    }

    /// <summary>
    /// True while the Praxis Tear difficulty menu must not accept input: the mod chooses the modifiers, and letting
    /// the menu change a rank only for it to be reset leaves the slots showing values that no longer match.
    /// </summary>
    public bool ShouldBlockHeatMenuInput => IsActive && !GameActions.ApplyingHeat;

    /// <summary>Tells the player why the difficulty menu ignored their input. Repeats collapse into one HUD line.</summary>
    public void NoteHeatMenuLocked() =>
        LastMessage = $"Heat is set by Archipelago: {ActiveHeat} (Heat Reduction items lower it).";

    public void EnforceHeat()
    {
        if (!IsActive)
            return;
        GameActions.ApplySkillConvergence(
            grant: SkillConvergenceMode == "at_start" || (SkillConvergenceMode == "multiworld" && conduitGemReceived),
            withhold: WithholdsConduitGem);
        GameActions.ApplyHeat(ActiveHeat, RandomHeatAssortment, heatRunSeed, CuratedHeatDifficulty, DlcHeatModifiers, ChaosModifier, out _);
    }

    /// <summary>The boss's Conduit Gem was picked up while the multiworld holds it: take it away again.</summary>
    public void NoteConduitGemPickup()
    {
        if (!WithholdsConduitGem)
            return;
        GameActions.ApplySkillConvergence(grant: false, withhold: true);
        LastMessage = $"The {CatalogData.ConduitGemItemName} is somewhere in the multiworld.";
    }

    public void EnforceArchipelagoCoins()
    {
        if (!IsActive)
            return;
        GameActions.ApplyArchipelagoCoins(Coins);
    }

    /// <summary>The Ember Tree opened: show it the coin balance in place of the player's Ember.</summary>
    public void ShowCoinsToEmberTree()
    {
        if (!IsActive)
            return;
        GameActions.EnterEmberTree(Coins, state, SaveState);
        LogCoinSwap("tree opened");
    }

    /// <summary>The Ember Tree closed: give the player's Ember back.</summary>
    public void ShowEmberAfterEmberTree()
    {
        var wasOpen = Coins.TreeOpen;
        GameActions.LeaveEmberTree(Coins, state, SaveState);
        LogCoinSwap("tree closed");
        // The game redraws its top-left Ember number from the save while the tree is closing, which is before the real Ember
        // is back, so the label can be left showing the coin balance. Redraw it now that the real value is restored.
        if (wasOpen)
            GameActions.RefreshHudCurrencies();
    }

    /// <summary>A purchase went through while the tree was open: charge the same amount to the coin ledger.</summary>
    public void NoteCoinsSpentInEmberTree(int amount)
    {
        if (!Coins.TreeOpen)
            return;
        GameActions.NoteEmberTreeSpend(Coins, amount);
    }

    private void LogCoinSwap(string what)
    {
        if (!(plugin.RelicDiagnosticsEnabled?.Value ?? false))
            return;
        var slot = GameCode.Game?.LocalSaveSlot;
        ArchipelagoPlugin.LogSource.LogInfo(
            $"[Coins] {what}: coins received={Coins.Received} spent={Coins.Spent} available={Coins.Available} " +
            $"numShards={slot?.numShards} stash={(Coins.TreeOpen ? Coins.StashedEmber.ToString() : "-")}");
    }

    public void EnforceWeapons()
    {
        if (!IsActive)
            return;
        GameActions.ApplyWeapons(ownedWeapons, includeDlcWeapons: DlcActive);
    }

    /// <summary>
    /// Reports every Ember Tree node and weapon mod the local save already has unlocked.
    /// Scanning the save is independent of which UI or cutscene unlocked the entry, and checks are
    /// idempotent, so unlocks earned before connecting are credited as well.
    /// </summary>
    private void ScanProgressionUnlocks()
    {
        if (Time.realtimeSinceStartup < nextProgressionScanAt)
            return;
        nextProgressionScanAt = Time.realtimeSinceStartup + 1f;
        ScanSaveUnlocksNow();
    }

    /// <summary>
    /// Runs the unlock scan right now instead of waiting for the next once-a-second tick. The game calls this after an
    /// Ember Tree purchase so the check is recorded before the tooltip is redrawn, which keeps the "(sent)" mark in step
    /// with what the player just bought. It is the same scan, so the baseline rules still apply.
    /// </summary>
    public void ScanUnlocksAfterPurchase()
    {
        if (!IsConnected || !IsActive || state is null)
            return;
        nextProgressionScanAt = Time.realtimeSinceStartup + 1f;
        ScanSaveUnlocksNow();
        FlushPendingChecks();
    }

    private void ScanSaveUnlocksNow()
    {

        try
        {
            // The LocalSaveSlot getter throws while no save is loaded (title screen, loading), and the
            // interop layer logs an error for every such call. A running world implies a loaded save,
            // so only read the slot once one exists.
            if (GameCode.Game?.World is null)
                return;
            var saveSlot = GameCode.Game.LocalSaveSlot;
            if (saveSlot is null)
                return;

            // The save's Ember is the game's own now. Two one-time repairs run before anything else touches it: a game
            // stop while the tree showed coins leaves the real Ember only in the state file, and older builds wrote a
            // coin count into the Ember field.
            if (state is not null && !Coins.TreeOpen)
            {
                var repaired = GameActions.RecoverInterruptedTree(state);
                var migrated = GameActions.MigrateEmber(state);
                if (repaired)
                    ArchipelagoPlugin.LogSource.LogInfo("[Coins] The game stopped while the Ember Tree was open; your Ember was put back.");
                if (migrated)
                    ArchipelagoPlugin.LogSource.LogInfo("[Coins] Cleared the coin count that an older build had written into your Ember.");
                if (repaired || migrated || !state.EmberMigrated)
                    SaveState();
            }

            EnforceHeat();
            EnforceArchipelagoCoins();
            EnforceWeapons();
            FlushPendingFillers();

            // Ember Tree nodes are judged by purchase, not by "unlocked": the game gives Thick Skin and Slayer away
            // unlocked at level 0, so only a node with at least one paid level counts as bought.
            var nodeStates = new Dictionary<int, (bool Unlocked, int Levels)>();
            var unlockedNodes = new List<int>();
            foreach (var node in GameCatalog.Data.EmberTree)
            {
                var data = saveSlot.GetEmberTreeUpgradeData(node.DefId);
                if (data is null)
                    continue;
                nodeStates[node.DefId] = (data.Unlocked, data.Level);
                if (data.Unlocked)
                    unlockedNodes.Add(node.DefId);
            }
            var unlockedMods = new List<int>();
            foreach (var mod in GameCatalog.Data.WeaponMods)
            {
                var data = saveSlot.GetWeaponMod(mod.DefId, 0);
                if (data is not null && data.Unlocked)
                    unlockedMods.Add(mod.DefId);
            }

            var unlockedDlcMods = new List<int>();
            if (DlcActive)
            {
                foreach (var mod in GameCatalog.Data.Dlc.WeaponMods)
                {
                    var data = saveSlot.GetWeaponMod(mod.DefId, 0);
                    if (data is not null && data.Unlocked)
                        unlockedDlcMods.Add(mod.DefId);
                }
            }

            // The first scan of a brand-new seed records what is already unlocked, such as the five Ember Tree nodes
            // the game gives a fresh save, so those never become checks. It runs once per seed.
            if (state is not null && !state.BaselineTaken && !state.BaselineSkipped)
            {
                state.BaselineEmberTree = UnlockBaseline.TakeBaseline(unlockedNodes).OrderBy(id => id).ToList();
                state.BaselineEmberTreeLevels = UnlockBaseline.TakeEmberTreeBaseline(
                    nodeStates.Select(node => new KeyValuePair<int, (bool Unlocked, int Levels)>(node.Key, node.Value)));
                state.EmberTreeLevelBaselineTaken = true;
                state.BaselineWeaponMods = UnlockBaseline.TakeBaseline(unlockedMods).OrderBy(id => id).ToList();
                state.BaselineTaken = true;
                SaveState();
                var freeNodes = unlockedNodes.Count - state.BaselineEmberTreeLevels.Count;
                ArchipelagoPlugin.LogSource.LogInfo(
                    $"New seed: {state.BaselineWeaponMods.Count} weapon mod(s) were already unlocked and are not checks. " +
                    $"Ember Tree nodes are sent when bought ({unlockedNodes.Count} node(s) were already unlocked at connect, " +
                    $"{state.BaselineEmberTreeLevels.Count} of them with a bought level; {freeNodes} unlocked for free).");
            }
            else if (state is not null && state.BaselineTaken && !state.EmberTreeLevelBaselineTaken)
            {
                // A seed whose baseline was written by an older version holds Thick Skin and Slayer as "already
                // unlocked". Convert it: nodes bought so far stay excluded, nodes still at level 0 are checks again.
                state.BaselineEmberTreeLevels = UnlockBaseline.MigrateEmberTreeBaseline(state.BaselineEmberTree, nodeStates);
                state.EmberTreeLevelBaselineTaken = true;
                SaveState();
                ArchipelagoPlugin.LogSource.LogInfo(
                    $"Migrated the Ember Tree baseline: {state.BaselineEmberTreeLevels.Count} bought node(s) stay excluded; " +
                    "free level-0 nodes are checks once bought.");
            }

            // A DLC weapon mod the player already owns when a DLC seed first connects is not a check, just like the
            // base mods. The baseline for them is recorded the first time a seed is seen with the DLC on, even if the
            // base baseline was taken earlier, so turning the DLC on for a seed never reports old mods.
            if (state is not null && DlcActive && !state.BaselineSkipped && state.BaselineDlcWeaponMods.Count == 0 &&
                !state.DlcBaselineTaken)
            {
                state.BaselineDlcWeaponMods = UnlockBaseline.TakeBaseline(unlockedDlcMods).OrderBy(id => id).ToList();
                state.DlcBaselineTaken = true;
                SaveState();
                ArchipelagoPlugin.LogSource.LogInfo(
                    $"New DLC seed: {state.BaselineDlcWeaponMods.Count} DLC weapon mod(s) were already unlocked and are not checks.");
            }

            // Ember Tree nodes are no longer decided here. Each purchase is reported by EmberTreePurchaseScanPatch, which
            // runs inside the game's own purchase call, so a node cannot be swallowed by a baseline that was taken after
            // the player had already bought it. The baseline above is kept only for weapon mods.
            var baselineMods = new HashSet<int>(state?.BaselineWeaponMods ?? new List<int>());
            foreach (var id in unlockedMods)
            {
                if (UnlockBaseline.ShouldReport(id, unlockedNow: true, baselineMods))
                    CheckWeaponMod(id);
            }
            var baselineDlcMods = new HashSet<int>(state?.BaselineDlcWeaponMods ?? new List<int>());
            foreach (var id in unlockedDlcMods)
            {
                if (UnlockBaseline.ShouldReport(id, unlockedNow: true, baselineDlcMods))
                    CheckDlcWeaponMod(id);
            }
        }
        catch (Exception exception)
        {
            if (!string.Equals(lastScanError, exception.Message, StringComparison.Ordinal))
            {
                lastScanError = exception.Message;
                ArchipelagoPlugin.LogSource.LogWarning($"Could not scan save unlocks: {exception.Message}");
            }
        }
    }

    /// <summary>
    /// The local player entered the dead state. This fires on every death, including one the player is revived from, so it
    /// only sends in the every-death mode. In run-end mode the send waits for <see cref="NotifyRunEnded"/>.
    /// </summary>
    public void NotifyLocalDeath()
    {
        if (!DeathLinkPolicy.SendOnDeath(DeathLinkMode))
            return;
        SendDeathLink(" died in Ember Knights.");
    }

    /// <summary>
    /// A run ended. Sends the DeathLink in run-end mode when the run was lost. A run that ended because a DeathLink from another
    /// player killed this one never sends one back, so two players cannot bounce a death between them.
    /// </summary>
    public void NotifyRunEnded(bool defeat)
    {
        var receivedThisRun = deathLinkReceivedThisRun;
        deathLinkReceivedThisRun = false;
        if (!DeathLinkPolicy.SendOnRunEnd(DeathLinkMode, defeat))
            return;
        if (receivedThisRun)
        {
            ArchipelagoPlugin.LogSource.LogInfo("[DeathLink] The run ended after a DeathLink from another player, so none is sent back.");
            return;
        }
        SendDeathLink(" lost a run in Ember Knights.");
    }

    private bool deathLinkReceivedThisRun;

    private void SendDeathLink(string cause)
    {
        var now = DateTime.UtcNow;
        if (!IsConnected || !IsActive || !DeathLinkEnabled || deathLinkService is null ||
            now < suppressDeathUntil || now - lastDeathSentAt < TimeSpan.FromSeconds(3))
            return;

        try
        {
            var slotName = plugin.SlotName.Value.Trim();
            deathLinkService.SendDeathLink(new DeathLink(slotName, slotName + cause));
            lastDeathSentAt = now;
            LastMessage = "DeathLink sent.";
        }
        catch (Exception exception)
        {
            ArchipelagoPlugin.LogSource.LogWarning($"Could not send DeathLink: {exception.Message}");
        }
    }

    private void RegisterSessionEvents(ArchipelagoSession currentSession)
    {
        currentSession.Items.ItemReceived += _ => mainThreadActions.Enqueue(() =>
        {
            if (ReferenceEquals(session, currentSession))
                itemsDirty = true;
        });
        currentSession.MessageLog.OnMessageReceived += message => mainThreadActions.Enqueue(() =>
        {
            if (ReferenceEquals(session, currentSession))
                LastMessage = message.ToString();
        });
        currentSession.Socket.ErrorReceived += (exception, message) => mainThreadActions.Enqueue(() =>
        {
            if (ReferenceEquals(session, currentSession))
                ArchipelagoPlugin.LogSource.LogWarning($"Archipelago socket error: {message} ({exception.Message})");
        });
        currentSession.Socket.SocketClosed += reason => mainThreadActions.Enqueue(() => SocketClosed(currentSession, reason));

        var deathLinks = currentSession.CreateDeathLinkService();
        deathLinkService = deathLinks;
        deathLinks.OnDeathLinkReceived += deathLink => mainThreadActions.Enqueue(() =>
        {
            if (ReferenceEquals(session, currentSession))
                ReceiveDeathLink(deathLink);
        });
    }

    private void CompleteConnection(ArchipelagoSession currentSession, LoginResult result)
    {
        if (!ReferenceEquals(session, currentSession))
            return;
        connecting = false;

        if (result is LoginFailure failure)
        {
            ConnectionFailed(currentSession, string.Join("; ", failure.Errors));
            return;
        }
        if (result is not LoginSuccessful success)
        {
            ConnectionFailed(currentSession, "The server returned an unknown login result.");
            return;
        }

        try
        {
            var slotName = plugin.SlotName.Value.Trim();
            var seed = currentSession.RoomState.Seed ?? "";
            if (string.IsNullOrEmpty(seed))
                throw new InvalidDataException("The server did not provide a seed name.");

            // One state file per multiworld session (seed, team, slot), the same identity the reference client uses.
            // A different room with the same slot name gets its own file, and the host and port are not part of it,
            // so a room that moves to a new port resumes where it left off.
            var loadedState = stateStore.Load(seed, success.Team, slotName);
            // A seed that ran before the baseline existed has already reported what it was going to. Giving it a
            // baseline now could hide a node the player bought but has not been credited for, so it is left alone.
            if (!loadedState.BaselineTaken && !loadedState.BaselineSkipped &&
                UnlockBaseline.SeedHasAlreadyRun(loadedState.NextItemIndex, loadedState.PendingChecks.Count))
            {
                loadedState.BaselineSkipped = true;
                ArchipelagoPlugin.LogSource.LogInfo(
                    "This seed ran before the unlock baseline existed; every unlocked Ember Tree node and weapon mod " +
                    "is still reported as a check.");
            }
            state = loadedState;
            ArchipelagoPlugin.LogSource.LogInfo(
                $"Session state: seed {seed}, team {success.Team}, slot '{slotName}' -> " +
                $"{Path.GetFileName(stateStore.GetPath(seed, success.Team, slotName))} " +
                $"(items received so far: {loadedState.NextItemIndex}, baseline taken: {loadedState.BaselineTaken}).");

            pendingChecks.Clear();
            pendingChecks.UnionWith(state.PendingChecks);
            Goal = ReadSlotString(success.SlotData, "goal", "praxis");
            AshFillerAmount = success.SlotData.ContainsKey("ash_filler_amount")
                ? Math.Clamp(ReadSlotInt(success.SlotData, "ash_filler_amount", 0), 0, 50)
                : null;
            DeathLinkEnabled = ReadSlotBool(success.SlotData, "death_link", plugin.DeathLink.Value);
            DeathLinkMode = DeathLinkPolicy.ReadMode(ReadSlotString(success.SlotData, "death_link_mode", DeathLinkPolicy.EveryDeath));
            deathLinkReceivedThisRun = false;
            success.SlotData.TryGetValue("dlc_heat_modifiers", out var dlcHeatRaw);
            DlcHeatModifiers = DlcPolicy.ReadDlcActive(dlcHeatRaw);
            success.SlotData.TryGetValue("chaos_modifier", out var chaosRaw);
            ChaosModifier = DlcPolicy.ReadDlcActive(chaosRaw);
            SkillConvergenceMode = ReadSlotString(success.SlotData, "skill_convergence", "normal");
            conduitGemReceived = false;
            var maxHeat = HeatSolver.MaxHeatFor(DlcHeatModifiers, ChaosModifier);
            StartHeat = Math.Clamp(ReadSlotInt(success.SlotData, "start_heat", 0), 0, maxHeat);
            MinimumHeat = Math.Clamp(ReadSlotInt(success.SlotData, "minimum_heat", 15), 0, maxHeat);
            HeatReductionPerItem = Math.Max(1, ReadSlotInt(success.SlotData, "heat_reduction_per_item", 1));
            var heatModeText = ReadSlotString(success.SlotData, "heat_mode", plugin.HeatMode.Value);
            RandomHeatAssortment = !string.Equals(heatModeText, "sequential", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(heatModeText, "1", StringComparison.Ordinal);
            // heat_mode alone decides whether the curated tiers apply.
            CuratedHeatDifficulty =
                string.Equals(heatModeText, "curated_heat_difficulty", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(heatModeText, "2", StringComparison.Ordinal);
            var rerollText = ReadSlotString(success.SlotData, "heat_reroll", plugin.HeatReroll.Value);
            rerollHeatEachRun = !string.Equals(rerollText, "once", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(rerollText, "1", StringComparison.Ordinal);
            // string.GetHashCode() is randomized per process in .NET, which would change the "once" roll every
            // time the game restarts. Use a stable hash so the same seed always yields the same assortment.
            heatRunSeed = HeatSolver.StableHash(seed) ^ 0x45D9F3B;
            wasInRunWorld = false;
            RelicOrbPickupPatch.Reset();
            StartingArchipelagoCoins = Math.Clamp(
                ReadSlotInt(success.SlotData, "starting_archipelago_coins", plugin.StartingArchipelagoCoins.Value),
                1,
                100);
            Coins.SetReceived(StartingArchipelagoCoins);
            startingWeapons.Clear();
            foreach (var weaponId in ReadStartingWeapons(success.SlotData, seed, plugin.ExtraStartingWeapons.Value))
                startingWeapons.Add(weaponId);
            ownedWeapons.Clear();
            ownedWeapons.UnionWith(startingWeapons);
            success.SlotData.TryGetValue("dlc", out var dlcRaw);
            DlcActive = DlcPolicy.ReadDlcActive(dlcRaw);
            success.SlotData.TryGetValue("trap_enemies_any_world", out var anyWorldRaw);
            TrapEnemiesAnyWorld = TrapSpawnPolicy.ReadAnyWorld(anyWorldRaw);
            success.SlotData.TryGetValue("starting_skill_ids", out var startingSkillsRaw);
            success.SlotData.TryGetValue("starting_standard_skill_ids", out var oldStartingSkillsRaw);
            skillMode = StartingSkillPolicy.Read(
                startingSkillsRaw,
                oldStartingSkillsRaw,
                id => GameCatalog.Data.SkillForAbility(id) is not null ||
                      GameCatalog.Data.StandardSkillForAbility(id) is not null ||
                      GameCatalog.Data.DlcSkillForAbility(id) is not null,
                id => GameCatalog.Data.StandardSkillForAbility(id) is not null);
            success.SlotData.TryGetValue("starting_relic_ids", out var startingRelicsRaw);
            startingRelics = StartingRelicPolicy.ReadStartingRelics(
                startingRelicsRaw,
                id => GameCatalog.Data.IsDefaultRelic(id) || GameCatalog.Data.IsOrbRelic(id) ||
                      GameCatalog.Data.IsDlcOrbRelic(id));
            loggedIn = true;
            IsActive = true;
            StatusText = $"Connected - {slotName} @ {currentSession.RoomState.Seed}";
            LastMessage = DeathLinkEnabled ? "Connected with DeathLink enabled." : "Connected.";
            ArchipelagoPlugin.LogSource.LogInfo(
                $"Connected to Archipelago as '{slotName}' (seed {seed}, goal {Goal}, start heat {StartHeat}, min heat {MinimumHeat}, step {HeatReductionPerItem}, starting coins {StartingArchipelagoCoins}, starting weapons [{string.Join(", ", startingWeapons)}]).");
            itemsDirty = true;
            nextItemSyncAt = 0f;
            SaveState();
            EnforceArchipelagoCoins();
            EnforceWeapons();

            if (DeathLinkEnabled)
                deathLinkService?.EnableDeathLink();
            FlushPendingChecks();
            TrySendGoal();
            ScoutUpgradeLocations(currentSession);
        }
        catch (Exception exception)
        {
            loggedIn = false;
            StatusText = "Connected, but AP initialization failed";
            LastMessage = exception.Message;
            ArchipelagoPlugin.LogSource.LogError(exception);
        }
    }

    private void ConnectionFailed(ArchipelagoSession currentSession, string message)
    {
        if (!ReferenceEquals(session, currentSession))
            return;
        connecting = false;
        loggedIn = false;
        StatusText = IsActive ? "Reconnect failed - AP mode still active" : "Connection failed";
        LastMessage = message;
        ArchipelagoPlugin.LogSource.LogWarning($"Archipelago connection failed: {message}");
    }

    private void SocketClosed(ArchipelagoSession currentSession, string reason)
    {
        if (!ReferenceEquals(session, currentSession))
            return;
        loggedIn = false;
        connecting = false;
        SaveState();
        StatusText = IsActive ? "Disconnected - AP mode active; press F6 to reconnect" : "Disconnected";
        LastMessage = string.IsNullOrWhiteSpace(reason) ? "The Archipelago connection closed." : reason;
    }

    private void DisconnectSessionOnly()
    {
        var oldSession = session;
        session = null;
        deathLinkService = null;
        loggedIn = false;
        if (oldSession?.Socket.Connected == true)
            _ = oldSession.Socket.DisconnectAsync();
    }

    private void SyncItems()
    {
        if (!IsConnected || session is null || state is null)
            return;

        try
        {
            var items = session.Items.AllItemsReceived;
            ReceivedItemCount = items.Count;
            ownedAbilities.Clear();
            ownedWeapons.Clear();
            ownedWeapons.UnionWith(startingWeapons);
            ownedRelics.Clear();
            receivedRelicOrder.Clear();
            var heatReductions = 0;
            var coins = StartingArchipelagoCoins;
            foreach (var item in items)
            {
                if (GameCatalog.Data.SkillForItem(item.ItemId) is { } skill)
                    ownedAbilities.Add(skill.AbilityId);
                if (GameCatalog.Data.StandardSkillForItem(item.ItemId) is { } standardSkill)
                    ownedAbilities.Add(standardSkill.AbilityId);
                if (GameCatalog.Data.WeaponForItem(item.ItemId) is { } weapon)
                    ownedWeapons.Add(weapon.WeaponId);
                if (GameCatalog.Data.RelicForItem(item.ItemId) is { } relic && ownedRelics.Add(relic.DefId))
                    receivedRelicOrder.Add(relic.DefId);
                if (GameCatalog.Data.DefaultRelicForItem(item.ItemId) is { } defaultRelic &&
                    ownedRelics.Add(defaultRelic.DefId))
                    receivedRelicOrder.Add(defaultRelic.DefId);
                // DLC items are only ever sent by a seed that has the DLC on, but they are recorded only then, so a stray
                // DLC item in a DLC-off seed can never unlock anything.
                if (DlcActive)
                {
                    if (GameCatalog.Data.DlcSkillForItem(item.ItemId) is { } dlcSkill)
                        ownedAbilities.Add(dlcSkill.AbilityId);
                    if (GameCatalog.Data.DlcWeaponForItem(item.ItemId) is { } dlcWeapon)
                        ownedWeapons.Add(dlcWeapon.WeaponId);
                    if (GameCatalog.Data.DlcRelicForItem(item.ItemId) is { } dlcRelic && ownedRelics.Add(dlcRelic.DefId))
                        receivedRelicOrder.Add(dlcRelic.DefId);
                }
                if (GameCatalog.Data.IsHeatReductionItem(item.ItemId))
                    heatReductions++;
                if (item.ItemId == GameCatalog.Data.ConduitGemItemId)
                    conduitGemReceived = true;
                if (GameCatalog.Data.FillerForItem(item.ItemId) is { Kind: "coin" } coinBundle)
                    coins += coinBundle.Amount;
            }
            HeatReductionsReceived = heatReductions;
            Coins.SetReceived(coins);
            EnforceHeat();
            EnforceArchipelagoCoins();
            EnforceWeapons();

            while (state.NextItemIndex < items.Count)
            {
                var index = state.NextItemIndex;
                if (!ApplyItem(items[index]))
                {
                    itemsDirty = true;
                    nextItemSyncAt = Time.realtimeSinceStartup + 1f;
                    return;
                }
                state.NextItemIndex = index + 1;
                SaveState();
            }
        }
        catch (Exception exception)
        {
            itemsDirty = true;
            nextItemSyncAt = Time.realtimeSinceStartup + 2f;
            ArchipelagoPlugin.LogSource.LogError($"Could not reconcile Archipelago items: {exception}");
        }
    }

    private bool ApplyItem(ItemInfo item)
    {
        if (GameCatalog.Data.StandardSkillForItem(item.ItemId) is { } standard)
        {
            LastMessage = $"Received skill: {standard.Name}";
            ArchipelagoPlugin.LogSource.LogInfo(LastMessage);
            return true;
        }
        if (GameCatalog.Data.SkillForItem(item.ItemId) is { } skill)
        {
            LastMessage = $"Received skill: {skill.Name}";
            ArchipelagoPlugin.LogSource.LogInfo(LastMessage);
            return true;
        }
        if (GameCatalog.Data.WeaponForItem(item.ItemId) is { } weapon)
        {
            EnforceWeapons();
            LastMessage = $"Received weapon: {weapon.Name}";
            ArchipelagoPlugin.LogSource.LogInfo(LastMessage);
            return true;
        }
        if (GameCatalog.Data.RelicForItem(item.ItemId) is { } relic)
        {
            LastMessage = $"Received relic: {relic.Name}";
            ArchipelagoPlugin.LogSource.LogInfo(LastMessage);
            return true;
        }
        if (GameCatalog.Data.DefaultRelicForItem(item.ItemId) is { } defaultRelic)
        {
            LastMessage = $"Received relic: {defaultRelic.Name}";
            ArchipelagoPlugin.LogSource.LogInfo(LastMessage);
            return true;
        }
        if (GameCatalog.Data.DlcSkillForItem(item.ItemId) is { } dlcSkill)
        {
            LastMessage = $"Received skill: {dlcSkill.Name}";
            ArchipelagoPlugin.LogSource.LogInfo(LastMessage);
            return true;
        }
        if (GameCatalog.Data.DlcWeaponForItem(item.ItemId) is { } dlcWeapon)
        {
            EnforceWeapons();
            LastMessage = $"Received weapon: {dlcWeapon.Name}";
            ArchipelagoPlugin.LogSource.LogInfo(LastMessage);
            return true;
        }
        if (GameCatalog.Data.DlcRelicForItem(item.ItemId) is { } dlcRelic)
        {
            LastMessage = $"Received relic: {dlcRelic.Name}";
            ArchipelagoPlugin.LogSource.LogInfo(LastMessage);
            return true;
        }
        if (GameCatalog.Data.IsHeatReductionItem(item.ItemId))
        {
            LastMessage = $"Received {CatalogData.HeatReductionItemName} (active heat: {ActiveHeat}).";
            ArchipelagoPlugin.LogSource.LogInfo(LastMessage);
            return true;
        }
        if (item.ItemId == GameCatalog.Data.ConduitGemItemId)
        {
            LastMessage = $"Received {CatalogData.ConduitGemItemName}. Talk to Evee in the hub.";
            ArchipelagoPlugin.LogSource.LogInfo(LastMessage);
            return true;
        }
        if (GameCatalog.Data.FillerForItem(item.ItemId) is { } filler)
        {
            if (filler.Kind == "coin")
            {
                EnforceArchipelagoCoins();
                LastMessage = $"Received {filler.Name}.";
                ArchipelagoPlugin.LogSource.LogInfo(LastMessage);
                return true;
            }

            if (filler.Kind == "ash")
            {
                if (TryGrantAsh(filler))
                    return true;
                if (state is null)
                    return false;
                state.PendingFillers.Add(item.ItemId);
                LastMessage = $"{filler.Name} queued until a save is loaded.";
                ArchipelagoPlugin.LogSource.LogInfo(LastMessage);
                return true;
            }

            var applied = filler.Kind switch
            {
                "ember" => GameActions.GrantEmber(filler.Amount),
                "gold" => GameActions.GrantGold(filler.Amount),
                "trap_ambush" => GameActions.TriggerEnemyAmbushTrap(filler.Amount),
                "trap_boss" => GameActions.TriggerBossAmbushTrap(),
                "trap_praxis" => GameActions.TriggerPraxisArenaTrap(),
                _ => throw new InvalidDataException($"Unknown filler kind '{filler.Kind}'."),
            };
            if (applied)
            {
                LastMessage = filler.Kind.StartsWith("trap_", StringComparison.Ordinal)
                    ? $"Trap triggered: {filler.Name}!"
                    : $"Received {filler.Name}.";
                ArchipelagoPlugin.LogSource.LogInfo(LastMessage);
                return true;
            }

            if (state is not null)
            {
                state.PendingFillers.Add(item.ItemId);
                LastMessage = filler.Kind.StartsWith("trap_", StringComparison.Ordinal)
                    ? $"Trap armed for next battle: {filler.Name}"
                    : $"{filler.Name} queued for next run.";
                ArchipelagoPlugin.LogSource.LogInfo(LastMessage);
                return true;
            }
            return false;
        }

        ArchipelagoPlugin.LogSource.LogWarning($"Ignoring unknown Ember Knights item ID {item.ItemId}.");
        return true;
    }

    /// <summary>
    /// Gives the player the Ash an Ash item is worth and reports what the game actually accepted. Returns false only
    /// when the save is not ready yet, so the caller queues the item; a grant the game clamped is still a success.
    /// </summary>
    private bool TryGrantAsh(FillerDefinition filler)
    {
        var requested = AshFillerAmount ?? filler.Amount;
        if (!GameActions.GrantAsh(requested, out var added))
            return false;

        LastMessage = added <= 0
            ? $"Received {filler.Name}, but no more Ash is needed."
            : added < requested
                ? $"Received {added} Ash (the game only needed {added} more)."
                : $"Received {added} Ash.";
        ArchipelagoPlugin.LogSource.LogInfo(LastMessage);
        return true;
    }

    private void FlushPendingFillers()
    {
        if (state is null || state.PendingFillers.Count == 0)
            return;

        var changed = false;
        for (var i = 0; i < state.PendingFillers.Count; i++)
        {
            var itemId = state.PendingFillers[i];
            if (GameCatalog.Data.FillerForItem(itemId) is not { } filler)
            {
                state.PendingFillers.RemoveAt(i--);
                changed = true;
                continue;
            }

            if (filler.Kind == "ash")
            {
                // TryGrantAsh writes its own message, including how much the game really accepted.
                if (!TryGrantAsh(filler))
                    continue;
                state.PendingFillers.RemoveAt(i--);
                changed = true;
                continue;
            }

            var applied = filler.Kind switch
            {
                "ember" => GameActions.GrantEmber(filler.Amount),
                "gold" => GameActions.GrantGold(filler.Amount),
                "trap_ambush" => GameActions.TriggerEnemyAmbushTrap(filler.Amount),
                "trap_boss" => GameActions.TriggerBossAmbushTrap(),
                "trap_praxis" => GameActions.TriggerPraxisArenaTrap(),
                _ => true,
            };
            if (!applied)
                continue;

            state.PendingFillers.RemoveAt(i--);
            changed = true;
            LastMessage = filler.Kind.StartsWith("trap_", StringComparison.Ordinal)
                ? $"Trap triggered: {filler.Name}!"
                : $"Received {filler.Name}.";
            ArchipelagoPlugin.LogSource.LogInfo(LastMessage);
            // Trigger at most one armed trap per scan tick so multiple queued traps stagger across combat.
            if (filler.Kind.StartsWith("trap_", StringComparison.Ordinal))
                break;
        }

        if (changed)
            SaveState();
    }

    private void CheckLocation(long locationId)
    {
        if (!IsActive || state is null || locationId <= 0)
            return;
        if (IsConnected && session is not null && session.Locations.AllLocationsChecked.Contains(locationId))
            return;
        if (IsConnected && session is not null && session.Locations.AllLocations.Count > 0 &&
            !session.Locations.AllLocations.Contains(locationId))
            return;

        if (pendingChecks.Add(locationId))
        {
            state.PendingChecks = pendingChecks.ToList();
            SaveState();
            LastMessage = $"Check: {GameCatalog.Data.GetLocationName(locationId)}";
            ArchipelagoPlugin.LogSource.LogInfo(LastMessage);
        }
        FlushPendingChecks();
    }

    private void FlushPendingChecks()
    {
        if (!IsConnected || session is null || state is null || pendingChecks.Count == 0)
            return;

        try
        {
            var checkedLocations = session.Locations.AllLocationsChecked;
            var completed = pendingChecks.Where(checkedLocations.Contains).ToArray();
            var toSend = pendingChecks.Where(id => !checkedLocations.Contains(id) &&
                (session.Locations.AllLocations.Count == 0 || session.Locations.AllLocations.Contains(id))).ToArray();
            if (toSend.Length > 0)
                session.Locations.CompleteLocationChecks(toSend);

            var flushed = completed.Length + toSend.Length;
            if (flushed > 0)
            {
                pendingChecks.ExceptWith(completed);
                pendingChecks.ExceptWith(toSend);
                state.PendingChecks = pendingChecks.ToList();
                SaveState();
            }
        }
        catch (Exception exception)
        {
            ArchipelagoPlugin.LogSource.LogWarning($"Could not flush Archipelago checks: {exception.Message}");
        }
    }

    private void TrySendGoal()
    {
        if (!IsConnected || session is null || state is null || !state.GoalPending)
            return;
        try
        {
            session.SetGoalAchieved();
            state.GoalPending = false;
            SaveState();
            LastMessage = $"Goal achieved: {GoalPolicy.Describe(Goal)}.";
            ArchipelagoPlugin.LogSource.LogInfo(LastMessage);
        }
        catch (Exception exception)
        {
            ArchipelagoPlugin.LogSource.LogWarning($"Could not report goal: {exception.Message}");
        }
    }

    private void ReceiveDeathLink(DeathLink deathLink)
    {
        if (!IsActive || !DeathLinkEnabled)
            return;
        var now = DateTime.UtcNow;
        if (now < suppressDeathUntil)
            return;

        suppressDeathUntil = now + TimeSpan.FromSeconds(4);
        var killed = GameActions.KillLocalPlayers();
        // The run this death ends was ended by someone else, so the run-end send must stay quiet for it.
        if (killed > 0)
            deathLinkReceivedThisRun = true;
        LastMessage = killed > 0
            ? $"DeathLink from {deathLink.Source}: local death applied."
            : $"DeathLink from {deathLink.Source}: no live local player to apply it to.";
    }

    private void SaveState()
    {
        if (state is null)
            return;
        try
        {
            stateStore.Save(state);
        }
        catch (Exception exception)
        {
            ArchipelagoPlugin.LogSource.LogError($"Could not save Archipelago session state: {exception}");
            LastMessage = "Warning: AP session state could not be saved.";
        }
    }

    private static string ReadSlotString(IReadOnlyDictionary<string, object> slotData, string key, string fallback) =>
        slotData.TryGetValue(key, out var value) && value is not null ? value.ToString() ?? fallback : fallback;

    private static bool ReadSlotBool(IReadOnlyDictionary<string, object> slotData, string key, bool fallback)
    {
        if (!slotData.TryGetValue(key, out var value) || value is null)
            return fallback;
        if (value is bool boolean)
            return boolean;
        if (value is string text && bool.TryParse(text, out var parsed))
            return parsed;
        try
        {
            return Convert.ToInt64(value) != 0;
        }
        catch (FormatException)
        {
            return fallback;
        }
    }

    private static int ReadSlotInt(IReadOnlyDictionary<string, object> slotData, string key, int fallback)
    {
        if (!slotData.TryGetValue(key, out var value) || value is null)
            return fallback;
        try
        {
            return Convert.ToInt32(value);
        }
        catch (Exception)
        {
            return fallback;
        }
    }

    private static List<int> ReadStartingWeapons(
        IReadOnlyDictionary<string, object> slotData,
        string seed,
        int fallbackExtraCount)
    {
        var result = new HashSet<int> { 1 };
        if (slotData.TryGetValue("starting_weapon_ids", out var raw) &&
            raw is System.Collections.IEnumerable enumerable &&
            raw is not string)
        {
            foreach (var element in enumerable)
            {
                try
                {
                    var id = Convert.ToInt32(element);
                    // A starting weapon is always a base weapon: the world never starts a seed with a DLC weapon.
                    if (id == 1 || GameCatalog.Data.IsRandomizedWeapon(id))
                        result.Add(id);
                }
                catch (Exception)
                {
                }
            }
            return result.OrderBy(id => id).ToList();
        }

        var extraCount = Math.Clamp(
            ReadSlotInt(slotData, "extra_starting_weapons", fallbackExtraCount),
            0,
            GameCatalog.Data.Weapons.Count);
        var rng = new System.Random(StringComparer.Ordinal.GetHashCode(seed));
        var pool = GameCatalog.Data.Weapons.Select(w => w.WeaponId).OrderBy(_ => rng.Next()).Take(extraCount);
        foreach (var id in pool)
            result.Add(id);
        return result.OrderBy(id => id).ToList();
    }
}
