using Csla.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Threading.Tasks;
using Threa.Dal;
using Threa.Dal.Sqlite;

namespace GameMechanics.Test;

/// <summary>
/// Secret answers are stored as BCrypt hashes; older plaintext answers still validate and are
/// hashed by migration 5 or the next save.
/// </summary>
[TestClass]
public class SecretAnswerHashTests : TestBase
{
    private async Task ExecuteAsync(string sql)
    {
        using var connection = Services!.GetRequiredService<SqliteDatabase>().Open();
        using var command = connection.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<int> AddPlaintextPlayerAsync(string email, string storedAnswer)
    {
        // As older versions stored it: the normalized answer itself
        await ExecuteAsync($@"INSERT INTO Players (Email, Json) VALUES ('{email}',
            json_object('Email', '{email}', 'Name', '{email}', 'SecretQuestion', 'Pet?', 'SecretAnswer', '{storedAnswer}', 'IsEnabled', json('true')))");
        return (await Services!.GetRequiredService<IPlayerDal>().GetPlayerByEmailAsync(email))!.Id;
    }

    [TestMethod]
    public async Task SavePlayerAsync_PlainAnswer_StoredAsBcryptHash()
    {
        InitServices(seedData: false);
        var dal = Services!.GetRequiredService<IPlayerDal>();

        var saved = await dal.SavePlayerAsync(new Threa.Dal.Dto.Player { Email = "bob", Name = "Bob", SecretAnswer = "fluffy" });

        var stored = (await dal.GetPlayerAsync(saved.Id))!.SecretAnswer;
        Assert.AreNotEqual("fluffy", stored);
        Assert.IsTrue(BCrypt.Net.BCrypt.Verify("fluffy", stored));
        Assert.IsTrue(await GameMechanics.Player.RecoveryAttempts.CheckAnswerAsync(dal, Services!.GetRequiredService<IUnitOfWork>(), "bob", "  Fluffy "));
    }

    [TestMethod]
    public async Task SavePlayerAsync_AnswerShapedLikeAHash_StillHashedAndValidates()
    {
        InitServices(seedData: false);
        var dal = Services!.GetRequiredService<IPlayerDal>();
        var answer = "$2a$10$" + new string('a', 53);

        var saved = await dal.SavePlayerAsync(new Threa.Dal.Dto.Player { Email = "odd", Name = "Odd", SecretAnswer = answer });

        Assert.AreNotEqual(answer, (await dal.GetPlayerAsync(saved.Id))!.SecretAnswer);
        Assert.IsTrue(await GameMechanics.Player.RecoveryAttempts.CheckAnswerAsync(dal, Services!.GetRequiredService<IUnitOfWork>(), "odd", answer));
    }

    [TestMethod]
    public async Task ValidateSecretAnswerAsync_OlderPlaintextAnswer_ValidatesAndHashesIt()
    {
        InitServices(seedData: false);
        var dal = Services!.GetRequiredService<IPlayerDal>();
        var id = await AddPlaintextPlayerAsync("carol", "rex");

        Assert.IsTrue(await GameMechanics.Player.RecoveryAttempts.CheckAnswerAsync(dal, Services!.GetRequiredService<IUnitOfWork>(), "carol", "Rex"));

        var stored = (await dal.GetPlayerAsync(id))!.SecretAnswer;
        Assert.IsTrue(BCrypt.Net.BCrypt.Verify("rex", stored), "hashed on first check");
        Assert.IsTrue(await GameMechanics.Player.RecoveryAttempts.CheckAnswerAsync(dal, Services!.GetRequiredService<IUnitOfWork>(), "carol", "rex"));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public async Task ValidateSecretAnswerAsync_NoAnswerOnRecord_ReturnsFalse(string answer)
    {
        InitServices(seedData: false);
        await AddPlaintextPlayerAsync("dave", "");

        Assert.IsFalse(await GameMechanics.Player.RecoveryAttempts.CheckAnswerAsync(Services!.GetRequiredService<IPlayerDal>(), Services!.GetRequiredService<IUnitOfWork>(), "dave", answer));
    }

    [TestMethod]
    public async Task EnsureSchema_PlaintextAnswersBeforeMigration5_HashesThem()
    {
        InitServices(seedData: false);
        var id = await AddPlaintextPlayerAsync("erin", "blue");
        // Back to a database that hasn't had migration 5
        await ExecuteAsync("DELETE FROM SchemaVersion WHERE Version >= 5");

        var services = new ServiceCollection();
        services.AddCsla();
        services.AddTestSqlite(DbPath!);
        await using (var restarted = services.BuildServiceProvider())
        {
            restarted.GetRequiredService<SqliteDatabase>().EnsureSchema();
        }

        var stored = (await Services!.GetRequiredService<IPlayerDal>().GetPlayerAsync(id))!.SecretAnswer;
        Assert.IsTrue(BCrypt.Net.BCrypt.Verify("blue", stored));
    }
}
