using System.Text;
using Microsoft.Extensions.FileProviders;
using Microsoft.Net.Http.Headers;

namespace DevEcho.Server.Admin;

/// <summary>
/// Serves the built management UI under the admin path, so the UI, its assets and its API all live below {AdminPath}.
/// </summary>
public static class AdminUi
{
    private const string BaseTag = "<base href=\"/\" />";

    /// <summary>
    /// The UI's own policy: only our scripts, no plugins, no remote images (a captured HTML preview can't call home),
    /// and only frames from this origin (the mail viewer). Monaco needs blob: workers and inline styles.
    /// </summary>
    public const string UiContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; " +
        "font-src 'self' data:; connect-src 'self'; worker-src 'self' blob:; frame-src 'self' blob:; " +
        "object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'self'";

    /// <summary>Serves files from <see cref="DevEchoOptions.UiPath"/> at {AdminPath}/ and its client-side routes.</summary>
    public static WebApplication UseAdminUi(this WebApplication app, DevEchoOptions settings)
    {
        var adminPath = settings.NormalizedAdminPath;
        var uiRoot = settings.ResolveUiPath(app.Environment.ContentRootPath);
        var indexPath = Path.Combine(uiRoot, "index.html");

        // Runs before routing (which ignores trailing slashes): "/admin" goes to "/admin/" so relative asset URLs resolve,
        // and "/" goes to the UI when RedirectRootToAdmin is on, so it never reaches a flow.
        app.Use((context, next) =>
        {
            var path = context.Request.Path.Value;
            if (string.Equals(path, adminPath, StringComparison.OrdinalIgnoreCase)
                || (settings.RedirectRootToAdmin && path == "/"))
            {
                context.Response.Redirect(adminPath + "/");
                return Task.CompletedTask;
            }

            return next(context);
        });

        if (Directory.Exists(uiRoot))
        {
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = new PhysicalFileProvider(uiRoot),
                RequestPath = adminPath,
                OnPrepareResponse = context =>
                {
                    // Vite puts a content hash in every asset name, so they can be cached for good.
                    if (context.Context.Request.Path.StartsWithSegments(adminPath + "/assets"))
                    {
                        context.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
                    }
                },
            });
        }
        else
        {
            app.Logger.LogWarning("Web UI not found at {UiPath}. Build it with 'npm run build' in DevEcho.Web.", uiRoot);
        }

        // Route only after the static files had their chance; otherwise the mock catch-all would claim every asset.
        app.UseRouting();

        // Any other GET under the admin path that isn't the API or a file is a UI route (e.g. /admin/history/12).
        app.MapGet(adminPath + "/{**route}", async (HttpContext context, string? route) =>
        {
            if (route is not null && (route == "api" || route.StartsWith("api/", StringComparison.OrdinalIgnoreCase) || Path.HasExtension(route)))
            {
                return Results.NotFound();
            }

            if (!File.Exists(indexPath))
            {
                return Results.Text(
                    "The DevEcho web UI has not been built. Run 'npm run build' in DevEcho.Web, or use the Docker image.",
                    "text/plain", statusCode: StatusCodes.Status404NotFound);
            }

            // The UI uses relative asset URLs; the base tag points them (and the router) at the admin path.
            var html = await File.ReadAllTextAsync(indexPath, context.RequestAborted);
            html = html.Replace(BaseTag, $"<base href=\"{adminPath}/\" />", StringComparison.Ordinal);
            context.Response.Headers[HeaderNames.CacheControl] = "no-cache";
            context.Response.Headers[HeaderNames.ContentSecurityPolicy] = UiContentSecurityPolicy;
            return Results.Content(html, "text/html", Encoding.UTF8);
        }).ExcludeFromDescription();

        return app;
    }
}
