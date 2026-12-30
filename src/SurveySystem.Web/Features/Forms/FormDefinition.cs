using System.Text.Json;
using System.Text.Json.Serialization;

namespace SurveySystem.Web.Features.Forms;

/// <summary>Text in one or both UI languages. The respondent sees their language, else the survey's primary one.</summary>
public sealed class LocalizedText
{
    [JsonPropertyName("en")] public string? En { get; set; }
    [JsonPropertyName("ar")] public string? Ar { get; set; }

    public string Get(string culture, string primary)
    {
        var mine = culture == "ar" ? Ar : En;
        if (!string.IsNullOrWhiteSpace(mine)) return mine;
        var main = primary == "ar" ? Ar : En;
        return !string.IsNullOrWhiteSpace(main) ? main : (En ?? Ar ?? "");
    }

    public bool IsEmpty => string.IsNullOrWhiteSpace(En) && string.IsNullOrWhiteSpace(Ar);
    public static LocalizedText Of(string en, string? ar = null) => new() { En = en, Ar = ar };
}

public static class QuestionTypes
{
    public const string ShortText = "short_text", LongText = "long_text", Email = "email", Number = "number", Date = "date";
    public const string Single = "single", Dropdown = "dropdown", Multi = "multi";
    public const string Scale = "scale", Rating = "rating", Emoji = "emoji", Nps = "nps", Slider = "slider";
    public const string Matrix = "matrix", Ranking = "ranking", Duel = "duel", Statement = "statement";

    public static readonly string[] All =
    [
        ShortText, LongText, Email, Number, Date, Single, Dropdown, Multi,
        Scale, Rating, Emoji, Nps, Slider, Matrix, Ranking, Duel, Statement,
    ];

    public static bool HasOptions(string t) => t is Single or Dropdown or Multi or Matrix or Ranking or Duel;
    public static bool CanBranch(string t) => t is Single or Dropdown;
    public static bool CanScore(string t) => t is Single or Dropdown or Multi;
    public static bool IsNumeric(string t) => t is Number or Scale or Rating or Emoji or Nps or Slider;
}

public static class DedupModes
{
    public const string None = "none", Browser = "browser", Email = "email";
}

public sealed class FormSettings
{
    [JsonPropertyName("quiz")] public bool Quiz { get; set; }
    [JsonPropertyName("dedup")] public string Dedup { get; set; } = DedupModes.None;
    [JsonPropertyName("showProgress")] public bool ShowProgress { get; set; } = true;
    [JsonPropertyName("thankYou")] public LocalizedText? ThankYou { get; set; }
    [JsonPropertyName("accent")] public string Accent { get; set; } = "blue";
}

public sealed class FormOption
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("label")] public LocalizedText Label { get; set; } = new();
    /// <summary>Branching: a later section key, "end", or null (continue).</summary>
    [JsonPropertyName("goto")] public string? Goto { get; set; }
    [JsonPropertyName("correct")] public bool Correct { get; set; }
}

public sealed class FormQuestion
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = QuestionTypes.ShortText;
    [JsonPropertyName("title")] public LocalizedText Title { get; set; } = new();
    [JsonPropertyName("description")] public LocalizedText? Description { get; set; }
    [JsonPropertyName("required")] public bool Required { get; set; }
    [JsonPropertyName("options")] public List<FormOption> Options { get; set; } = [];
    /// <summary>Matrix rows.</summary>
    [JsonPropertyName("rows")] public List<FormOption> Rows { get; set; } = [];
    [JsonPropertyName("min")] public decimal? Min { get; set; }
    [JsonPropertyName("max")] public decimal? Max { get; set; }
    [JsonPropertyName("step")] public decimal? Step { get; set; }
    [JsonPropertyName("minLabel")] public LocalizedText? MinLabel { get; set; }
    [JsonPropertyName("maxLabel")] public LocalizedText? MaxLabel { get; set; }
    /// <summary>Multiple choice: picks allowed.</summary>
    [JsonPropertyName("minPicks")] public int? MinPicks { get; set; }
    [JsonPropertyName("maxPicks")] public int? MaxPicks { get; set; }
    /// <summary>Quiz: points for a correct answer, and the explanation shown afterwards.</summary>
    [JsonPropertyName("points")] public int Points { get; set; } = 1;
    [JsonPropertyName("explanation")] public LocalizedText? Explanation { get; set; }

    /// <summary>The same question with other options and rows; the original stays as it is.</summary>
    public FormQuestion With(List<FormOption> options, List<FormOption> rows)
    {
        var copy = (FormQuestion)MemberwiseClone();
        copy.Options = options;
        copy.Rows = rows;
        return copy;
    }

    public bool Answerable => Type != QuestionTypes.Statement;

    // Ranges with the defaults the respondent page and validator share.
    public int ScaleMin => (int)(Min ?? 1);
    public int ScaleMax => Type switch
    {
        QuestionTypes.Rating => (int)(Max ?? 5),
        QuestionTypes.Emoji => 5,
        QuestionTypes.Nps => 10,
        _ => (int)(Max ?? 5),
    };
    public int RangeMin => Type switch { QuestionTypes.Nps => 0, QuestionTypes.Rating or QuestionTypes.Emoji => 1, _ => ScaleMin };
    public decimal SliderMin => Min ?? 0;
    public decimal SliderMax => Max ?? 100;
    public decimal SliderStep => Step is > 0 ? Step.Value : 1;
}

public sealed class FormSection
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("title")] public LocalizedText? Title { get; set; }
    [JsonPropertyName("description")] public LocalizedText? Description { get; set; }
    /// <summary>Where to go after this section when no answer branches: a later section key, "end", or null (next).</summary>
    [JsonPropertyName("next")] public string? Next { get; set; }
    [JsonPropertyName("questions")] public List<FormQuestion> Questions { get; set; } = [];
}

public sealed class FormDefinition
{
    [JsonPropertyName("v")] public int SchemaVersion { get; set; } = 1;
    [JsonPropertyName("primary")] public string Primary { get; set; } = "en";
    [JsonPropertyName("languages")] public List<string> Languages { get; set; } = ["en"];
    [JsonPropertyName("title")] public LocalizedText Title { get; set; } = new();
    [JsonPropertyName("description")] public LocalizedText? Description { get; set; }
    [JsonPropertyName("settings")] public FormSettings Settings { get; set; } = new();
    [JsonPropertyName("sections")] public List<FormSection> Sections { get; set; } = [];

    public IEnumerable<FormQuestion> AllQuestions => Sections.SelectMany(s => s.Questions);
    public FormQuestion? Question(string key) => AllQuestions.FirstOrDefault(q => q.Key == key);
    public string T(LocalizedText? text, string culture) => text?.Get(culture, Primary) ?? "";
    public bool Bilingual => Languages.Count > 1;

    public static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        MaxDepth = 16,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static FormDefinition Parse(string json) => JsonSerializer.Deserialize<FormDefinition>(json, Json) ?? throw new JsonException("empty");

    /// <summary>A new, blank, valid survey.</summary>
    public static FormDefinition Blank(string culture)
    {
        var lang = culture == "ar" ? "ar" : "en";
        var title = lang == "ar" ? LocalizedText.Of("", "استبيان بدون عنوان") : LocalizedText.Of("Untitled survey");
        return new FormDefinition
        {
            Primary = lang,
            Languages = [lang],
            Title = title,
            Sections =
            [
                new FormSection
                {
                    Key = "s1",
                    Questions =
                    [
                        new FormQuestion
                        {
                            Key = "q1", Type = QuestionTypes.Single, Required = false,
                            Title = lang == "ar" ? LocalizedText.Of("", "سؤال بدون عنوان") : LocalizedText.Of("Untitled question"),
                            Options =
                            [
                                new FormOption { Key = "o1", Label = lang == "ar" ? LocalizedText.Of("", "الخيار 1") : LocalizedText.Of("Option 1") },
                                new FormOption { Key = "o2", Label = lang == "ar" ? LocalizedText.Of("", "الخيار 2") : LocalizedText.Of("Option 2") },
                            ],
                        },
                    ],
                },
            ],
        };
    }
}
