using Csla;
using System;
using System.Threading.Tasks;
using Threa.Dal;

namespace GameMechanics.GameMaster
{
  [Serializable]
  public class GmCharacterList : ReadOnlyListBase<GmCharacterList, GmCharacterInfo>
  {
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(GmCharacterList), new GameMechanics.Security.IsStaffRule(Csla.Rules.AuthorizationActions.GetObject));
    }

    [Fetch]
    private async Task Fetch(
      [Inject] ICharacterDal dal,
      [Inject] IChildDataPortal<GmCharacterInfo> characterPortal)
    {
      var items = await dal.GetAllCharactersAsync();
      using (LoadListMode)
      {
        foreach (var item in items)
          Add(characterPortal.FetchChild(item));
      }
    }
  }
}
