using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Forms;

/// <summary>One pass over a definition for <see cref="DefinitionValidator"/>: survey, then sections, questions and options.</summary>
internal sealed class DefinitionCheck(FormDefinition def, PlatformOptions limits, bool forPublish)
{
    private readonly Dictionary<string, int> _sectionIndex = new(StringComparer.Ordinal);
    private readonly HashSet<string> _sectionKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _questionKeys = new(StringComparer.Ordinal);

    // Where the check is now; every issue carries it.
    private int _at;
    private string? _section;
    private string? _question;

    public List<ValidationIssue> Issues { get; } = [];

    private void Add(string error, int? number = null) =>
        Issues.Add(new("Builder.Error." + error, _section, _question, number is { } n ? DefinitionValidator.Text(n) : null));

    public void Run()
    {
        def.Languages ??= [];
        def.Title ??= new();
        def.Settings ??= new();
        def.Sections ??= [];

        CheckSurvey();
        for (var i = 0; i < def.Sections.Count; i++) _sectionIndex.TryAdd(def.Sections[i]?.Key ?? "", i);
        for (_at = 0; _at < def.Sections.Count; _at++)
        {
            (_section, _question) = (null, null);
            if (def.Sections[_at] is { } section) CheckSection(section);
            else Add("Invalid");
        }

        (_section, _question) = (null, null);
        var questions = def.Sections.Where(s => s is not null).SelectMany(s => s.Questions).Where(q => q is not null).ToList();
        if (questions.Count > limits.MaxQuestions) Add("TooManyQuestions", limits.MaxQuestions);
        if (forPublish && !questions.Any(q => QuestionTypes.All.Contains(q.Type) && q.Answerable)) Add("NoQuestions");
    }

    private void CheckSurvey()
    {
        if (def.SchemaVersion != 1) Add("Invalid");
        if (!LanguagesValid()) Add("Languages");
        CheckText(def.Title, DefinitionValidator.MaxTitle);
        CheckText(def.Description, DefinitionValidator.MaxDescription);
        CheckText(def.Settings.ThankYou, DefinitionValidator.MaxThankYou);
        CheckFilled(def.Title, "SurveyTitle");
        if (def.Settings.Dedup is not (DedupModes.None or DedupModes.Browser or DedupModes.Email)) Add("Invalid");
        if (!DefinitionValidator.Accents.Contains(def.Settings.Accent)) Add("Invalid");
        if (def.Sections.Count < 1) Add("NoSections");
        if (def.Sections.Count > DefinitionValidator.MaxSections) Add("TooManySections", DefinitionValidator.MaxSections);
    }

    private bool LanguagesValid() =>
        def.Languages.Count is 1 or 2 && def.Languages.All(l => l is "en" or "ar") &&
        def.Languages.Distinct().Count() == def.Languages.Count && def.Languages.Contains(def.Primary);

    private void CheckSection(FormSection section)
    {
        _section = section.Key;
        section.Questions ??= [];
        CheckKey(section.Key, _sectionKeys);
        CheckText(section.Title, DefinitionValidator.MaxTitle);
        CheckText(section.Description, DefinitionValidator.MaxDescription);
        if (section.Next is not null && !LeadsForward(section.Next)) Add("Branch");
        foreach (var q in section.Questions)
        {
            _question = q?.Key;
            if (q is null) Add("Invalid");
            else CheckQuestion(q);
        }
    }

    private void CheckQuestion(FormQuestion q)
    {
        q.Options ??= [];
        q.Rows ??= [];
        q.Title ??= new();
        CheckKey(q.Key, _questionKeys);
        if (!QuestionTypes.All.Contains(q.Type)) { Add("Type"); return; }

        CheckText(q.Title, DefinitionValidator.MaxQuestionTitle);
        CheckText(q.Description, DefinitionValidator.MaxQuestionDescription);
        CheckText(q.Explanation, DefinitionValidator.MaxQuestionDescription);
        CheckText(q.MinLabel, DefinitionValidator.MaxLabel);
        CheckText(q.MaxLabel, DefinitionValidator.MaxLabel);
        CheckFilled(q.Title, "QuestionTitle");
        if (q.Points is < 0 or > 100) Add("Points");

        // Leftovers after a change of type are dropped without a word.
        if (!QuestionTypes.HasOptions(q.Type)) q.Options.Clear();
        else CheckOptions(q);
        if (q.Type != QuestionTypes.Matrix) q.Rows.Clear();
        else CheckRows(q);
        if (q.Type == QuestionTypes.Multi && !PicksValid(q)) Add("Picks");
        if (!RangeValid(q)) Add("Range");
    }

    private void CheckOptions(FormQuestion q)
    {
        var max = q.Type switch
        {
            QuestionTypes.Duel => 5,
            QuestionTypes.Ranking => 10,
            QuestionTypes.Matrix => 7,
            _ => limits.MaxOptions,
        };
        if (q.Options.Count > max) Add("TooManyOptions", max);
        if (forPublish && q.Options.Count < 2) Add("FewOptions");
        CheckLabels(q.Options);
        foreach (var option in q.Options.Where(o => o is not null))
        {
            if (option.Goto is not null && !(QuestionTypes.CanBranch(q.Type) && LeadsForward(option.Goto))) Add("Branch");
            if (!QuestionTypes.CanScore(q.Type)) option.Correct = false;
        }
    }

    private void CheckRows(FormQuestion q)
    {
        if (q.Rows.Count > limits.MaxMatrixRows) Add("TooManyRows", limits.MaxMatrixRows);
        if (forPublish && q.Rows.Count < 1) Add("FewRows");
        CheckLabels(q.Rows);
    }

    /// <summary>Options and matrix rows alike: a unique key and a label.</summary>
    private void CheckLabels(List<FormOption> items)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item is null) { Add("Invalid"); continue; }
            item.Label ??= new();
            CheckKey(item.Key, keys);
            CheckText(item.Label, DefinitionValidator.MaxLabel);
            CheckFilled(item.Label, "OptionLabel");
        }
    }

    private static bool PicksValid(FormQuestion q)
    {
        var count = q.Options.Count;
        return !(q.MinPicks < 0 || q.MaxPicks < 1 || q.MinPicks > count || q.MaxPicks > Math.Max(count, 1) || q.MinPicks > q.MaxPicks);
    }

    private static bool RangeValid(FormQuestion q) => q.Type switch
    {
        QuestionTypes.Scale => q.Min is 0 or 1 && !(q.Max is < 2 or > 11 || q.Max % 1 != 0),
        QuestionTypes.Rating => !(q.Max is < 3 or > 10 || q.Max % 1 != 0),
        QuestionTypes.Slider => q.SliderMin < q.SliderMax && q.SliderStep > 0 && (q.SliderMax - q.SliderMin) / q.SliderStep <= 1000 &&
                                Math.Abs(q.SliderMin) <= 1_000_000 && Math.Abs(q.SliderMax) <= 1_000_000,
        QuestionTypes.Number => !(q.Min > q.Max),
        _ => true,
    };

    private void CheckKey(string? key, HashSet<string> taken)
    {
        if (!DefinitionValidator.IsKey(key) || !taken.Add(key!)) Add("Key");
    }

    /// <summary>Jumps go forward only, so a survey can never loop.</summary>
    private bool LeadsForward(string target) => target == "end" || (_sectionIndex.TryGetValue(target, out var to) && to > _at);

    private void CheckText(LocalizedText? text, int max)
    {
        if (text is null) return;
        // Bidi overrides and other invisible characters can disguise a survey title or option label (U+202E etc.).
        text.En = FormLogic.StripInvisible(text.En);
        text.Ar = FormLogic.StripInvisible(text.Ar);
        if (text.En?.Length > max || text.Ar?.Length > max) Add("TextTooLong", max);
    }

    private void CheckFilled(LocalizedText text, string error)
    {
        if (forPublish && string.IsNullOrWhiteSpace(def.T(text, def.Primary))) Add(error);
    }
}
