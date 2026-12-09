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
}
