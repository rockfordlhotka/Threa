using System;
using System.Threading.Tasks;
using Threa.Dal;

namespace GameMechanics.Player;

/// <summary>
/// Wrong-password lockout, shared by sign-in and the current-password checks (changing the
/// password, the secret question or answer): after <see cref="MaxFailures"/> wrong passwords in a
/// row, password checks for the account are refused for <see cref="LockoutPeriod"/>, so a password
/// can't be guessed online. The counters live on the player record; a right password, or a reset,
/// clears them.
/// </summary>
public static class PasswordAttempts
{
    public const int MaxFailures = 5;
    public static readonly TimeSpan LockoutPeriod = TimeSpan.FromMinutes(15);

    /// <summary>Shown when a signed-in check is refused because of the lockout.</summary>
    public const string LockedOutMessage = "Too many wrong passwords. Try again in 15 minutes.";

    /// <summary>Whether password checks for <paramref name="player"/> are refused right now.</summary>
    public static bool IsLockedOut(Threa.Dal.Dto.Player player) =>
        player.PasswordLockoutUntil is { } until && until > DateTime.UtcNow;

    /// <summary>
    /// Records a wrong password for player <paramref name="playerId"/>; the <see cref="MaxFailures"/>th
    /// in a row starts the lockout. Read and written in one unit of work, so concurrent guesses can't
    /// each read the same count.
    /// </summary>
    public static Task RecordFailureAsync(IPlayerDal dal, IUnitOfWork unitOfWork, int playerId) =>
        unitOfWork.RunAsync(async () =>
        {
            var player = await dal.GetPlayerAsync(playerId);
            if (player == null)
                return;
            // A lockout that has run out starts the count over
            if (player.PasswordLockoutUntil is { } until && until <= DateTime.UtcNow)
                Clear(player);
            player.FailedPasswordAttempts++;
            if (player.FailedPasswordAttempts >= MaxFailures)
                player.PasswordLockoutUntil = DateTime.UtcNow + LockoutPeriod;
            await dal.SavePlayerAsync(player);
        });

    /// <summary>Clears player <paramref name="playerId"/>'s count after a right password (if there is one).</summary>
    public static Task RecordSuccessAsync(IPlayerDal dal, IUnitOfWork unitOfWork, int playerId) =>
        unitOfWork.RunAsync(async () =>
        {
            var player = await dal.GetPlayerAsync(playerId);
            if (player == null || player.FailedPasswordAttempts == 0 && player.PasswordLockoutUntil == null)
                return;
            Clear(player);
            await dal.SavePlayerAsync(player);
        });

    /// <summary>Clears the count and any lockout on a record the caller is about to save.</summary>
    public static void Clear(Threa.Dal.Dto.Player player)
    {
        player.FailedPasswordAttempts = 0;
        player.PasswordLockoutUntil = null;
    }

    /// <summary>
    /// The current-password check for a signed-in change: refused while locked out; a wrong password
    /// is recorded and refused. An account without a password has nothing to check. Call it before
    /// (outside) the unit of work that saves the change, so a recorded failure isn't rolled back with
    /// it; the caller clears the count (<see cref="Clear"/>) on the record it saves.
    /// </summary>
    /// <param name="player">The stored record.</param>
    /// <param name="refusal">The message for a wrong password.</param>
    public static async Task VerifyCurrentPasswordAsync(IPlayerDal dal, IUnitOfWork unitOfWork,
        Threa.Dal.Dto.Player player, string? password, string refusal)
    {
        if (string.IsNullOrWhiteSpace(player.HashedPassword))
            return;
        if (IsLockedOut(player))
            throw new System.Security.SecurityException(LockedOutMessage);
        if (string.IsNullOrEmpty(password) || !BCrypt.Net.BCrypt.Verify(password, player.HashedPassword))
        {
            await RecordFailureAsync(dal, unitOfWork, player.Id);
            throw new System.Security.SecurityException(refusal);
        }
    }
}
