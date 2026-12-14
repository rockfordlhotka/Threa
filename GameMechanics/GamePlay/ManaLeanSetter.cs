using System;
using System.Threading.Tasks;
using Csla;
using Threa.Dal;

namespace GameMechanics.GamePlay;

/// <summary>
/// The game master says how the place their table is at leans a magic school's mana gathering (design/POWERS.md
/// decision 44, "Built (stage 2b)"): a number added to that school's gathering TV, within
/// <see cref="GameRules.MaxManaLean"/> either way (+3: water mana in a desert; -2: fire mana by a volcano). 0 clears it.
/// It applies to every gathering at the table until changed. The table's game master (or an administrator) only.
/// </summary>
[Serializable]
public class ManaLeanSetter : CommandBase<ManaLeanSetter>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(ManaLeanSetter), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, GameMechanics.Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    /// <summary>The table update a page publishes after a change (<c>TableUpdateMessage.UpdateType</c>): Play pages read the table again.</summary>
    public const string UpdateType = "ManaLeanChanged";

    /// <summary>Why <paramref name="lean"/> isn't a lean, or null.</summary>
    public static string? Refusal(int lean) =>
        Math.Abs(lean) > GameRules.MaxManaLean
            ? $"A place leans a school's gathering by at most {GameRules.MaxManaLean} either way."
            : null;

    [Execute]
    private Task ExecuteAsync(Guid tableId, string schoolId, int lean,
        [Inject] ITableDal tableDal, [Inject] IMagicSchoolDal schoolDal, [Inject] IUnitOfWork unitOfWork)
    {
        if (Refusal(lean) is { } refusal)
            throw new ArgumentOutOfRangeException(nameof(lean), refusal);

        return unitOfWork.RunAsync(async () =>
        {
            if (await schoolDal.GetSchoolAsync(schoolId) == null)
                throw new ArgumentException($"There is no magic school \"{schoolId}\".", nameof(schoolId));
            var table = await tableDal.GetTableAsync(tableId);
            if (lean == 0)
                table.ManaLeans.Remove(schoolId);
            else
                table.ManaLeans[schoolId] = lean;
            await tableDal.SaveTableAsync(table);
        });
    }
}
