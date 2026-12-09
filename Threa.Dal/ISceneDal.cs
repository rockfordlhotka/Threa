using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Threa.Dal.Dto;

namespace Threa.Dal;

/// <summary>
/// Scenes, maps in play at a table, and their tokens (design/BATTLE_MAP.md "Scene", "Tokens"). A
/// scene is one row (its map document as JSON); each token is a row of its own, so moving one is a
/// single-row write. Which scene is a table's active one is the table's
/// (<see cref="ITableDal.SetActiveSceneAsync"/>).
/// </summary>
public interface ISceneDal
{
    /// <summary>
    /// Inserts a new scene and records which map images its document places (for
    /// <see cref="IMapImageDal.GetUsesAsync"/>). On return <paramref name="scene"/> carries its id
    /// and version.
    /// </summary>
    Task<SceneDto> AddSceneAsync(SceneDto scene);

    /// <summary>A scene; throws <see cref="NotFoundException"/> when there is none with that id.</summary>
    Task<SceneDto> GetSceneAsync(int id);

    /// <summary>A table's scenes, without their documents, newest first.</summary>
    Task<List<SceneSummaryDto>> GetScenesByTableAsync(Guid tableId);

    /// <summary>
    /// Saves a scene's document (its walls, doors...) if the stored row still has
    /// <see cref="SceneDto.Version"/>; otherwise throws <see cref="ConcurrencyException"/> (or
    /// <see cref="NotFoundException"/> when it was deleted). Its image uses are recorded again. On
    /// success <paramref name="scene"/> carries its new version.
    /// </summary>
    Task SaveSceneDocumentAsync(SceneDto scene);

    /// <summary>
    /// Sets one door's state in a scene's document (one field, in place; the scene's version, which
    /// is for the editor's changes, stays). Throws <see cref="NotFoundException"/> when the scene or
    /// a wall with that id isn't there.
    /// </summary>
    Task SetDoorStateAsync(int sceneId, Guid wallId, MapDoorState state);

    /// <summary>
    /// Turns one of a scene's document lights on or off (one field, in place, as a door's state; the
    /// scene's version stays). Throws <see cref="NotFoundException"/> when the scene or a light with
    /// that id isn't there.
    /// </summary>
    Task SetLightOnAsync(int sceneId, Guid lightId, bool on);

    /// <summary>Sets a scene's token lock (one field, in place). Throws <see cref="NotFoundException"/> for no such scene.</summary>
    Task SetTokensLockedAsync(int sceneId, bool locked);

    /// <summary>Sets a scene's vision mode (one field, in place). Throws <see cref="NotFoundException"/> for no such scene.</summary>
    Task SetVisionModeAsync(int sceneId, SceneVisionMode mode);

    /// <summary>Sets a scene's visibility in meters, null for clear (one field, in place). Throws <see cref="NotFoundException"/> for no such scene.</summary>
    Task SetVisibilityAsync(int sceneId, double? meters);

    /// <summary>Sets whether players are shown the whole scene (stage 23; one field, in place). Throws <see cref="NotFoundException"/> for no such scene.</summary>
    Task SetPlayersSeeAllAsync(int sceneId, bool on);

    /// <summary>
    /// Deletes a scene with its tokens and image uses; a table it was active at has no active scene
    /// afterwards. A missing scene does nothing.
    /// </summary>
    Task DeleteSceneAsync(int id);

    /// <summary>A scene's tokens, each with its character as stored now.</summary>
    Task<List<SceneTokenDto>> GetTokensAsync(int sceneId);

    /// <summary>A token with its character, or null when there is none with that id.</summary>
    Task<SceneTokenDto?> GetTokenAsync(Guid id);

    /// <summary>
    /// The tokens of these characters on a scene, with their characters (stage 23: a portrait check reads only
    /// these, not the whole scene).
    /// </summary>
    Task<List<SceneTokenDto>> GetCharacterTokensAsync(int sceneId, IReadOnlyCollection<int> characterIds);

    /// <summary>A scene's vision mode and whole-map switch without its document, or null when there is none.</summary>
    Task<SceneViewSettingsDto?> GetViewSettingsAsync(int sceneId);

    /// <summary>
    /// Inserts a token (a new <see cref="SceneTokenDto.Id"/> is given if it's empty). A second
    /// token for the same character on the same scene throws <see cref="DuplicateKeyException"/>
    /// (any other failure, a reused token id included, is an <see cref="OperationFailedException"/>).
    /// </summary>
    Task<SceneTokenDto> AddTokenAsync(SceneTokenDto token);

    /// <summary>
    /// Changes a token's name, image, size, hidden flag, layer, item template, light and rotation (not
    /// its position, scene, kind, character or round movement); records its image in the image index.
    /// Throws <see cref="NotFoundException"/> for no such token.
    /// </summary>
    Task UpdateTokenAsync(SceneTokenDto token);

    /// <summary>Moves a token (its position only). Throws <see cref="NotFoundException"/> for no such token.</summary>
    Task MoveTokenAsync(Guid id, double x, double y);

    /// <summary>
    /// Turns a token (its <see cref="SceneTokenDto.Rotation"/> only: a character token's facing,
    /// design/BATTLE_MAP.md "Facing (stage 13)"). Throws <see cref="NotFoundException"/> for no such token.
    /// </summary>
    Task TurnTokenAsync(Guid id, double rotation);

    /// <summary>
    /// Sets a token's <see cref="SceneTokenDto.SizeMeters"/> only (stage 20: the size the GM gives a character token;
    /// 0 for its species' size). Throws <see cref="NotFoundException"/> for no such token.
    /// </summary>
    Task SetTokenSizeAsync(Guid id, double sizeMeters);

    /// <summary>
    /// Sets a token's <see cref="SceneTokenDto.Posture"/> only (stage 21: standing, crouching, prone). Throws
    /// <see cref="NotFoundException"/> for no such token.
    /// </summary>
    Task SetTokenPostureAsync(Guid id, TokenPosture posture);

    /// <summary>
    /// Sets a token's <see cref="SceneTokenDto.NoticeTV"/> only (stage 22: the TV a search must reach to find it
    /// while it's hidden; null: none). Throws <see cref="NotFoundException"/> for no such token.
    /// </summary>
    Task SetTokenNoticeTVAsync(Guid id, int? noticeTV);

    /// <summary>Deletes a token. A missing token does nothing.</summary>
    Task RemoveTokenAsync(Guid id);

    /// <summary>
    /// Sets a token's movement this round (<see cref="SceneTokenDto.MovedThisRound"/>,
    /// <see cref="SceneTokenDto.RoundSprint"/> and <see cref="SceneTokenDto.RoundDifficultTerrain"/>).
    /// Throws <see cref="NotFoundException"/> for no such token.
    /// </summary>
    Task SetRoundMovementAsync(Guid id, double movedThisRound, TokenRoundSprint sprint, bool difficultTerrain = false);

    /// <summary>
    /// Raises a token's <see cref="SceneTokenDto.RoundSprint"/> to <paramref name="sprint"/> (a lower
    /// one already taken is replaced; a higher one stays). Throws <see cref="NotFoundException"/> for
    /// no such token.
    /// </summary>
    Task RaiseRoundSprintAsync(Guid id, TokenRoundSprint sprint);

    /// <summary>
    /// Clears the round's movement (<see cref="SceneTokenDto.MovedThisRound"/>,
    /// <see cref="SceneTokenDto.RoundSprint"/> and <see cref="SceneTokenDto.RoundDifficultTerrain"/>) of every token on every scene of table
    /// <paramref name="tableId"/>, in one statement. Returns how many tokens had any.
    /// </summary>
    Task<int> ClearRoundMovementAsync(Guid tableId);

    /// <summary>
    /// The scenes (each with its table) that hold a token of a character of species <paramref name="speciesId"/>
    /// (stage 20: a species' size change reaches those maps). Each scene once.
    /// </summary>
    Task<List<(Guid TableId, int SceneId)>> GetScenesWithSpeciesAsync(string speciesId);
}
