using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Csla;
using GameMechanics.GamePlay;
using GameMechanics.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Agents;

/// <summary>
/// What <see cref="DevTestTableService.CreateAsync"/> makes: how many player characters (each with
/// its own dev player), the setting's theme, and whether to put up a battle-map scene.
/// </summary>
public sealed record DevTestTableOptions
{
    /// <summary>Player characters to create, 1 to 8 (default 3), each owned by its own new Player-role player.</summary>
    public int PcCount { get; init; } = 3;

    /// <summary>The table's theme (<see cref="GameSettings.All"/>); default Fantasy.</summary>
    public string Theme { get; init; } = GameSettings.Default;

    /// <summary>
    /// Also put up an active battle-map scene: a room with a closed door and the PCs' tokens on it
    /// (outside the room's east wall), so an agent can move its NPCs and open the door.
    /// </summary>
    public bool WithScene { get; init; } = true;
}

/// <summary>One player character of a dev test table: its character, the dev player that owns it, that player's sign-in email and password.</summary>
public sealed record DevTestPlayerCharacter(int CharacterId, string Name, int PlayerId, string PlayerName, string Email, string Password);

/// <summary>
/// What <see cref="DevTestTableService.CreateAsync"/> made: everything needed to point an agent at
/// the table's <c>/mcp</c> endpoint and for a human to sign in as the GM.
/// </summary>
public sealed record DevTestTableResult(
    Guid TableId,
    string TableName,
    int GameMasterPlayerId,
    string GameMasterPlayerName,
    string GameMasterEmail,
    string GameMasterPassword,
    IReadOnlyList<DevTestPlayerCharacter> PlayerCharacters,
    string AgentKey,
    int? SceneId);

/// <summary>What <see cref="DevTestTableService.RemoveAsync"/> came to.</summary>
public enum DevTestTableRemovalStatus
{
    /// <summary>The table and everything it brought went.</summary>
    Removed,
    /// <summary>No table with that id.</summary>
    TableNotFound,
    /// <summary>The table was not made by <see cref="DevTestTableService.CreateAsync"/>; it stays.</summary>
    NotADevTable,
}

/// <summary>What <see cref="DevTestTableService.RemoveAsync"/> did, with the message the HTTP layer returns.</summary>
public sealed record DevTestTableRemoval(DevTestTableRemovalStatus Status, string Message);

/// <summary>
/// Makes and removes the disposable dev test tables a real agent can be pointed at locally
/// (design/NPC_AGENT_MCP.md "Trying a real agent locally"). <see cref="CreateAsync"/> builds a GM
/// player, the player characters (activated, so they are playable), an Active table seating them
/// through the app's own join path (<see cref="TableCharacterAttacher"/>) in one unit of work, and
/// the table's agent key, all under the dev GM's own principal in one scope; a part-way failure
/// (including a cancellation) removes everything made so far before it rethrows. <see cref="RemoveAsync"/>
/// undoes a table only if it is one of these (a <c>devgm-</c> game master and a <c>[dev] </c> name);
/// its cleanup does not depend on the table's roster (see the method). The web app exposes them as
/// development-only endpoints; this service is never an MCP tool.
/// </summary>
public sealed class DevTestTableService
{
    /// <summary>The dev game masters' name prefix; <see cref="RemoveAsync"/> only removes tables whose GM carries it.</summary>
    public const string DevGameMasterNamePrefix = "devgm-";

    /// <summary>The dev tables' name prefix; <see cref="RemoveAsync"/> only removes tables whose name carries it.</summary>
    public const string DevTableNamePrefix = "[dev] ";

    private const int PcCountMax = 8;

    private readonly ITableDal _tableDal;
    private readonly IPlayerDal _playerDal;
    private readonly ICharacterDal _characterDal;
    private readonly ISceneDal _sceneDal;
    private readonly TableAgentKeyService _agentKeys;
    private readonly IServiceScopeFactory _scopes;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<DevTestTableService>? _logger;

    public DevTestTableService(
        ITableDal tableDal,
        IPlayerDal playerDal,
        ICharacterDal characterDal,
        ISceneDal sceneDal,
        TableAgentKeyService agentKeys,
        IServiceScopeFactory scopes,
        IUnitOfWork unitOfWork,
        ILogger<DevTestTableService>? logger = null)
    {
        _tableDal = tableDal;
        _playerDal = playerDal;
        _characterDal = characterDal;
        _sceneDal = sceneDal;
        _agentKeys = agentKeys;
        _scopes = scopes;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

    /// <summary>
    /// Creates a dev test table: a GM player (<c>devgm-&lt;8 hex&gt;</c>, role GameMaster), one player
    /// character per dev player (<c>devpc-&lt;8 hex&gt;-&lt;n&gt;</c>, role Player, random password,
    /// activated so it is playable), an Active table (theme option, name <c>[dev] &lt;8 hex&gt;</c>)
    /// with the dev GM as its game master and the PCs seated through <see cref="TableCharacterAttacher"/>
    /// (the app's own join path: playable check, roster row, first-played chronicle, the table's
    /// setting) in one unit of work, and the table's agent key. With <see cref="DevTestTableOptions.WithScene"/>,
    /// an active battle-map scene too: a room with a closed door and the PCs' tokens east of it.
    /// A failure part-way (any exception, a cancellation included) removes everything made so far -
    /// best effort - before it rethrows, so no orphaned dev players or characters are left behind.
    /// </summary>
    public async Task<DevTestTableResult> CreateAsync(DevTestTableOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new DevTestTableOptions();
        if (options.PcCount is < 1 or > PcCountMax)
            throw new ArgumentOutOfRangeException(nameof(options), options.PcCount, $"PcCount must be from 1 to {PcCountMax}.");
        // The theme is matched case-insensitively ("Fantasy" works) and stored in its canonical form
        var theme = GameSettings.All.FirstOrDefault(
            t => string.Equals(t, options.Theme, StringComparison.OrdinalIgnoreCase));
        if (theme is null)
            throw new ArgumentOutOfRangeException(nameof(options), options.Theme, $"Theme must be one of: {string.Join(", ", GameSettings.All)}.");
        options = options with { Theme = theme };
        cancellationToken.ThrowIfCancellationRequested();

        // One 8-hex token ties the table, its GM and its PC players together, so RemoveAsync can
        // find exactly this table's people again (and only theirs)
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();

        // Everything made so far, so a part-way failure can leave nothing behind: the dev players,
        // their characters, and the table (its roster rows and its scene go with it)
        var createdPlayerIds = new List<int>();
        var createdCharacterIds = new List<int>();
        Guid? createdTableId = null;
        try
        {
            // The dev players first, each in its own unit of work (nothing else depends on them yet)
            var gmPassword = NewPassword();
            var gameMaster = await CreatePlayerAsync($"{DevGameMasterNamePrefix}{token}", GameMechanics.Player.Roles.GameMaster, gmPassword);
            createdPlayerIds.Add(gameMaster.Id);
            var pcPlayers = new List<(Threa.Dal.Dto.Player Player, string Password)>();
            for (var i = 1; i <= options.PcCount; i++)
            {
                var password = NewPassword();
                var player = await CreatePlayerAsync($"devpc-{token}-{i}", GameMechanics.Player.Roles.Player, password);
                createdPlayerIds.Add(player.Id);
                pcPlayers.Add((player, password));
            }
            cancellationToken.ThrowIfCancellationRequested();

            // Everything else runs as the dev GM through the real business objects: the principal is
            // set on one scope (the least-privileged one that may do it - the table's own game master)
            // and dies with the scope, like the generator's approved batch (NpcGenerator)
            await using var scope = _scopes.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            sp.GetRequiredService<ApplicationContext>().User = ThreaPrincipal.ForTableGameMaster(gameMaster.Id);

            var characterPortal = sp.GetRequiredService<IDataPortal<CharacterEdit>>();
            var tablePortal = sp.GetRequiredService<IDataPortal<GamePlay.TableEdit>>();

            // One character per dev player, activated (playable - the join path refuses characters
            // that are not activated for play)
            var pcs = new List<DevTestPlayerCharacter>();
            foreach (var (player, password) in pcPlayers)
            {
                var pc = await characterPortal.CreateAsync(player.Id);
                pc.Name = player.Name;
                pc.Activate();
                // Enough AP to act (a fresh sheet holds its 1); the pools' defaults (FAT 15, VIT 15) do
                pc.ActionPoints.Available = 3;
                var saved = await pc.SaveAsync();
                createdCharacterIds.Add(saved.Id);
                pcs.Add(new DevTestPlayerCharacter(saved.Id, saved.Name, player.Id, player.Name, player.Email, password));
            }
            cancellationToken.ThrowIfCancellationRequested();

            // The table itself: named, themed, started (Lobby -> Active, round 1)
            var table = await tablePortal.CreateAsync();
            table.Name = DevTableNamePrefix + token;
            table.Theme = options.Theme;
            table.StartTimeSeconds = new DateTimeOffset(DateTime.UtcNow).ToUnixTimeSeconds();
            table.StartSession();
            table = await tablePortal.UpdateAsync(table);
            createdTableId = table.Id;
            cancellationToken.ThrowIfCancellationRequested();

            // The PCs seat through the app's own attach step (TableCharacterAttacher: it refuses
            // unplayable characters, seats them, records the first play and aligns the character
            // with the table's setting), all or nothing in one unit of work. The attacher's own unit
            // joins this one (a unit started inside another joins it), and nothing it calls starts
            // background work inside the unit
            var attacherPortal = sp.GetRequiredService<IDataPortal<TableCharacterAttacher>>();
            await _unitOfWork.RunAsync(async () =>
            {
                foreach (var pc in pcs)
                {
                    var attacher = await attacherPortal.ExecuteAsync(pc.CharacterId, table.Id, pc.PlayerId);
                    if (!attacher.Success)
                        throw new InvalidOperationException($"Seating {pc.Name} at the table failed: {attacher.ErrorMessage}");
                }
            });
            cancellationToken.ThrowIfCancellationRequested();

            // The key the agent authenticates /mcp with (the only time it is available)
            var agentKey = await _agentKeys.CreateKeyAsync(table.Id);

            var sceneId = options.WithScene ? (int?)await CreateSceneAsync(table.Id, pcs) : null;

            return new DevTestTableResult(
                table.Id, table.Name, gameMaster.Id, gameMaster.Name, gameMaster.Email, gmPassword,
                pcs, agentKey, sceneId);
        }
        catch (Exception)
        {
            // A part-way failure leaves nothing behind: best-effort cleanup of everything made so
            // far, then the original failure (a cancellation included) goes back to the caller
            await CleanupPartialAsync(createdPlayerIds, createdCharacterIds, createdTableId);
            throw;
        }
    }

    /// <summary>
    /// Removes a dev test table: refuses unless its GM player is a <c>devgm-</c> player and its
    /// name starts <c>[dev] </c>. The cleanup does not depend on the table's roster: the dev PCs
    /// come from the dev players' own characters (fetched before anything is deleted - the table
    /// may have lost them), and their lowest id is the floor - ids only grow, so everything this
    /// table made has a greater one. The table's templates are the distinct SourceTemplateId of
    /// every NPC its batches spawned: the ones at the table now, and the ones no longer in it
    /// (archived with <see cref="NpcArchiver"/> or taken off by the GM), found as characters with
    /// an id above the floor that are NPCs, not templates, come from a template above the floor and
    /// are not seated at any other table's roster. Revokes the agent key, then - in one unit of
    /// work - deletes those NPCs, the templates they came from (only one above the floor and used
    /// by no character left anywhere: a template made earlier by anyone, or that a batch reused via
    /// reuseTemplateId, stays), the dev PCs, the dev players and the table itself; the cascades the
    /// DAL provides (table rows, scenes and tokens go with <see cref="ITableDal.DeleteTableAsync"/>,
    /// a character's items, tokens and roster rows with <see cref="ICharacterDal.DeleteCharacterAsync"/>),
    /// so nothing is left behind.
    /// </summary>
    public async Task<DevTestTableRemoval> RemoveAsync(Guid tableId, CancellationToken cancellationToken = default)
    {
        GameTable table;
        try
        {
            table = await _tableDal.GetTableAsync(tableId);
        }
        catch (NotFoundException)
        {
            return new DevTestTableRemoval(DevTestTableRemovalStatus.TableNotFound, $"Table {tableId} does not exist.");
        }

        var gameMaster = await _playerDal.GetPlayerAsync(table.GameMasterId);
        var token = table.Name.StartsWith(DevTableNamePrefix, StringComparison.Ordinal)
            ? table.Name[DevTableNamePrefix.Length..]
            : null;
        if (gameMaster is null || token is null ||
            !gameMaster.Name.StartsWith(DevGameMasterNamePrefix, StringComparison.Ordinal) ||
            gameMaster.Name != $"{DevGameMasterNamePrefix}{token}")
        {
            return new DevTestTableRemoval(DevTestTableRemovalStatus.NotADevTable,
                $"Table {tableId} was not made by the dev test-table builder (its GM is not a {DevGameMasterNamePrefix} player of this table), so it stays.");
        }
        cancellationToken.ThrowIfCancellationRequested();

        // The key goes first (the table row goes with it anyway); it runs in its own unit of work,
        // so it stays outside the one below
        await _agentKeys.RevokeKeyAsync(tableId);

        // Everything the cleanup needs is read before the unit of work starts (read first, then
        // write inside the unit), and none of it depends on the roster's order or contents alone
        var devPlayers = (await _playerDal.GetAllPlayersAsync())
            .Where(p => p.Name == gameMaster.Name || p.Name.StartsWith($"devpc-{token}-", StringComparison.Ordinal))
            .ToList();
        var devCharacterIds = new List<int>();
        foreach (var player in devPlayers)
            foreach (var character in await _characterDal.GetCharactersAsync(player.Id))
                devCharacterIds.Add(character.Id);
        // The floor: the dev PCs' lowest id. Ids only grow, so everything this table made after
        // them - its batches' templates and the NPCs they spawned - has a greater one
        var floor = devCharacterIds.Count > 0 ? devCharacterIds.Min() : int.MaxValue;

        // The batches' NPCs and templates: the ones at the table now...
        var roster = await _tableDal.GetTableCharactersAsync(tableId);
        var rosterCharacterIds = roster.Select(r => r.CharacterId).ToHashSet();
        var templateIds = new HashSet<int>();
        var spawnedNpcIds = new HashSet<int>();
        foreach (var rosterCharacterId in rosterCharacterIds)
        {
            var character = await _characterDal.GetCharacterAsync(rosterCharacterId);
            if (!character.IsNpc)
                continue; // a PC is not a batch's NPC: it goes with its dev player below
            spawnedNpcIds.Add(character.Id);
            if (character.SourceTemplateId is { } sourceId)
                templateIds.Add(sourceId);
        }
        // ...and the ones no longer in it (archived or taken off the table): made after the table's
        // PCs, from a template made after them too, and not seated at any other table's roster
        var allCharacters = await _characterDal.GetAllCharactersAsync();
        foreach (var character in allCharacters)
        {
            if (character.Id <= floor || !character.IsNpc || character.IsTemplate)
                continue;
            if (character.SourceTemplateId is not { } sourceId || sourceId <= floor)
                continue;
            if (rosterCharacterIds.Contains(character.Id))
                continue; // already counted above: it is at this table's roster now
            if (await _tableDal.GetTableForCharacterAsync(character.Id) is not null)
                continue; // seated at another table's roster: not this table's to remove
            spawnedNpcIds.Add(character.Id);
            templateIds.Add(sourceId);
        }

        // A template goes only if it is above the floor, one of the batches' templates, and no
        // character left anywhere still comes from it (the NPCs being deleted do not count)
        var stillUsed = allCharacters
            .Where(c => c.SourceTemplateId is not null
                        && !spawnedNpcIds.Contains(c.Id)
                        && !devCharacterIds.Contains(c.Id))
            .Select(c => c.SourceTemplateId!.Value)
            .ToHashSet();
        var templateIdsToDelete = templateIds.Where(id => id > floor && !stillUsed.Contains(id)).ToList();

        cancellationToken.ThrowIfCancellationRequested();

        // The deletes, all or nothing, in one unit of work
        await _unitOfWork.RunAsync(async () =>
        {
            foreach (var npcId in spawnedNpcIds)
                await _characterDal.DeleteCharacterAsync(npcId);
            foreach (var templateId in templateIdsToDelete)
                await _characterDal.DeleteCharacterAsync(templateId);
            foreach (var characterId in devCharacterIds)
                await _characterDal.DeleteCharacterAsync(characterId);
            foreach (var player in devPlayers)
                await _playerDal.DeletePlayerAsync(player.Id);
            // The table: its roster, join requests, extended actions and scenes (with tokens) go with it
            await _tableDal.DeleteTableAsync(tableId);
        });

        return new DevTestTableRemoval(DevTestTableRemovalStatus.Removed,
            $"Table {tableId} and its dev players went.");
    }

    /// <summary>
    /// Best-effort cleanup after <see cref="CreateAsync"/> failed part-way: everything it made so
    /// far goes - the PCs' characters (their roster rows with them), the table (its roster, scenes
    /// and tokens with it) and the dev players, by the ids it tracked as it made them. Never
    /// throws: the failure that started the cleanup (a cancellation included) is what the caller
    /// gets, and a failed delete only costs a warning, never the cleanup of what follows.
    /// </summary>
    private async Task CleanupPartialAsync(List<int> playerIds, List<int> characterIds, Guid? tableId)
    {
        foreach (var characterId in characterIds)
        {
            try
            {
                await _characterDal.DeleteCharacterAsync(characterId);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Dev test-table cleanup could not delete character {CharacterId}", characterId);
            }
        }
        if (tableId is { } id)
        {
            try
            {
                await _tableDal.DeleteTableAsync(id);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Dev test-table cleanup could not delete table {TableId}", id);
            }
        }
        foreach (var playerId in playerIds)
        {
            try
            {
                await _playerDal.DeletePlayerAsync(playerId);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Dev test-table cleanup could not delete player {PlayerId}", playerId);
            }
        }
    }

    private async Task<Threa.Dal.Dto.Player> CreatePlayerAsync(string name, string role, string password)
    {
        // The dev players live in whatever database the service runs against; the email only has
        // to be findable, and these are never signed in through the mail flows
        var salt = BCrypt.Net.BCrypt.GenerateSalt(12);
        var player = await _playerDal.SavePlayerAsync(new Threa.Dal.Dto.Player
        {
            Name = name,
            Email = $"{name}@dev.local",
            Salt = salt,
            HashedPassword = BCrypt.Net.BCrypt.HashPassword(password, salt),
            Roles = role,
        });
        return player;
    }

    /// <summary>
    /// The scene the builder puts up: a 20 x 20 grid of 1.5 m squares, the room from
    /// (0, 0) to (4, 4) with a closed door in its east wall (as GameMechanics.Test/MapAgentTests
    /// builds its scenes), and one token per PC east of the room.
    /// </summary>
    private async Task<int> CreateSceneAsync(Guid tableId, IReadOnlyList<DevTestPlayerCharacter> pcs)
    {
        var scene = await _sceneDal.AddSceneAsync(new SceneDto
        {
            TableId = tableId,
            Name = "Dev room",
            Document = new MapDocumentDto
            {
                Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 20, MetersPerSquare = 1.5 },
                Walls =
                [
                    Wall(0, 0, 4, 0), Wall(0, 4, 4, 4), Wall(0, 0, 0, 4),
                    Wall(4, 0, 4, 1.5), Wall(4, 2.5, 4, 4),
                    new MapWallDto
                    {
                        Id = Guid.NewGuid(),
                        A = new MapPointDto { X = 4, Y = 1.5 },
                        B = new MapPointDto { X = 4, Y = 2.5 },
                        Door = MapDoorKind.Door,
                        DoorState = MapDoorState.Closed,
                    },
                ],
            },
        });
        for (var i = 0; i < pcs.Count; i++)
        {
            await _sceneDal.AddTokenAsync(new SceneTokenDto
            {
                SceneId = scene.Id,
                CharacterId = pcs[i].CharacterId,
                Name = pcs[i].Name,
                // East of the room, a square apart, so a spawned NPC placed beside the first PC is in its reach
                X = 6.5 + i % 2,
                Y = 1.5 + i / 2,
            });
        }
        await _tableDal.SetActiveSceneAsync(tableId, scene.Id);
        return scene.Id;
    }

    private static MapWallDto Wall(double ax, double ay, double bx, double by) =>
        new() { Id = Guid.NewGuid(), A = new MapPointDto { X = ax, Y = ay }, B = new MapPointDto { X = bx, Y = by } };

    private static string NewPassword() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
