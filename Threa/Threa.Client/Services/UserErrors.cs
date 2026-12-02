namespace Threa.Services;

/// <summary>
/// What a page may show a user about a failure: the message business code raised, never a stack
/// trace, an exception type, or the text of a database or I/O error.
/// </summary>
public static class UserErrors
{
    public const string Generic = "Something went wrong. Please try again.";

    public static string? Describe(Exception? ex) => ex switch
    {
        null => null,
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

    /// <summary>Failures whose message describes the storage, not the user's request.</summary>
    private static bool IsInfrastructure(Exception? ex) =>
        ex is Threa.Dal.OperationFailedException or System.Data.Common.DbException or IOException;
}
