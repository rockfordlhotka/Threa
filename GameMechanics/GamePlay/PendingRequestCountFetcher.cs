using Csla;
using System;
using System.Threading.Tasks;
using Threa.Dal;

namespace GameMechanics.GamePlay;

/// <summary>
/// Command to fetch the count of pending join requests for a table.
/// Used for badge display showing "3 pending" on campaign list.
/// </summary>
[Serializable]
public class PendingRequestCountFetcher : CommandBase<PendingRequestCountFetcher>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(PendingRequestCountFetcher), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, GameMechanics.Security.TableAccess.GameMaster));
    }

    public static readonly PropertyInfo<int> CountProperty = RegisterProperty<int>(nameof(Count));
    public int Count
    {
        get => ReadProperty(CountProperty);
        private set => LoadProperty(CountProperty, value);
    }

    [Execute]
    private async Task ExecuteAsync(
        Guid tableId,
        [Inject] IJoinRequestDal joinRequestDal)
    {
        var count = await joinRequestDal.GetPendingCountForTableAsync(tableId);
        LoadProperty(CountProperty, count);
    }
}
