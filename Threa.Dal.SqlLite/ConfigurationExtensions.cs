using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Threa.Dal.Sqlite;

namespace Threa.Dal;

public static class SqliteConfigurationExtensions
{
    /// <summary>
    /// Registers all SQLite DAL implementations for production use.
    /// </summary>
    public static void AddSqlite(this IServiceCollection services)
    {
        RegisterDalServices(services);
        services.AddSingleton(provider =>
        {
            var config = provider.GetService<IConfiguration>();
            var dbPath = config?["ConnectionStrings:Sqlite"] ?? "threa.db";
            return new SqliteDatabase(dbPath, provider.GetService<ILogger<SqliteDatabase>>());
        });
    }

    /// <summary>
    /// Registers all SQLite DAL implementations for testing with a specific database path.
    /// Each test class should use a unique database file for isolation.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="databasePath">Path to the test database file (e.g., test_{className}_{guid}.db).</param>
    public static void AddTestSqlite(this IServiceCollection services, string databasePath)
    {
        RegisterDalServices(services);
        services.AddSingleton(provider => new SqliteDatabase(databasePath, provider.GetService<ILogger<SqliteDatabase>>()));
    }

    private static void RegisterDalServices(IServiceCollection services)
    {
        // Each DAL call opens its own pooled connection (SqliteDatabase.Open), so the DALs
        // hold no connection and nothing lives for a whole Blazor circuit
        services.AddSingleton<IUnitOfWork>(provider => provider.GetRequiredService<SqliteDatabase>());
        services.AddTransient<IPlayerDal, PlayerDal>();
        services.AddTransient<ICharacterDal, CharacterDal>();
        services.AddTransient<IImageDal, ImageDal>();
        services.AddTransient<ISpeciesDal, SpeciesDal>();
        services.AddTransient<IItemTemplateDal, ItemTemplateDal>();
        services.AddTransient<ICharacterItemDal, CharacterItemDal>();
        services.AddTransient<IEffectDefinitionDal, EffectDefinitionDal>();
        services.AddTransient<ICharacterEffectDal, CharacterEffectDal>();
        services.AddTransient<IItemEffectDal, ItemEffectDal>();
        services.AddTransient<ISkillDal, SkillDal>();
        services.AddTransient<IMagicSchoolDal, MagicSchoolDal>();
        services.AddTransient<IPowerSourceDal, PowerSourceDal>();
        services.AddTransient<IExtendedActionDal, ExtendedActionDal>();
        services.AddTransient<ITableDal, TableDal>();
        services.AddTransient<IEffectTemplateDal, EffectTemplateDal>();
        services.AddTransient<IJoinRequestDal, JoinRequestDal>();
        services.AddTransient<IManaDal, ManaDal>();
        services.AddTransient<ISpellDefinitionDal, SpellDefinitionDal>();
        services.AddTransient<ILocationEffectDal, LocationEffectDal>();
        services.AddTransient<IMapDal, MapDal>();
        services.AddTransient<IMapImageDal, MapImageDal>();
        services.AddTransient<ISceneDal, SceneDal>();
        services.AddTransient<ISceneExplorationDal, SceneExplorationDal>();
    }
}
