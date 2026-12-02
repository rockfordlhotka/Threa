using System;

namespace Threa.Dal;

/// <summary>
/// A save was refused because the stored record changed after the caller loaded it (someone
/// else saved it in between). Reload the record and apply the change again.
/// </summary>
/// <remarks>The message is meant for users: it names the record, not the storage.</remarks>
public class ConcurrencyException : Exception
{
    public ConcurrencyException(string message)
        : base(message)
    { }
}
