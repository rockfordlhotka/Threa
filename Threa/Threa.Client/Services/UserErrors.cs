namespace Threa.Services;

/// <summary>
/// What a page may show a user about a failure: the business message a data portal operation
/// raised, never a stack trace or exception type.
/// </summary>
public static class UserErrors
{
    public const string Generic = "Something went wrong. Please try again.";

    public static string? Describe(Exception? ex) => ex switch
    {
        null => null,
        Csla.DataPortalException dpe => string.IsNullOrWhiteSpace(dpe.BusinessExceptionMessage) ? Generic : dpe.BusinessExceptionMessage,
        _ => Generic
    };
}
