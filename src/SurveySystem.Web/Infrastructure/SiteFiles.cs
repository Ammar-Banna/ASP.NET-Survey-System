using System.Text;
using Microsoft.Extensions.Options;

namespace SurveySystem.Web.Infrastructure;

/// <summary>robots.txt and sitemap.xml, built from the public address so they are right on every host.</summary>
public static class SiteFiles
{
    private static readonly string[] Public = ["/", "/About", "/Account/Register", "/Privacy", "/Terms"];

    public static void MapSiteFiles(this WebApplication app)
    {
        app.MapGet("/robots.txt", (IOptions<SurveyOptions> o) => Results.Text($"""
            User-agent: *
            Disallow: /Admin
            Disallow: /Me
            Sitemap: {Base(o)}/sitemap.xml

            """));

        app.MapGet("/sitemap.xml", (IOptions<SurveyOptions> o) =>
        {
            var urls = string.Concat(Public.Select(p => $"  <url><loc>{System.Security.SecurityElement.Escape(Base(o) + p)}</loc></url>\n"));
            return Results.Text($"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">\n{urls}</urlset>\n",
                "application/xml", Encoding.UTF8);
        });
    }

    private static string Base(IOptions<SurveyOptions> o) => o.Value.PublicBaseUrl.TrimEnd('/');
}
