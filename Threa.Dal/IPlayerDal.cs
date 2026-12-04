using System.Threading.Tasks;
using Threa.Dal.Dto;

namespace Threa.Dal;

public interface IPlayerDal
{
    Task<IEnumerable<Player>> GetAllPlayersAsync();
    Task<Player?> GetPlayerAsync(int id);
    Task<Player?> GetPlayerByEmailAsync(string email);
    Task<Player> GetPlayerByEmailAsync(string email, string password);
    Task<Player> SavePlayerAsync(Player obj);
    Task ChangePassword(int id, string oldPassword, string newPassword);
    Task DeletePlayerAsync(int id);

    /// <summary>
    /// Gets the secret question for a username. Returns null if user not found (prevents enumeration).
    /// </summary>
    Task<string?> GetSecretQuestionAsync(string username);

    /// <summary>
    /// Whether <paramref name="answer"/> is <paramref name="player"/>'s secret answer (the stored
    /// form is the DAL's). An empty answer never matches. The attempt policy is GameMechanics'
    /// (RecoveryAttempts).
    /// </summary>
    bool SecretAnswerMatches(Player player, string answer);

    /// <summary>
    /// Resets password for username. Should only be called after successful answer validation.
    /// </summary>
    Task ResetPasswordAsync(string username, string newPassword);


    /// <summary>
    /// Counts enabled users with Administrator role.
    /// Used by last-admin protection rule.
    /// </summary>
    Task<int> CountEnabledAdminsAsync();
}