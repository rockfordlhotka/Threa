using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Messaging;
using GameMechanics.Powers;
using Threa.Dal;

namespace GameMechanics.GamePlay;

/// <summary>
/// The game master's controls over outside sources at their table (design/POWERS.md decision 23, "Built (stage 2d)"):
/// a source's limit and amount (<see cref="PowerSourceStateSetter"/>) and cutting it off or restoring it
/// (<see cref="PowerSourceCutOffSetter"/>), on the table's clock. The table's game master (or an administrator) only.
/// After a change the page publishes <see cref="UpdateType"/>: Play pages read the character again (its items'
/// recharge from a source).
/// </summary>
public static class PowerSourceChanges
{
    /// <summary>The table update a page publishes after a change (<c>TableUpdateMessage.UpdateType</c>).</summary>
    public const string UpdateType = "PowerSourceChanged";

    internal static async Task<Threa.Dal.Dto.PowerSource> SourceAsync(IPowerSourceDal sourceDal, string sourceId) =>
        await sourceDal.GetSourceAsync(sourceId)
            ?? throw new ArgumentException($"There is no outside source \"{sourceId}\".", nameof(sourceId));
}

/// <summary>
/// Sets how a source stands at the table: its limit (<c>max</c> -1 for unlimited, decision 23's default), the amount it
/// holds now, and how much comes back every how many game seconds (0 and 0: none). Its cut-offs are kept.
/// </summary>
[Serializable]
public class PowerSourceStateSetter : CommandBase<PowerSourceStateSetter>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(PowerSourceStateSetter), new Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    /// <summary>A <c>max</c> that means no limit.</summary>
    public const int Unlimited = -1;

    [Execute]
    private Task ExecuteAsync(Guid tableId, string sourceId, int max, int current, int rechargeAmount, int rechargeSeconds,
        [Inject] ITableDal tableDal, [Inject] IPowerSourceDal sourceDal, [Inject] IUnitOfWork unitOfWork)
    {
        int? limit = max == Unlimited ? null : max;
        if (PowerSources.LimitRefusal(limit, current, rechargeAmount, rechargeSeconds) is { } refusal)
            throw new ArgumentException(refusal);
        return unitOfWork.RunAsync(async () =>
        {
            await PowerSourceChanges.SourceAsync(sourceDal, sourceId);
            var table = await tableDal.GetTableAsync(tableId);
            var now = CharacterChronicle.TableTime(table);
            var state = PowerSources.WithLimit(table.Sources.GetValueOrDefault(sourceId), limit, current, rechargeAmount, rechargeSeconds, now);
            await tableDal.SetPowerSourceStateAsync(tableId, sourceId, state);
        });
    }
}

/// <summary>
/// Cuts a source off at the table (a planar disruption, a blackout) for <c>forSeconds</c> of game time from now (0: until
/// restored), or restores it (<c>cutOff</c> false). Cut off, nothing at the table draws on it (stage 3) and items
/// recharging from it don't. After a change it publishes the table's map update
/// (<see cref="MapUpdateKind.VisionChanged"/>): a source cut off or restored changes what the table's characters'
/// effects give lights and sight (design/POWERS.md "Built (stage 11)"; review finding 3), as a character's save
/// publishes it when its own lights or sight change.
/// </summary>
[Serializable]
public class PowerSourceCutOffSetter : CommandBase<PowerSourceCutOffSetter>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(PowerSourceCutOffSetter), new Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    [Execute]
    private async Task ExecuteAsync(Guid tableId, string sourceId, bool cutOff, long forSeconds,
        [Inject] ITableDal tableDal, [Inject] IPowerSourceDal sourceDal, [Inject] IUnitOfWork unitOfWork,
        [Inject(AllowNull = true)] IMapUpdateService? updates)
    {
        if (forSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(forSeconds), "A source is cut off for a time still to come.");
        await unitOfWork.RunAsync(async () =>
        {
            await PowerSourceChanges.SourceAsync(sourceDal, sourceId);
            var table = await tableDal.GetTableAsync(tableId);
            var now = CharacterChronicle.TableTime(table);
            var state = table.Sources.GetValueOrDefault(sourceId);
            var outages = cutOff
                ? PowerSources.CutOff(state?.Outages, now, forSeconds == 0 ? null : now + forSeconds)
                : PowerSources.Restore(state?.Outages, now);
            await tableDal.SetPowerSourceStateAsync(tableId, sourceId, PowerSources.WithOutages(state, outages));
        });
        // Once the change is in: the table's maps relight and re-see, as a character's save does when its own
        // lights or sight change (review finding 3)
        updates?.Publish(new MapUpdateMessage { TableId = tableId, Kind = MapUpdateKind.VisionChanged });
    }
}

/// <summary>
/// Cuts one character at the table off from a source (a priest out of favor) for <c>forSeconds</c> of game time from now
/// (0: until restored), or restores it (<c>cutOff</c> false; a cut-off of the whole table stays). Saved with the character.
/// </summary>
[Serializable]
public class CharacterSourceCutOffSetter : CommandBase<CharacterSourceCutOffSetter>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(CharacterSourceCutOffSetter), new Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    [Execute]
    private async Task ExecuteAsync(Guid tableId, int characterId, string sourceId, bool cutOff, long forSeconds,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] ITableDal tableDal, [Inject] IPowerSourceDal sourceDal,
        [Inject] IUnitOfWork unitOfWork)
    {
        if (forSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(forSeconds), "A source is cut off for a time still to come.");
        await PowerSourceChanges.SourceAsync(sourceDal, sourceId);
        await GmCharacterChange.RunAsync(tableId, characterId, character =>
        {
            if (cutOff)
                character.CutOffFromSource(sourceId, forSeconds == 0 ? null : character.CurrentGameTimeSeconds + forSeconds);
            else
                character.RestoreSource(sourceId);
            return Task.CompletedTask;
        }, characterPortal, tableDal, unitOfWork, syncClock: true);
    }
}
