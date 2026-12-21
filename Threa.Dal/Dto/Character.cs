using System.Collections.Generic;

namespace Threa.Dal.Dto;

public class Character
{
    public int Id { get; set; }
    public int PlayerId { get; set; }

    /// <summary>
    /// The stored row's version (its own column, not part of the JSON). A save succeeds only if
    /// the row still has this version; see <see cref="ConcurrencyException"/>.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int Version { get; set; }
    public string Name { get; set; } = string.Empty;
    public string TrueName { get; set; } = string.Empty;
    public string Aliases { get; set; } = string.Empty;
    public bool IsPlayable { get; set; }
    public bool IsNpc { get; set; }
    public bool IsTemplate { get; set; }
    public string Setting { get; set; } = "fantasy";
    public bool VisibleToPlayers { get; set; } = true;
    public string Species { get; set; } = string.Empty;

    /// <summary>
    /// The creature gives off no heat (undead, a robot): thermal sight doesn't see it in the dark
    /// (design/BATTLE_MAP.md stage 15; every character is warm unless this says otherwise).
    /// </summary>
    public bool IsCold { get; set; }

    /// <summary>
    /// True: the table's NPC agent runs this NPC (the default, so every NPC stored before this flag
    /// existed - its JSON has no property - stays agent-run). False: the GM runs it, and the NPC
    /// agent's tools refuse to act for it (design/NPC_AGENT_MCP.md, "NPC generation").
    /// </summary>
    public bool AgentControlled { get; set; } = true;
    public int DamageClass { get; set; }
    public string Height { get; set; } = string.Empty;
    public string Weight { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public string SkinDescription { get; set; } = string.Empty;
    public string HairDescription { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public long? Birthdate { get; set; }
    public int XPTotal { get; set; }
    public int XPBanked { get; set; }
    public int ActionPointMax { get; set; }
    public int ActionPointRecovery { get; set; }
    public int ActionPointAvailable { get; set; }
    // This round's AP state (reset at end of round): AP locked by resting, AP spent, actions taken
    public int ActionPointLocked { get; set; }
    public int ActionPointSpent { get; set; }
    public int ActionsTakenThisRound { get; set; }
    // Passed out (low FAT/VIT at the end of a round, or set by the GM): can't act until they come to
    public bool IsPassedOut { get; set; }
    // Knocked out by the GM: stays out until the GM brings them round (no automatic come-to)
    public bool PassedOutByGm { get; set; }
    // Game time (epoch seconds) the character died; null while alive
    public long? DiedAtGameTime { get; set; }
    // The last roll made when a pre-use concentration completed (as logged), and its game time; null if none yet
    public string? LastConcentrationCheck { get; set; }
    public long? LastConcentrationCheckAt { get; set; }
    // The character's chronicle: important events in game time (first played, deaths, revivals...)
    public List<CharacterEvent> Events { get; set; } = new();
    // Sustained concentrations that ended and whose linked effects on targets are still to be removed
    public List<LinkedEffectRemoval> PendingLinkedEffectRemovals { get; set; } = new();
    public int VitValue { get; set; }
    public int VitBaseValue { get; set; }
    public int VitPendingHealing { get; set; }
    public int VitPendingDamage { get; set; }
    /// <summary>Of <see cref="VitPendingDamage"/>, what the character did to themselves (a Drive): not "hurt" for item triggers.</summary>
    public int VitPendingSelfDamage { get; set; }
    public int FatValue { get; set; }
    public int FatBaseValue { get; set; }
    public int FatPendingHealing { get; set; }
    public int FatPendingDamage { get; set; }
    /// <summary>Of <see cref="FatPendingDamage"/>, what the character did to themselves (power paid in FAT, gathering): not "hurt".</summary>
    public int FatPendingSelfDamage { get; set; }
    public string ImageUrl { get; set; } = string.Empty;
    public List<CharacterAttribute> AttributeList { get; set; } = [];
    public List<CharacterSkill> Skills { get; set; } = [];

    /// <summary>
    /// Items owned by this character.
    /// Note: Items are managed separately via ICharacterItemDal for efficiency.
    /// This list is populated on-demand and may not always be filled.
    /// </summary>
    public List<CharacterItem> Items { get; set; } = [];

    /// <summary>
    /// Active effects on this character (buffs, debuffs, conditions, etc.).
    /// This list is populated on-demand and may not always be filled.
    /// </summary>
    public List<CharacterEffect> Effects { get; set; } = [];

    /// <summary>
    /// Setting-aware currency wallet. Each entry is a currency code + amount pair.
    /// </summary>
    public List<WalletEntry> Wallet { get; set; } = [];

    /// <summary>
    /// The pools the character's powers spend (design/POWERS.md "Pools", stage 2): one per school whose mana skill
    /// it has. Their max is the skill's level, not stored.
    /// </summary>
    public List<CharacterPool> Pools { get; set; } = [];

    /// <summary>
    /// When this character was or is cut off from an outside source (a priest out of favor; design/POWERS.md
    /// "Built (stage 2d)"), by source id, on the character's game clock. Set by the GM's <c>CharacterSourceCutOffSetter</c>.
    /// </summary>
    public Dictionary<string, List<SourceOutage>> SourceOutages { get; set; } = [];

    /// <summary>
    /// Currency held by this character (in copper pieces for easy calculation).
    /// </summary>
    [Obsolete("Use Wallet instead. Kept for backward compatibility with existing JSON data.")]
    public int CopperCoins { get; set; }
    [Obsolete("Use Wallet instead. Kept for backward compatibility with existing JSON data.")]
    public int SilverCoins { get; set; }
    [Obsolete("Use Wallet instead. Kept for backward compatibility with existing JSON data.")]
    public int GoldCoins { get; set; }
    [Obsolete("Use Wallet instead. Kept for backward compatibility with existing JSON data.")]
    public int PlatinumCoins { get; set; }

    /// <summary>
    /// Gets the total currency value in copper pieces.
    /// Uses Wallet when available, falls back to legacy fields.
    /// </summary>
    [Obsolete("Use ICurrencyProvider.CalculateBaseValue() instead.")]
    public int TotalCopperValue
    {
        get
        {
            if (Wallet.Count > 0)
            {
                long total = 0;
                foreach (var entry in Wallet)
                {
                    total += entry.CurrencyCode switch
                    {
                        "PP" => (long)entry.Amount * 8000,
                        "GP" => (long)entry.Amount * 400,
                        "SP" => (long)entry.Amount * 20,
                        "CP" => entry.Amount,
                        _ => 0
                    };
                }
                return (int)total;
            }
            return CopperCoins + (SilverCoins * 20) + (GoldCoins * 400) + (PlatinumCoins * 8000);
        }
    }

    /// <summary>
    /// Current game time in seconds from epoch 0.
    /// Used for epoch-based effect expiration.
    /// </summary>
    public long CurrentGameTimeSeconds { get; set; }

    // Template organization properties (for NPC templates)

    /// <summary>
    /// Folder-like grouping for NPC templates (e.g., "Humanoids", "Beasts", "Undead").
    /// </summary>
    public string? Category { get; set; }

    /// <summary>
    /// Comma-separated tags for filtering NPC templates (e.g., "minion,melee", "boss,caster").
    /// </summary>
    public string? Tags { get; set; }

    /// <summary>
    /// GM notes about template usage (tactics, encounter suggestions, etc.).
    /// </summary>
    public string? TemplateNotes { get; set; }

    /// <summary>
    /// Default attitude when NPC is instantiated from template.
    /// </summary>
    public NpcDisposition DefaultDisposition { get; set; } = NpcDisposition.Hostile;

    /// <summary>
    /// Auto-calculated threat level based on combat AS values.
    /// Higher values indicate more dangerous NPCs.
    /// </summary>
    public int DifficultyRating { get; set; }

    // Source template tracking (for spawned NPCs)

    /// <summary>
    /// ID of the template this NPC was spawned from.
    /// Null for player characters and templates themselves.
    /// </summary>
    public int? SourceTemplateId { get; set; }

    /// <summary>
    /// Denormalized name of the source template for display (e.g., "From: Goblin Warrior").
    /// Null for player characters and templates themselves.
    /// </summary>
    public string? SourceTemplateName { get; set; }

    /// <summary>
    /// Whether this character is archived (dismissed but not deleted).
    /// Archived characters don't appear in active lists but can be restored.
    /// </summary>
    public bool IsArchived { get; set; }
}
