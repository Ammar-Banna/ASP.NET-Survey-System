namespace SurveySystem.Web.Features.Forms;

/// <summary>A question as asked over the survey's life, with every option anyone could pick.</summary>
/// <param name="Question">The newest wording, plus the options and rows that newer versions no longer offer.</param>
/// <param name="Versions">Published versions that asked it with a comparable type.</param>
/// <param name="Removed">Keys of options and rows the newest version no longer offers.</param>
public sealed record AskedQuestion(FormQuestion Question, FormDefinition Definition, bool Retired, string DomId, HashSet<int> Versions, HashSet<string> Removed);

/// <summary>Lines up a survey's published versions, so results and exports can read old answers after an edit.</summary>
public sealed class QuestionHistory(SurveyStore store)
{
    /// <summary>The latest version's questions in order, then questions only older versions asked.</summary>
    public async Task<(FormDefinition? Latest, List<AskedQuestion> Questions)> LoadAsync(SurveyRecord survey, CancellationToken ct)
    {
        if (survey.PublishedVersion is not int latestVersion) return (null, []);
        var versions = await store.AnsweredVersionsAsync(survey.SurveyID, latestVersion, ct);
        return versions.TryGetValue(latestVersion, out var latest) ? (latest, Merge(versions)) : (null, []);
    }

    public static List<AskedQuestion> Merge(IReadOnlyDictionary<int, FormDefinition> versions)
    {
        var latest = versions.Keys.Max();
        var questions = new List<AskedQuestion>();
        foreach (var version in versions.Keys.OrderDescending())
        {
            var def = versions[version];
            foreach (var q in def.AllQuestions.Where(q => q.Answerable))
            {
                var at = questions.FindIndex(x => x.Question.Key == q.Key && Comparable(x.Question.Type, q.Type));
                if (at < 0)
                {
                    var domId = questions.Any(x => x.Question.Key == q.Key) ? $"{q.Key}-v{version}" : q.Key;
                    questions.Add(new AskedQuestion(q, def, version != latest, domId, [version], []));
                }
                else questions[at] = WithOlder(questions[at], q, version);
            }
        }
        return questions;
    }

    private static AskedQuestion WithOlder(AskedQuestion newer, FormQuestion older, int version)
    {
        var options = older.Options.Where(o => newer.Question.Options.All(n => n.Key != o.Key)).ToList();
        var rows = older.Rows.Where(r => newer.Question.Rows.All(n => n.Key != r.Key)).ToList();
        newer.Versions.Add(version);
        if (options.Count + rows.Count == 0) return newer;
        newer.Removed.UnionWith(options.Concat(rows).Select(o => o.Key));
        // Copied, not changed in place: definitions are cached and shared.
        return newer with { Question = newer.Question.With([.. newer.Question.Options, .. options], [.. newer.Question.Rows, .. rows]) };
    }

    /// <summary>Whether answers of both types are stored and shown the same way.</summary>
    private static bool Comparable(string a, string b) => Family(a) == Family(b);

    private static string Family(string type) => type switch
    {
        QuestionTypes.Dropdown => QuestionTypes.Single,
        QuestionTypes.LongText => QuestionTypes.ShortText,
        _ => type,
    };
}
