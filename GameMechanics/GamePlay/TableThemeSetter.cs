using System;
using System.Threading.Tasks;
using Csla;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.GamePlay;

/// <summary>
/// A table's theme (fantasy or sci-fi) is the setting of every character at it: their currencies,
/// calendar and the look of the pages. One rule, applied when the theme changes
/// (<see cref="TableThemeSetter"/>) and when a character joins a table (the join paths call
/// <see cref="AlignCharacterAsync"/>).
/// </summary>
public static class TableSetting
{
    /// <summary>
    /// Gives the stored character the table's theme as its setting, if it differs. Only the setting
    /// changes: the wallet keeps every currency it holds (a fetched character adds the new
    /// setting's currencies at zero, <see cref="WalletEditList.AddMissing"/>), so switching back
    /// brings the old money back. Returns whether it changed. Run inside the caller's unit of
    /// work when it has one.
    /// </summary>
    public static Task<bool> AlignCharacterAsync(ICharacterDal characterDal, int characterId, GameTable table) =>
        SetAsync(characterDal, characterId, GameSettings.IsValid(table.Theme) ? table.Theme : GameSettings.Default);

    internal static async Task<bool> SetAsync(ICharacterDal characterDal, int characterId, string setting)
    {
        var character = await characterDal.GetCharacterAsync(characterId);
        if (character.Setting == setting)
            return false;
        character.Setting = setting;
        // The new setting's currencies at zero, next to the old ones (an empty stored wallet means
        // the coins are still in the legacy fields: the fetch migrates those, so leave it empty)
        if (character.Wallet.Count > 0)
            foreach (var denom in CurrencyProviderFactory.GetProvider(setting).Denominations)
                if (!character.Wallet.Exists(e => e.CurrencyCode == denom.Code))
                    character.Wallet.Add(new WalletEntry { CurrencyCode = denom.Code, Amount = 0 });
        await characterDal.SaveCharacterAsync(character);
        return true;
    }
}

/// <summary>
/// The game master switches their table between fantasy and sci-fi: the table's theme and the
/// setting of every character at it, all or nothing. Nobody's money is lost (each character keeps
/// both settings' currencies; the pages show the current one's). The table's game master (or an
/// administrator) only. The caller reloads its copies and publishes the change ("ThemeChanged")
/// afterwards, never inside the unit.
/// </summary>
[Serializable]
public class TableThemeSetter : CommandBase<TableThemeSetter>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(TableThemeSetter), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, GameMechanics.Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<int> CharactersChangedProperty = RegisterProperty<int>(nameof(CharactersChanged));
    /// <summary>How many characters at the table took the new setting.</summary>
    public int CharactersChanged
    {
        get => ReadProperty(CharactersChangedProperty);
        private set => LoadProperty(CharactersChangedProperty, value);
    }

    [Execute]
    private Task ExecuteAsync(Guid tableId, string theme,
        [Inject] ITableDal tableDal, [Inject] ICharacterDal characterDal, [Inject] IUnitOfWork unitOfWork)
    {
        if (!GameSettings.IsValid(theme))
            throw new ArgumentException($"\"{theme}\" isn't a theme: {string.Join(", ", GameSettings.All)}.", nameof(theme));

        return unitOfWork.RunAsync(async () =>
        {
            var table = await tableDal.GetTableAsync(tableId);
            table.Theme = theme;
            await tableDal.SaveTableAsync(table);

            int changed = 0;
            foreach (var tc in await tableDal.GetTableCharactersAsync(tableId))
                if (await TableSetting.SetAsync(characterDal, tc.CharacterId, theme))
                    changed++;
            CharactersChanged = changed;
        });
    }
}
