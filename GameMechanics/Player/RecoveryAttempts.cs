using System;
using System.Threading.Tasks;
using Threa.Dal;

namespace GameMechanics.Player;

/// <summary>
/// The password-recovery lockout: after <see cref="MaxFailures"/> wrong secret answers, recovery
/// for the account is refused for <see cref="LockoutPeriod"/>, so an answer can't be guessed
/// online. The counters live on the player record; a right answer clears them, and a lockout that
/// has run out starts the count over. (The sign-in lockout is <see cref="PasswordAttempts"/>.)
/// </summary>
public static class RecoveryAttempts
{
    public const int MaxFailures = 3;
    public static readonly TimeSpan LockoutPeriod = TimeSpan.FromMinutes(15);

    /// <summary>Shown while recovery is refused.</summary>
    public const string LockedOutMessage = "Too many failed attempts. Please try again later.";

    /// <summary>Whether recovery for <paramref name="player"/> is refused right now (false for no player).</summary>
    public static bool IsLockedOut(Threa.Dal.Dto.Player? player) =>
        player?.RecoveryLockoutUntil is { } until && until > DateTime.UtcNow;

    /// <summary>Wrong answers left before the lockout (the full count for an unknown player, so it reveals nothing).</summary>
    public static int Remaining(Threa.Dal.Dto.Player? player) =>
        player == null ? MaxFailures : Math.Max(0, MaxFailures - player.FailedRecoveryAttempts);

    /// <summary>
    /// Checks <paramref name="answer"/> against <paramref name="username"/>'s secret answer and
    /// records the attempt: a right answer clears the count, a wrong one adds to it and the
    /// <see cref="MaxFailures"/>th starts the lockout. False for an unknown player or while locked out.
    /// The (slow) answer check happens before the unit of work, so it doesn't hold the write lock;
    /// the count is read and written inside it, so concurrent guesses can't each read the same count.
    /// </summary>
    public static async Task<bool> CheckAnswerAsync(IPlayerDal dal, IUnitOfWork unitOfWork, string username, string answer)
    {
        var player = await dal.GetPlayerByEmailAsync(username);
        if (player == null || IsLockedOut(player))
            return false;
        bool isCorrect = dal.SecretAnswerMatches(player, answer);
        // An older plaintext answer is hashed here too, not by the save inside the transaction
        var storedAnswer = dal.SecretAnswerForStorage(player.SecretAnswer);

        return await unitOfWork.RunAsync(async () =>
        {
            var current = await dal.GetPlayerByEmailAsync(username);
            // Locked out meanwhile, or the answer was changed since it was checked
            if (current == null || IsLockedOut(current) || current.SecretAnswer != player.SecretAnswer)
                return false;

            // A lockout that has run out starts the count over
            if (current.RecoveryLockoutUntil.HasValue)
            {
                current.FailedRecoveryAttempts = 0;
                current.RecoveryLockoutUntil = null;
            }

            if (isCorrect)
            {
                current.FailedRecoveryAttempts = 0;
            }
            else
            {
                current.FailedRecoveryAttempts++;
                if (current.FailedRecoveryAttempts >= MaxFailures)
                    current.RecoveryLockoutUntil = DateTime.UtcNow + LockoutPeriod;
            }

            current.SecretAnswer = storedAnswer;
            await dal.SavePlayerAsync(current);
            return isCorrect;
        });
    }
}
