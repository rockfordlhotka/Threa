using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Threading.Tasks;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

[TestClass]
public class TableAndJoinRequestDalTests : TestBase
{
    private async Task<(Threa.Dal.Dto.Player player, Character character, GameTable table)> SeedAsync(IServiceProvider provider)
    {
        var player = await AddPlayerAsync(new Threa.Dal.Dto.Player { Id = 0, Email = "alice", Name = "Alice" });
        var characterDal = provider.GetRequiredService<ICharacterDal>();
        var character = await characterDal.SaveCharacterAsync(new Character { PlayerId = player.Id, Name = "Thorn", Species = "Human" });
        var tableDal = provider.GetRequiredService<ITableDal>();
        var table = await tableDal.SaveTableAsync(new GameTable { Id = Guid.NewGuid(), Name = "Friday game", GameMasterId = 99 });
        return (player, character, table);
    }

    [TestMethod]
    public async Task GetTableCharactersAsync_CharacterAttached_ReturnsPlayerName()
    {
        var provider = InitServices(seedData: false);
        var (player, character, table) = await SeedAsync(provider);
        var tableDal = provider.GetRequiredService<ITableDal>();

        await tableDal.AddCharacterToTableAsync(new TableCharacter
        {
            TableId = table.Id,
            CharacterId = character.Id,
            PlayerId = player.Id,
            JoinedAt = DateTime.UtcNow
        });

        var rows = await tableDal.GetTableCharactersAsync(table.Id);
        Assert.HasCount(1, rows);
        Assert.AreEqual("Thorn", rows[0].CharacterName);
        Assert.AreEqual("Alice", rows[0].PlayerName);
    }

    [TestMethod]
    public async Task GetTableCharactersAsync_LegacyRowWithZeroPlayerIdColumn_ReturnsPlayerName()
    {
        var provider = InitServices(seedData: false);
        var (player, character, table) = await SeedAsync(provider);
        var tableDal = provider.GetRequiredService<ITableDal>();
        await tableDal.AddCharacterToTableAsync(new TableCharacter
        {
            TableId = table.Id,
            CharacterId = character.Id,
            PlayerId = player.Id,
            JoinedAt = DateTime.UtcNow
        });

        // Rows written by older versions have 0 in the PlayerId column
        var connection = provider.GetRequiredService<SqliteConnection>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE TableCharacters SET PlayerId = 0";
            await command.ExecuteNonQueryAsync();
        }

        var rows = await tableDal.GetTableCharactersAsync(table.Id);
        Assert.AreEqual("Alice", rows[0].PlayerName);
    }

    [TestMethod]
    public async Task DeleteCharacterAsync_PendingJoinRequest_RemovesRequest()
    {
        var provider = InitServices(seedData: false);
        var (player, character, table) = await SeedAsync(provider);
        var joinDal = provider.GetRequiredService<IJoinRequestDal>();
        var request = await joinDal.SaveRequestAsync(new JoinRequest
        {
            Id = Guid.NewGuid(),
            CharacterId = character.Id,
            TableId = table.Id,
            PlayerId = player.Id,
            Status = JoinRequestStatus.Pending,
            RequestedAt = DateTime.UtcNow
        });
        Assert.AreEqual(1, await joinDal.GetPendingCountForTableAsync(table.Id));

        await provider.GetRequiredService<ICharacterDal>().DeleteCharacterAsync(character.Id);

        Assert.AreEqual(0, await joinDal.GetPendingCountForTableAsync(table.Id));
        Assert.IsNull(await joinDal.GetRequestAsync(request.Id));
    }
}
