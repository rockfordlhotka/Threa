using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Threa.Dal.Dto;

namespace GameMechanics.Effects.Behaviors;

/// <summary>
/// Behavior for Concentration effects (magazine reloading, rituals, etc.).
/// Progress is tracked per round, and the effect can be interrupted.
/// </summary>
public class ConcentrationBehavior : IEffectBehavior
{
    public const string MagazineReloadName = "Reloading Magazine";

    public EffectType EffectType => EffectType.Concentration;

    public EffectAddResult OnAdding(EffectRecord effect, CharacterEdit character)
    {
        // Only one concentration effect at a time
        foreach (var existing in character.Effects)
        {
            if (existing.EffectType == EffectType.Concentration)
            {
                return EffectAddResult.Reject("Already concentrating on another action");
            }
        }
        return EffectAddResult.AddNormally();
    }

    public void OnApply(EffectRecord effect, CharacterEdit character)
    {
        // Nothing special on initial application
    }

    public EffectTickResult OnTick(EffectRecord effect, CharacterEdit character)
    {
        var state = ConcentrationState.FromJson(effect.BehaviorState);
        if (state == null)
            return EffectTickResult.ExpireEarly("Invalid concentration state");

        // Gathering mana brings it in a minute at a time (design/POWERS.md "Built (stage 2b)")
        if (state.ConcentrationType == Powers.ManaGathering.ConcentrationType)
            return Powers.ManaGathering.Tick(effect, character, state);

        // Handle casting-time concentration types (MagazineReload, SpellCasting, RitualPreparation)
        if (IsCastingTimeConcentration(state.ConcentrationType))
        {
            return TickCastingTime(effect, character, state);
        }

        // Handle sustained concentration types (SustainedSpell, SustainedAbility, MentalControl)
        if (IsSustainedConcentration(state.ConcentrationType))
        {
            return TickSustainedConcentration(effect, character, state);
        }

        // Unknown concentration type, just continue
        return EffectTickResult.Continue();
    }

    /// <summary>
    /// Checks if the concentration type is a casting-time type (has finite duration).
    /// This includes both pre-use (deferred action) and post-use (maintenance) skill concentration.
    /// </summary>
    private static bool IsCastingTimeConcentration(string? concentrationType)
    {
        return concentrationType == "MagazineReload"
            || concentrationType == "SpellCasting"
            || concentrationType == "RitualPreparation"
            || concentrationType == "AmmoContainerReload"
            || concentrationType == "AmmoContainerUnload"
            || concentrationType == "WeaponUnload"
            || concentrationType == "MedicalHealing"
            || concentrationType == "PreUseSkill"
            || concentrationType == "PostUseSkill"
            || concentrationType == Powers.ManaGathering.ConcentrationType
            || concentrationType == Combat.FullRoundActions.ConcentrationType;
    }

    /// <summary>
    /// Checks if the concentration type is a sustained type (maintains active effect indefinitely).
    /// </summary>
    private static bool IsSustainedConcentration(string? concentrationType)
    {
        return concentrationType == "SustainedSpell"
            || concentrationType == "SustainedAbility"
            || concentrationType == "MentalControl"
            // An extended action's concentration (design/POWERS.md "Extended actions", stage 8a): sustained, no drain
            || concentrationType == Powers.ExtendedActions.ConcentrationType;
    }

    /// <summary>
    /// Applies FAT/VIT drain to the character for sustained concentration.
    /// </summary>
    /// <param name="character">The character concentrating</param>
    /// <param name="state">The concentration state with drain values</param>
    /// <returns>True if character can continue, false if exhausted</returns>
    private static bool ApplyDrain(CharacterEdit character, ConcentrationState state)
    {
        // Apply FAT drain
        if (state.FatDrainPerRound > 0)
        {
            character.Fatigue.PendingDamage += state.FatDrainPerRound;
        }

        // Apply VIT drain
        if (state.VitDrainPerRound > 0)
        {
            character.Vitality.PendingDamage += state.VitDrainPerRound;
        }

        // Check if character is exhausted
        // Current Value minus pending damage equals effective pool
        // Exhausted when effective pool <= 0
        int effectiveFat = character.Fatigue.Value - character.Fatigue.PendingDamage;
        int effectiveVit = character.Vitality.Value - character.Vitality.PendingDamage;

        bool fatigueExhausted = effectiveFat <= 0;
        bool vitalityExhausted = effectiveVit <= 0;

        return !(fatigueExhausted || vitalityExhausted);
    }

    /// <summary>
    /// Handles OnTick for sustained concentration types.
    /// Applies FAT/VIT drain and expires early if character is exhausted.
    /// </summary>
    private EffectTickResult TickSustainedConcentration(EffectRecord effect, CharacterEdit character, ConcentrationState state)
    {
        // Apply drain
        bool canContinue = ApplyDrain(character, state);

        if (!canContinue)
        {
            // Character is exhausted, concentration breaks
            string message = $"Too exhausted to maintain {state.SpellName ?? "concentration"}";
            return EffectTickResult.ExpireEarly(message);
        }

        // Update description with drain info
        var drainParts = new List<string>();
        if (state.FatDrainPerRound > 0)
            drainParts.Add($"{state.FatDrainPerRound} FAT");
        if (state.VitDrainPerRound > 0)
            drainParts.Add($"{state.VitDrainPerRound} VIT");

        string drainDesc = drainParts.Count > 0 ? $" ({string.Join(" + ", drainParts)}/round)" : "";
        effect.Description = $"Sustaining {state.SpellName ?? "effect"}{drainDesc}";

        return EffectTickResult.Continue();
    }

    /// <summary>
    /// A sustained concentration ended (broken, dropped, removed or run out): its linked effects
    /// on its targets are to go. The caster can't reach its targets, so it records the removal
    /// (<see cref="CharacterEdit.PendingLinkedEffectRemovals"/>, saved with the character, so it
    /// survives whatever ended it) for <see cref="LinkedEffectCleanup"/>: the time system carries
    /// it out at the next advance, the GM's effect removal at once. Targets are linked by the
    /// state's <see cref="ConcentrationState.LinkedEffectIds"/> or by their effects'
    /// <see cref="EffectRecord.SourceEffectId"/> (this effect's id).
    /// </summary>
    private static void PrepareLinkedEffectRemoval(EffectRecord effect, CharacterEdit character, ConcentrationState state)
    {
        character.AddPendingLinkedEffectRemoval(new LinkedEffectRemoval
        {
            ConcentrationEffectId = effect.Id,
            LinkedEffectIds = state.LinkedEffectIds ?? new List<Guid>(),
            Name = state.SpellName
        });

        if (state.LinkedEffectIds == null || state.LinkedEffectIds.Count == 0)
            return;

        // The message for the log (the removal itself is the pending record above)
        character.LastConcentrationResult = new ConcentrationCompletionResult
        {
            ActionType = "SustainedBreak",
            Payload = JsonSerializer.Serialize(new
            {
                ConcentrationEffectId = effect.Id,
                LinkedEffectIds = state.LinkedEffectIds,
                SpellName = state.SpellName
            }),
            Message = $"{state.SpellName ?? "Sustained effect"} ended",
            Success = false  // Indicates concentration was broken, not completed
        };
    }

    /// <summary>
    /// Handles OnTick for casting-time concentration types.
    /// Increments progress, updates description, and expires early when complete.
    /// </summary>
    private EffectTickResult TickCastingTime(EffectRecord effect, CharacterEdit character, ConcentrationState state)
    {
        // Increment progress by RoundsPerTick (minimum 1)
        state.CurrentProgress += Math.Max(1, state.RoundsPerTick);

        // Update description with progress
        effect.Description = GetProgressDescription(state);

        // Check if complete
        if (state.TotalRequired > 0 && state.CurrentProgress >= state.TotalRequired)
        {
            // Serialize updated state before expiration
            effect.BehaviorState = state.Serialize();
            // Use CompleteEarly to trigger OnExpire (which executes deferred action)
            return EffectTickResult.CompleteEarly(state.CompletionMessage ?? $"{state.ConcentrationType} complete!");
        }

        // Not complete yet, save state and continue
        effect.BehaviorState = state.Serialize();
        return EffectTickResult.Continue();
    }

    /// <summary>
    /// Gets a progress description string based on concentration type.
    /// </summary>
    public static string GetProgressDescription(ConcentrationState state)
    {
        // A full-round action says how long it takes: "Rest: until the end of the round"
        if (Combat.FullRoundActions.From(state) is { } fullRound)
            return Combat.FullRoundActions.Describe(fullRound);
        return state.ConcentrationType switch
        {
            "MagazineReload" => $"Loading magazine: {state.CurrentProgress}/{state.TotalRequired} rounds",
            "SpellCasting" => $"Casting spell: {state.CurrentProgress}/{state.TotalRequired} rounds",
            "RitualPreparation" => $"Preparing ritual: {state.CurrentProgress}/{state.TotalRequired} rounds",
            "AmmoContainerReload" => $"Loading ammo: {state.CurrentProgress}/{state.TotalRequired} rounds",
            "AmmoContainerUnload" => $"Unloading ammo: {state.CurrentProgress}/{state.TotalRequired} rounds",
            "MedicalHealing" => $"Treating patient: {state.CurrentProgress}/{state.TotalRequired} rounds",
            "PreUseSkill" => $"Concentrating on skill: {state.CurrentProgress}/{state.TotalRequired} rounds",
            "PostUseSkill" => $"Maintaining concentration: {state.CurrentProgress}/{state.TotalRequired} rounds",
            _ => $"Concentrating: {state.CurrentProgress}/{state.TotalRequired} rounds"
        };
    }

    public void OnExpire(EffectRecord effect, CharacterEdit character)
    {
        var state = ConcentrationState.FromJson(effect.BehaviorState);
        if (state == null)
            return;

        // A sustained concentration given a duration that ran out ends its linked effects too
        if (IsSustainedConcentration(state.ConcentrationType))
        {
            PrepareLinkedEffectRemoval(effect, character, state);
            return;
        }

        // For PostUseSkill, handle normal completion (linked effects removed, no debuff)
        if (state.ConcentrationType == "PostUseSkill")
        {
            HandlePostUseSkillCompletion(effect, character, state);
            return;
        }

        // For other casting-time concentration, execute the deferred action
        if (IsCastingTimeConcentration(state.ConcentrationType) && !string.IsNullOrEmpty(state.DeferredActionType))
        {
            ExecuteDeferredAction(character, state);
        }
    }

    /// <summary>
    /// Executes the deferred action stored in the concentration state.
    /// Called when concentration completes normally (OnExpire).
    /// </summary>
    private void ExecuteDeferredAction(CharacterEdit character, ConcentrationState state)
    {
        switch (state.DeferredActionType)
        {
            case "MagazineReload":
                ExecuteMagazineReload(character, state);
                break;
            case "SpellCast":
                ExecuteSpellCast(character, state);
                break;
            case "AmmoContainerReload":
                ExecuteAmmoContainerReload(character, state);
                break;
            case "AmmoContainerUnload":
                ExecuteAmmoContainerUnload(character, state);
                break;
            case "WeaponUnload":
                ExecuteWeaponUnload(character, state);
                break;
            case "MedicalHealing":
                ExecuteMedicalHealing(character, state);
                break;
            case "SkillUse":
                ExecuteSkillUse(character, state);
                break;
            case Combat.FullRoundActions.ConcentrationType:
                ExecuteFullRoundAction(character, state);
                break;
            case Powers.ManaGathering.ConcentrationType:
                // The mana came in as it ticked: only the log line is left
                var gathering = Powers.ManaGatheringPayload.FromJson(state.DeferredActionPayload);
                character.LastConcentrationResult = new ConcentrationCompletionResult
                {
                    ActionType = Powers.ManaGathering.ConcentrationType,
                    Payload = state.DeferredActionPayload,
                    Message = gathering != null
                        ? Powers.ManaGathering.CompletionMessage(character, gathering)
                        : $"{character.Name} finishes gathering mana.",
                    Success = true
                };
                break;
        }
    }

    /// <summary>
    /// A full-round action completed at the end of its last round (<see cref="Combat.FullRoundActions"/>):
    /// a rest's FAT recovery goes into the pending pool here, inside the effects' end of round and before
    /// the pools are applied, so it lands this round. The result tells the time system (its log line).
    /// The AP it held comes back with the round's (<see cref="ActionPoints.EndOfRound"/>).
    /// </summary>
    private static void ExecuteFullRoundAction(CharacterEdit character, ConcentrationState state)
    {
        var payload = Combat.FullRoundActionPayload.FromJson(state.DeferredActionPayload);
        if (payload?.Kind == Combat.FullRoundActionKind.Rest && payload.RestPoints > 0)
            character.Fatigue.PendingHealing += payload.RestPoints;
        character.LastConcentrationResult = new ConcentrationCompletionResult
        {
            ActionType = Combat.FullRoundActions.ConcentrationType,
            Payload = state.DeferredActionPayload,
            Message = state.CompletionMessage ?? $"{character.Name}'s {payload?.Name ?? "action"} takes effect.",
            Success = true
        };
    }

    /// <summary>
    /// Handles magazine reload completion.
    /// Stores result in character.LastConcentrationResult for UI to process.
    /// </summary>
    private void ExecuteMagazineReload(CharacterEdit character, ConcentrationState state)
    {
        var payload = MagazineReloadPayload.FromJson(state.DeferredActionPayload);
        if (payload == null)
            return;

        // Store result for UI/controller to process
        character.LastConcentrationResult = new ConcentrationCompletionResult
        {
            ActionType = "MagazineReload",
            Payload = state.DeferredActionPayload,
            Message = state.CompletionMessage ?? "Magazine reloaded!",
            Success = true
        };
    }

    /// <summary>
    /// Handles spell cast completion.
    /// STUB: Full implementation pending spell system in future milestone.
    /// </summary>
    private void ExecuteSpellCast(CharacterEdit character, ConcentrationState state)
    {
        var payload = SpellCastPayload.FromJson(state.DeferredActionPayload);
        if (payload == null)
            return;

        // TODO: Spell effect creation pending spell system implementation
        // For now, just store result for UI/controller
        character.LastConcentrationResult = new ConcentrationCompletionResult
        {
            ActionType = "SpellCast",
            Payload = state.DeferredActionPayload,
            Message = state.CompletionMessage ?? "Spell cast successfully!",
            Success = true
        };
    }

    /// <summary>
    /// Handles ammo container reload completion.
    /// Stores result in character.LastConcentrationResult for UI to process.
    /// </summary>
    private void ExecuteAmmoContainerReload(CharacterEdit character, ConcentrationState state)
    {
        var payload = AmmoContainerReloadPayload.FromJson(state.DeferredActionPayload);
        if (payload == null)
            return;

        // Store result for UI/controller to process
        character.LastConcentrationResult = new ConcentrationCompletionResult
        {
            ActionType = "AmmoContainerReload",
            Payload = state.DeferredActionPayload,
            Message = state.CompletionMessage ?? "Ammo container reloaded!",
            Success = true
        };
    }

    /// <summary>
    /// Handles ammo container unload completion.
    /// Stores result in character.LastConcentrationResult for server-side processing.
    /// </summary>
    private void ExecuteAmmoContainerUnload(CharacterEdit character, ConcentrationState state)
    {
        var payload = AmmoContainerUnloadPayload.FromJson(state.DeferredActionPayload);
        if (payload == null)
            return;

        // Store result for TimeAdvancementService to process
        character.LastConcentrationResult = new ConcentrationCompletionResult
        {
            ActionType = "AmmoContainerUnload",
            Payload = state.DeferredActionPayload,
            Message = state.CompletionMessage ?? "Ammo container unloaded!",
            Success = true
        };
    }

    /// <summary>
    /// Handles weapon unload completion.
    /// Stores result in character.LastConcentrationResult for TimeAdvancementService to process.
    /// </summary>
    private void ExecuteWeaponUnload(CharacterEdit character, ConcentrationState state)
    {
        var payload = WeaponUnloadPayload.FromJson(state.DeferredActionPayload);
        if (payload == null)
            return;

        // Store result for TimeAdvancementService to process
        character.LastConcentrationResult = new ConcentrationCompletionResult
        {
            ActionType = "WeaponUnload",
            Payload = state.DeferredActionPayload,
            Message = state.CompletionMessage ?? "Weapon unloaded!",
            Success = true
        };
    }

    /// <summary>
    /// Handles medical healing completion.
    /// Stores result in character.LastConcentrationResult for TimeAdvancementService to apply healing.
    /// </summary>
    private void ExecuteMedicalHealing(CharacterEdit character, ConcentrationState state)
    {
        var payload = MedicalHealingPayload.FromJson(state.DeferredActionPayload);
        if (payload == null)
            return;

        // Store result for TimeAdvancementService to process
        character.LastConcentrationResult = new ConcentrationCompletionResult
        {
            ActionType = "MedicalHealing",
            Payload = state.DeferredActionPayload,
            Message = state.CompletionMessage ?? "Treatment complete!",
            Success = true
        };
    }

    /// <summary>
    /// Handles skill use completion after pre-use concentration.
    /// Stores result in character.LastConcentrationResult: the time system rolls the skill
    /// (<see cref="Combat.CombatService.CompletePreUseSkill"/>).
    /// </summary>
    private void ExecuteSkillUse(CharacterEdit character, ConcentrationState state)
    {
        // Set even when the payload can't be read: the time system then tells the GM it wasn't rolled
        var payload = SkillUsePayload.FromJson(state.DeferredActionPayload);
        character.LastConcentrationResult = new ConcentrationCompletionResult
        {
            ActionType = "SkillUse",
            Payload = state.DeferredActionPayload,
            Message = state.CompletionMessage ?? $"Concentrated on {payload?.SkillName ?? "a skill"}: it's rolled now.",
            Success = true
        };
    }

    public void OnRemove(EffectRecord effect, CharacterEdit character)
    {
        var state = ConcentrationState.FromJson(effect.BehaviorState);
        if (state == null)
            return;

        // Handle casting-time concentration interruption
        if (IsCastingTimeConcentration(state.ConcentrationType))
        {
            // Special handling for PostUseSkill - apply penalty effect instead of normal interruption
            if (state.ConcentrationType == "PostUseSkill")
            {
                HandlePostUseSkillInterruption(effect, character, state);
            }
            else
            {
                HandleCastingTimeInterruption(character, state);
            }
        }

        // Handle sustained concentration cleanup
        if (IsSustainedConcentration(state.ConcentrationType))
        {
            PrepareLinkedEffectRemoval(effect, character, state);
        }
    }

    /// <summary>
    /// Handles interruption of casting-time concentration.
    /// Stores result with Success=false in character.LastConcentrationResult.
    /// NOTE: Does NOT execute the deferred action - the action is lost when interrupted.
    /// </summary>
    private void HandleCastingTimeInterruption(CharacterEdit character, ConcentrationState state)
    {
        var message = state.ConcentrationType == Powers.ManaGathering.ConcentrationType
            ? Powers.ManaGathering.InterruptionMessage(character.Name, Powers.ManaGatheringPayload.FromJson(state.DeferredActionPayload))
            : state.InterruptionMessage ?? $"{state.ConcentrationType ?? "Concentration"} interrupted!";

        // A full-round action spoiled in its first round: the AP it held comes back (what it cost stays
        // spent, and it doesn't happen: a spoiled rest recovers nothing)
        if (Combat.FullRoundActions.From(state) is { IsFirstRound: true })
            character.ActionPoints.ReleaseHeld();

        // A pre-use skill's concentration broken: it's never rolled, and the character's last check says so (an NPC
        // agent reads it in get_npc instead of an earlier roll)
        if (state.ConcentrationType == "PreUseSkill")
        {
            var skillName = SkillUsePayload.FromJson(state.DeferredActionPayload)?.SkillName ?? "skill";
            character.LastConcentrationCheck = $"{character.Name}'s {skillName}, concentration interrupted: not rolled.";
            character.LastConcentrationCheckAt = character.CurrentGameTimeSeconds;
        }

        character.LastConcentrationResult = new ConcentrationCompletionResult
        {
            ActionType = state.DeferredActionType ?? state.ConcentrationType ?? "Unknown",
            Payload = state.DeferredActionPayload,
            Message = message,
            Success = false
        };
    }

    /// <summary>
    /// Handles normal completion of post-use skill concentration.
    /// Linked effects are removed from targets, but no debuff is applied.
    /// </summary>
    private static void HandlePostUseSkillCompletion(EffectRecord effect, CharacterEdit character, ConcentrationState state)
    {
        var payload = SkillUsePayload.FromJson(state.DeferredActionPayload);
        RecordPostUseLinkedEffects(effect, character, payload);

        // The message for the log (the linked effects are the pending record above)
        character.LastConcentrationResult = new ConcentrationCompletionResult
        {
            ActionType = "PostUseSkillEnded",
            Payload = state.DeferredActionPayload,
            Message = state.CompletionMessage ?? "Concentration complete - effect ended.",
            Success = true
        };
    }

    /// <summary>
    /// Handles interruption of post-use skill concentration.
    /// Linked effects are removed from targets AND the debuff penalty is applied.
    /// </summary>
    /// <remarks>
    /// The penalty goes on the character here, where the concentration is interrupted (an action,
    /// the GM, a drop), so it's saved with the character whatever broke it: the result below isn't
    /// saved. Linked effects on targets are recorded for <see cref="LinkedEffectCleanup"/>.
    /// </remarks>
    private static void HandlePostUseSkillInterruption(EffectRecord effect, CharacterEdit character, ConcentrationState state)
    {
        var payload = SkillUsePayload.FromJson(state.DeferredActionPayload);
        if (payload == null)
            return;

        RecordPostUseLinkedEffects(effect, character, payload);

        // Any early end is an interruption (Rocky 2026-12-08: an action, a failed check, a drop or the
        // GM's removal alike); only the GM can waive it (EffectList.RemoveEffect's interruptionPenalty)
        var debuff = InterruptionPenalty(state);
        var applied = debuff != null ? character.Effects.ApplyConcentrationInterruption(payload.SkillName, debuff) : null;

        // Build the message
        var message = state.InterruptionMessage ?? "Concentration interrupted!";
        if (applied != null)
            message += $" {applied.Name} applied.";

        // The message for the log
        character.LastConcentrationResult = new ConcentrationCompletionResult
        {
            ActionType = "PostUseSkillInterrupted",
            Payload = state.DeferredActionPayload,
            Message = message,
            Success = false
        };
    }

    /// <summary>
    /// The penalty ending a concentration early gives: a post-use skill concentration's configured
    /// debuff (else the older plain -1 for <see cref="SkillUsePayload.InterruptionPenaltyRounds"/>),
    /// or null when there is none (another kind of concentration, or 0 rounds). The screens that end
    /// one warn with it (<see cref="DescribePenalty"/>).
    /// </summary>
    public static InterruptionDebuffConfig? InterruptionPenalty(ConcentrationState? state)
    {
        if (state?.ConcentrationType != "PostUseSkill")
            return null;
        var payload = SkillUsePayload.FromJson(state.DeferredActionPayload);
        if (payload == null)
            return null;
        var debuff = payload.InterruptionDebuff
            ?? (payload.InterruptionPenaltyRounds > 0
                ? new InterruptionDebuffConfig
                {
                    Name = $"{payload.SkillName} Concentration Broken",
                    Description = $"Concentration on {payload.SkillName} was interrupted. -1 to all ability scores.",
                    DurationRounds = payload.InterruptionPenaltyRounds,
                    GlobalAsPenalty = -1
                }
                : null);
        return debuff is { DurationRounds: > 0 } ? debuff : null;
    }

    /// <summary>The penalty removing <paramref name="effect"/> early gives (<see cref="InterruptionPenalty(ConcentrationState?)"/>), or null.</summary>
    public static InterruptionDebuffConfig? InterruptionPenalty(EffectRecord effect) =>
        effect.EffectType == EffectType.Concentration ? InterruptionPenalty(ConcentrationState.FromJson(effect.BehaviorState)) : null;

    /// <summary>The penalty in words, for a warning: "Lockpicking Concentration Broken: -1 to all ability scores for 2 rounds".</summary>
    public static string DescribePenalty(InterruptionDebuffConfig penalty)
    {
        var parts = new List<string>();
        if (penalty.GlobalAsPenalty != 0)
            parts.Add($"{penalty.GlobalAsPenalty:+0;-0} to all ability scores");
        if (penalty.SkillPenalties is { Count: > 0 } skills)
            parts.AddRange(skills.Select(s => $"{s.Value:+0;-0} {s.Key}"));
        if (penalty.AttributePenalties is { Count: > 0 } attributes)
            parts.AddRange(attributes.Select(a => $"{a.Value:+0;-0} {a.Key}"));
        var what = parts.Count > 0 ? $": {string.Join(", ", parts)}" : "";
        return $"{penalty.Name}{what} for {penalty.DurationRounds} round{(penalty.DurationRounds == 1 ? "" : "s")}";
    }

    /// <summary>
    /// A post-use concentration ended (completed or interrupted): the effects it kept on its
    /// targets (<see cref="SkillUsePayload.LinkedEffects"/>) are recorded on the character for
    /// <see cref="LinkedEffectCleanup"/>, as a sustained concentration's are.
    /// </summary>
    private static void RecordPostUseLinkedEffects(EffectRecord effect, CharacterEdit character, SkillUsePayload? payload)
    {
        if (payload?.LinkedEffects is not { Count: > 0 } linked)
            return;
        character.AddPendingLinkedEffectRemoval(new LinkedEffectRemoval
        {
            ConcentrationEffectId = effect.Id,
            LinkedEffectIds = linked.Select(l => l.EffectId).ToList(),
            Name = payload.SkillName
        });
    }

    public IEnumerable<EffectModifier> GetAttributeModifiers(EffectRecord effect, string attributeName, int baseValue)
    {
        return [];
    }

    public IEnumerable<EffectModifier> GetAbilityScoreModifiers(EffectRecord effect, string skillName, string attributeName, int currentAS)
    {
        // Concentrating on reloading reduces combat effectiveness
        if (effect.Name == MagazineReloadName)
        {
            if (skillName.Contains("Attack", StringComparison.OrdinalIgnoreCase) ||
                skillName.Contains("Ranged", StringComparison.OrdinalIgnoreCase))
            {
                return [new EffectModifier { Description = "Concentrating on reload", Value = -2 }];
            }
        }
        return [];
    }

    public IEnumerable<EffectModifier> GetSuccessValueModifiers(EffectRecord effect, string actionType, int currentSV)
    {
        return [];
    }

    /// <summary>
    /// Checks if the character is concentrating.
    /// </summary>
    /// <remarks>
    /// While concentrating, a character cannot use most skills without breaking concentration.
    /// Exception: The Drive skill (VIT to FAT conversion) is allowed while concentrating,
    /// as this represents the character pushing through exhaustion to maintain focus.
    /// The UI layer (TabPlaySkills.razor) enforces this exception.
    /// </remarks>
    public static bool IsConcentrating(CharacterEdit character)
    {
        foreach (var effect in character.Effects)
        {
            if (effect.EffectType == EffectType.Concentration)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Checks if the character is reloading a magazine.
    /// </summary>
    public static bool IsReloadingMagazine(CharacterEdit character)
    {
        foreach (var effect in character.Effects)
        {
            if (effect.EffectType == EffectType.Concentration && effect.Name == MagazineReloadName)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Gets the current reload progress.
    /// </summary>
    public static (int current, int total)? GetReloadProgress(CharacterEdit character)
    {
        foreach (var effect in character.Effects)
        {
            if (effect.EffectType == EffectType.Concentration && effect.Name == MagazineReloadName)
            {
                var state = ConcentrationState.FromJson(effect.BehaviorState);
                if (state != null)
                    return (state.CurrentProgress, state.TotalRequired);
            }
        }
        return null;
    }

    /// <summary>
    /// Breaks concentration, removing the effect.
    /// </summary>
    public static void BreakConcentration(CharacterEdit character, string reason = "Action interrupted")
    {
        var toRemove = new List<EffectRecord>();
        foreach (var effect in character.Effects)
        {
            if (effect.EffectType == EffectType.Concentration)
                toRemove.Add(effect);
        }

        foreach (var effect in toRemove)
        {
            character.Effects.RemoveEffect(effect.Id);
        }
    }

    /// <summary>
    /// Creates state for weapon reload concentration.
    /// Used when loading individual rounds from loose ammo or magazines.
    /// </summary>
    /// <param name="weaponItemId">The weapon CharacterItem ID being reloaded</param>
    /// <param name="ammoSourceItemId">The magazine/ammo source CharacterItem ID</param>
    /// <param name="roundsToLoad">Number of rounds to load when complete</param>
    /// <param name="isLooseAmmo">True if source is loose ammo stack, false if magazine</param>
    /// <param name="ammoType">The type of ammo being loaded (optional)</param>
    /// <param name="weaponName">Display name of the weapon (optional)</param>
    /// <returns>Serialized ConcentrationState JSON</returns>
    public static string CreateWeaponReloadState(
        Guid weaponItemId,
        Guid ammoSourceItemId,
        int roundsToLoad,
        bool isLooseAmmo,
        string? ammoType = null,
        string? weaponName = null)
    {
        // Magazine swap is always 1 round; loose ammo rate: 3 rounds per game round (1 round per second)
        int totalRounds = isLooseAmmo ? (int)Math.Ceiling(roundsToLoad / 3.0) : 1;

        var payload = new MagazineReloadPayload
        {
            WeaponItemId = weaponItemId,
            MagazineItemId = ammoSourceItemId,
            RoundsToLoad = roundsToLoad,
            IsLooseAmmo = isLooseAmmo,
            AmmoType = ammoType
        };

        string displayName = weaponName ?? "weapon";
        string sourceDesc = isLooseAmmo ? "rounds" : "magazine";

        return new ConcentrationState
        {
            ConcentrationType = "MagazineReload",
            TotalRequired = totalRounds,
            CurrentProgress = 0,
            RoundsPerTick = 1,
            TargetItemId = ammoSourceItemId,
            SourceItemId = weaponItemId,
            DeferredActionType = "MagazineReload",
            DeferredActionPayload = payload.Serialize(),
            CompletionMessage = $"{displayName} loaded with {roundsToLoad} {sourceDesc}!",
            InterruptionMessage = "Reload interrupted!"
        }.Serialize();
    }

    /// <summary>
    /// Creates state for magazine reload concentration.
    /// </summary>
    /// <param name="weaponItemId">The weapon CharacterItem ID being reloaded</param>
    /// <param name="magazineItemId">The magazine/ammo source CharacterItem ID</param>
    /// <param name="roundsToLoad">Number of rounds to load when complete</param>
    /// <param name="totalRounds">Number of concentration rounds required (default 3)</param>
    /// <returns>Serialized ConcentrationState JSON</returns>
    [Obsolete("Use CreateWeaponReloadState instead")]
    public static string CreateMagazineReloadState(
        Guid weaponItemId,
        Guid magazineItemId,
        int roundsToLoad,
        int totalRounds = 3)
    {
        var payload = new MagazineReloadPayload
        {
            WeaponItemId = weaponItemId,
            MagazineItemId = magazineItemId,
            RoundsToLoad = roundsToLoad,
            IsLooseAmmo = false
        };

        return new ConcentrationState
        {
            ConcentrationType = "MagazineReload",
            TotalRequired = totalRounds,
            CurrentProgress = 0,
            RoundsPerTick = 1,
            TargetItemId = magazineItemId,
            SourceItemId = weaponItemId,
            DeferredActionType = "MagazineReload",
            DeferredActionPayload = payload.Serialize(),
            CompletionMessage = $"Magazine loaded with {roundsToLoad} rounds!",
            InterruptionMessage = "Reload interrupted!"
        }.Serialize();
    }

    /// <summary>
    /// Creates state for spell casting concentration.
    /// STUB: Full implementation pending spell system in future milestone.
    /// </summary>
    /// <param name="spellId">The spell ID to cast</param>
    /// <param name="targetId">Target character ID (if single-target spell)</param>
    /// <param name="castingRounds">Number of rounds required to cast</param>
    /// <param name="spellName">Display name of the spell</param>
    /// <returns>Serialized ConcentrationState JSON</returns>
    public static string CreateSpellCastingState(
        int spellId,
        Guid? targetId,
        int castingRounds,
        string spellName)
    {
        var payload = new SpellCastPayload
        {
            SpellId = spellId,
            TargetId = targetId
        };

        return new ConcentrationState
        {
            ConcentrationType = "SpellCasting",
            TotalRequired = castingRounds,
            CurrentProgress = 0,
            RoundsPerTick = 1,
            DeferredActionType = "SpellCast",
            DeferredActionPayload = payload.Serialize(),
            CompletionMessage = $"{spellName} cast successfully!",
            InterruptionMessage = $"{spellName} interrupted!"
        }.Serialize();
    }

    /// <summary>
    /// Creates state for sustained spell concentration.
    /// </summary>
    /// <param name="spellName">Display name of the sustained spell</param>
    /// <param name="linkedEffectIds">Effect IDs on target characters (can be empty, added later)</param>
    /// <param name="fatDrainPerRound">FAT cost per round (default 1)</param>
    /// <param name="vitDrainPerRound">VIT cost per round (default 0)</param>
    /// <param name="casterId">The character ID of the caster</param>
    /// <returns>Serialized ConcentrationState JSON</returns>
    public static string CreateSustainedConcentrationState(
        string spellName,
        List<Guid>? linkedEffectIds = null,
        int fatDrainPerRound = 1,
        int vitDrainPerRound = 0,
        Guid? casterId = null)
    {
        return new ConcentrationState
        {
            ConcentrationType = "SustainedSpell",
            SpellName = spellName,
            LinkedEffectIds = linkedEffectIds ?? new List<Guid>(),
            FatDrainPerRound = fatDrainPerRound,
            VitDrainPerRound = vitDrainPerRound,
            SourceCasterId = casterId,
            // No fixed duration - sustained until dropped or broken
            TotalRequired = 0,
            CurrentProgress = 0
        }.Serialize();
    }

    /// <summary>
    /// Creates state for ammo container reload concentration.
    /// Rate: 3 rounds per game round (1 round per second).
    /// </summary>
    /// <param name="containerId">The ammo container CharacterItem ID being loaded</param>
    /// <param name="sourceItemId">The loose ammo source CharacterItem ID</param>
    /// <param name="roundsToLoad">Number of rounds to load when complete</param>
    /// <param name="containerName">Display name of the container</param>
    /// <param name="ammoType">Type of ammo being loaded (optional)</param>
    /// <returns>Serialized ConcentrationState JSON</returns>
    public static string CreateAmmoContainerReloadState(
        Guid containerId,
        Guid sourceItemId,
        int roundsToLoad,
        string containerName,
        string? ammoType = null)
    {
        // Rate: 3 rounds per game round (1 round per second)
        int totalRounds = (int)Math.Ceiling(roundsToLoad / 3.0);

        var payload = new AmmoContainerReloadPayload
        {
            ContainerId = containerId,
            SourceItemId = sourceItemId,
            RoundsToLoad = roundsToLoad,
            AmmoType = ammoType,
            ContainerName = containerName
        };

        return new ConcentrationState
        {
            ConcentrationType = "AmmoContainerReload",
            TotalRequired = totalRounds,
            CurrentProgress = 0,
            RoundsPerTick = 1,
            TargetItemId = containerId,
            SourceItemId = sourceItemId,
            DeferredActionType = "AmmoContainerReload",
            DeferredActionPayload = payload.Serialize(),
            CompletionMessage = $"{containerName} loaded with {roundsToLoad} rounds!",
            InterruptionMessage = "Reload interrupted!"
        }.Serialize();
    }

    /// <summary>
    /// Creates state for ammo container unload concentration.
    /// Used when unloading individual rounds from a magazine/container back to loose ammo.
    /// Rate: 3 rounds per game round (1 round per second).
    /// </summary>
    /// <param name="containerId">The ammo container CharacterItem ID being unloaded</param>
    /// <param name="characterId">The character ID who owns the container</param>
    /// <param name="roundsToUnload">Number of rounds to unload when complete</param>
    /// <param name="containerName">Display name of the container</param>
    /// <param name="ammoType">Type of ammo being unloaded (optional)</param>
    /// <returns>Serialized ConcentrationState JSON</returns>
    public static string CreateAmmoContainerUnloadState(
        Guid containerId,
        int characterId,
        int roundsToUnload,
        string containerName,
        string? ammoType = null)
    {
        // Unload rate: 6 rounds per game round (2 rounds per second) - half the time of loading
        int totalRounds = (int)Math.Ceiling(roundsToUnload / 6.0);

        var payload = new AmmoContainerUnloadPayload
        {
            ContainerId = containerId,
            CharacterId = characterId,
            RoundsToUnload = roundsToUnload,
            AmmoType = ammoType,
            ContainerName = containerName
        };

        return new ConcentrationState
        {
            ConcentrationType = "AmmoContainerUnload",
            TotalRequired = totalRounds,
            CurrentProgress = 0,
            RoundsPerTick = 1,
            TargetItemId = containerId,
            DeferredActionType = "AmmoContainerUnload",
            DeferredActionPayload = payload.Serialize(),
            CompletionMessage = $"{containerName} unloaded - {roundsToUnload} rounds returned to inventory!",
            InterruptionMessage = "Unload interrupted!"
        }.Serialize();
    }

    /// <summary>
    /// Creates state for weapon unload concentration.
    /// Used when unloading individual rounds from a weapon back to loose ammo in inventory.
    /// Unload rate: 6 rounds per game round (2 rounds per second) - half the time of loading.
    /// </summary>
    /// <param name="weaponItemId">The weapon CharacterItem ID being unloaded</param>
    /// <param name="characterId">The character ID who owns the weapon</param>
    /// <param name="roundsToUnload">Number of rounds to unload when complete</param>
    /// <param name="weaponName">Display name of the weapon</param>
    /// <param name="ammoType">Type of ammo being unloaded (optional)</param>
    /// <returns>Serialized ConcentrationState JSON</returns>
    public static string CreateWeaponUnloadState(
        Guid weaponItemId,
        int characterId,
        int roundsToUnload,
        string weaponName,
        string? ammoType = null)
    {
        // Unload rate: 6 rounds per game round (2 rounds per second) - half the time of loading
        int totalRounds = (int)Math.Ceiling(roundsToUnload / 6.0);

        var payload = new WeaponUnloadPayload
        {
            WeaponItemId = weaponItemId,
            CharacterId = characterId,
            RoundsToUnload = roundsToUnload,
            AmmoType = ammoType,
            WeaponName = weaponName
        };

        return new ConcentrationState
        {
            ConcentrationType = "WeaponUnload",
            TotalRequired = totalRounds,
            CurrentProgress = 0,
            RoundsPerTick = 1,
            TargetItemId = weaponItemId,
            DeferredActionType = "WeaponUnload",
            DeferredActionPayload = payload.Serialize(),
            CompletionMessage = $"{weaponName} unloaded - {roundsToUnload} rounds returned to inventory!",
            InterruptionMessage = "Unload interrupted!"
        }.Serialize();
    }

    /// <summary>
    /// Creates state for medical healing concentration.
    /// The skill check has already been rolled; this stores the result for when treatment completes.
    /// </summary>
    /// <param name="targetCharacterId">The character ID receiving healing</param>
    /// <param name="targetName">Display name of the target</param>
    /// <param name="healerCharacterId">The character ID performing the healing</param>
    /// <param name="healerName">Display name of the healer</param>
    /// <param name="skillName">Name of the medical skill (First-Aid, Nursing, Doctor)</param>
    /// <param name="successValue">The SV from the skill check (determines healing amount)</param>
    /// <param name="concentrationRounds">Number of rounds to complete treatment</param>
    /// <returns>Serialized ConcentrationState JSON</returns>
    public static string CreateMedicalHealingState(
        int targetCharacterId,
        string targetName,
        int healerCharacterId,
        string healerName,
        string skillName,
        int successValue,
        int concentrationRounds)
    {
        var payload = new MedicalHealingPayload
        {
            TargetCharacterId = targetCharacterId,
            TargetName = targetName,
            HealerCharacterId = healerCharacterId,
            HealerName = healerName,
            SkillName = skillName,
            SuccessValue = successValue
        };

        // Get healing amount from result tables for display in completion message
        var healingResult = GameMechanics.Actions.ResultTables.GetResult(successValue, Threa.Dal.Dto.ResultTableType.Healing);
        int healingAmount = healingResult.IsSuccess ? healingResult.EffectValue : 0;

        string completionMessage = healingAmount > 0
            ? $"{healerName} completes {skillName} treatment on {targetName} - heals {healingAmount} FAT/VIT!"
            : $"{healerName} completes {skillName} treatment on {targetName} - no healing (failed check)";

        return new ConcentrationState
        {
            ConcentrationType = "MedicalHealing",
            TotalRequired = concentrationRounds,
            CurrentProgress = 0,
            RoundsPerTick = 1,
            DeferredActionType = "MedicalHealing",
            DeferredActionPayload = payload.Serialize(),
            CompletionMessage = completionMessage,
            InterruptionMessage = $"{skillName} treatment interrupted!"
        }.Serialize();
    }

    /// <summary>
    /// Creates state for pre-use skill concentration: the character concentrates first, and the skill is
    /// rolled when the concentration completes (<see cref="Combat.CombatService.CompletePreUseSkill"/>, from
    /// the time system), with what the roll needs carried in the payload.
    /// </summary>
    /// <param name="skillId">The skill ID</param>
    /// <param name="skillName">The skill name</param>
    /// <param name="concentrationRounds">Number of rounds to concentrate</param>
    /// <param name="additionalData">Optional additional context data</param>
    /// <param name="light">The light's AS modifier for the roll (stage 16), or null.</param>
    /// <param name="targetValue">The TV to roll against (null: the standard TV).</param>
    /// <param name="boost">The AS boost paid when the concentration started.</param>
    /// <param name="multipleActionPenalty">The multiple-action penalty read before that action was paid (0 or -1).</param>
    /// <returns>Serialized ConcentrationState JSON</returns>
    public static string CreatePreUseSkillState(
        string skillId,
        string skillName,
        int concentrationRounds,
        string? additionalData = null,
        Map.LightModifier? light = null,
        int? targetValue = null,
        int boost = 0,
        int multipleActionPenalty = 0)
    {
        var payload = new SkillUsePayload
        {
            SkillId = skillId,
            SkillName = skillName,
            InterruptionPenaltyRounds = 0, // No penalty for pre-use interruption
            AdditionalData = additionalData,
            // Stage 16: the light's modifier goes with the deferred roll
            LightModifier = light?.Value ?? 0,
            LightReason = light?.Reason,
            TargetValue = targetValue,
            Boost = boost,
            MultipleActionPenalty = multipleActionPenalty
        };

        return new ConcentrationState
        {
            ConcentrationType = "PreUseSkill",
            TotalRequired = concentrationRounds,
            CurrentProgress = 0,
            RoundsPerTick = 1,
            DeferredActionType = "SkillUse",
            DeferredActionPayload = payload.Serialize(),
            CompletionMessage = $"Concentrated on {skillName}: it's rolled now.",
            InterruptionMessage = $"{skillName} concentration interrupted: not rolled."
        }.Serialize();
    }

    /// <summary>
    /// Creates state for a full-round action (<see cref="Combat.FullRoundActions"/>): a casting-time
    /// concentration of <see cref="Combat.FullRoundActionPayload.Rounds"/> rounds (1 for a full round) whose
    /// deferred action is the payload, carried out when it completes at the end of its last round.
    /// </summary>
    public static string CreateFullRoundActionState(Combat.FullRoundActionPayload payload)
    {
        payload.Rounds = Math.Max(1, payload.Rounds);
        return new ConcentrationState
        {
            ConcentrationType = Combat.FullRoundActions.ConcentrationType,
            TotalRequired = payload.Rounds,
            CurrentProgress = 0,
            RoundsPerTick = 1,
            DeferredActionType = Combat.FullRoundActions.ConcentrationType,
            DeferredActionPayload = payload.Serialize(),
            InterruptionMessage = $"{payload.Name} spoiled: it doesn't happen."
        }.Serialize();
    }

    /// <summary>
    /// Creates state for post-use skill concentration.
    /// Character must maintain concentration after using the skill.
    /// While concentrating, linked effects on targets are maintained.
    /// When concentration ends (normal or interrupted), linked effects are removed.
    /// If interrupted, also applies the configured debuff penalty.
    /// </summary>
    /// <param name="skillId">The skill ID</param>
    /// <param name="skillName">The skill name</param>
    /// <param name="concentrationRounds">Number of rounds to maintain concentration</param>
    /// <param name="linkedEffects">Effects on targets maintained while concentrating</param>
    /// <param name="interruptionDebuff">Debuff configuration for interruption penalty</param>
    /// <param name="additionalData">Optional additional context data</param>
    /// <returns>Serialized ConcentrationState JSON</returns>
    public static string CreatePostUseSkillState(
        string skillId,
        string skillName,
        int concentrationRounds,
        List<LinkedEffectInfo>? linkedEffects = null,
        InterruptionDebuffConfig? interruptionDebuff = null,
        string? additionalData = null)
    {
        // Default debuff if not specified
        interruptionDebuff ??= new InterruptionDebuffConfig
        {
            Name = $"{skillName} Concentration Broken",
            Description = $"Concentration on {skillName} was interrupted.",
            DurationRounds = 3,
            GlobalAsPenalty = -1
        };

        var payload = new SkillUsePayload
        {
            SkillId = skillId,
            SkillName = skillName,
            LinkedEffects = linkedEffects,
            InterruptionDebuff = interruptionDebuff,
            AdditionalData = additionalData
        };

        return new ConcentrationState
        {
            ConcentrationType = "PostUseSkill",
            TotalRequired = concentrationRounds,
            CurrentProgress = 0,
            RoundsPerTick = 1,
            LinkedEffects = linkedEffects,
            InterruptionDebuff = interruptionDebuff,
            DeferredActionPayload = payload.Serialize(),
            CompletionMessage = $"Concentration on {skillName} complete",
            InterruptionMessage = $"{skillName} concentration interrupted!"
        }.Serialize();
    }
}

/// <summary>
/// State for concentration effects.
/// </summary>
public class ConcentrationState
{
    // ==== EXISTING FIELDS ====
    [JsonPropertyName("type")]
    public string ConcentrationType { get; set; } = "";  // "MagazineReload", "SpellCasting", "SustainedSpell"

    [JsonPropertyName("targetItemId")]
    public Guid? TargetItemId { get; set; }             // Magazine being reloaded

    [JsonPropertyName("targetItemId2")]
    public Guid? SourceItemId { get; set; }             // Weapon using the magazine

    [JsonPropertyName("totalRequired")]
    public int TotalRequired { get; set; }              // Total rounds needed

    [JsonPropertyName("currentProgress")]
    public int CurrentProgress { get; set; }            // Rounds completed

    [JsonPropertyName("roundsPerTick")]
    public int RoundsPerTick { get; set; } = 3;         // Progress per round (usually 1)

    // ==== NEW FIELDS: Casting-Time Concentration ====

    [JsonPropertyName("deferredActionType")]
    public string? DeferredActionType { get; set; }     // "MagazineReload", "SpellCast"

    [JsonPropertyName("deferredActionPayload")]
    public string? DeferredActionPayload { get; set; }  // JSON-serialized action parameters

    [JsonPropertyName("completionMessage")]
    public string? CompletionMessage { get; set; }      // "Magazine reloaded!"

    [JsonPropertyName("interruptionMessage")]
    public string? InterruptionMessage { get; set; }    // "Reload interrupted!"

    // ==== NEW FIELDS: Sustained Concentration ====

    [JsonPropertyName("spellName")]
    public string? SpellName { get; set; }              // Name of sustained spell

    [JsonPropertyName("linkedEffectIds")]
    public List<Guid>? LinkedEffectIds { get; set; }    // Active effects on target(s) - for SustainedSpell

    [JsonPropertyName("linkedEffects")]
    public List<LinkedEffectInfo>? LinkedEffects { get; set; }  // Full linked effect info - for PostUseSkill

    [JsonPropertyName("interruptionDebuff")]
    public InterruptionDebuffConfig? InterruptionDebuff { get; set; }  // Debuff config for PostUseSkill interruption

    [JsonPropertyName("fatDrainPerRound")]
    public int FatDrainPerRound { get; set; }           // FAT cost per round (0 for casting-time)

    [JsonPropertyName("vitDrainPerRound")]
    public int VitDrainPerRound { get; set; }           // VIT cost per round (0 for casting-time)

    [JsonPropertyName("sourceCasterId")]
    public Guid? SourceCasterId { get; set; }           // Character ID of caster

    public string Serialize()
    {
        return JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            WriteIndented = false,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        });
    }

    public static ConcentrationState? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonSerializer.Deserialize<ConcentrationState>(json);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// Result of a concentration effect completing or being interrupted.
/// Used to communicate the outcome to the UI/controller layer.
/// </summary>
public class ConcentrationCompletionResult
{
    /// <summary>
    /// The type of action that was being concentrated on (e.g., "MagazineReload", "SpellCast").
    /// </summary>
    public string ActionType { get; set; } = "";

    /// <summary>
    /// The serialized payload for the action (for further processing by UI/controller).
    /// </summary>
    public string? Payload { get; set; }

    /// <summary>
    /// Message to display to the user.
    /// </summary>
    public string Message { get; set; } = "";

    /// <summary>
    /// True if concentration completed successfully, false if interrupted.
    /// </summary>
    public bool Success { get; set; }
}
