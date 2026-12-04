namespace EmberKnights.Archipelago;

/// <summary>
/// When a DeathLink is sent. No game dependencies, so it can be unit tested.
///
/// A player can be revived during a run (an Ember Tree perk gives up to four revives), and the game's death state fires on
/// every death, revived or not. Sending on each one flooded the multiworld with deaths that did not end anything. The seed
/// can therefore ask for the DeathLink to be sent only when the run is lost.
/// </summary>
public static class DeathLinkPolicy
{
    /// <summary>The seed's YAML value for sending on every death. This is what every seed did before the option existed.</summary>
    public const string EveryDeath = "every_death";

    /// <summary>The seed's YAML value for sending only when the run ends in defeat.</summary>
    public const string RunEnd = "run_end";

    /// <summary>
    /// Reads the mode from slot data. Anything missing or unrecognised is <see cref="EveryDeath"/>, so a seed generated before
    /// the option existed keeps behaving as it always did. The numeric forms (0 and 1) are what an option's raw value looks
    /// like when a client reads it as a number.
    /// </summary>
    public static string ReadMode(string? raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Equals(RunEnd, StringComparison.OrdinalIgnoreCase) || text == "1")
            return RunEnd;
        return EveryDeath;
    }

    /// <summary>True when the player dying (a death that may still be revived) should send a DeathLink now.</summary>
    public static bool SendOnDeath(string mode) => mode == EveryDeath;

    /// <summary>True when the run ending in defeat should send a DeathLink now.</summary>
    public static bool SendOnRunEnd(string mode, bool defeat) => mode == RunEnd && defeat;
}
