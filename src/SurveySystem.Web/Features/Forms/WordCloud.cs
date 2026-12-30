using SurveySystem.Web.Features.Survey;

namespace SurveySystem.Web.Features.Forms;

/// <summary>Counts the words people used most, in Arabic and English.</summary>
public static class WordCloud
{
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "the","and","for","are","but","not","you","your","with","this","that","was","were","have","has","had","its","our","out","all","can","too","very","just",
        "they","them","their","from","there","what","when","which","who","will","would","could","should","about","more","less","some","than","then","also","into",
        "really","because","been","being","much","many","only","like","get","got","one","two",
        "في","من","على","الى","الي","عن","مع","هذا","هذه","ذلك","التي","الذي","كان","كانت","لكن","او","ثم","قد","لا","ما","لم","لن","هو","هي","انا","نحن","انت",
        "كل","بعض","جدا","ايضا","عند","حتى","اذا","لقد","هناك","كما","بين","غير","فقط","مثل","يكون","وهو","وهي","وال","ولا","فيه","فيها","به","بها",
    };

    /// <summary>Most frequent words, folded like the admin search (case, Latin accents, harakat, Arabic letter variants).</summary>
    public static List<WordStat> Of(IEnumerable<string> texts, int top = 24)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var text in texts)
        {
            var folded = InputRules.SearchKey(text);
            var start = -1;
            for (var i = 0; i <= folded.Length; i++)
            {
                var letter = i < folded.Length && char.IsLetterOrDigit(folded[i]);
                if (letter && start < 0) start = i;
                else if (!letter && start >= 0)
                {
                    var word = folded[start..i];
                    if (word.StartsWith("ال", StringComparison.Ordinal) && word.Length > 4) word = word[2..]; // "the" prefix in Arabic
                    if (word.Length >= 3 && !StopWords.Contains(word) && !word.All(char.IsDigit))
                        counts[word] = counts.GetValueOrDefault(word) + 1;
                    start = -1;
                }
            }
        }
        var list = counts.Where(kv => kv.Value > 1 || counts.Count < 12)
            .OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(top).ToList();
        if (list.Count == 0) return [];
        var max = list[0].Value;
        return list.Select(kv => new WordStat(kv.Key, kv.Value, Math.Clamp(1 + (int)Math.Round(4.0 * kv.Value / max), 1, 5))).ToList();
    }
}
