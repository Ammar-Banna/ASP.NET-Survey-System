using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SurveySystem.Web.Features.Forms;

public sealed class FormTemplate
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("icon")] public string Icon { get; set; } = "logo";
    [JsonPropertyName("name")] public LocalizedText Name { get; set; } = new();
    [JsonPropertyName("summary")] public LocalizedText Summary { get; set; } = new();
    [JsonPropertyName("definition")] public JsonElement Definition { get; set; }

    public int QuestionCount => FormDefinition.Parse(Definition.GetRawText()).AllQuestions.Count(q => q.Answerable);
}

/// <summary>Built-in bilingual starting points (embedded Features/Forms/Templates/*.json).</summary>
public sealed class Templates
{
    private static readonly string[] Order = ["showcase", "skills", "event", "quiz", "nps", "retro"];

    public IReadOnlyList<FormTemplate> All { get; }

    public Templates()
    {
        var asm = Assembly.GetExecutingAssembly();
        All = asm.GetManifestResourceNames()
            .Where(n => n.Contains(".Features.Forms.Templates.", StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal))
            .Select(n =>
            {
                using var s = asm.GetManifestResourceStream(n)!;
                return JsonSerializer.Deserialize<FormTemplate>(s)!;
            })
            .OrderBy(t => Array.IndexOf(Order, t.Id) is var i && i < 0 ? 99 : i)
            .ToList();
    }

    public FormTemplate? Find(string? id) => All.FirstOrDefault(t => t.Id == id);

    /// <summary>A fresh copy of the template's definition, with the primary language set to the creator's UI language.</summary>
    public FormDefinition Instantiate(FormTemplate template, string culture)
    {
        var def = FormDefinition.Parse(template.Definition.GetRawText());
        if (def.Languages.Contains(culture)) def.Primary = culture;
        return def;
    }
}
