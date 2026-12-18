using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Agents;
using GameMechanics.Combat;
using GameMechanics.Powers;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Review finding 5: a character that is gone (the GM deleted him while a read was under way) must not break
/// the table's reads. The data portal wraps a fetch's failures (DataPortalException, then CallMethodException,
/// then the fetch's own NotFoundException), so <see cref="NpcTurnWatcher"/> and the agent's pending attacks
/// catch a missing character the way <c>ExtendedActionService.IsGone</c> does - with the shared helper - and
/// skip that NPC. The character DAL below plays the gone NPC: the table list still reads him (the first fetch
/// after arming succeeds), and his full fetch - the watcher's concentration read, the view's reaction read -
/// fails as if the GM had deleted him in between.
/// </summary>
[TestClass]
public class NpcAgentGoneTests : TestBase
{
    private int? _goneFor;
    private int _goneCalls;

    /// <summary>What the armed NPC's full fetch throws from the second call on: a gone <see
    /// cref="NotFoundException"/> by default, or whatever the test arms (task C finding 4's other failure).</summary>
    private Exception? _failWith;

    /// <summary>The character DAL, except that the NPC the test arms is gone after the table list reads him.</summary>
    private sealed class GoneCharacterDal(ICharacterDal inner, NpcAgentGoneTests test) : ICharacterDal
    {
        public Task<Character> GetCharacterAsync(int id)
        {
            // The table list's read of him (the first call after arming) succeeds; every later one is gone
            // (or fails with whatever the test armed - task C finding 4's other failure)
            if (test._goneFor == id && ++test._goneCalls >= 2)
                throw test._failWith ?? new NotFoundException($"No character {id}.");
            return inner.GetCharacterAsync(id);
        }

        public async Task<List<Character>> GetCharactersByIdsAsync(IEnumerable<int> ids)
        {
            var characters = await inner.GetCharactersByIdsAsync(ids);
            if (test._goneFor is { } gone)
                // The watcher's cheap read (review finding 8) says he holds a concentration, so it fetches him
                // in full - where he is gone (finding 5's skip); the stored row it reads is his
                foreach (var character in characters.Where(c => c.Id == gone))
                    character.Effects.Add(new CharacterEffect
                    {
                        CharacterId = character.Id, EffectType = EffectType.Concentration, Name = "Concentrating"
                    });
            return characters;
        }

        public Task<Character> SaveCharacterAsync(Character character) => inner.SaveCharacterAsync(character);
        public Character GetBlank() => inner.GetBlank();
        public Task<List<Character>> GetCharactersAsync(int playerId) => inner.GetCharactersAsync(playerId);
        public Task<List<Character>> GetAllCharactersAsync() => inner.GetAllCharactersAsync();
        public Task<List<Character>> GetNpcTemplatesAsync() => inner.GetNpcTemplatesAsync();
        public Task<List<Character>> GetArchivedNpcsAsync() => inner.GetArchivedNpcsAsync();
        public Task DeleteCharacterAsync(int id) => inner.DeleteCharacterAsync(id);
    }

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IDiceRoller>(new DeterministicDiceRoller());
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
        // Registered last, so it replaces the SQLite character DAL
        services.AddTransient<ICharacterDal>(sp => new GoneCharacterDal(
            new Threa.Dal.Sqlite.CharacterDal(sp.GetRequiredService<Threa.Dal.Sqlite.SqliteDatabase>()), this));
    }

    private async Task<(Guid TableId, int Brigand, int Guard)> SetupAsync()
    {
        InitServices();
        var table = await Services!.GetRequiredService<ITableDal>().SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, CurrentRound = 1, IsInCombat = false,
            StartTimeSeconds = 100_000
        });
        var brigand = await CharacterAsync("Brigand", table.Id, isNpc: true);
        var guard = await CharacterAsync("Guard", table.Id, isNpc: false);
        return (table.Id, brigand.Id, guard.Id);
    }

    private async Task<CharacterEdit> CharacterAsync(string name, Guid tableId, bool isNpc)
    {
        var characters = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var character = characters.Create(42);
        character.Name = name;
        character.IsNpc = isNpc;
        character = await character.SaveAsync();
        await Services!.GetRequiredService<ITableDal>().AddCharacterToTableAsync(new TableCharacter
        {
            TableId = tableId, CharacterId = character.Id, PlayerId = 42, CharacterName = name
        });
        return await characters.FetchAsync(character.Id);
    }

    [TestMethod]
    public async Task Wait_NpcGoneSinceTheListWasRead_SkipsHimInsteadOfBreaking()
    {
        var (tableId, brigand, _) = await SetupAsync();
        var watcher = Services!.GetRequiredService<NpcTurnWatcher>();
        var baseline = await watcher.PeekAsync(tableId);

        // The GM deletes Brigand in between: the table list still reads him (the watcher's cheap read even
        // says he holds a concentration), but his full fetch is gone
        _goneFor = brigand;
        _goneCalls = 0;

        // Before the fix the wrapped NotFoundException broke the whole read; now he is skipped
        var after = await watcher.PeekAsync(tableId, baseline.Cursor);
        Assert.AreEqual("TimedOut", after.Status, "The read came back whole, with nothing for the agent to decide");
        Assert.IsFalse(after.Needs.Any(n => n.NpcIds.Contains(brigand)), "The gone NPC is skipped");
    }

    [TestMethod]
    public async Task PendingAttacks_NpcGoneSinceTheListWasRead_SkipsHisAttackInsteadOfBreaking()
    {
        var (tableId, brigand, guard) = await SetupAsync();

        // Guard attacks Brigand; the attack waits for its defense
        SignIn(42);
        var guardCharacter = await Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(guard);
        var attackOptions = await AttackOptions.ForCharacterAsync(guardCharacter,
            Services!.GetRequiredService<ICharacterItemDal>(), Services!.GetRequiredService<IItemTemplateDal>(),
            Services!.GetRequiredService<ISkillDal>());
        var attackData = attackOptions.BuildMelee(null, new AttackChoices { UsePhysicality = false });
        await Services!.GetRequiredService<ITargetingInteractionManager>()
            .StartInteractionAsync(tableId, guard, "Guard", brigand, "Brigand", attackData);

        // The GM deletes Brigand in between: the table list still reads him, but the view's full fetch of the
        // defender (for the instants it could cast as the defense) is gone
        _goneFor = brigand;
        _goneCalls = 0;
        SignInAsAgent(tableId);

        // Before the fix the wrapped NotFoundException broke the whole list; now the gone NPC's attack is skipped
        var pending = await Services!.GetRequiredService<NpcAgentView>().GetPendingAttacksAsync(tableId);
        Assert.IsFalse(pending.Any(p => p.DefenderId == brigand), "The gone NPC's attack is skipped");
        Assert.IsFalse(pending.Any(), "No other attacks: the list came back whole");
    }

    [TestMethod]
    public async Task PendingAttacks_OneAttackSReactionReadFails_ListsItWithoutItsReactions()
    {
        var (tableId, brigand, guard) = await SetupAsync();

        // Task C finding 4: one attack's reaction read failing for any other reason must not fail the whole
        // get_pending_attacks. An instant the NPC defenders know (Flash), so a healthy defender's attack
        // lists its reactions and the failing one's absence is what the fix shows
        var skills = Services!.GetRequiredService<ISkillDal>();
        await skills.SaveSkillAsync(new Skill
        {
            Id = "flash", Name = "Flash", Category = SkillCategory.Spell, PrimaryAttribute = "WIL", IsMagic = true,
            Untrained = 7, Trained = 4,
            Power = new PowerSettings
            {
                Speed = PowerSpeed.Instant,
                PoolCosts = [new PowerPoolCost { Pool = PowerPools.Mana("fire"), Amount = 1 }],
                Check = new PowerCheck { Kind = PowerCheckKind.FixedTV, TV = 8 },
                Outcome = new PowerOutcome(),
                Lasting = new PowerLasting { Kind = PowerLastingKind.Instant }
            }
        });
        var characters = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        async Task WithFlashAsync(int id)
        {
            var character = await characters.FetchAsync(id);
            var flash = await character.Skills.AddSkillAsync("Flash",
                Services!.GetRequiredService<IDataPortal<GameMechanics.Reference.SkillList>>(),
                Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
            flash.Level = 3;
            character = await character.SaveAsync();
        }
        await WithFlashAsync(brigand);
        var sentinel = await CharacterAsync("Sentinel", tableId, isNpc: true);
        await WithFlashAsync(sentinel.Id);
        sentinel = await characters.FetchAsync(sentinel.Id); // the skill save above left this one stale
        var assailant = await CharacterAsync("Assailant", tableId, isNpc: true);
        // The defender can act (the AP and FAT a reaction needs) and the attacker has something to build
        // the melee with
        sentinel.ActionPoints.Available = 6;
        sentinel.Fatigue.Value = 10;
        sentinel = await sentinel.SaveAsync();
        assailant.ActionPoints.Available = 6;
        assailant.Fatigue.Value = 10;
        assailant = await assailant.SaveAsync();

        // Two attacks wait for their defense: Guard's on Brigand (whose reaction read will fail) and the
        // Assailant's on Sentinel (a healthy read)
        SignIn(42);
        var guardCharacter = await characters.FetchAsync(guard);
        var attackOptions = await AttackOptions.ForCharacterAsync(guardCharacter,
            Services!.GetRequiredService<ICharacterItemDal>(), Services!.GetRequiredService<IItemTemplateDal>(),
            Services!.GetRequiredService<ISkillDal>());
        var attackData = attackOptions.BuildMelee(null, new AttackChoices { UsePhysicality = false });
        await Services!.GetRequiredService<ITargetingInteractionManager>()
            .StartInteractionAsync(tableId, guard, "Guard", brigand, "Brigand", attackData);
        var assailantCharacter = await characters.FetchAsync(assailant.Id);
        var assailantOptions = await AttackOptions.ForCharacterAsync(assailantCharacter,
            Services!.GetRequiredService<ICharacterItemDal>(), Services!.GetRequiredService<IItemTemplateDal>(),
            Services!.GetRequiredService<ISkillDal>());
        await Services!.GetRequiredService<ITargetingInteractionManager>()
            .StartInteractionAsync(tableId, assailant.Id, "Assailant", sentinel.Id, "Sentinel",
                assailantOptions.BuildMelee(null, new AttackChoices { UsePhysicality = false }));

        // Brigand's reaction read fails for a reason other than being gone (the data portal wraps it): the
        // attack is listed without its reactions, the failure logged, and the healthy attack comes through
        SignInAsAgent(tableId);
        _goneFor = brigand;
        _goneCalls = 0;
        _failWith = new OperationFailedException("The library is closed.");

        var pending = await Services!.GetRequiredService<NpcAgentView>().GetPendingAttacksAsync(tableId);
        Assert.AreEqual(2, pending.Count, "Both attacks are listed - the whole read no longer fails");
        Assert.IsNull(pending.Single(p => p.DefenderId == brigand).Reactions,
            "The attack whose reaction read failed is listed without its reactions");
        var onSentinel = pending.Single(p => p.DefenderId == sentinel.Id);
        Assert.IsNotNull(onSentinel.Reactions, "The healthy attack lists its reactions");
        Assert.IsTrue(onSentinel.Reactions!.Any(r => r.SkillId == "flash"), "Flash is among them");
    }
}
