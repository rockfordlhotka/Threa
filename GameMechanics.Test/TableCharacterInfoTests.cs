using Csla;
using Csla.Configuration;
using GameMechanics.GamePlay;
using GameMechanics.Effects;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Linq;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

[TestClass]
public class TableCharacterInfoTests : TestBase
{

    [TestMethod]
    public async System.Threading.Tasks.Task TableCharacterList_EffectsSavedOnTheCharacter_AreCounted()
    {
        // CharacterEdit keeps effects in the character record; the table roster has to read them there
        var provider = InitServices();
        var table = await provider.GetRequiredService<ITableDal>().SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Ambush", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, CurrentRound = 1
        });
        var characters = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var character = characters.Create(42);
        character.Name = "Wounded";
        character = await character.SaveAsync();
        await provider.GetRequiredService<ITableDal>().AddCharacterToTableAsync(new TableCharacter
        {
            TableId = table.Id, CharacterId = character.Id, PlayerId = 42, JoinedAt = DateTime.UtcNow
        });

        var effects = provider.GetRequiredService<IChildDataPortal<EffectRecord>>();
        character = await characters.FetchAsync(character.Id);
        character.Effects.AddEffect(effects.CreateChild(EffectType.Wound, "Light", "LeftArm", null, null));
        var ended = effects.CreateChild(EffectType.Buff, "Faded", null, null, null);
        ended.IsActive = false;
        character.Effects.AddEffect(ended);
        character.Effects.AddEffect(effects.CreateChild(EffectType.Buff, "Blessed", null, null, null));
        _ = await character.SaveAsync();

        var list = await provider.GetRequiredService<IDataPortal<TableCharacterList>>().FetchAsync(table.Id);
        var info = list.Single(c => c.CharacterId == character.Id);

        Assert.AreEqual(1, info.WoundCount);
        Assert.AreEqual("Light", info.WoundSummary);
        Assert.AreEqual(1, info.EffectCount, "Inactive effects aren't counted");
        Assert.AreEqual("Blessed", info.EffectSummary);
    }

    // Finding 3: the wound effect at a location carries how many wounds it holds (LightWounds +
    // SeriousWounds), so the roster counts the locations carrying wounds and the wounds themselves
    // apart - an attack's result counts the wounds, as TotalWounds does
    [TestMethod]
    public async Task TableCharacterList_WoundsAtLocations_CountsLocationsAndWoundsApart()
    {
        var provider = InitServices();
        var table = await provider.GetRequiredService<ITableDal>().SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Ambush", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, CurrentRound = 1
        });
        var characters = provider.GetRequiredService<IDataPortal<CharacterEdit>>();
        var effectPortal = provider.GetRequiredService<IChildDataPortal<EffectRecord>>();
        var character = characters.Create(42);
        character.Name = "Wounded";
        character = await character.SaveAsync();
        await provider.GetRequiredService<ITableDal>().AddCharacterToTableAsync(new TableCharacter
        {
            TableId = table.Id, CharacterId = character.Id, PlayerId = 42, JoinedAt = DateTime.UtcNow
        });

        // Two serious wounds on the LeftArm (one wound record at the location) and one on the Torso
        character = await characters.FetchAsync(character.Id);
        GameMechanics.Effects.Behaviors.WoundBehavior.TakeWound(character, "LeftArm", effectPortal);
        GameMechanics.Effects.Behaviors.WoundBehavior.TakeWound(character, "LeftArm", effectPortal);
        GameMechanics.Effects.Behaviors.WoundBehavior.TakeWound(character, "Torso", effectPortal);
        _ = await character.SaveAsync();

        var list = await provider.GetRequiredService<IDataPortal<TableCharacterList>>().FetchAsync(table.Id);
        var info = list.Single(c => c.CharacterId == character.Id);

        Assert.AreEqual(2, info.WoundCount, "the two body locations carrying wounds");
        Assert.AreEqual(3, info.TotalWounds, "the three wounds themselves, the two on the LeftArm together");
    }

    [TestMethod]
    public void TableCharacterInfo_PopulatesPendingPools_FromCharacterDto()
    {
        // Arrange
        var provider = InitServices();
        var portal = provider.GetRequiredService<IChildDataPortal<TableCharacterInfo>>();

        var tableChar = new TableCharacter
        {
            TableId = Guid.NewGuid(),
            CharacterId = 1,
            PlayerId = 42,
            JoinedAt = DateTime.UtcNow,
            ConnectionStatus = ConnectionStatus.Connected
        };

        var character = new Character
        {
            Id = 1,
            PlayerId = 42,
            Name = "Test Character",
            Species = "Human",
            FatValue = 8,
            FatBaseValue = 10,
            FatPendingDamage = 3,
            FatPendingHealing = 1,
            VitValue = 12,
            VitBaseValue = 15,
            VitPendingDamage = 5,
            VitPendingHealing = 2,
            ActionPointAvailable = 4,
            ActionPointMax = 6,
            Effects = []
        };

        // Act
        var info = portal.FetchChild(tableChar, character);

        // Assert
        Assert.AreEqual(3, info.FatPendingDamage, "FatPendingDamage should be 3");
        Assert.AreEqual(1, info.FatPendingHealing, "FatPendingHealing should be 1");
        Assert.AreEqual(5, info.VitPendingDamage, "VitPendingDamage should be 5");
        Assert.AreEqual(2, info.VitPendingHealing, "VitPendingHealing should be 2");
    }

    [TestMethod]
    public void TableCharacterInfo_CountsWoundsAndEffects_FromCharacterDto()
    {
        // Arrange
        var provider = InitServices();
        var portal = provider.GetRequiredService<IChildDataPortal<TableCharacterInfo>>();

        var tableChar = new TableCharacter
        {
            TableId = Guid.NewGuid(),
            CharacterId = 1,
            PlayerId = 42,
            JoinedAt = DateTime.UtcNow,
            ConnectionStatus = ConnectionStatus.Connected
        };

        var character = new Character
        {
            Id = 1,
            PlayerId = 42,
            Name = "Test Character",
            Species = "Human",
            FatValue = 10,
            FatBaseValue = 10,
            VitValue = 15,
            VitBaseValue = 15,
            ActionPointAvailable = 6,
            ActionPointMax = 6,
            Effects = new List<CharacterEffect>
            {
                // 3 wounds
                new CharacterEffect { Id = Guid.NewGuid(), EffectType = EffectType.Wound, Name = "Light", IsActive = true },
                new CharacterEffect { Id = Guid.NewGuid(), EffectType = EffectType.Wound, Name = "Light", IsActive = true },
                new CharacterEffect { Id = Guid.NewGuid(), EffectType = EffectType.Wound, Name = "Serious", IsActive = true },
                // 2 non-wound effects
                new CharacterEffect { Id = Guid.NewGuid(), EffectType = EffectType.Buff, Name = "Shield Spell", IsActive = true, RoundsRemaining = 5 },
                new CharacterEffect { Id = Guid.NewGuid(), EffectType = EffectType.Poison, Name = "Poison", IsActive = true, RoundsRemaining = 3 }
            }
        };

        // Act
        var info = portal.FetchChild(tableChar, character);

        // Assert
        Assert.AreEqual(3, info.WoundCount, "WoundCount should be 3");
        Assert.AreEqual(2, info.EffectCount, "EffectCount should be 2");
    }

    [TestMethod]
    public void TableCharacterInfo_BuildsWoundSummary_WithGroupedCounts()
    {
        // Arrange
        var provider = InitServices();
        var portal = provider.GetRequiredService<IChildDataPortal<TableCharacterInfo>>();

        var tableChar = new TableCharacter
        {
            TableId = Guid.NewGuid(),
            CharacterId = 1,
            PlayerId = 42,
            JoinedAt = DateTime.UtcNow,
            ConnectionStatus = ConnectionStatus.Connected
        };

        var character = new Character
        {
            Id = 1,
            PlayerId = 42,
            Name = "Test Character",
            Species = "Human",
            FatValue = 10,
            FatBaseValue = 10,
            VitValue = 15,
            VitBaseValue = 15,
            ActionPointAvailable = 6,
            ActionPointMax = 6,
            Effects = new List<CharacterEffect>
            {
                new CharacterEffect { Id = Guid.NewGuid(), EffectType = EffectType.Wound, Name = "Light", IsActive = true },
                new CharacterEffect { Id = Guid.NewGuid(), EffectType = EffectType.Wound, Name = "Light", IsActive = true },
                new CharacterEffect { Id = Guid.NewGuid(), EffectType = EffectType.Wound, Name = "Serious", IsActive = true }
            }
        };

        // Act
        var info = portal.FetchChild(tableChar, character);

        // Assert - should be "Light x2, Serious" or similar
        Assert.IsTrue(info.WoundSummary.Contains("Light x2"), $"WoundSummary should contain 'Light x2', got: {info.WoundSummary}");
        Assert.IsTrue(info.WoundSummary.Contains("Serious"), $"WoundSummary should contain 'Serious', got: {info.WoundSummary}");
    }

    [TestMethod]
    public void TableCharacterInfo_BuildsEffectSummary_WithDurations()
    {
        // Arrange
        var provider = InitServices();
        var portal = provider.GetRequiredService<IChildDataPortal<TableCharacterInfo>>();

        var tableChar = new TableCharacter
        {
            TableId = Guid.NewGuid(),
            CharacterId = 1,
            PlayerId = 42,
            JoinedAt = DateTime.UtcNow,
            ConnectionStatus = ConnectionStatus.Connected
        };

        var character = new Character
        {
            Id = 1,
            PlayerId = 42,
            Name = "Test Character",
            Species = "Human",
            FatValue = 10,
            FatBaseValue = 10,
            VitValue = 15,
            VitBaseValue = 15,
            ActionPointAvailable = 6,
            ActionPointMax = 6,
            Effects = new List<CharacterEffect>
            {
                new CharacterEffect { Id = Guid.NewGuid(), EffectType = EffectType.Buff, Name = "Shield Spell", IsActive = true, RoundsRemaining = 5 },
                new CharacterEffect { Id = Guid.NewGuid(), EffectType = EffectType.Buff, Name = "Blessed", IsActive = true, RoundsRemaining = null },
                new CharacterEffect { Id = Guid.NewGuid(), EffectType = EffectType.Poison, Name = "Poison", IsActive = true, RoundsRemaining = 3 }
            }
        };

        // Act
        var info = portal.FetchChild(tableChar, character);

        // Assert
        Assert.IsTrue(info.EffectSummary.Contains("Shield Spell (5 rnd)"), $"EffectSummary should contain 'Shield Spell (5 rnd)', got: {info.EffectSummary}");
        Assert.IsTrue(info.EffectSummary.Contains("Blessed"), $"EffectSummary should contain 'Blessed', got: {info.EffectSummary}");
        Assert.IsTrue(info.EffectSummary.Contains("Poison (3 rnd)"), $"EffectSummary should contain 'Poison (3 rnd)', got: {info.EffectSummary}");
        // Blessed should NOT have " rnd" since it has no duration
        Assert.IsFalse(info.EffectSummary.Contains("Blessed ("), $"EffectSummary should not have duration for Blessed, got: {info.EffectSummary}");
    }

    [TestMethod]
    [DataRow(1, 0, "Full round: Rest", "Rest", "until the end of the round")]
    [DataRow(3, 1, "3 rounds: Pick the lock", "Pick the lock", "round 2 of 3, until the end of round 3")]
    public void TableCharacterInfo_FullRoundAction_SaysWhatAndUntilWhen(int rounds, int progress, string effectName, string name, string until)
    {
        var provider = InitServices();
        var portal = provider.GetRequiredService<IChildDataPortal<TableCharacterInfo>>();
        var state = GameMechanics.Effects.Behaviors.ConcentrationState.FromJson(
            GameMechanics.Effects.Behaviors.ConcentrationBehavior.CreateFullRoundActionState(new GameMechanics.Combat.FullRoundActionPayload
            {
                Kind = name == "Rest" ? GameMechanics.Combat.FullRoundActionKind.Rest : GameMechanics.Combat.FullRoundActionKind.Action,
                Name = name,
                Rounds = rounds
            }))!;
        state.CurrentProgress = progress;
        var character = new Character
        {
            Id = 1, PlayerId = 42, Name = "Alia", Species = "Human",
            FatValue = 10, FatBaseValue = 10, VitValue = 15, VitBaseValue = 15, ActionPointAvailable = 0, ActionPointMax = 6,
            Effects = [new CharacterEffect { Id = Guid.NewGuid(), EffectType = EffectType.Concentration, Name = effectName, IsActive = true, CustomProperties = state.Serialize() }]
        };

        var info = portal.FetchChild(new TableCharacter { TableId = Guid.NewGuid(), CharacterId = 1, PlayerId = 42, JoinedAt = DateTime.UtcNow }, character);

        Assert.IsTrue(info.IsConcentrating);
        Assert.AreEqual(name, info.FullRoundAction);
        Assert.AreEqual(until, info.FullRoundUntil);
    }

    [TestMethod]
    public void TableCharacterInfo_OtherConcentration_NoFullRoundAction()
    {
        var provider = InitServices();
        var portal = provider.GetRequiredService<IChildDataPortal<TableCharacterInfo>>();
        var character = new Character
        {
            Id = 1, PlayerId = 42, Name = "Alia", Species = "Human",
            FatValue = 10, FatBaseValue = 10, VitValue = 15, VitBaseValue = 15, ActionPointAvailable = 6, ActionPointMax = 6,
            Effects = [new CharacterEffect { Id = Guid.NewGuid(), EffectType = EffectType.Concentration, Name = "Concentrating: Lockpick", IsActive = true,
                CustomProperties = GameMechanics.Effects.Behaviors.ConcentrationBehavior.CreatePreUseSkillState("lock", "Lockpick", 3) }]
        };

        var info = portal.FetchChild(new TableCharacter { TableId = Guid.NewGuid(), CharacterId = 1, PlayerId = 42, JoinedAt = DateTime.UtcNow }, character);

        Assert.AreEqual("", info.FullRoundAction);
        Assert.AreEqual("", info.FullRoundUntil);
    }

    [TestMethod]
    public void TableCharacterInfo_HandlesNullEffectsList_Gracefully()
    {
        // Arrange
        var provider = InitServices();
        var portal = provider.GetRequiredService<IChildDataPortal<TableCharacterInfo>>();

        var tableChar = new TableCharacter
        {
            TableId = Guid.NewGuid(),
            CharacterId = 1,
            PlayerId = 42,
            JoinedAt = DateTime.UtcNow,
            ConnectionStatus = ConnectionStatus.Connected
        };

        var character = new Character
        {
            Id = 1,
            PlayerId = 42,
            Name = "Test Character",
            Species = "Human",
            FatValue = 10,
            FatBaseValue = 10,
            VitValue = 15,
            VitBaseValue = 15,
            ActionPointAvailable = 6,
            ActionPointMax = 6,
            Effects = null! // Explicitly null
        };

        // Act
        var info = portal.FetchChild(tableChar, character);

        // Assert - should handle null gracefully
        Assert.AreEqual(0, info.WoundCount, "WoundCount should be 0 for null effects");
        Assert.AreEqual(0, info.EffectCount, "EffectCount should be 0 for null effects");
        Assert.AreEqual("", info.WoundSummary, "WoundSummary should be empty for null effects");
        Assert.AreEqual("", info.EffectSummary, "EffectSummary should be empty for null effects");
    }
}
