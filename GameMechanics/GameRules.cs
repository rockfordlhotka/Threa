namespace GameMechanics;

/// <summary>
/// The game's fixed numbers, in one place (design/GAME_RULES_SPECIFICATION.md, TIME_SYSTEM.md,
/// COMBAT_SYSTEM.md). Code that needs one of these uses the constant, not its own copy.
/// </summary>
public static class GameRules
{
    /// <summary>A combat round lasts 3 seconds.</summary>
    public const int SecondsPerRound = 3;

    /// <summary>A minute: 60 seconds (20 rounds).</summary>
    public const int SecondsPerMinute = 60;

    /// <summary>An hour: 3600 seconds.</summary>
    public const int SecondsPerHour = 60 * SecondsPerMinute;

    /// <summary>A day: 86400 seconds.</summary>
    public const int SecondsPerDay = 24 * SecondsPerHour;

    /// <summary>A week: 604800 seconds.</summary>
    public const int SecondsPerWeek = 7 * SecondsPerDay;

    // There is no "turn" (design/POWERS.md decision 47, Rocky 2026-12-13: "we could totally drop 'Turn' as it is
    // confusing"): times are rounds, minutes, hours, days and weeks.

    /// <summary>
    /// The standard target value for the fixed checks: Physicality bonus, shield block, armor
    /// skill, medical (Average difficulty).
    /// </summary>
    public const int StandardTV = 8;

    /// <summary>
    /// The TV each of a cast's action options adds: skipping gestures, vocals or components, or a step down the time
    /// ladder (design/POWERS.md decisions 36 and 37).
    /// </summary>
    public const int PowerOptionTV = 1;

    /// <summary>The highest TV a power's fixed-TV check may set (design/POWERS.md).</summary>
    public const int MaxPowerTV = 30;

    /// <summary>
    /// The farthest an ordinary activation reaches, as a range value (100: 10 km), for its range and for an area's
    /// radius. Farther (another city, orbit, another planet) takes a ritual, an extended action (design/POWERS.md
    /// decision 52; Rocky 2026-12-13).
    /// </summary>
    public const int MaxPowerRangeValue = 100;

    /// <summary>
    /// How many more targets after the first a chain may jump to (design/POWERS.md stage 6: at most
    /// <c>1 + MaxChainJumps</c> targets).
    /// </summary>
    public const int MaxChainJumps = 20;

    /// <summary>How long a place with a duration lasts at most: a year, in seconds (design/POWERS.md stage 7; longer is a ritual).</summary>
    public const int MaxPlaceSeconds = 365 * 24 * 60 * 60;

    /// <summary>
    /// Gathering mana's TV before the place's lean (design/POWERS.md "Built (stage 2b)"), when the mana skill's
    /// definition can't be read (it sets the same, <c>ManaSkills.Create</c>).
    /// </summary>
    public const int ManaGatheringTV = 6;

    /// <summary>How far the GM may lean a school's gathering TV either way for a place (design/POWERS.md decision 44).</summary>
    public const int MaxManaLean = 10;

    /// <summary>Gathering brings in 1 mana a minute, for 1 FAT each (Rocky 2026-12-13).</summary>
    public const int RoundsPerMinute = SecondsPerMinute / SecondsPerRound;

    /// <summary>A success value of 8 or more is a critical success.</summary>
    public const int CriticalSuccessValue = 8;

    /// <summary>The fewest rounds an action that takes several rounds takes (design/ACTIONS.md "How Long an Action
    /// Takes": one round is a full round, its own setting).</summary>
    public const int MinMultiRoundActionRounds = 2;

    /// <summary>
    /// The lowest base value a player can give an attribute during creation (10 + 4dF rolls 6-14).
    /// </summary>
    public const int MinAttributeBase = 6;

    /// <summary>The highest base value a player can give an attribute during creation.</summary>
    public const int MaxAttributeBase = 14;

    /// <summary>
    /// The lowest base value any attribute can have, for any character (the GM's NPCs and templates
    /// too, who may go outside the creation range).
    /// </summary>
    public const int LowestAttributeBase = 1;

    /// <summary>The lowest level a skill can have (0: unlearned).</summary>
    public const int MinSkillLevel = 0;

    /// <summary>The highest level a skill can be raised to with XP (SKILL_PROGRESSION.md).</summary>
    public const int MaxSkillLevel = 10;

    /// <summary>The XP difficulty (1-14) used for a skill whose definition wasn't loaded.</summary>
    public const int DefaultSkillDifficulty = 5;

    /// <summary>How far a melee attack reaches unless its weapon reaches farther, as a range value: Range 1, 1 m between
    /// the two sides' edges (COMBAT_SYSTEM.md "Range and Distance"); an unarmed attack and a medical action always reach
    /// this far (stage 17, `Combat.MeleeReach`).</summary>
    public const int MeleeReach = 1;

    /// <summary>The longest reach a melee weapon can have: Range 2, 4 m ("extended melee": polearms and spears; Rocky
    /// 2026-12-08, design/BATTLE_MAP.md "Decisions on #293").</summary>
    public const int MaxMeleeReach = 2;

    /// <summary>Slack on a reach's meters (edge to edge): a target 1.25 m away is within Range 1 (the battle map's
    /// `MapQueries.InReach`).</summary>
    public const double MeleeReachToleranceMeters = 0.25;

    /// <summary>How far a prone character crawls in a combat round, in meters: its whole round's limit while it is prone
    /// (Rocky 2026-12-08, MOVEMENT.md "Prone and Crouching"; no sprint while prone).</summary>
    public const int CrawlMetersPerRound = 1;

    /// <summary>A battle map square's size when a map doesn't set one: the usual 5 ft square
    /// (design/BATTLE_MAP.md "Coordinates and scale").</summary>
    public const double DefaultMetersPerSquare = 1.5;

    /// <summary>The largest square (meters) tokens snap to the middle of (Rocky 2026-12-09): on bigger squares two
    /// neighbours' middles are too far apart for melee (Range 1 is 1 m edge to edge, 2 m squares leave 1 m between
    /// two 1 m tokens), so a token stays where it's dropped and placing several spreads them
    /// <see cref="DefaultMetersPerSquare"/> apart (`TokenLayout`).</summary>
    public const double TokenSnapMaxMetersPerSquare = 2.0;

    /// <summary>Up to this distance (meters) range doesn't make things harder to notice; past it -1 AS per
    /// doubling (GAME_RULES_SPECIFICATION.md "Noticing at Range"; the battle map's `MapNoticing`).</summary>
    public const double NoticingFreeMeters = 25;

    /// <summary>How far a Search reaches (Range 2: 4 m, edge of the searcher's token to the hidden thing; Rocky
    /// 2026-12-08, design/BATTLE_MAP.md "Decisions on #293", Noticing).</summary>
    public const double SearchMeters = 4;

    /// <summary>The lowest notice TV the GM can give a hidden thing (design/BATTLE_MAP.md "Built (stage 22)").</summary>
    public const int MinNoticeTV = 1;

    /// <summary>The highest notice TV the GM can give a hidden thing.</summary>
    public const int MaxNoticeTV = 30;

    // Light in the rules (GAME_RULES_SPECIFICATION.md "Light and Darkness" "Modifiers"; Rocky 2026-12-07;
    // the battle map's `LightRules`, design/BATTLE_MAP.md "Light in the rules (stage 16)")

    /// <summary>A ranged attack on a target in dim light (as the attacker sees it): +1 TV.</summary>
    public const int DimRangedAttackTV = 1;

    /// <summary>A melee attack on a target the attacker can't see (in the dark, only sensed): +2 TV.</summary>
    public const int UnseenMeleeAttackTV = 2;

    /// <summary>Firing blind at a spot (a ranged attack on a target the attacker can't see): +4 TV.</summary>
    public const int FiringBlindTV = 4;

    /// <summary>Noticing (and other "uses sight" checks) in dim light: -2 AS.</summary>
    public const int NoticingDimAS = -2;

    /// <summary>Noticing in the dark (sound and touch only), or what is noticed can't be seen: -4 AS.</summary>
    public const int NoticingDarkAS = -4;

    /// <summary>Fine visual work (lockpicking, first aid, repair, forgery) in dim light: -1 AS.</summary>
    public const int FineWorkDimAS = -1;

    /// <summary>Fine visual work in the dark: -4 AS (reading is impossible).</summary>
    public const int FineWorkDarkAS = -4;

    /// <summary>Stealth (hiding, sneaking) in dim light: +1 AS.</summary>
    public const int StealthDimAS = 1;

    /// <summary>Stealth in the dark: +2 AS.</summary>
    public const int StealthDarkAS = 2;

    /// <summary>Stealth while carrying a lit light (or glowing), whatever the light around: -2 AS.</summary>
    public const int StealthCarryingLightAS = -2;

    // Token size: a species' size gives its characters' tokens their footprint across, in meters
    // (GAME_RULES_SPECIFICATION.md "Species Size"; Rocky 2026-12-08; the battle map's `SpeciesSizes.FootprintMeters`,
    // design/BATTLE_MAP.md "Built (stage 20)")

    /// <summary>A Tiny species' token: 0.5 m across.</summary>
    public const double TinyFootprintMeters = 0.5;

    /// <summary>A Small species' token: 0.75 m across.</summary>
    public const double SmallFootprintMeters = 0.75;

    /// <summary>A Medium species' token (and an object's, unless sized): 1 m across.</summary>
    public const double MediumFootprintMeters = 1.0;

    /// <summary>A Large species' token: 2 m across.</summary>
    public const double LargeFootprintMeters = 2.0;

    /// <summary>A Huge species' token: 3 m across.</summary>
    public const double HugeFootprintMeters = 3.0;

    // Sockets (design/POWERS.md "Built (stage 4)")

    /// <summary>How deep sockets nest (a gem in a mount in a sword): a chain longer than this is a loop.</summary>
    public const int MaxSocketDepth = 8;

    /// <summary>The most sockets an item template can have, all groups together.</summary>
    public const int MaxSocketsPerItem = 20;
}
