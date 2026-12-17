using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Threa.Dal.Dto;

namespace Threa.Dal;

/// <summary>
/// Extended actions at game tables (design/POWERS.md "Extended actions", decision 25; migration 31). The DAL
/// stores and reads; the rules are GameMechanics' (<c>ExtendedActions</c>, <c>ExtendedActionService</c>).
/// </summary>
public interface IExtendedActionDal
{
    /// <summary>
    /// The action <paramref name="id"/>. Throws <see cref="NotFoundException"/> when there is no such row.
    /// </summary>
    Task<ExtendedAction> GetAsync(int id);

    /// <summary>
    /// The table's actions, newest first. Without <paramref name="includeEnded"/>, only the running ones.
    /// </summary>
    Task<List<ExtendedAction>> GetForTableAsync(Guid tableId, bool includeEnded = false);

    /// <summary>Adds the action, returning it with its new id.</summary>
    Task<ExtendedAction> AddAsync(ExtendedAction action);

    /// <summary>
    /// Updates the action's row; throws <see cref="NotFoundException"/> when there is none (deleted since it was loaded).
    /// </summary>
    Task<ExtendedAction> UpdateAsync(ExtendedAction action);

    /// <summary>Deletes the table's extended actions (a table delete cascades in code). A missing table does nothing.</summary>
    Task DeleteForTableAsync(Guid tableId);
}
