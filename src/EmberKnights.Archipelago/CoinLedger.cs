namespace EmberKnights.Archipelago;

/// <summary>
/// The Archipelago Coin balance, kept apart from the game's Ember. Coins pay for Ember Tree nodes; Ember found in runs is
/// the game's own and is never touched outside the Ember Tree screen. Pure logic with no game dependencies, so it can be
/// unit tested.
///
/// The game's Ember Tree reads the save's <c>numShards</c> to decide what is affordable and calls <c>SpendShards</c> to
/// charge. So while that screen is open the coin balance is shown to it as the shard count, and the real Ember is held
/// aside and put back when the screen closes. <see cref="EnterTree"/> and <see cref="LeaveTree"/> do that bookkeeping.
/// </summary>
public sealed class CoinLedger
{
    /// <summary>All coins the multiworld has given, including the starting coins.</summary>
    public int Received { get; private set; }

    /// <summary>
    /// Coins spent on Ember Tree nodes. It is not stored: every node and level costs exactly one coin, so it is the number
    /// of upgrades the save has invested, which survives a restart and a respec by itself. See <see cref="SetSpent"/>.
    /// </summary>
    public int Spent { get; private set; }

    /// <summary>True while the Ember Tree screen shows coins in place of Ember.</summary>
    public bool TreeOpen { get; private set; }

    /// <summary>The real Ember held aside while the tree is open. Meaningful only while <see cref="TreeOpen"/>.</summary>
    public int StashedEmber { get; private set; }

    /// <summary>
    /// The save's lifetime "Ember spent" total, held aside with the Ember. The game's own purchase raises it by the price,
    /// and the tree's display may subtract it, so while the tree shows coins it is held at zero and put back on close.
    /// </summary>
    public int StashedSpent { get; private set; }

    /// <summary>Coins the player can spend right now.</summary>
    public int Available => Math.Max(0, Received - Spent);

    public void SetReceived(int received) => Received = Math.Max(0, received);

    /// <summary>Sets the spent total from the save's invested upgrade count; called whenever the tree is entered or scanned.</summary>
    public void SetSpent(int spent) => Spent = Math.Max(0, spent);

    /// <summary>
    /// Opens the tree: remembers the real Ember and returns the value the tree must see as its Ember (the coin balance).
    /// Opening twice keeps the first stash, so a repeated open can never overwrite real Ember with the coin balance.
    /// </summary>
    public int EnterTree(int realEmber, int realShardsSpent = 0)
    {
        if (!TreeOpen)
        {
            StashedEmber = Math.Max(0, realEmber);
            StashedSpent = Math.Max(0, realShardsSpent);
            TreeOpen = true;
        }
        return Available;
    }

    /// <summary>
    /// A purchase while the tree is open. The tree has already deducted from the shard count it sees, so the coin ledger
    /// takes the same amount. Returns the new coin balance to show. Outside the tree this does nothing, because then the
    /// charge is a real Ember spend that belongs to the game.
    /// </summary>
    public bool TrySpend(int amount, out int available)
    {
        available = Available;
        if (!TreeOpen || amount <= 0)
            return false;
        Spent += Math.Min(amount, Available);
        available = Available;
        return true;
    }

    /// <summary>
    /// Closes the tree and returns what to write back: the real Ember and the real "Ember spent" total. Closing a tree that
    /// was never opened returns null, so nothing is written.
    /// </summary>
    public (int Ember, int ShardsSpent)? LeaveTree()
    {
        if (!TreeOpen)
            return null;
        TreeOpen = false;
        var restore = (StashedEmber, StashedSpent);
        StashedEmber = 0;
        StashedSpent = 0;
        return restore;
    }

    /// <summary>
    /// What to write into the save after a disconnect left the tree swap half done: the stashed Ember and "Ember spent"
    /// total when a swap is open, otherwise nothing to restore.
    /// </summary>
    public (int Ember, int ShardsSpent)? PendingRestore => TreeOpen ? (StashedEmber, StashedSpent) : null;

    /// <summary>Clears everything, for a disconnect or a new seed.</summary>
    public void Reset()
    {
        Received = 0;
        Spent = 0;
        TreeOpen = false;
        StashedEmber = 0;
        StashedSpent = 0;
    }

    /// <summary>
    /// What an existing save's Ember should become the first time the separate coin system runs on it. Before this system
    /// the mod wrote a coin count into the Ember field, so that value is not real Ember and is cleared once. A save that
    /// has already been migrated is left alone.
    /// </summary>
    public static int? MigratedEmber(bool alreadyMigrated, int currentEmber) =>
        alreadyMigrated ? null : currentEmber != 0 ? 0 : null;
}
