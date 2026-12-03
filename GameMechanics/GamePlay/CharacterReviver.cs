using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Csla;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.GamePlay;

/// <summary>
/// Bringing a dead character back to life, on the stored character: clears the death, sets VIT
/// to 1 with no VIT damage left pending (or they'd die again at the end of the round), optionally
/// removes the wounds and damaging effects they died with, and records the revival in the
/// chronicle. At VIT 1 they can't act and pass out at the end of the round until healed. The
/// death stays in the chronicle.
/// </summary>
public static class Revival
{
    /// <summary>VIT a revived character has.</summary>
    public const int RevivedVitality = 1;

    /// <summary>
    /// Revives <paramref name="character"/> at <paramref name="gameTimeSeconds"/>. With
    /// <paramref name="clearDamagingEffects"/>, wounds, poisons, diseases and any effect that deals
    /// damage each tick are removed (buffs, curses and the rest stay). Throws if they aren't dead.
    /// Returns how many effects were removed.
    /// </summary>
    public static int Revive(Character character, long gameTimeSeconds, string description, bool clearDamagingEffects)
    {
        if (character.DiedAtGameTime is null)
            throw new InvalidOperationException($"{character.Name} isn't dead.");

        character.DiedAtGameTime = null;
        character.VitValue = Math.Max(character.VitValue, RevivedVitality);
        character.VitPendingDamage = 0;
        int removed = clearDamagingEffects ? character.Effects.RemoveAll(IsDamaging) : 0;
        character.Events.Add(new CharacterEvent
        {
            GameTimeSeconds = gameTimeSeconds,
            Kind = CharacterEventKind.Revival,
            Description = removed > 0 ? $"{description} (wounds and damaging effects healed)" : description
        });
        return removed;
    }

    /// <summary>"Revived" or "Revived: how".</summary>
    public static string Describe(string? how) =>
        string.IsNullOrWhiteSpace(how) ? "Revived" : $"Revived: {how.Trim()}";

    /// <summary>
    /// Whether an effect hurts the character: a wound, poison or disease, or anything whose state
    /// deals FAT or VIT damage per tick.
    /// </summary>
    public static bool IsDamaging(CharacterEffect effect) =>
        effect.EffectType is EffectType.Wound or EffectType.Poison or EffectType.Disease
        || DealsDamagePerTick(effect.CustomProperties);

    private static bool DealsDamagePerTick(string? state)
    {
        if (string.IsNullOrWhiteSpace(state))
            return false;
        try
        {
            using var doc = JsonDocument.Parse(state);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;
            return doc.RootElement.EnumerateObject().Any(p =>
                (p.Name.Equals("FatDamagePerTick", StringComparison.OrdinalIgnoreCase)
                 || p.Name.Equals("VitDamagePerTick", StringComparison.OrdinalIgnoreCase))
                && p.Value.ValueKind == JsonValueKind.Number && p.Value.GetDouble() > 0);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

/// <summary>
/// The GM brings a dead character at their table back to life (a healing spell, a medical pod,
/// divine favour), as its own unit of work, recorded at the table's game time
/// (<see cref="Revival"/>). The table's game master (or an administrator) only. The caller
/// reloads its copy afterwards.
/// </summary>
[Serializable]
public class CharacterReviver : CommandBase<CharacterReviver>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(CharacterReviver), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, GameMechanics.Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    /// <summary>VIT a revived character has.</summary>
    public const int RevivedVitality = Revival.RevivedVitality;

    /// <summary>
    /// Revives character <paramref name="characterId"/> at table <paramref name="tableId"/>;
    /// <paramref name="how"/> says what brought them back. With
    /// <paramref name="clearDamagingEffects"/>, their wounds and damaging effects go too.
    /// </summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int characterId, string? how, bool clearDamagingEffects,
        [Inject] ICharacterDal characterDal, [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork) =>
        unitOfWork.RunAsync(async () =>
        {
            var character = await characterDal.GetCharacterAsync(characterId);
            var atTable = (await tableDal.GetTableCharactersAsync(tableId)).Exists(tc => tc.CharacterId == characterId);
            if (!atTable)
                throw new InvalidOperationException($"{character.Name} isn't at this table.");

            var table = await tableDal.GetTableAsync(tableId);
            Revival.Revive(character, CharacterChronicle.TableTime(table), Revival.Describe(how), clearDamagingEffects);
            await characterDal.SaveCharacterAsync(character);
        });
}

/// <summary>
/// In local play (the character isn't at any table, so there's no GM), the character's owner
/// brings them back to life, recorded at the character's own game time as "Revived (local play)"
/// (<see cref="Revival"/>). At a table, the GM revives (<see cref="CharacterReviver"/>).
/// </summary>
[Serializable]
public class LocalCharacterReviver : CommandBase<LocalCharacterReviver>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(LocalCharacterReviver), new GameMechanics.Security.CharacterAccessRule(Csla.Rules.AuthorizationActions.EditObject, write: true));
    }

    /// <summary>Revives character <paramref name="characterId"/>, who isn't at a table.</summary>
    [Execute]
    private Task ExecuteAsync(int characterId, bool clearDamagingEffects,
        [Inject] ICharacterDal characterDal, [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork) =>
        unitOfWork.RunAsync(async () =>
        {
            var character = await characterDal.GetCharacterAsync(characterId);
            if ((await tableDal.GetTablesForCharacterAsync(characterId)).Any())
                throw new InvalidOperationException($"{character.Name} is at a table: the GM revives them there.");

            Revival.Revive(character, character.CurrentGameTimeSeconds, "Revived (local play)", clearDamagingEffects);
            await characterDal.SaveCharacterAsync(character);
        });
}
