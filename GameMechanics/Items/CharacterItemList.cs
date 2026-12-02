using System;
using System.Threading.Tasks;
using Csla;
using Threa.Dal;

namespace GameMechanics.Items;

[Serializable]
public class CharacterItemList : ReadOnlyListBase<CharacterItemList, CharacterItemInfo>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(CharacterItemList), new GameMechanics.Security.CharacterAccessRule(Csla.Rules.AuthorizationActions.GetObject, write: false));
    }

    [Fetch]
    private async Task Fetch(int characterId,
        [Inject] ICharacterItemDal dal,
        [Inject] IChildDataPortal<CharacterItemInfo> childPortal)
    {
        var items = await dal.GetCharacterItemsAsync(characterId);
        using (LoadListMode)
        {
            foreach (var item in items)
            {
                Add(childPortal.FetchChild(item));
            }
        }
    }
}
