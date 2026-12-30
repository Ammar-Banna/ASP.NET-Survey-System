using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using SurveySystem.Web.Features.Accounts;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Localization;

namespace SurveySystem.Web.Features.Forms;

/// <summary>JSON endpoints for the builder (autosave) and the per-survey CSV export. Owner-scoped; 404 for anyone else.</summary>
public static class FormsEndpoints
{
    public const int MaxBuilderBody = 256 * 1024;

    public sealed record SaveRequest(JsonElement Definition, string? Revision);

    public static void MapFormsEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/Me/api/surveys").RequireAuthorization(Kinds.MemberPolicy);

        api.MapGet("/{id:int}/draft", async (int id, HttpContext ctx, SurveyStore store) =>
        {
            var survey = await store.GetAsync(MemberSignIn.Id(ctx.User), id, ctx.RequestAborted);
            if (survey is null) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Text($"{{\"definition\":{survey.DraftJson},\"revision\":{JsonSerializer.Serialize(survey.Revision)}}}", "application/json");
        });

        api.MapPut("/{id:int}/draft", async (int id, HttpContext ctx, SurveyStore store, IAntiforgery antiforgery, Loc loc) =>
        {
            try { await antiforgery.ValidateRequestAsync(ctx); }
            catch (AntiforgeryValidationException) { return Results.StatusCode(StatusCodes.Status400BadRequest); }

            SaveRequest? body;
            try { body = await ctx.Request.ReadFromJsonAsync<SaveRequest>(ctx.RequestAborted); }
            catch (JsonException) { body = null; }
            if (body is null || body.Definition.ValueKind != JsonValueKind.Object)
                return Results.UnprocessableEntity(new { issues = new[] { new { code = "Builder.Error.Invalid", message = loc["Builder.Error.Invalid"] } } });

            var result = await store.SaveDraftAsync(MemberSignIn.Id(ctx.User), id, body.Definition.GetRawText(), body.Revision, ctx.RequestAborted);
            return result.Outcome switch
            {
                SaveOutcome.Saved => Results.Ok(new { revision = result.Revision }),
                SaveOutcome.NotFound => Results.NotFound(),
                SaveOutcome.Conflict => Results.Conflict(new { message = loc["Builder.Conflict"] }),
                _ => Results.UnprocessableEntity(new { issues = Describe(result.Issues!, loc) }),
            };
        }).WithMetadata(new RequestSizeLimitAttribute(MaxBuilderBody));

        app.MapGet("/Me/Surveys/{id:int}/export", async (int id, HttpContext ctx, SurveyStore store, ResponseReader responses) =>
        {
            var survey = await store.GetAsync(MemberSignIn.Id(ctx.User), id, ctx.RequestAborted);
            if (survey is null) return Results.NotFound();
            ctx.Response.ContentType = "text/csv; charset=utf-8";
            ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"survey-{survey.PublicId}-{DateTime.UtcNow:yyyy-MM-dd}.csv\"";
            ctx.Response.Headers.CacheControl = "no-store";
            await using var writer = new StreamWriter(ctx.Response.Body, Csv.Encoding);
            await foreach (var row in responses.CsvRowsAsync(survey, Loc.CurrentCulture, ctx.RequestAborted))
                await writer.WriteAsync(Csv.Line(row));
            return Results.Empty;
        }).RequireAuthorization(Kinds.MemberPolicy);
    }

    public static IEnumerable<object> Describe(IEnumerable<ValidationIssue> issues, Loc loc) =>
        issues.Select(i => new { code = i.Code, message = i.Arg is null ? loc[i.Code] : loc[i.Code, i.Arg], section = i.Section, question = i.Question });
}
