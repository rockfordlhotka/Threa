using Microsoft.Data.Sqlite;
using Threa.Dal.Dto;

namespace Threa.Dal.Sqlite;

public class PlayerDal : IPlayerDal
{
    private readonly SqliteDatabase _db;

    public PlayerDal(SqliteDatabase db)
    {
        _db = db;
    }

    public async Task<IEnumerable<Player>> GetAllPlayersAsync()
    {
        using var connection = _db.Open();
        try
        {
            var sql = "SELECT Id, Json FROM Players";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = await command.ExecuteReaderAsync();
            var players = new List<Player>();
            while (reader.Read())
            {
                var id = reader.GetInt32(0);
                var json = reader.GetString(1);
                var player = System.Text.Json.JsonSerializer.Deserialize<Player>(json);
                if (player != null)
                {
                    player.Id = id;
                    players.Add(player);
                }
            }
            return players;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error getting all players", ex);
        }
    }

    public async Task DeletePlayerAsync(int id)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "DELETE FROM Players WHERE Id = @Id";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Id", id);
            await command.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error deleting player {id}", ex);
        }
    }

    public async Task<Player?> GetPlayerAsync(int id)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "SELECT Json FROM Players WHERE Id = @Id";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Id", id);
            using var reader = await command.ExecuteReaderAsync();
            if (!reader.Read())
                return null;
            string json = reader.GetString(0);
            var result = System.Text.Json.JsonSerializer.Deserialize<Player>(json);
            if (result != null)
                result.Id = id;
            return result;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error getting player {id}", ex);
        }
    }

    public async Task<Player?> GetPlayerByEmailAsync(string email)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "SELECT Id, Json FROM Players WHERE Email = @Email COLLATE NOCASE";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Email", email);
            using var reader = await command.ExecuteReaderAsync();
            if (!reader.Read())
                return null;
            var id = reader.GetInt32(0);
            var json = reader.GetString(1);
            var result = System.Text.Json.JsonSerializer.Deserialize<Player>(json);
            if (result != null)
                result.Id = id;
            return result;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error getting player {email}", ex);
        }
    }

    /// <summary>A hash nobody's password matches, at the same work factor as real ones.</summary>
    private static readonly Lazy<string> DummyHash =
        new(() => BCrypt.Net.BCrypt.HashPassword(Guid.NewGuid().ToString(), BCrypt.Net.BCrypt.GenerateSalt(12)));

    public async Task<Player> GetPlayerByEmailAsync(string email, string password)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "SELECT Id, Json FROM Players WHERE Email = @Email COLLATE NOCASE";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Email", email);
            using var reader = await command.ExecuteReaderAsync();
            Player? result = null;
            if (reader.Read())
            {
                result = System.Text.Json.JsonSerializer.Deserialize<Player>(reader.GetString(1));
                if (result != null)
                    result.Id = reader.GetInt32(0);
            }

            // Always verify: this overload is the login check, so an empty password (or an
            // account without a password hash) never matches. Lookups without a password use
            // GetPlayerByEmailAsync(email). A missing user is checked against a dummy hash, so
            // the response time doesn't tell whether the username exists.
            var hash = string.IsNullOrEmpty(result?.HashedPassword) ? DummyHash.Value : result.HashedPassword;
            bool verified = BCrypt.Net.BCrypt.Verify(password ?? string.Empty, hash);
            if (result == null || string.IsNullOrEmpty(password) || string.IsNullOrEmpty(result.HashedPassword) || !verified)
                throw new NotFoundException($"{nameof(Player)} {email}");
            return result;
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error getting player {email}", ex);
        }
    }

    public async Task<Player> SavePlayerAsync(Player player)
    {
        using var connection = _db.Open();
        try
        {
            // The answer is stored hashed (callers pass it normalized or already hashed)
            player.SecretAnswer = SecretAnswerHash.ForStorage(player.SecretAnswer);
            var json = System.Text.Json.JsonSerializer.Serialize(player);
            if (player.Id > 0)
            {
                // The Email column is what logins look up, so it follows the record. A player
                // deleted since it was loaded stays deleted (no re-insert under the old id).
                using var update = connection.CreateCommand("UPDATE Players SET Email = @Email, Json = @Json WHERE Id = @Id");
                update.Parameters.AddWithValue("@Id", player.Id);
                update.Parameters.AddWithValue("@Email", player.Email);
                update.Parameters.AddWithValue("@Json", json);
                if (await update.ExecuteNonQueryAsync() == 0)
                    throw new NotFoundException($"{nameof(Player)} {player.Id}");
                return player;
            }

            using var insert = connection.CreateCommand("INSERT INTO Players (Email, Json) VALUES (@Email, @Json) RETURNING Id");
            insert.Parameters.AddWithValue("@Email", player.Email);
            insert.Parameters.AddWithValue("@Json", json);
            player.Id = Convert.ToInt32(await insert.ExecuteScalarAsync());
            return player;
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error saving player", ex);
        }
    }

    public async Task ChangePassword(int id, string oldPassword, string newPassword)
    {
        var existingPlayer = await GetPlayerAsync(id)
            ?? throw new NotFoundException($"{nameof(Player)} {id}");
        using var connection = _db.Open();
        try
        {
            // Verify old password using BCrypt.Verify (extracts salt from hash)
            if (!string.IsNullOrWhiteSpace(existingPlayer.HashedPassword))
            {
                if (!BCrypt.Net.BCrypt.Verify(oldPassword, existingPlayer.HashedPassword))
                    throw new OperationFailedException($"Old password doesn't match for {nameof(Player)} {id}");
            }

            // Hash new password with fresh salt (salt is embedded in the hash)
            existingPlayer.Salt = BCrypt.Net.BCrypt.GenerateSalt(12);
            existingPlayer.HashedPassword = BCrypt.Net.BCrypt.HashPassword(newPassword, existingPlayer.Salt);

            var sql = "UPDATE Players SET Json = @Json WHERE Id = @Id";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Id", existingPlayer.Id);
            command.Parameters.AddWithValue("@Json", System.Text.Json.JsonSerializer.Serialize(existingPlayer));
            await command.ExecuteNonQueryAsync();
        }
        catch (OperationFailedException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error changing password", ex);
        }
    }

    public async Task<string?> GetSecretQuestionAsync(string username)
    {
        var player = await GetPlayerByEmailAsync(username);
        // Return null for unknown user (prevents enumeration)
        return player?.SecretQuestion;
    }

    public async Task<bool> IsRecoveryLockedOutAsync(string username)
    {
        var player = await GetPlayerByEmailAsync(username);
        if (player == null) return false;

        return player.RecoveryLockoutUntil.HasValue &&
               player.RecoveryLockoutUntil.Value > DateTime.UtcNow;
    }

    public async Task<int> GetRemainingRecoveryAttemptsAsync(string username)
    {
        var player = await GetPlayerByEmailAsync(username);
        if (player == null) return 3; // Default for unknown (don't reveal)

        const int maxAttempts = 3;
        var remaining = maxAttempts - player.FailedRecoveryAttempts;
        return remaining > 0 ? remaining : 0;
    }

    public async Task<bool> ValidateSecretAnswerAsync(string username, string answer)
    {
        // The BCrypt work (checking the answer; hashing an older plaintext one) happens before
        // the transaction, so it doesn't hold the database's write lock
        var player = await GetPlayerByEmailAsync(username);
        if (player == null || IsRecoveryLockedOut(player)) return false;
        var isCorrect = SecretAnswerHash.Matches(player.SecretAnswer, answer);
        var storedAnswer = SecretAnswerHash.ForStorage(player.SecretAnswer);

        // The attempt counters are read, changed and written back in one transaction, so
        // concurrent guesses can't each read the same count
        return await _db.RunAsync(async () =>
        {
            var current = await GetPlayerByEmailAsync(username);
            // Locked out meanwhile, or the answer was changed since it was checked
            if (current == null || IsRecoveryLockedOut(current) || current.SecretAnswer != player.SecretAnswer)
                return false;

            // Clear expired lockout
            if (current.RecoveryLockoutUntil.HasValue)
            {
                current.FailedRecoveryAttempts = 0;
                current.RecoveryLockoutUntil = null;
            }

            if (isCorrect)
            {
                // Reset attempts on success
                current.FailedRecoveryAttempts = 0;
                current.RecoveryLockoutUntil = null;
            }
            else
            {
                // Lockout after 3 failed attempts (15 minutes)
                current.FailedRecoveryAttempts++;
                if (current.FailedRecoveryAttempts >= 3)
                    current.RecoveryLockoutUntil = DateTime.UtcNow.AddMinutes(15);
            }

            // Already hashed above, so the save doesn't hash inside the transaction
            current.SecretAnswer = storedAnswer;
            await SavePlayerAsync(current);
            return isCorrect;
        });
    }

    private static bool IsRecoveryLockedOut(Player player) =>
        player.RecoveryLockoutUntil.HasValue && player.RecoveryLockoutUntil.Value > DateTime.UtcNow;

    public async Task ResetPasswordAsync(string username, string newPassword)
    {
        var player = await GetPlayerByEmailAsync(username)
            ?? throw new NotFoundException($"Player {username}");

        // Hash new password with BCrypt
        var salt = BCrypt.Net.BCrypt.GenerateSalt(12);
        player.Salt = salt;
        player.HashedPassword = BCrypt.Net.BCrypt.HashPassword(newPassword, salt);

        // Clear recovery state, and the wrong-password lockout: the new password works at once
        player.FailedRecoveryAttempts = 0;
        player.RecoveryLockoutUntil = null;
        player.FailedPasswordAttempts = 0;
        player.PasswordLockoutUntil = null;
        player.ResetTokenHash = null;
        player.ResetTokenExpiresUtc = null;

        await SavePlayerAsync(player);
    }

    public async Task<int> CountEnabledAdminsAsync()
    {
        // Fetch all players and filter in C# (consistent with JSON storage pattern)
        var players = await GetAllPlayersAsync();
        return players.Count(p =>
            p.IsEnabled &&
            p.Roles != null &&
            p.Roles.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Contains("Administrator", StringComparer.OrdinalIgnoreCase));
    }
}
