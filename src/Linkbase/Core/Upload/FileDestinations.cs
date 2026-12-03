using Linkbase.Core.Extraction;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Authorization;

namespace Linkbase.Core.Upload;

public static class FileDestinations
{
    // Registers a destination of the client's own. Call it at start-up, before or after the example is registered.
    public static IServiceCollection AddFileDestination<T>(this IServiceCollection services) where T : class, IFileDestination
    {
        services.AddScoped<IFileDestination, T>();
        return services;
    }

    // The example HTTP destination when Upload:Url is set, and the service that sends files to whatever is registered.
    public static IServiceCollection AddFileUpload(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<UploadService>();
        if (configuration["Upload:Url"] is { Length: > 0 })
        {
            var allowPrivate = configuration.GetValue("Extraction:AllowPrivateAddresses", false);
            services.AddHttpClient<HttpFileDestination>(client => client.Timeout = TimeSpan.FromSeconds(60))
                .ConfigurePrimaryHttpMessageHandler(() => allowPrivate
                    ? new SocketsHttpHandler()
                    : new SocketsHttpHandler { ConnectCallback = PublicAddress.ConnectAsync });
            services.AddScoped<IFileDestination>(sp => sp.GetRequiredService<HttpFileDestination>());
        }

        return services;
    }

    // GET /uploads/{id}: a file listed on a record, fetched from its destination on demand. Always sent as a download, never
    // shown in the page, because the file is whatever someone uploaded. Anything the person may not see is a plain 404.
    public static WebApplication MapUploadDownloads(this WebApplication app)
    {
        app.MapGet("/uploads/{id:long}", async (long id, UploadService uploads, HttpContext context) =>
        {
            // This is a plain request, not a page, so nothing has told the authentication state who is asking, and asking it
            // unprompted throws. Hand it whoever the request signed in, for the identities that read it (principal, oidc, demo).
            if (context.RequestServices.GetService<AuthenticationStateProvider>() is IHostEnvironmentAuthenticationStateProvider authentication)
            {
                authentication.SetAuthenticationState(Task.FromResult(new AuthenticationState(context.User)));
            }

            var file = await uploads.FetchAsync(id, context.RequestAborted);
            if (file is null)
            {
                return Results.NotFound();
            }

            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["Cache-Control"] = "private, no-store";
            return Results.File(file.Content, "application/octet-stream", Path.GetFileName(file.FileName));
        });
        return app;
    }
}
