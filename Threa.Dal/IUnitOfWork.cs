using System;
using System.Threading.Tasks;

namespace Threa.Dal;

/// <summary>
/// Runs several DAL calls as one atomic unit: every DAL call made inside the work joins
/// the same database transaction, which commits when the work completes and rolls back
/// if it throws. A unit started inside another one joins the outer unit.
/// </summary>
/// <remarks>
/// Don't start background work (fire-and-forget tasks) inside a unit: it would share the
/// unit's connection, and a DAL call running concurrently with another one in the unit throws
/// <see cref="System.InvalidOperationException"/>.
/// </remarks>
public interface IUnitOfWork
{
    /// <summary>Runs <paramref name="work"/> in one transaction.</summary>
    Task RunAsync(Func<Task> work);

    /// <summary>Runs <paramref name="work"/> in one transaction and returns its result.</summary>
    Task<T> RunAsync<T>(Func<Task<T>> work);

    /// <summary>
    /// Runs <paramref name="action"/> once the unit this flow is in has committed (at once outside
    /// a unit; never if the unit rolls back): telling others about a change (a map update) only once
    /// they can read it.
    /// </summary>
    void AfterCommit(Action action) => action();
}
