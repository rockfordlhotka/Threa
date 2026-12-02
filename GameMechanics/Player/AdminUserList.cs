using System;
using System.Threading.Tasks;
using Csla;
using Threa.Dal;

namespace GameMechanics.Player;

[Serializable]
public class AdminUserList : ReadOnlyListBase<AdminUserList, AdminUserInfo>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(AdminUserList), new GameMechanics.Security.IsAdministratorRule(Csla.Rules.AuthorizationActions.GetObject));
    }

    [Fetch]
    private async Task Fetch([Inject] IPlayerDal dal, [Inject] IChildDataPortal<AdminUserInfo> childPortal)
    {
        var players = await dal.GetAllPlayersAsync();
        using (LoadListMode)
        {
            foreach (var player in players)
            {
                Add(childPortal.FetchChild(player));
            }
        }
    }
}
