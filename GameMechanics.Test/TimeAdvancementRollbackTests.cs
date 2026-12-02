using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;
using Threa.Dal.Sqlite;

namespace GameMechanics.Test;

/// <summary>
/// The end-of-round batch saves every character at the table or none: when one save fails,
/// the saves before it roll back.
/// </summary>
[TestClass]
public class TimeAdvancementRollbackTests : TestBase
{
    /// <summary>The character DAL, except that saving <see cref="FailSaveFor"/> fails.</summary>
    private sealed class FailingCharacterDal(ICharacterDal inner) : ICharacterDal
    {
        public static int? FailSaveFor { get; set; }

        public Task<Character> SaveCharacterAsync(Character character) =>
            character.Id == FailSaveFor
                ? throw new OperationFailedException("simulated save failure")
                : inner.SaveCharacterAsync(character);

        public Character GetBlank() => inner.GetBlank();
        public Task<List<Character>> GetCharactersAsync(int playerId) => inner.GetCharactersAsync(playerId);
        public Task<List<Character>> GetAllCharactersAsync() => inner.GetAllCharactersAsync();
        public Task<List<Character>> GetNpcTemplatesAsync() => inner.GetNpcTemplatesAsync();
        public Task<List<Character>> GetTableNpcsAsync(Guid tableId) => inner.GetTableNpcsAsync(tableId);
        public Task<List<string>> GetNpcCategoriesAsync() => inner.GetNpcCategoriesAsync();
        public Task<List<Character>> GetArchivedNpcsAsync() => inner.GetArchivedNpcsAsync();
        public Task<Character> GetCharacterAsync(int id) => inner.GetCharacterAsync(id);
        public Task DeleteCharacterAsync(int id) => inner.DeleteCharacterAsync(id);
    }

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
        // Registered last, so it replaces the SQLite character DAL
        services.AddTransient<ICharacterDal>(sp => new FailingCharacterDal(new CharacterDal(sp.GetRequiredService<SqliteDatabase>())));
    }

    [TestCleanup]
    public void ResetFailure() => FailingCharacterDal.FailSaveFor = null;

    [TestMethod]
    public async Task AdvanceRounds_SecondCharacterSaveFails_FirstCharacterSaveRolledBack()
    {
        InitServices();
        var tableDal = Services!.GetRequiredService<ITableDal>();
        var table = await tableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Camp", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, CurrentRound = 1, IsInCombat = true
        });
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var ids = new List<int>();
        foreach (var name in new[] { "First", "Second" })
        {
            var character = portal.Create(42);
            character.Name = name;
            character = await character.SaveAsync();
            await tableDal.AddCharacterToTableAsync(new TableCharacter
            {
                TableId = table.Id, CharacterId = character.Id, PlayerId = 42, JoinedAt = DateTime.UtcNow
            });
            ids.Add(character.Id);
        }
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var firstVersionBefore = (await characterDal.GetCharacterAsync(ids[0])).Version;
        FailingCharacterDal.FailSaveFor = ids[1];

        var result = await Services!.GetRequiredService<TimeAdvancementService>().AdvanceRoundsAsync(table.Id, 1);

        Assert.IsEmpty(result.UpdatedCharacterIds);
        Assert.IsTrue(result.Errors.Any(e => e.StartsWith("Nothing was saved")), string.Join("; ", result.Errors));
        Assert.AreEqual(firstVersionBefore, (await characterDal.GetCharacterAsync(ids[0])).Version,
            "the first character's save was rolled back with the second's failure");
    }
}
