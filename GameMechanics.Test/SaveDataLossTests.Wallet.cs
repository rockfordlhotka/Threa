using Csla;
using GameMechanics.Items;
using GameMechanics.Reference;
using GameMechanics.Skills;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

public partial class SaveDataLossTests : TestBase
{
    #region Legacy wallet migration

#pragma warning disable CS0612, CS0618 // legacy coin fields
    private static async Task<int> CreateLegacyCoinCharacterAsync(
        IDataPortal<CharacterEdit> dp, ICharacterDal dal)
    {
        var character = dp.Create(42);
        character.Name = "Legacy Coins";
        character = await character.SaveAsync();

        // Rewrite the record the way characters stored before the wallet existed look
        var dto = await dal.GetCharacterAsync(character.Id);
        dto.Setting = GameSettings.Fantasy;
        dto.Wallet = [];
        dto.PlatinumCoins = 1;
        dto.GoldCoins = 2;
        dto.SilverCoins = 3;
        dto.CopperCoins = 4;
        await dal.SaveCharacterAsync(dto);
        return character.Id;
    }
#pragma warning restore CS0612, CS0618

    [TestMethod]
    public async Task CharacterEditUpdate_LegacyCoinsOneDenominationEdited_WritesWholeWallet()
    {
        var provider = InitServices();
        var dp = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var dal = provider.GetRequiredService<ICharacterDal>();
        var id = await CreateLegacyCoinCharacterAsync(dp, dal);

        var character = await dp.FetchAsync(id);
        Assert.AreEqual(2, character.Wallet.GetAmount("GP"), "Legacy GP should migrate into the wallet");
        character.Wallet.SetAmount("GP", 7);
        character = await character.SaveAsync();

        var stored = await dal.GetCharacterAsync(id);
        Assert.AreEqual(4, stored.Wallet.Count, "Every migrated denomination must be written");

        var reloaded = await dp.FetchAsync(id);
        Assert.AreEqual(1, reloaded.Wallet.GetAmount("PP"));
        Assert.AreEqual(7, reloaded.Wallet.GetAmount("GP"));
        Assert.AreEqual(3, reloaded.Wallet.GetAmount("SP"));
        Assert.AreEqual(4, reloaded.Wallet.GetAmount("CP"));
    }

    [TestMethod]
    public async Task CharacterEditUpdate_LegacyCoinsWalletUntouched_KeepsAllCoins()
    {
        var provider = InitServices();
        var dp = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var dal = provider.GetRequiredService<ICharacterDal>();
        var id = await CreateLegacyCoinCharacterAsync(dp, dal);

        var character = await dp.FetchAsync(id);
        character.Name = "Renamed";
        character = await character.SaveAsync();

        var reloaded = await dp.FetchAsync(id);
        Assert.AreEqual(1, reloaded.Wallet.GetAmount("PP"));
        Assert.AreEqual(2, reloaded.Wallet.GetAmount("GP"));
        Assert.AreEqual(3, reloaded.Wallet.GetAmount("SP"));
        Assert.AreEqual(4, reloaded.Wallet.GetAmount("CP"));
    }

    #endregion
}
