using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Csla;
using Threa.Dal;

namespace GameMechanics.Player;

/// <summary>
/// CSLA command for password recovery workflow.
/// Step 1: GetSecretQuestion - Fetches question for username
/// Step 2: ValidateAnswer - Validates secret answer; a right one returns a <see cref="ResetToken"/>
/// Step 3: ResetPassword - Sets new password with that token: single use, valid for
/// <see cref="ResetTokenLifetime"/>, and refused during a recovery lockout. The answer itself
/// isn't sent again, so the page doesn't carry it between the steps.
/// </summary>
[Serializable]
public class PasswordRecovery : CommandBase<PasswordRecovery>
{
    #region Properties

    public static readonly PropertyInfo<string> UsernameProperty = RegisterProperty<string>(nameof(Username));
    public string Username
    {
        get => ReadProperty(UsernameProperty);
        set => LoadProperty(UsernameProperty, value);
    }

    public static readonly PropertyInfo<string> SecretQuestionProperty = RegisterProperty<string>(nameof(SecretQuestion));
    public string SecretQuestion
    {
        get => ReadProperty(SecretQuestionProperty);
        private set => LoadProperty(SecretQuestionProperty, value);
    }

    public static readonly PropertyInfo<string> SecretAnswerProperty = RegisterProperty<string>(nameof(SecretAnswer));
    public string SecretAnswer
    {
        get => ReadProperty(SecretAnswerProperty);
        set => LoadProperty(SecretAnswerProperty, value);
    }

    public static readonly PropertyInfo<string> ResetTokenProperty = RegisterProperty<string>(nameof(ResetToken));
    /// <summary>Step 2's result for a right answer, and step 3's input.</summary>
    public string ResetToken
    {
        get => ReadProperty(ResetTokenProperty);
        set => LoadProperty(ResetTokenProperty, value);
    }

    public static readonly PropertyInfo<bool> IsTokenValidProperty = RegisterProperty<bool>(nameof(IsTokenValid));
    /// <summary>Step 3: whether the reset token was accepted (false: answer the question again).</summary>
    public bool IsTokenValid
    {
        get => ReadProperty(IsTokenValidProperty);
        private set => LoadProperty(IsTokenValidProperty, value);
    }

    /// <summary>How long a reset token from a right answer stays usable.</summary>
    public static readonly TimeSpan ResetTokenLifetime = TimeSpan.FromMinutes(15);

    public static readonly PropertyInfo<string> NewPasswordProperty = RegisterProperty<string>(nameof(NewPassword));
    public string NewPassword
    {
        get => ReadProperty(NewPasswordProperty);
        set => LoadProperty(NewPasswordProperty, value);
    }

    public static readonly PropertyInfo<bool> IsAnswerValidProperty = RegisterProperty<bool>(nameof(IsAnswerValid));
    public bool IsAnswerValid
    {
        get => ReadProperty(IsAnswerValidProperty);
        private set => LoadProperty(IsAnswerValidProperty, value);
    }

    public static readonly PropertyInfo<bool> IsLockedOutProperty = RegisterProperty<bool>(nameof(IsLockedOut));
    public bool IsLockedOut
    {
        get => ReadProperty(IsLockedOutProperty);
        private set => LoadProperty(IsLockedOutProperty, value);
    }

    public static readonly PropertyInfo<int> RemainingAttemptsProperty = RegisterProperty<int>(nameof(RemainingAttempts));
    public int RemainingAttempts
    {
        get => ReadProperty(RemainingAttemptsProperty);
        private set => LoadProperty(RemainingAttemptsProperty, value);
    }

    public static readonly PropertyInfo<bool> PasswordResetSuccessProperty = RegisterProperty<bool>(nameof(PasswordResetSuccess));
    public bool PasswordResetSuccess
    {
        get => ReadProperty(PasswordResetSuccessProperty);
        private set => LoadProperty(PasswordResetSuccessProperty, value);
    }

    public static readonly PropertyInfo<string> ErrorMessageProperty = RegisterProperty<string>(nameof(ErrorMessage));
    public string ErrorMessage
    {
        get => ReadProperty(ErrorMessageProperty);
        private set => LoadProperty(ErrorMessageProperty, value);
    }

    #endregion

    #region Factory Methods

    public static async Task<PasswordRecovery> GetSecretQuestionAsync(string username, IDataPortal<PasswordRecovery> portal)
    {
        var cmd = await portal.CreateAsync();
        cmd.Username = username;
        return await portal.ExecuteAsync(cmd);
    }

    #endregion

    #region Data Portal Operations

    [Create]
    private void Create()
    {
        // Initialize default values
        Username = string.Empty;
        SecretAnswer = string.Empty;
        ResetToken = string.Empty;
        NewPassword = string.Empty;
        ErrorMessage = string.Empty;
    }

    /// <summary>
    /// Recovery attempts for the same username run one at a time. The attempt counter behind the
    /// lockout is a read-modify-write of the player record, so simultaneous guesses would each
    /// read the same count and the lockout would never trip. Striped (a fixed set of locks chosen
    /// by the username's hash) so made-up usernames can't grow memory. In-process locks: this
    /// assumes one app instance, which is how Threa is deployed (a single replica on SQLite).
    /// </summary>
    private static readonly SemaphoreSlim[] AttemptLocks =
        Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private static SemaphoreSlim LockFor(string? username) =>
        AttemptLocks[(int)((uint)StringComparer.OrdinalIgnoreCase.GetHashCode((username ?? string.Empty).Trim()) % (uint)AttemptLocks.Length)];

    [Execute]
    private async Task ExecuteAsync([Inject] IPlayerDal dal, [Inject] IUnitOfWork unitOfWork)
    {
        var attemptLock = LockFor(Username);
        await attemptLock.WaitAsync();
        try
        {
            await ExecuteStepAsync(dal, unitOfWork);
        }
        finally
        {
            attemptLock.Release();
        }
    }

    private async Task ExecuteStepAsync(IPlayerDal dal, IUnitOfWork unitOfWork)
    {
        // If NewPassword is set, this is Step 3 (reset password)
        if (!string.IsNullOrEmpty(NewPassword))
        {
            await ExecuteResetPasswordAsync(dal, unitOfWork);
            return;
        }

        // If SecretAnswer is set, this is Step 2 (validate answer)
        if (!string.IsNullOrEmpty(SecretAnswer))
        {
            await ExecuteValidateAnswerAsync(dal, unitOfWork);
            return;
        }

        // Otherwise, this is Step 1 (get secret question)
        await ExecuteGetSecretQuestionAsync(dal);
    }

    private async Task ExecuteGetSecretQuestionAsync(IPlayerDal dal)
    {
        // Check lockout first
        IsLockedOut = RecoveryAttempts.IsLockedOut(await dal.GetPlayerByEmailAsync(Username));
        if (IsLockedOut)
        {
            ErrorMessage = RecoveryAttempts.LockedOutMessage;
            return;
        }

        // Get secret question (returns null for unknown user)
        var question = await dal.GetSecretQuestionAsync(Username);

        // Return generic message even if user not found (prevent enumeration)
        // The UI will show "If that username exists..." message
        SecretQuestion = question ?? string.Empty;
        RemainingAttempts = RecoveryAttempts.Remaining(await dal.GetPlayerByEmailAsync(Username));
    }

    private async Task ExecuteValidateAnswerAsync(IPlayerDal dal, IUnitOfWork unitOfWork)
    {
        // Check lockout first
        IsLockedOut = RecoveryAttempts.IsLockedOut(await dal.GetPlayerByEmailAsync(Username));
        if (IsLockedOut)
        {
            ErrorMessage = RecoveryAttempts.LockedOutMessage;
            return;
        }

        // Validate answer
        IsAnswerValid = await RecoveryAttempts.CheckAnswerAsync(dal, unitOfWork, Username, SecretAnswer);
        RemainingAttempts = RecoveryAttempts.Remaining(await dal.GetPlayerByEmailAsync(Username));
        if (IsAnswerValid)
            ResetToken = await IssueResetTokenAsync(dal, unitOfWork) ?? string.Empty;

        if (!IsAnswerValid)
        {
            // Check if now locked out
            IsLockedOut = RecoveryAttempts.IsLockedOut(await dal.GetPlayerByEmailAsync(Username));
            if (IsLockedOut)
            {
                ErrorMessage = RecoveryAttempts.LockedOutMessage;
            }
            else
            {
                ErrorMessage = $"Incorrect answer. You have {RemainingAttempts} attempt(s) remaining.";
            }
        }
    }

    private async Task ExecuteResetPasswordAsync(IPlayerDal dal, IUnitOfWork unitOfWork)
    {
        // The reset stands on its own (the command can be executed directly): it needs the token a
        // right answer issued, and the lockout still applies.
        PasswordResetSuccess = false;
        IsLockedOut = RecoveryAttempts.IsLockedOut(await dal.GetPlayerByEmailAsync(Username));
        if (IsLockedOut)
        {
            ErrorMessage = RecoveryAttempts.LockedOutMessage;
            return;
        }

        // Checked before the token is used up, so a too-short password can be fixed on the
        // same step with the same token
        if (NewPassword.Length < 6)
        {
            // Checked (not used up), so a reset that has expired goes back to the answer step now
            IsTokenValid = await CheckResetTokenAsync(dal, unitOfWork, consume: false);
            ErrorMessage = IsTokenValid
                ? "Password must be at least 6 characters."
                : "The reset has expired or was already used. Answer the security question again.";
            return;
        }

        IsTokenValid = await CheckResetTokenAsync(dal, unitOfWork, consume: true);
        if (!IsTokenValid)
        {
            ErrorMessage = "The reset has expired or was already used. Answer the security question again.";
            return;
        }

        try
        {
            await dal.ResetPasswordAsync(Username, NewPassword);
            PasswordResetSuccess = true;
        }
        catch (NotFoundException)
        {
            ErrorMessage = "Password reset failed. Please try again.";
        }
    }

    /// <summary>
    /// A new single-use reset token for <see cref="Username"/> (null if the account is gone). Only
    /// its hash is stored, replacing any earlier token.
    /// </summary>
    private async Task<string?> IssueResetTokenAsync(IPlayerDal dal, IUnitOfWork unitOfWork)
    {
        var token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        return await unitOfWork.RunAsync(async () =>
        {
            var player = await dal.GetPlayerByEmailAsync(Username);
            if (player == null)
                return null;
            player.ResetTokenHash = HashToken(token);
            player.ResetTokenExpiresUtc = DateTime.UtcNow + ResetTokenLifetime;
            await dal.SavePlayerAsync(player);
            return token;
        });
    }

    /// <summary>
    /// Whether <see cref="ResetToken"/> is <see cref="Username"/>'s current, unexpired token. With
    /// <paramref name="consume"/>, a matching one is used up (cleared) in the same transaction, so
    /// it works once.
    /// </summary>
    private Task<bool> CheckResetTokenAsync(IPlayerDal dal, IUnitOfWork unitOfWork, bool consume)
    {
        if (string.IsNullOrEmpty(ResetToken))
            return Task.FromResult(false);
        var offered = HashToken(ResetToken);
        return unitOfWork.RunAsync(async () =>
        {
            var player = await dal.GetPlayerByEmailAsync(Username);
            if (player?.ResetTokenHash is not { } stored
                || player.ResetTokenExpiresUtc is not { } expires || expires <= DateTime.UtcNow
                || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.ASCII.GetBytes(stored), System.Text.Encoding.ASCII.GetBytes(offered)))
                return false;
            if (!consume)
                return true;
            player.ResetTokenHash = null;
            player.ResetTokenExpiresUtc = null;
            await dal.SavePlayerAsync(player);
            return true;
        });
    }

    private static string HashToken(string token) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));

    #endregion
}
