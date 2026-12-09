using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Threa.Dal.Dto;

namespace Threa.Dal;

/// <summary>
/// What each character has seen of a scene (design/BATTLE_MAP.md "Vision and fog of war"): one
/// <c>SceneExploration</c> row per scene and character. Deleting a scene, a table or a character
/// (or a character leaving the table) deletes its rows.
/// </summary>
public interface ISceneExplorationDal
{
    /// <summary>
    /// A scene's rows, one per character that has seen it (none: an empty list): the player
    /// characters' rows, or with <paramref name="npcs"/> the NPCs' (<see cref="SceneExplorationDto.IsNpc"/>).
    /// </summary>
    Task<List<SceneExplorationDto>> GetExplorationAsync(int sceneId, bool npcs = false);

    /// <summary>
    /// The player characters' last-seen markers for one token on a scene (each character whose row has one,
    /// and whether it sees the token now), without the rows' masks (stage 23's portrait check).
    /// </summary>
    Task<List<(int CharacterId, bool Visible)>> GetLastSeenOfTokenAsync(int sceneId, Guid tokenId);

    /// <summary>
    /// Stores a row, adding it or replacing the scene and character's one. A row's
    /// <see cref="SceneExplorationDto.IsNpc"/> is set when it is added and never changes.
    /// </summary>
    Task SaveExplorationAsync(SceneExplorationDto exploration);

    /// <summary>Deletes the rows of these characters on a scene (missing ones do nothing).</summary>
    Task DeleteExplorationAsync(int sceneId, IEnumerable<int> characterIds);

    /// <summary>
    /// What characters found on a scene by searching (design/BATTLE_MAP.md "Built (stage 22)"; none: an empty
    /// list). Deleted with the scene, the table, the character and its leaving the table, as exploration is.
    /// </summary>
    Task<List<SceneFindDto>> GetFindsAsync(int sceneId);

    /// <summary>Records finds; one already recorded (the same scene, character, kind and thing) is left as it is.</summary>
    Task AddFindsAsync(IEnumerable<SceneFindDto> finds);

    /// <summary>Deletes what these characters found on a scene (none recorded does nothing).</summary>
    Task DeleteFindsAsync(int sceneId, IEnumerable<int> characterIds);

    /// <summary>
    /// Deletes every character's finds of these things of <paramref name="kind"/> on scene <paramref name="sceneId"/>
    /// (only that scene's: scenes made from one library map share wall and region ids; none recorded does nothing).
    /// </summary>
    Task DeleteFindsOfAsync(int sceneId, SceneFindKind kind, IEnumerable<System.Guid> thingIds);
}
