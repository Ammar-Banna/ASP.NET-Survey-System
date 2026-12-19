using System.Net;
using Microsoft.AspNetCore.Html;
using Microsoft.Extensions.Primitives;
using SurveySystem.Web.Features.Forms;

namespace SurveySystem.Web.Pages.Shared;

/// <summary>Everything the respondent form partial needs. Used by the public answer page and by the owner's preview.</summary>
public sealed class FormView
{
    public required FormDefinition Definition { get; init; }
    public required string Culture { get; init; }
    public string? Action { get; init; }
    public bool Preview { get; init; }
    public string Token { get; init; } = Guid.NewGuid().ToString("N");
    public long Started { get; init; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public IReadOnlyDictionary<string, string> Errors { get; init; } = new Dictionary<string, string>();
    public IFormCollection? Posted { get; init; }

    public string T(LocalizedText? text) => Definition.T(text, Culture);

    public string? Value(string field) => Posted is not null && Posted.TryGetValue(field, out var v) && !StringValues.IsNullOrEmpty(v) ? v.ToString() : null;
    public bool Has(string field, string value) => Posted is not null && Posted.TryGetValue(field, out var v) && v.Contains(value);
    public string? Error(string questionKey) => Errors.GetValueOrDefault(questionKey);

    /// <summary>Encodes the text, then turns {{q:key}} into a live placeholder that respond.js fills in.</summary>
    public IHtmlContent Piped(LocalizedText? text)
    {
        var encoded = WebUtility.HtmlEncode(T(text));
        var html = FormLogic.PipeRegex().Replace(encoded, m => $"<span class=\"pipe\" data-pipe=\"{m.Groups[1].Value}\">…</span>");
        return new HtmlString(html);
    }

    public static readonly string[] Emoji = ["😞", "🙁", "😐", "🙂", "😄"];
}
