namespace Threa.Services;

/// <summary>
/// What a page may show a user about a failure: the message business code raised, never a stack
/// trace, an exception type, or the text of a database or I/O error.
/// </summary>
public static class UserErrors
{
    public const string Generic = "Something went wrong. Please try again.";
    public const string NotAllowed = "You aren't allowed to do that.";

    public static string? Describe(Exception? ex) => ex switch
    {
        null => null,
        // Written for users: names the record that changed elsewhere
        Threa.Dal.ConcurrencyException ce => ce.Message,
        // An authorization rule refused it (e.g. a GM acting at another GM's table)
        Csla.Security.SecurityException => NotAllowed,
        // The same, raised inside a data portal operation (a command's or service's access check)
        Csla.DataPortalException { BusinessException: Csla.Security.SecurityException } => NotAllowed,
        ChangeNotMadeException cnm => cnm.Message,
        // A save refused because the object breaks its rules: the broken rules are the message
        Csla.Rules.ValidationException ve => string.IsNullOrWhiteSpace(ve.Message) ? Generic : ve.Message,
        Csla.DataPortalException dpe when IsInfrastructure(dpe.BusinessException)
            || string.IsNullOrWhiteSpace(dpe.BusinessExceptionMessage) => Generic,
        Csla.DataPortalException dpe => dpe.BusinessExceptionMessage,
        _ => Generic
    };

    /// <summary>
    /// The error to show for a CSLA view model: its exception, described as above, or else the
    /// view model's own reason for not saving (not valid, busy, not authorized). When there is an
    /// exception, <c>ViewModelErrorText</c> holds its raw message, so it isn't shown.
    /// </summary>
    public static string? For<T>(Csla.Blazor.ViewModel<T> vm) =>
        vm.Exception is not null ? Describe(vm.Exception)
        : string.IsNullOrWhiteSpace(vm.ViewModelErrorText) ? null
        : vm.ViewModelErrorText;

    /// <summary>
    /// True when a save was refused because the record changed elsewhere since it was loaded
    /// (<see cref="Threa.Dal.ConcurrencyException"/>): reload it, then show <see cref="Describe"/>.
    /// </summary>
    public static bool IsConcurrency(Exception? ex) => ex switch
    {
        Threa.Dal.ConcurrencyException => true,
        Csla.DataPortalException dpe => dpe.BusinessException is Threa.Dal.ConcurrencyException,
        _ => false
    };

    /// <summary>Failures whose message describes the storage, not the user's request.</summary>
    private static bool IsInfrastructure(Exception? ex) =>
        ex is Threa.Dal.OperationFailedException or System.Data.Common.DbException or IOException;
}
