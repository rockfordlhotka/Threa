using System.Collections.Generic;
using System.Threading.Tasks;
using Threa.Dal.Dto;

namespace Threa.Dal;

/// <summary>The library of outside sources (design/POWERS.md decision 23, "Built (stage 2d)").</summary>
public interface IPowerSourceDal
{
    /// <summary>Every source, by name.</summary>
    Task<List<PowerSource>> GetAllSourcesAsync();

    /// <summary>The source <paramref name="id"/>, or null.</summary>
    Task<PowerSource?> GetSourceAsync(string id);

    /// <summary>Saves a source (insert or update by id).</summary>
    Task<PowerSource> SaveSourceAsync(PowerSource source);

    /// <summary>Updates an existing source; throws <see cref="NotFoundException"/> when there is none (deleted since it was loaded).</summary>
    Task<PowerSource> UpdateSourceAsync(PowerSource source);

    /// <summary>
    /// The names of item templates and skills that name source <paramref name="id"/> (an item pool recharging from it,
    /// a power's cost <c>"source:&lt;id&gt;"</c>).
    /// </summary>
    Task<List<string>> GetUsersAsync(string id);

    /// <summary>
    /// Deletes a source with how it stands at every table and every character's cut-offs from it. A missing source does
    /// nothing. Whether it may be deleted is GameMechanics' rule (<c>PowerSourceEdit</c>).
    /// </summary>
    Task DeleteSourceAsync(string id);
}
