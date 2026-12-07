using System.Collections.Generic;
using System.Threading.Tasks;
using Threa.Dal.Dto;

namespace Threa.Dal;

/// <summary>
/// The GMs' map library (design/BATTLE_MAP.md "Map"): one row per map, its model a JSON document.
/// </summary>
public interface IMapDal
{
    /// <summary>A map; throws <see cref="NotFoundException"/> when there is none with that id.</summary>
    Task<MapDto> GetMapAsync(int id);

    /// <summary>Who owns a map, or null when there is none with that id.</summary>
    Task<int?> GetMapOwnerAsync(int id);

    /// <summary>A GM's maps, without their documents, by name.</summary>
    Task<List<MapSummaryDto>> GetMapsByOwnerAsync(int ownerPlayerId);

    /// <summary>
    /// Inserts a new map (<see cref="MapDto.Id"/> 0), or updates a stored one if it still has
    /// <see cref="MapDto.Version"/>; otherwise throws <see cref="ConcurrencyException"/> (or
    /// <see cref="NotFoundException"/> when it was deleted). On success <paramref name="map"/>
    /// carries its id and new version.
    /// </summary>
    Task<MapDto> SaveMapAsync(MapDto map);

    /// <summary>Deletes a map. Its images stay (other maps and scenes may use them).</summary>
    Task DeleteMapAsync(int id);

    /// <summary>The owners of the maps whose document places image <paramref name="imageId"/>.</summary>
    Task<List<int>> GetOwnersOfMapsUsingImageAsync(int imageId);
}
