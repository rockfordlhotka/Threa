using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Effects;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// End-of-round and time-skip processing for a whole table (<see cref="TimeAdvancementService"/>).
/// </summary>
[TestClass]
public class TimeAdvancementServiceTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private async Task<Guid> AddTableAsync()
    {
        var table = await Services!.GetRequiredService<ITableDal>().SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Camp", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, CurrentRound = 1, IsInCombat = true
        });
        return table.Id;
    }

    private async Task<CharacterEdit> AddCharacterAsync(Guid tableId, string name)
    {
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var character = portal.Create(42);
        character.Name = name;
        character = await character.SaveAsync();
        await Services!.GetRequiredService<ITableDal>().AddCharacterToTableAsync(new TableCharacter
        {
            TableId = tableId, CharacterId = character.Id, PlayerId = 42, JoinedAt = DateTime.UtcNow
        });
        return character;
    }

    [TestMethod]
    public async Task AdvanceRounds_HealerFinishesTreatment_PatientSavedFirstStillGetsTheHealing()
    {
        InitServices();
        var tableId = await AddTableAsync();
        // The patient joins first, so it is processed (and used to be saved) before the healer
        var patient = await AddCharacterAsync(tableId, "Patient");
        var healer = await AddCharacterAsync(tableId, "Healer");

        // The patient is short of FAT and VIT
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await characterDal.GetCharacterAsync(patient.Id);
        dto.FatValue = 1;
        dto.VitValue = 1;
        await characterDal.SaveCharacterAsync(dto);

        // The healer's treatment (SV 3) completes at the end of this round
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var effects = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();
        healer = await portal.FetchAsync(healer.Id);
        healer.Effects.AddEffect(effects.CreateChild(EffectType.Concentration, "Treating: Patient", null, null,
            ConcentrationBehavior.CreateMedicalHealingState(patient.Id, "Patient", healer.Id, "Healer", "First-Aid",
                successValue: 3, concentrationRounds: 1)));
        _ = await healer.SaveAsync();

        var result = await Services!.GetRequiredService<TimeAdvancementService>().AdvanceRoundsAsync(tableId, 1);

        Assert.AreEqual(0, result.Errors.Count, string.Join("; ", result.Errors));
        CollectionAssert.AreEquivalent(new[] { patient.Id, healer.Id }, result.UpdatedCharacterIds);
        var stored = await portal.FetchAsync(patient.Id);
        Assert.IsTrue(stored.Fatigue.PendingHealing > 0 || stored.Fatigue.Value > 1,
            "The healing the healer's completed treatment gave the patient was saved");
        Assert.IsTrue(stored.Vitality.PendingHealing > 0 || stored.Vitality.Value > 1);
        Assert.IsFalse((await portal.FetchAsync(healer.Id)).Effects.Any(e => e.EffectType == EffectType.Concentration),
            "The treatment is over");
    }
}
