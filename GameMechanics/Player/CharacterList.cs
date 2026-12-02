using Csla;
using System;
using System.Threading.Tasks;
using Threa.Dal;

namespace GameMechanics.Player
{
  [Serializable]
  public class CharacterList : ReadOnlyListBase<CharacterList, CharacterInfo>
  {
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(CharacterList), new GameMechanics.Security.IsCallerRule(Csla.Rules.AuthorizationActions.GetObject, 0, staffMayActForOthers: true));
    }

    [Fetch]
    private async Task Fetch(int playerId, 
      [Inject] ICharacterDal dal, 
      [Inject] ITableDal tableDal,
      [Inject] IChildDataPortal<CharacterInfo> characterPortal)
    {
      var items = await dal.GetCharactersAsync(playerId);
      using (LoadListMode)
      {
        foreach (var item in items)
        {
          var table = await tableDal.GetTableForCharacterAsync(item.Id);
          Add(characterPortal.FetchChild(item, table));
        }
      }
    }
  }
}
