using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Security;
using Microsoft.Extensions.DependencyInjection;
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

/// <summary>One player character of a dev test table: its character, the dev player that owns it, and that player's password.</summary>
public sealed record DevTestPlayerCharacter(int CharacterId, string Name, int PlayerId, string PlayerName, string Password);

/// <summary>
/// What <see cref="DevTestTableService.CreateAsync"/> made: everything needed to point an agent at
/// the table's <c>/mcp</c> endpoint and for a human to sign in as the GM.
/// </summary>
public sealed record DevTestTableResult(
    Guid TableId,
    string TableName,
    int GameMasterPlayerId,
    string GameMasterPlayerName,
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
/// player, the player characters, an Active table with them at it and the table's agent key, all
/// under the dev GM's own principal in one scope; <see cref="RemoveAsync"/> undoes a table only if
/// it is one of these (a <c>devgm-</c> game master and a <c>[dev] </c> name). The web app exposes
/// them as development-only endpoints; this service is never an MCP tool.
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

    public DevTestTableService(
        ITableDal tableDal,
        IPlayerDal playerDal,
        ICharacterDal characterDal,
        ISceneDal sceneDal,
        TableAgentKeyService agentKeys,
        IServiceScopeFactory scopes)
    {
        _tableDal = tableDal;
        _playerDal = playerDal;
        _characterDal = characterDal;
        _sceneDal = sceneDal;
        _agentKeys = agentKeys;
        _scopes = scopes;
    }

    /// <summary>
    /// Creates a dev test table: a GM player (<c>devgm-&lt;8 hex&gt;</c>, role GameMaster), one player
    /// character per dev player (<c>devpc-&lt;8 hex&gt;-&lt;n&gt;</c>, role Player, random password), an
    /// Active table (theme option, name <c>[dev] &lt;8 hex&gt;</c>) with the dev GM as its game master
    /// and the PCs joined to it, and the table's agent key. With <see cref="DevTestTableOptions.WithScene"/>,
    /// an active battle-map scene too: a room with a closed door and the PCs' tokens east of it.
    /// </summary>
    public async Task<DevTestTableResult> CreateAsync(DevTestTableOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new DevTestTableOptions();
        if (options.PcCount is < 1 or > PcCountMax)
            throw new ArgumentOutOfRangeException(nameof(options), options.PcCount, $"PcCount must be from 1 to {PcCountMax}.");
        if (!GameSettings.IsValid(options.Theme))
            throw new ArgumentOutOfRangeException(nameof(options), options.Theme, $"Theme must be one of: {string.Join(", ", GameSettings.All)}.");

        // One 8-hex token ties the table, its GM and its PC players together, so RemoveAsync can
        // find exactly this table's people again (and only theirs)
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();

        // The dev players first, each in its own unit of work (nothing else depends on them yet)
        var gmPassword = NewPassword();
        var gameMaster = await CreatePlayerAsync($"{DevGameMasterNamePrefix}{token}", GameMechanics.Player.Roles.GameMaster, gmPassword);
        var pcPlayers = new List<(Threa.Dal.Dto.Player Player, string Password)>();
        for (var i = 1; i <= options.PcCount; i++)
        {
            var password = NewPassword();
            pcPlayers.Add((await CreatePlayerAsync($"devpc-{token}-{i}", GameMechanics.Player.Roles.Player, password), password));
        }

        // Everything else runs as the dev GM through the real business objects: the principal is
        // set on one scope (the least-privileged one that may do it - the table's own game master)
        // and dies with the scope, like the generator's approved batch (NpcGenerator)
        await using var scope = _scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        sp.GetRequiredService<ApplicationContext>().User = ThreaPrincipal.ForTableGameMaster(gameMaster.Id);

        var characterPortal = sp.GetRequiredService<IDataPortal<CharacterEdit>>();
        var tablePortal = sp.GetRequiredService<IDataPortal<GamePlay.TableEdit>>();

        // One character per dev player, joined to the table under its player
        var pcs = new List<DevTestPlayerCharacter>();
        foreach (var (player, password) in pcPlayers)
        {
            var pc = await characterPortal.CreateAsync(player.Id);
            pc.Name = player.Name;
            // Enough AP to act (a fresh sheet holds its 1); the pools' defaults (FAT 15, VIT 15) do
            pc.ActionPoints.Available = 3;
            var saved = await pc.SaveAsync();
            pcs.Add(new DevTestPlayerCharacter(saved.Id, saved.Name, player.Id, player.Name, password));
        }

        // The table itself: named, themed, started (Lobby -> Active, round 1)
        var table = await tablePortal.CreateAsync();
        table.Name = DevTableNamePrefix + token;
        table.Theme = options.Theme;
        table.StartTimeSeconds = new DateTimeOffset(DateTime.UtcNow).ToUnixTimeSeconds();
        table.StartSession();
        table = await tablePortal.UpdateAsync(table);

        foreach (var pc in pcs)
        {
            await _tableDal.AddCharacterToTableAsync(new TableCharacter
            {
                TableId = table.Id,
                CharacterId = pc.CharacterId,
                PlayerId = pc.PlayerId,
                JoinedAt = DateTime.UtcNow,
            });
        }

        // The key the agent authenticates /mcp with (the only time it is available)
        var agentKey = await _agentKeys.CreateKeyAsync(table.Id);

        var sceneId = options.WithScene ? (int?)await CreateSceneAsync(table.Id, pcs) : null;

        return new DevTestTableResult(
            table.Id, table.Name, gameMaster.Id, gameMaster.Name, gmPassword,
            pcs, agentKey, sceneId);
    }

    /// <summary>
    /// Removes a dev test table: refuses unless its GM player is a <c>devgm-</c> player and its
    /// name starts <c>[dev] </c>. Revokes the agent key, then deletes the table's characters
    /// (the PCs and the NPCs spawned there), the character templates that batch created, every
    /// character the dev players own, the dev players and the table itself - the cascades the DAL
    /// provides (table rows and scenes with their tokens go with <see cref="ITableDal.DeleteTableAsync"/>,
    /// a character's items, tokens and join requests with <see cref="ICharacterDal.DeleteCharacterAsync"/>),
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

        // The key goes first (the table row goes with it anyway)
        await _agentKeys.RevokeKeyAsync(tableId);

        // The table's characters, and the templates the generator's batches spawned them from
        var templateIds = new HashSet<int>();
        var firstDevCharacterId = int.MaxValue;
        foreach (var roster in await _tableDal.GetTableCharactersAsync(tableId))
        {
            var character = await _characterDal.GetCharacterAsync(roster.CharacterId);
            if (character.SourceTemplateId is { } templateId)
                templateIds.Add(templateId);
            if (!character.IsNpc)
                firstDevCharacterId = Math.Min(firstDevCharacterId, character.Id);
            await _characterDal.DeleteCharacterAsync(roster.CharacterId);
        }
        // Templates are shared (owned by no player), and a batch may reuse one the GM already had
        // (reuseTemplateId): only a template made after this table's PCs (ids only grow), that no
        // character left anywhere still comes from, is this table's own
        var stillUsed = (await _characterDal.GetAllCharactersAsync())
            .Where(c => c.SourceTemplateId is not null)
            .Select(c => c.SourceTemplateId!.Value)
            .ToHashSet();
        foreach (var templateId in templateIds.Where(id => id > firstDevCharacterId && !stillUsed.Contains(id)))
            await _characterDal.DeleteCharacterAsync(templateId);

        // The dev players of this table (the GM and the PCs' players) and whatever characters they own
        var devPlayers = (await _playerDal.GetAllPlayersAsync())
            .Where(p => p.Name == gameMaster.Name || p.Name.StartsWith($"devpc-{token}-", StringComparison.Ordinal))
            .ToList();
        foreach (var player in devPlayers)
        {
            foreach (var character in await _characterDal.GetCharactersAsync(player.Id))
                await _characterDal.DeleteCharacterAsync(character.Id);
            await _playerDal.DeletePlayerAsync(player.Id);
        }

        // The table: its roster, NPCs, join requests, extended actions and scenes (with tokens) go with it
        await _tableDal.DeleteTableAsync(tableId);

        return new DevTestTableRemoval(DevTestTableRemovalStatus.Removed,
            $"Table {tableId} and its dev players went.");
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
