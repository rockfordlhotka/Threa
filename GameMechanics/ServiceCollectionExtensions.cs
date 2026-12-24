using GameMechanics.Actions;
using GameMechanics.Batch;
using GameMechanics.Combat.Effects;
using GameMechanics.Effects;
using GameMechanics.Items;
using GameMechanics.Time;
using GameMechanics.Time.Calendars;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GameMechanics;

/// <summary>
/// Extension methods for configuring GameMechanics services.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Adds GameMechanics services to the service collection.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddGameMechanics(this IServiceCollection services)
    {
        // Register time formatting service (singleton - stateless)
        services.AddSingleton<IGameTimeFormatService, DefaultGameTimeFormatService>();

        // Register calendar systems
        services.AddSingleton<IGameCalendar, CommonCalendar>();
        services.AddSingleton<IGameCalendar, TriumvirateCalendar>();
        services.AddSingleton<IGameCalendar, StandardFantasyCalendar>();
        services.AddSingleton<IGameCalendar, ConfederateCalendar>();
        services.AddSingleton<IGameCalendar, ImperialCalendar>();
        services.AddSingleton<IGameCalendarProvider, GameCalendarProvider>();

        // Register travel calculator service
        services.AddScoped<ITravelCalculator, TravelCalculator>();

        // Register effect services
        services.AddScoped<ItemEffectService>();

        // Register attack effect service for on-hit effect triggering
        services.AddScoped<AttackEffectService>();

        // Dice (thread-safe singleton; register another IDiceRoller first to override, e.g. in tests)
        services.TryAddSingleton<IDiceRoller>(_ => new RandomDiceRoller());

        // Targeted combat state changes (costs, hits, attacker aftermath)
        services.AddScoped<Combat.CombatService>();

        // Targeting interactions between attacker and defender (needs an ITimeEventPublisher,
        // e.g. from AddInMemoryMessaging)
        // ...which take the battle map's facts again as each one resolves (stage 19: moving, range, cover, light; out of
        // reach, range or sight calls it off)
        services.AddSingleton<Messaging.IExchangeResolutionCheck, Map.MapResolutionCheck>();
        services.AddSingleton<Messaging.TargetingInteractionManager>();
        services.AddSingleton<Messaging.ITargetingInteractionManager>(sp =>
            sp.GetRequiredService<Messaging.TargetingInteractionManager>());
        // ...and what their sides pay: lock-ins, refunds and the result, on the stored characters
        // (pages and agents reach it as the caller through the scoped TargetedExchange)
        services.AddSingleton<Combat.ExchangePayments>();
        services.AddScoped<Combat.TargetedExchange>();

        // Register item management service
        services.AddScoped<ItemManagementService>();
        services.AddScoped<EquipmentService>();
        // Gathering mana (design/POWERS.md "Built (stage 2b)")
        services.AddScoped<Powers.ManaGatheringService>();
        // Casting a power (design/POWERS.md "Stage 3a")
        services.AddScoped<Powers.PowerPoolPayment>();
        services.AddScoped<Powers.PowerCastResolver>();
        services.AddScoped<Powers.PowerCastStarter>();
        services.AddScoped<Powers.PowerCastingService>();
        services.AddScoped<Powers.PowerPlaces>();
        // Extended actions at a table (design/POWERS.md "Extended actions", stage 8a)
        services.AddScoped<Powers.ExtendedActionService>();
        services.AddSingleton<Powers.PowerOfferTracker>();
        services.AddScoped<Powers.PowerOfferService>();
        services.AddScoped<Powers.PowerCounterService>();
        services.AddScoped<ItemActivationService>();
        services.AddScoped<Combat.WeaponReloadService>();
        // What a full-round action does when it completes (the time system and solo play)
        services.AddScoped<Combat.FullRoundActionCompleter>();

        // Register time advancement service for server-side time processing
        services.AddScoped<TimeAdvancementService>();

        // GM time control (combat, rounds, clock) for the GM page and headless callers
        // (needs an ITimeEventPublisher and IActivityLogService, e.g. from AddInMemoryMessaging)
        services.AddScoped<TableTimeService>();
        // Each table's round timeline (phase 0 buy-backs, phases, buy-forwards) lives in memory
        services.AddSingleton<RoundPhaseTracker>();
        services.AddScoped<RoundPhaseService>();
        // The GM's calls for a roll (design/CALLED_ROLLS.md) live in memory; the service holds their rules
        services.AddSingleton<RollCalls.RollCallTracker>();
        services.AddScoped<RollCalls.RollCallService>();

        // AI agents running a table's NPCs over MCP: the table's agent key and what the agent can read
        services.AddScoped<Agents.TableAgentKeyService>();
        services.AddScoped<Agents.NpcAgentView>();
        // NPC agents' proposed actions wait in memory for the GM's approval
        services.AddSingleton<Agents.NpcProposalQueue>();
        // An attack (or power attack) whose tool returned at lock-in (finding 1): the tracker keeps the
        // finished exchange until the watcher reports its result once through wait_for_npc_turn
        services.AddSingleton<Agents.NpcExchangeTracker>();
        services.AddScoped<Agents.NpcAgentActions>();
        // The plans the GM approved for NPCs live in memory; the service proposes and follows them
        services.AddSingleton<Agents.NpcPlanBook>();
        services.AddScoped<Agents.NpcPlans>();
        // The GM's NPC generator: catalogs for the agent, and the approved batch of NPCs it creates
        services.AddScoped<Agents.NpcGenerator>();
        // The GM's private line to the agent, and whether it is there
        services.AddSingleton<Agents.NpcAgentDesk>();
        // ...and wait until an NPC has something to decide
        services.AddScoped<Agents.NpcTurnWatcher>();
        // Disposable dev test tables for pointing a real agent at a local server (design/NPC_AGENT_MCP.md
        // "Trying a real agent locally"); the web app exposes them as development-only endpoints
        services.AddScoped<Agents.DevTestTableService>();
        // An NPC's disposition can change in play (design/NPC_DISPOSITION.md): the GM's command and
        // an approved agent proposal change it through this service, which saves it, tells the table's
        // log and wakes the watcher above through the notifier
        services.AddScoped<GamePlay.NpcDispositionService>();
        services.AddSingleton<Agents.NpcDispositionNotifier>();

        // Battle map images: upload checks and the authorized image endpoint's reads
        services.AddScoped<Map.MapImageService>();
        // ...and Universal VTT imports into the GM's maps
        services.AddScoped<Map.MapImportService>();
        // ...and what the table's active scene says about an attack: distance, range, sight, cover
        services.AddScoped<Map.MapQueries>();
        services.AddScoped<Map.BlindAttacks>();
        services.AddScoped<Map.MapSearch>();
        // ...and what the party sees on a scene (vision, fog, exploration; cached per scene in memory)
        services.AddSingleton<Map.SceneVisionCache>();
        services.AddScoped<Map.SceneVisibility>();
        // ...and what an NPC agent's NPC sees and the way it would move (stage 10)
        services.AddScoped<Map.NpcMapQueries>();
        // ...and region triggers: firing them (moves, round ends), and the GM's prompts waiting per table
        services.AddScoped<Map.SceneTriggers>();
        services.AddSingleton<Map.TriggerPromptQueue>();
        // ...and the map effects of what happens at the table (stage 11: a resolved exchange's shot)
        services.AddScoped<Map.MapEffectPublisher>();
        // ...and stored portraits (stage 23): a character's portrait from another site, downloaded safely
        // once and stored as a map image, in the background
        services.AddSingleton(_ => new Map.PortraitFetcher());
        services.AddScoped<Map.PortraitStore>();
        services.AddSingleton<Map.PortraitDownloadQueue>();
        services.AddSingleton<Map.IPortraitDownloads>(sp => sp.GetRequiredService<Map.PortraitDownloadQueue>());

        // Register batch action service for multi-character operations (damage/healing, visibility, dismiss)
        services.AddScoped<BatchActionService>();

        return services;
    }
}
