using Csla.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Threa.Dal;
using Threa.Dal.Sqlite;

namespace GameMechanics.Test;

/// <summary>
/// Base class for all tests that need a SQLite database.
/// Provides isolated test databases for each test class.
/// </summary>
public abstract class TestBase
{
    /// <summary>
    /// The service provider for the current test.
    /// </summary>
    protected ServiceProvider? Services { get; private set; }

    /// <summary>
    /// The path to the test database file.
    /// </summary>
    protected string? DbPath { get; private set; }

    /// <summary>
    /// Every database this test created (InitServices can run more than once per test).
    /// </summary>
    private readonly List<string> _dbPaths = [];

    /// <summary>
    /// Initializes the service provider with a fresh test database.
    /// </summary>
    /// <param name="seedData">Whether to seed test data into the database.</param>
    /// <returns>The configured service provider.</returns>
    protected ServiceProvider InitServices(bool seedData = true)
    {
        // Create unique test database file
        DbPath = Path.Combine(Path.GetTempPath(), $"test_{GetType().Name}_{Guid.NewGuid():N}.db");
        _dbPaths.Add(DbPath);

        var services = new ServiceCollection();
        services.AddCsla();
        // Registered after AddCsla, so it's the context manager CSLA uses (the last valid one)
        services.AddScoped<Csla.Core.IContextManager, TestContextManager>();
        services.AddTestSqlite(DbPath);
        ConfigureAdditionalServices(services);
        // Dice for business objects that roll (a new character's attributes); a class's own roller wins
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<IDiceRoller>(services, _ => new RandomDiceRoller());
        Services = services.BuildServiceProvider();

        // The business objects authorize every operation (GameMechanics/Security): tests run as an
        // administrator (player 42, the id they use) unless they sign in as someone else
        SignIn(42, GameMechanics.Player.Roles.Administrator, GameMechanics.Player.Roles.GameMaster, GameMechanics.Player.Roles.Player);

        if (seedData)
        {
            var seeder = new TestDataSeeder();
            seeder.SeedAllAsync(Services).GetAwaiter().GetResult();
        }

        return Services;
    }

    /// <summary>Makes <paramref name="playerId"/>, with <paramref name="roles"/>, the CSLA principal.</summary>
    protected void SignIn(int playerId, params string[] roles)
    {
        var claims = new List<System.Security.Claims.Claim> { new(System.Security.Claims.ClaimTypes.NameIdentifier, playerId.ToString()), new(System.Security.Claims.ClaimTypes.Name, $"player{playerId}") };
        claims.AddRange(roles.Select(r => new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, r)));
        SetPrincipal(new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(claims, "test")));
    }

    /// <summary>Makes an NPC agent for <paramref name="tableId"/> the CSLA principal.</summary>
    protected void SignInAsAgent(Guid tableId) =>
        SetPrincipal(new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new(GameMechanics.Security.ThreaPrincipal.AgentTableIdClaim, tableId.ToString()), new(System.Security.Claims.ClaimTypes.Name, "npc-agent")], "AgentKey")));

    /// <summary>An unauthenticated principal.</summary>
    protected void SignOut() =>
        SetPrincipal(new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity()));

    private void SetPrincipal(System.Security.Claims.ClaimsPrincipal principal) =>
        Services!.GetRequiredService<Csla.ApplicationContext>().User = principal;

    /// <summary>
    /// Override this method to register additional services.
    /// Called by InitServices before building the service provider.
    /// </summary>
    /// <param name="services">The service collection to add services to.</param>
    protected virtual void ConfigureAdditionalServices(IServiceCollection services)
    {
        // Default: no additional services
    }

    /// <summary>
    /// Cleans up test resources after each test.
    /// </summary>
    [TestCleanup]
    public virtual void Cleanup()
    {
        // DisposeAsync: some services (e.g. the in-memory publisher) are only IAsyncDisposable
        Services?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Services = null;

        // Disposing the provider returns its connection to Microsoft.Data.Sqlite's pool, which
        // keeps the file open; without this every delete below fails and the databases pile up
        // in %TEMP%. (Only idle pooled connections close, so other tests' open ones are safe.)
        SqliteConnection.ClearAllPools();

        foreach (var path in _dbPaths)
        {
            TryDelete(path);
            TryDelete(path + "-shm");
            TryDelete(path + "-wal");
        }
        _dbPaths.Clear();
        DbPath = null;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup errors
        }
    }

    /// <summary>
    /// Helper method to clear all players from the database.
    /// Use this in tests that need to verify first-user logic.
    /// </summary>
    protected async System.Threading.Tasks.Task ClearPlayersAsync()
    {
        if (Services == null)
            throw new InvalidOperationException("Services not initialized. Call InitServices() first.");

        var dal = Services.GetRequiredService<IPlayerDal>();
        var players = await dal.GetAllPlayersAsync();
        foreach (var player in players)
        {
            await dal.DeletePlayerAsync(player.Id);
        }
    }

    /// <summary>
    /// Helper method to add a player directly to the database.
    /// Use this in tests that need to set up specific player state.
    /// </summary>
    protected async System.Threading.Tasks.Task<Threa.Dal.Dto.Player> AddPlayerAsync(Threa.Dal.Dto.Player player)
    {
        if (Services == null)
            throw new InvalidOperationException("Services not initialized. Call InitServices() first.");

        var dal = Services.GetRequiredService<IPlayerDal>();
        return await dal.SavePlayerAsync(player);
    }

    /// <summary>
    /// Helper method to get a player by email.
    /// </summary>
    protected async System.Threading.Tasks.Task<Threa.Dal.Dto.Player?> GetPlayerByEmailAsync(string email)
    {
        if (Services == null)
            throw new InvalidOperationException("Services not initialized. Call InitServices() first.");

        var dal = Services.GetRequiredService<IPlayerDal>();
        return await dal.GetPlayerByEmailAsync(email);
    }
}
