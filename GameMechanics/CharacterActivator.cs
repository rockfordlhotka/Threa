using Csla;
using System;
using System.Threading.Tasks;
using Threa.Dal;

namespace GameMechanics
{
  /// <summary>
  /// Command object to activate a character, making it playable.
  /// This is a one-way operation - once activated, certain properties like attributes become read-only.
  /// </summary>
  [Serializable]
  public class CharacterActivator : CommandBase<CharacterActivator>
  {
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(CharacterActivator), new GameMechanics.Security.CharacterAccessRule(Csla.Rules.AuthorizationActions.EditObject, write: true));
    }

    // Output property
    public static readonly PropertyInfo<bool> SuccessProperty = RegisterProperty<bool>(nameof(Success));
    public bool Success
    {
      get => ReadProperty(SuccessProperty);
      private set => LoadProperty(SuccessProperty, value);
    }

    [Execute]
    private async Task ExecuteAsync(int characterId, [Inject] ICharacterDal dal, [Inject] IUnitOfWork unitOfWork)
    {
      // Read and write in one transaction, so no other save can land in between
      var activated = await unitOfWork.RunAsync(async () =>
      {
        var character = await dal.GetCharacterAsync(characterId);
        if (character == null || character.IsPlayable)
          return false;
        character.IsPlayable = true;
        await dal.SaveCharacterAsync(character);
        return true;
      });
      LoadProperty(SuccessProperty, activated);
    }
  }
}

