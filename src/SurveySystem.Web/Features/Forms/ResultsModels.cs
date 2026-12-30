namespace SurveySystem.Web.Features.Forms;

public sealed record OptionStat(string Key, string Label, int Count, double Percent, bool Correct = false, bool Removed = false);
public sealed record NumberStat(decimal Value, int Count);
public sealed record WordStat(string Word, int Count, int Weight);
public sealed record RankStat(string Key, string Label, double AverageRank, int FirstPlace);
public sealed record DuelStat(string Key, string Label, int Wins, int Appearances, double WinRate);

public sealed class QuestionResult
{
    public required FormQuestion Question { get; init; }
    public required FormDefinition Definition { get; init; }
    /// <summary>No longer asked (removed, or its type changed): shown so publishing never hides old answers.</summary>
    public bool Retired { get; init; }
    /// <summary>Unique on the page even when a question's old and new type both have answers.</summary>
    public required string DomId { get; init; }
    public int Answered { get; set; }
    public List<OptionStat> Options { get; } = [];
    public List<NumberStat> Distribution { get; } = [];
    public decimal? Average { get; set; }
    public decimal? Median { get; set; }
    public decimal? Min { get; set; }
    public decimal? Max { get; set; }
    public (int Detractors, int Passives, int Promoters, int Score)? Nps { get; set; }
    /// <summary>Matrix: row key → column key → count.</summary>
    public Dictionary<string, Dictionary<string, int>> Matrix { get; } = [];
    public List<RankStat> Ranking { get; } = [];
    public List<DuelStat> Duel { get; } = [];
    public List<string> RecentTexts { get; } = [];
    public List<WordStat> Words { get; } = [];
    public int CorrectCount { get; set; }
}

/// <summary>Shared by everyone who asks within the cache time: read it, never change it.</summary>
public sealed class SurveyResults
{
    public int Responses { get; set; }
    public int? AverageSeconds { get; set; }
    public double? AverageScorePercent { get; set; }
    public DateTime? LastResponseAt { get; set; }
    public List<(DateOnly Day, int Count)> Daily { get; } = [];
    public List<QuestionResult> Questions { get; } = [];
    public FormDefinition? Latest { get; set; }
}

public sealed record ResponseView(long ResponseID, int Version, DateTime SubmittedAt, string? Email, int? Score, int? MaxScore, int? DurationSeconds,
                                  List<(string Title, string Value)> Answers);

/// <summary>What one place may show of a question's result. The live wall is projected, so it hides more than the owner's page.</summary>
public sealed record QuestionResultView(QuestionResult Result, string Culture, int Responses, string? FilterBase = null,
                                        bool ShowTexts = true, bool ShowWords = true, bool ShowCorrect = true);
