using System;
using Azure.Identity;
using Azure.Monitor.Query.Logs;
using GlennSite.Status;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace GlennSite
{
    // This app is a small web server. It serves the static site in wwwroot/, plus one small API,
    // /api/status, that feeds the public monitoring chart.
    public class Startup
    {
        public Startup(IConfiguration configuration)
        {
            Configuration = configuration;
        }

        public IConfiguration Configuration { get; }

        public void ConfigureServices(IServiceCollection services)
        {
            // The status API is only switched on when the app knows which Log Analytics workspace
            // to read. In Azure, Bicep sets Status__WorkspaceId (the workspace's customer ID, which
            // is an identifier, not a secret). Without it, /api/status answers 503.
            var workspaceId = Configuration["Status:WorkspaceId"];
            if (!string.IsNullOrWhiteSpace(workspaceId))
            {
                // In Azure, AZURE_CLIENT_ID (set by Bicep) tells DefaultAzureCredential which
                // managed identity to use. Locally it uses your "az login".
                services.AddSingleton(new LogsQueryClient(new DefaultAzureCredential()));
                services.AddSingleton<IStatusSource>(sp =>
                    new LogAnalyticsStatusSource(sp.GetRequiredService<LogsQueryClient>(), workspaceId));
                services.AddSingleton<StatusCache>();
            }

            services.AddRouting();
        }

        public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
        {
            if (env.IsDevelopment())
            {
                app.UseDeveloperExceptionPage();
            }

            // HTTPS is handled by Azure Container Apps' ingress in front of this container,
            // which also redirects http to https. The container itself only speaks plain HTTP on
            // port 8080, so there is deliberately no UseHttpsRedirection() here.

            // "/" serves wwwroot/index.html; everything else is served as the file it names.
            // Any other URL gets a normal 404.
            app.UseDefaultFiles();
            app.UseStaticFiles();

            app.UseRouting();
            app.UseEndpoints(endpoints =>
            {
                endpoints.MapGet("/api/status", async (HttpContext context) =>
                {
                    var cache = context.RequestServices.GetService<StatusCache>();
                    var report = cache is null ? null : await cache.GetAsync(context.RequestAborted);
                    if (report is null)
                    {
                        context.Response.Headers.CacheControl = "no-store";
                        return Results.Json(new { error = "Status data is unavailable right now." },
                            statusCode: StatusCodes.Status503ServiceUnavailable);
                    }

                    // Browsers and any CDN may reuse the answer for 5 minutes.
                    context.Response.Headers.CacheControl = "public, max-age=300";
                    return Results.Json(report);
                });
            });
        }
    }
}
