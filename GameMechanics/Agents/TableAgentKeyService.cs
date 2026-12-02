using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Threa.Dal;

namespace GameMechanics.Agents;

/// <summary>
/// Issues, checks and revokes a table's agent key: the bearer token an AI agent sends to the
/// MCP endpoint to run that table's NPCs. One key per table; issuing a new one replaces the old.
/// </summary>
/// <remarks>
/// A key looks like <c>threa_{tableId:N}_{secret}</c>. The table id lets a check load one table;
/// the secret is 32 random bytes (base64url). Only a SHA-256 hash of the whole key is stored, on the
/// table record, so the key can be shown to the GM once and never again. A plain hash is enough
/// because the secret is random, not a password.
/// </remarks>
public class TableAgentKeyService
{
    /// <summary>Prefix of every agent key.</summary>
    public const string KeyPrefix = "threa_";

    private readonly ITableDal _tableDal;
    private readonly IUnitOfWork _unitOfWork;

    public TableAgentKeyService(ITableDal tableDal, IUnitOfWork unitOfWork)
    {
        _tableDal = tableDal;
        _unitOfWork = unitOfWork;
    }

    /// <summary>
    /// Issues a new key for the table, replacing any earlier one. Returns the key; this is the
    /// only time it is available.
    /// </summary>
    public async Task<string> CreateKeyAsync(Guid tableId)
    {
        var secret = Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var key = $"{KeyPrefix}{tableId:N}_{secret}";

        // Read and write in one transaction, so no other save can land in between
        await _unitOfWork.RunAsync(async () =>
        {
            var table = await _tableDal.GetTableAsync(tableId);
            table.AgentKeyHash = Hash(key);
            table.AgentKeyCreatedAt = DateTime.UtcNow;
            await _tableDal.SaveTableAsync(table);
        });
        return key;
    }

    /// <summary>
    /// Revokes the table's key, if it has one. Agents using it are refused from then on.
    /// </summary>
    public async Task RevokeKeyAsync(Guid tableId)
    {
        await _unitOfWork.RunAsync(async () =>
        {
            var table = await _tableDal.GetTableAsync(tableId);
            if (table.AgentKeyHash is null)
                return;

            table.AgentKeyHash = null;
            table.AgentKeyCreatedAt = null;
            await _tableDal.SaveTableAsync(table);
        });
    }

    /// <summary>
    /// When the table's current key was issued, or null when it has none.
    /// </summary>
    public async Task<DateTime?> GetKeyCreatedAtAsync(Guid tableId)
    {
        var table = await _tableDal.GetTableAsync(tableId);
        return table.AgentKeyHash is null ? null : table.AgentKeyCreatedAt;
    }

    /// <summary>
    /// The table a key belongs to, or null when the key is malformed, unknown, revoked or
    /// replaced, or its table has ended.
    /// </summary>
    public async Task<Guid?> ValidateAsync(string? key)
    {
        if (!TryParseTableId(key, out var tableId))
            return null;

        Threa.Dal.Dto.GameTable table;
        try
        {
            table = await _tableDal.GetTableAsync(tableId);
        }
        catch (NotFoundException)
        {
            return null;
        }

        if (table.AgentKeyHash is null || table.Status == Threa.Dal.Dto.TableStatus.Ended)
            return null;

        var expected = Convert.FromHexString(table.AgentKeyHash);
        var actual = SHA256.HashData(Encoding.UTF8.GetBytes(key!));
        return CryptographicOperations.FixedTimeEquals(expected, actual) ? tableId : null;
    }

    private static bool TryParseTableId(string? key, out Guid tableId)
    {
        tableId = Guid.Empty;
        // threa_ + 32 hex digits + _ + secret
        if (key is null || !key.StartsWith(KeyPrefix, StringComparison.Ordinal))
            return false;
        int idEnd = KeyPrefix.Length + 32;
        if (key.Length <= idEnd + 1 || key[idEnd] != '_')
            return false;
        return Guid.TryParseExact(key.AsSpan(KeyPrefix.Length, 32), "N", out tableId);
    }

    private static string Hash(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
