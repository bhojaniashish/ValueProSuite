namespace ValuPro.Api.Security;

/// <summary>
/// Headers on every API response. The API serves JSON and files that the web app fetches and shows from blob URLs,
/// so nothing it returns needs to run scripts, load resources or be framed.
/// </summary>
public static class SecurityHeaders
{
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app, bool isDevelopment) =>
        app.Use((context, next) =>
        {
            var path = context.Request.Path;
            // The development API explorer (/scalar, /openapi) is a page with its own scripts.
            var explorer = isDevelopment && (path.StartsWithSegments("/scalar") || path.StartsWithSegments("/openapi"));

            context.Response.OnStarting(() =>
            {
                var h = context.Response.Headers;
                h.XContentTypeOptions = "nosniff";
                h["Referrer-Policy"] = "no-referrer";
                if (!explorer)
                {
                    h.XFrameOptions = "DENY";
                    h.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
                    h["Cross-Origin-Resource-Policy"] = "same-origin";
                }
                // Responses carry personal and financial data: never keep them in shared or browser caches by default.
                if (!h.ContainsKey("Cache-Control")) h.CacheControl = "no-store";
                return Task.CompletedTask;
            });
            return next();
        });
}
