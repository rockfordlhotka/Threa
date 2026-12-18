using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Threa.Dal.Sqlite;

/// <summary>
/// The application's SQLite database. DAL methods open a short-lived connection per call
/// (<see cref="Open"/>; Microsoft.Data.Sqlite pools them), instead of sharing one connection for
/// a whole Blazor circuit. Inside <see cref="RunAsync(Func{Task})"/> every call joins the unit's
/// connection and transaction.
/// </summary>
/// <remarks>
/// The schema (<see cref="SchemaInitializer"/>) is brought up to date once, on first use.
/// Register one instance per database file (a singleton).
/// </remarks>
public sealed class SqliteDatabase : IUnitOfWork
{
    private readonly string _connectionString;
    private readonly ILogger<SqliteDatabase>? _logger;
    private readonly AsyncLocal<DbSession?> _ambient = new();
    // The unit whose connection this flow is already using (set by a DAL call's Open, so the
    // calls nested in it count as the same caller)
    private readonly AsyncLocal<DbSession?> _joinedOn = new();
    private readonly object _schemaLock = new();
    private volatile bool _schemaReady;

    /// <summary>The schema version this code brings a database to.</summary>
    public static int SchemaVersion => SchemaInitializer.CurrentVersion;

    /// <param name="dbPath">The database file path (a bare path, not a connection string).</param>
    /// <param name="logger">Logs an after-commit action that failed (<see cref="AfterCommit"/>) and a schema
    /// migration's warnings (a retired table that still holds rows, migration 33).</param>
    public SqliteDatabase(string dbPath, ILogger<SqliteDatabase>? logger = null)
    {
        _logger = logger;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Pooling = true,
        }.ToString();
    }

    /// <summary>
    /// Opens a connection for one DAL call. Dispose it when the call is done. Inside a unit of
    /// work this returns the unit's connection, whose commands join its transaction.
    /// </summary>
    public DbSession Open()
    {
        var ambient = _ambient.Value;
        if (ambient is { IsActive: true })
        {
            // A DAL call nested in another one on the same flow (e.g. a lookup while a reader is
            // open) may share the connection; a call from a task running alongside may not: one
            // SqliteConnection can't be used from two threads at once
            if (!ambient.TryEnter(nested: _joinedOn.Value == ambient))
                throw new InvalidOperationException(
                    "A DAL call ran concurrently with another one inside a unit of work. Start background work outside the unit.");
            _joinedOn.Value = ambient;
            return ambient.Join();
        }

        EnsureSchema();
        return new DbSession(OpenConnection(), ownsConnection: true);
    }

    /// <inheritdoc />
    public async Task RunAsync(Func<Task> work)
    {
        await RunAsync(async () =>
        {
            await work();
            return true;
        });
    }

    /// <inheritdoc />
    public async Task<T> RunAsync<T>(Func<Task<T>> work)
    {
        if (_ambient.Value is { IsActive: true })
            return await work();

        using var session = Open();
        // BEGIN IMMEDIATE: take the write lock up front, so a read-modify-write inside the unit
        // can't interleave with another writer.
        using var transaction = session.Connection.BeginTransaction(deferred: false);
        session.Transaction = transaction;
        _ambient.Value = session;
        T result;
        try
        {
            result = await work();
            transaction.Commit();
        }
        finally
        {
            _ambient.Value = null;
            session.Transaction = null;
        }
        // The unit is committed: an action that fails (a map update's publish) is logged, and
        // neither fails the unit nor keeps the others from running (the one place the DAL logs)
        foreach (var action in session.TakeAfterCommit())
            RunAfterCommit(action);
        return result;
    }

    /// <inheritdoc />
    public void AfterCommit(Action action)
    {
        if (_ambient.Value is { IsActive: true } session)
            session.AddAfterCommit(action);
        else
            RunAfterCommit(action);
    }

    // The work is committed: a failing action is logged, never thrown back into it
    private void RunAfterCommit(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "An action run after a unit of work committed failed");
        }
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        // Per-connection settings (journal_mode=WAL is persistent and set by the initializer)
        command.CommandText = "PRAGMA synchronous=NORMAL;";
        command.ExecuteNonQuery();
        return connection;
    }

    /// <summary>Brings the schema up to date, once per database.</summary>
    public void EnsureSchema()
    {
        if (_schemaReady)
            return;
        lock (_schemaLock)
        {
            if (_schemaReady)
                return;
            using var connection = OpenConnection();
            SchemaInitializer.Migrate(connection, message => _logger?.LogWarning("{MigrationWarning}", message));
            _schemaReady = true;
        }
    }
}

/// <summary>
/// A connection for one DAL call, or a call's share of a unit of work's connection.
/// </summary>
public sealed class DbSession : IDisposable
{
    private readonly bool _ownsConnection;
    private bool _disposed;

    internal DbSession(SqliteConnection connection, bool ownsConnection, SqliteTransaction? transaction = null, DbSession? owner = null)
    {
        Connection = connection;
        _ownsConnection = ownsConnection;
        _transaction = transaction;
        _owner = owner;
    }

    private SqliteTransaction? _transaction;
    private readonly DbSession? _owner;

    public SqliteConnection Connection { get; }

    /// <summary>The unit of work's transaction, if this call runs inside one.</summary>
    public SqliteTransaction? Transaction
    {
        get => _owner?.Transaction ?? _transaction;
        internal set => _transaction = value;
    }

    /// <summary>True while a unit of work is using this session.</summary>
    internal bool IsActive => !_disposed && _transaction != null;

    // DAL calls currently sharing this unit's connection
    private int _activeJoins;

    /// <summary>
    /// Admits a DAL call to the unit's connection: always when it's nested in a call already
    /// using it on the same flow, otherwise only when no other call is using it.
    /// </summary>
    internal bool TryEnter(bool nested)
    {
        if (Interlocked.Increment(ref _activeJoins) == 1 || nested)
            return true;
        Interlocked.Decrement(ref _activeJoins);
        return false;
    }

    internal DbSession Join() => new(Connection, ownsConnection: false, owner: this);

    // What runs once the unit commits (IUnitOfWork.AfterCommit)
    private readonly System.Collections.Generic.List<Action> _afterCommit = [];

    internal void AddAfterCommit(Action action)
    {
        lock (_afterCommit)
            _afterCommit.Add(action);
    }

    internal Action[] TakeAfterCommit()
    {
        lock (_afterCommit)
        {
            var actions = _afterCommit.ToArray();
            _afterCommit.Clear();
            return actions;
        }
    }

    /// <summary>Creates a command on this connection, in the unit of work's transaction if any.</summary>
    public SqliteCommand CreateCommand()
    {
        var command = Connection.CreateCommand();
        command.Transaction = Transaction;
        return command;
    }

    /// <summary>Creates a command with <paramref name="sql"/>.</summary>
    public SqliteCommand CreateCommand(string sql)
    {
        var command = CreateCommand();
        command.CommandText = sql;
        return command;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_owner != null)
            Interlocked.Decrement(ref _owner._activeJoins);
        if (_ownsConnection)
            Connection.Dispose();
    }
}
