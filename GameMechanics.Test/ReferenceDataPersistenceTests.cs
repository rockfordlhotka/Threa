using Csla;
using Csla.Configuration;
using GameMechanics.Reference;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Species and magic schools are stored in SQLite, so edits survive a restart.
/// A "restart" here is a second service provider (new connection, new DAL instances)
/// opened against the same database file.
/// </summary>
[TestClass]
public class ReferenceDataPersistenceTests : TestBase
{
    /// <summary>
    /// Opens a second service provider on the current test database. Dispose it in the test.
    /// </summary>
    private ServiceProvider Restart()
    {
        var services = new ServiceCollection();
        services.AddCsla();
        services.AddTestSqlite(DbPath!);
        return services.BuildServiceProvider();
    }

    // ---- Species ----

    [TestMethod]
    public async Task GetAllSpeciesAsync_FreshDatabase_ReturnsDefaultSpecies()
    {
        var provider = InitServices(seedData: false);
        var dal = provider.GetRequiredService<ISpeciesDal>();

        var species = await dal.GetAllSpeciesAsync();

        CollectionAssert.AreEqual(
            new[] { "Human", "Elf", "Dwarf", "Halfling", "Orc" },
            species.Select(s => s.Id).ToArray());
        var orc = species.Single(s => s.Id == "Orc");
        Assert.AreEqual(2, orc.AttributeModifiers.Single(m => m.AttributeName == "STR").Modifier);
        Assert.AreEqual(-1, orc.AttributeModifiers.Single(m => m.AttributeName == "SOC").Modifier);
    }

    [TestMethod]
    public async Task SaveSpeciesAsync_NewSpecies_PersistsAcrossRestart()
    {
        var provider = InitServices();
        await provider.GetRequiredService<ISpeciesDal>().SaveSpeciesAsync(new Species
        {
            Id = "Gnome",
            Name = "Gnome",
            Description = "Small and clever.",
            AttributeModifiers = [new SpeciesAttributeModifier { AttributeName = "INT", Modifier = 2 }]
        });

        using var restartedProvider = Restart();
        var dal = restartedProvider.GetRequiredService<ISpeciesDal>();
        var gnome = await dal.GetSpeciesAsync("Gnome");

        Assert.AreEqual("Small and clever.", gnome.Description);
        Assert.AreEqual(2, gnome.AttributeModifiers.Single(m => m.AttributeName == "INT").Modifier);
        Assert.AreEqual(6, (await dal.GetAllSpeciesAsync()).Count);
    }

    [TestMethod]
    public async Task SaveSpeciesAsync_ExistingSpecies_ReplacesRecord()
    {
        var provider = InitServices();
        var dal = provider.GetRequiredService<ISpeciesDal>();
        var elf = await dal.GetSpeciesAsync("Elf");
        elf.Description = "Edited elves.";
        elf.AttributeModifiers = [new SpeciesAttributeModifier { AttributeName = "WIL", Modifier = 1 }];
        await dal.SaveSpeciesAsync(elf);

        using var restartedProvider = Restart();
        var restarted = restartedProvider.GetRequiredService<ISpeciesDal>();
        var reloaded = await restarted.GetSpeciesAsync("Elf");

        Assert.AreEqual("Edited elves.", reloaded.Description);
        Assert.AreEqual(1, reloaded.AttributeModifiers.Count);
        Assert.AreEqual("WIL", reloaded.AttributeModifiers[0].AttributeName);
        Assert.AreEqual(5, (await restarted.GetAllSpeciesAsync()).Count);
    }

    [TestMethod]
    public async Task DeleteSpeciesAsync_DefaultSpecies_StaysDeletedAfterRestart()
    {
        var provider = InitServices();
        await provider.GetRequiredService<ISpeciesDal>().DeleteSpeciesAsync("Orc");

        using var restartedProvider = Restart();
        var dal = restartedProvider.GetRequiredService<ISpeciesDal>();

        var species = await dal.GetAllSpeciesAsync();
        Assert.AreEqual(4, species.Count);
        Assert.IsFalse(species.Any(s => s.Id == "Orc"));
        await Assert.ThrowsExactlyAsync<NotFoundException>(() => dal.GetSpeciesAsync("Orc"));
    }

    [TestMethod]
    public async Task GetSpeciesAsync_MissingId_ThrowsNotFoundException()
    {
        var provider = InitServices();
        var dal = provider.GetRequiredService<ISpeciesDal>();

        await Assert.ThrowsExactlyAsync<NotFoundException>(() => dal.GetSpeciesAsync("Nope"));
    }

    [TestMethod]
    public async Task DeleteSpecies_Human_Refused()
    {
        var provider = InitServices();
        var dal = provider.GetRequiredService<ISpeciesDal>();

        var ex = await Assert.ThrowsAsync<Csla.DataPortalException>(
            () => provider.GetRequiredService<Csla.IDataPortal<GameMechanics.Reference.SpeciesEdit>>().DeleteAsync("Human"));
        Assert.IsInstanceOfType<InvalidOperationException>(ex.BusinessException);
        Assert.AreEqual("Human", (await dal.GetSpeciesAsync("Human")).Id);
    }

    [TestMethod]
    public async Task GetAllSpeciesAsync_ResultMutated_StoreUnchanged()
    {
        var provider = InitServices();
        var dal = provider.GetRequiredService<ISpeciesDal>();

        var first = await dal.GetAllSpeciesAsync();
        first.Single(s => s.Id == "Elf").Description = "mutated";
        first.Clear();

        var second = await dal.GetAllSpeciesAsync();
        Assert.AreEqual(5, second.Count);
        Assert.AreNotEqual("mutated", second.Single(s => s.Id == "Elf").Description);
    }

    [TestMethod]
    public async Task SpeciesList_SavedSpecies_AvailableAfterRestart()
    {
        var provider = InitServices();
        await provider.GetRequiredService<ISpeciesDal>().SaveSpeciesAsync(new Species
        {
            Id = "Gnome",
            Name = "Gnome",
            Description = "Small and clever.",
            AttributeModifiers = [new SpeciesAttributeModifier { AttributeName = "INT", Modifier = 2 }]
        });

        using var restartedProvider = Restart();
        var portal = restartedProvider.GetRequiredService<IDataPortal<SpeciesList>>();
        var list = await portal.FetchAsync();

        Assert.AreEqual("Human", list[0].Id);
        Assert.AreEqual(2, list.Single(s => s.Id == "Gnome").GetModifier("INT"));
    }

    // ---- Magic schools ----

    [TestMethod]
    public async Task GetAllSchoolsAsync_FreshDatabase_ReturnsCoreSchools()
    {
        var provider = InitServices(seedData: false);
        var dal = provider.GetRequiredService<IMagicSchoolDal>();

        var schools = await dal.GetAllSchoolsAsync();

        CollectionAssert.AreEqual(
            new[] { "fire", "water", "light", "life" },
            schools.Select(s => s.Id).ToArray());
        Assert.IsTrue(schools.All(s => s.IsCore && s.IsActive));
        Assert.AreEqual("water-mana", schools.Single(s => s.Id == "water").ManaSkillId);
    }

    [TestMethod]
    public async Task SaveSchoolAsync_NewSchool_PersistsAcrossRestart()
    {
        var provider = InitServices();
        await provider.GetRequiredService<IMagicSchoolDal>().SaveSchoolAsync(new MagicSchoolDefinition
        {
            Id = "shadow",
            Name = "Shadow",
            Description = "Darkness and concealment.",
            ManaSkillId = "shadow-mana",
            DisplayOrder = 5
        });

        using var restartedProvider = Restart();
        var dal = restartedProvider.GetRequiredService<IMagicSchoolDal>();
        var shadow = await dal.GetSchoolAsync("shadow");

        Assert.IsNotNull(shadow);
        Assert.AreEqual("Darkness and concealment.", shadow.Description);
        Assert.AreEqual("shadow-mana", shadow.ManaSkillId);
        Assert.IsFalse(shadow.IsCore);
        Assert.AreEqual(5, (await dal.GetAllSchoolsAsync()).Count);
    }

    [TestMethod]
    public async Task SaveSchoolAsync_ExistingSchool_ReplacesRecord()
    {
        var provider = InitServices();
        var dal = provider.GetRequiredService<IMagicSchoolDal>();
        var fire = await dal.GetSchoolAsync("fire");
        Assert.IsNotNull(fire);
        fire.ColorCode = "#000000";
        fire.IsActive = false;
        await dal.SaveSchoolAsync(fire);

        using var restartedProvider = Restart();
        var restarted = restartedProvider.GetRequiredService<IMagicSchoolDal>();
        var reloaded = await restarted.GetSchoolAsync("fire");

        Assert.IsNotNull(reloaded);
        Assert.AreEqual("#000000", reloaded.ColorCode);
        Assert.IsFalse(reloaded.IsActive);
        Assert.AreEqual(4, (await restarted.GetAllSchoolsAsync()).Count);
    }

    [TestMethod]
    public async Task DeleteSchoolAsync_CustomSchool_StaysDeletedAfterRestart()
    {
        var provider = InitServices();
        var dal = provider.GetRequiredService<IMagicSchoolDal>();
        await dal.SaveSchoolAsync(new MagicSchoolDefinition { Id = "shadow", Name = "Shadow" });
        await dal.DeleteSchoolAsync("shadow");

        using var restartedProvider = Restart();
        var restarted = restartedProvider.GetRequiredService<IMagicSchoolDal>();

        Assert.IsNull(await restarted.GetSchoolAsync("shadow"));
        Assert.AreEqual(4, (await restarted.GetAllSchoolsAsync()).Count);
    }

    [TestMethod]
    public async Task DeleteSchool_CoreSchool_Refused()
    {
        var provider = InitServices();
        var dal = provider.GetRequiredService<IMagicSchoolDal>();

        var ex = await Assert.ThrowsAsync<Csla.DataPortalException>(
            () => provider.GetRequiredService<Csla.IDataPortal<GameMechanics.Magic.MagicSchoolDefinitionEdit>>().DeleteAsync("fire"));
        Assert.IsInstanceOfType<InvalidOperationException>(ex.BusinessException);
        Assert.IsNotNull(await dal.GetSchoolAsync("fire"));
    }

    [TestMethod]
    public async Task GetSchoolAsync_MissingId_ReturnsNull()
    {
        var provider = InitServices();
        var dal = provider.GetRequiredService<IMagicSchoolDal>();

        Assert.IsNull(await dal.GetSchoolAsync("nope"));
    }

    [TestMethod]
    public async Task GetAllSchoolsAsync_ResultMutated_StoreUnchanged()
    {
        var provider = InitServices();
        var dal = provider.GetRequiredService<IMagicSchoolDal>();

        var first = await dal.GetAllSchoolsAsync();
        first[0].Name = "mutated";
        first.Clear();

        var second = await dal.GetAllSchoolsAsync();
        Assert.AreEqual(4, second.Count);
        Assert.IsFalse(second.Any(s => s.Name == "mutated"));
    }
}
