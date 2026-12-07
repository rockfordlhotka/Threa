using GameMechanics.Map;
using Microsoft.Net.Http.Headers;

namespace Threa.Services;

/// <summary>
/// <c>GET /maps/images/{id}</c>: a stored map image's bytes (design/BATTLE_MAP.md "Images"), for
/// whoever may see it (<see cref="MapImageService.ReadAsync"/>, which asks
/// <c>AccessChecks.CanReadMapImageAsync</c>). An id's bytes never change (rows are stored once per uploader and
/// content hash), so the browser may keep them for a year; the ETag is the hash.
/// </summary>
public static class MapImageEndpoint
{
    /// <summary>The route; <see cref="MapImageService.UrlFor"/> builds its URLs.</summary>
    public const string Route = "/maps/images/{id:int}";

    public static void MapMapImages(this IEndpointRouteBuilder app) => app.MapGet(Route, GetAsync);

    private static async Task<IResult> GetAsync(int id, HttpContext http, MapImageService images, Csla.ApplicationContext applicationContext)
    {
        // The caller as the cookie sign-in has them (no Blazor circuit here)
        applicationContext.User = http.User;
        var read = await images.ReadAsync(id);
        switch (read.Status)
        {
            case MapImageReadStatus.NotSignedIn:
                return Results.Unauthorized();
            case MapImageReadStatus.NotAllowed:
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            case MapImageReadStatus.NotFound:
                return Results.NotFound();
        }

        // Private: the image is only for those allowed to see it
        http.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
        // The stream result disposes the content (and its database connection) once it is sent,
        // or answers 304 Not Modified to a matching If-None-Match
        return Results.Stream(read.Content!, read.Info!.ContentType,
            entityTag: new EntityTagHeaderValue($"\"{read.Info.Hash}\""),
            enableRangeProcessing: true);
    }
}
