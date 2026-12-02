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
    #region CharacterEdit XP merge

    [TestMethod]
    public async Task CharacterEditSave_SpendAndSaveTwiceWithoutRefetch_SavesActualBalance()
    {
        var provider = InitServices();
        var dp = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var dal = provider.GetRequiredService<ICharacterDal>();

        var character = dp.Create(42);
        character.Name = "XP Double Save";
        character.XPBanked = 100;
        character = await character.SaveAsync();

        var player = await dp.FetchAsync(character.Id);
        player.SpendXP(30);
        player = await player.SaveAsync();
        Assert.AreEqual(70, (await dal.GetCharacterAsync(character.Id)).XPBanked);

        // Keep editing the object Save returned, as the UI does
        player.SpendXP(10);
        player = await player.SaveAsync();

        Assert.AreEqual(60, player.XPBanked);
        Assert.AreEqual(60, (await dal.GetCharacterAsync(character.Id)).XPBanked,
            "Second save must not re-apply the first save's spending");
    }

    [TestMethod]
    public async Task CharacterEditSave_NewCharacterSavedTwice_DoesNotDoubleXP()
    {
        var provider = InitServices();
        var dp = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var dal = provider.GetRequiredService<ICharacterDal>();

        var character = dp.Create(42);
        character.Name = "New Character";
        character.XPBanked = 100;
        character = await character.SaveAsync();

        character.Name = "New Character Renamed";
        character = await character.SaveAsync();

        Assert.AreEqual(100, character.XPBanked);
        Assert.AreEqual(100, (await dal.GetCharacterAsync(character.Id)).XPBanked,
            "Initial XP must not be counted as a GM addition on the second save");
    }

    [TestMethod]
    public async Task CharacterEditSave_GmAddsXpThenStalePlayerSave_RefusedAndReloadKeepsAdditionOnce()
    {
        var provider = InitServices();
        var dp = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var dal = provider.GetRequiredService<ICharacterDal>();

        var character = dp.Create(42);
        character.Name = "XP Merge Twice";
        character.XPBanked = 100;
        character = await character.SaveAsync();

        var player = await dp.FetchAsync(character.Id);

        // GM grants 50 XP while the player has the sheet open
        var dto = await dal.GetCharacterAsync(character.Id);
        dto.XPBanked = 150;
        await dal.SaveCharacterAsync(dto);

        // The copy loaded before the grant can't be saved over it
        player.Name = "First save";
        await Assert.ThrowsExactlyAsync<DataPortalException>(() => player.SaveAsync());
        Assert.AreEqual(150, (await dal.GetCharacterAsync(character.Id)).XPBanked);

        // Reloaded, it saves twice: each save carries the version the previous one returned
        player = await dp.FetchAsync(character.Id);
        player.Name = "First save";
        player = await player.SaveAsync();
        Assert.AreEqual(150, player.XPBanked);

        player.SpendXP(10);
        player = await player.SaveAsync();

        Assert.AreEqual(140, (await dal.GetCharacterAsync(character.Id)).XPBanked,
            "GM addition must be applied exactly once");
    }

    #endregion
}
