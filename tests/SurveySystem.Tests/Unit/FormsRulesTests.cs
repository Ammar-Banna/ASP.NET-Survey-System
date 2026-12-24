using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using SurveySystem.Web.Features.Forms;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Tests.Unit;

public class FormsRulesTests
{
    private static readonly PlatformOptions Limits = new();

    /// <summary>Section a: "pet" branches (cat → section c, dog → next). Section b: required "dog_name". Section c: required "cat_name", quiz question.</summary>
    internal const string BranchingJson = """
    {
      "v": 1, "primary": "en", "languages": ["en"],
      "title": { "en": "Pets" },
      "settings": { "quiz": true, "dedup": "none", "showProgress": true, "accent": "teal" },
      "sections": [
        { "key": "a", "questions": [
          { "key": "pet", "type": "single", "title": { "en": "Cat or dog?" }, "required": true,
            "options": [ { "key": "cat", "label": { "en": "Cat" }, "goto": "c" }, { "key": "dog", "label": { "en": "Dog" } } ] } ] },
        { "key": "b", "next": "end", "questions": [
          { "key": "dog_name", "type": "short_text", "title": { "en": "Dog's name for {{q:pet}} lovers" }, "required": true } ] },
        { "key": "c", "questions": [
          { "key": "cat_name", "type": "short_text", "title": { "en": "Cat's name" }, "required": true },
          { "key": "legs", "type": "single", "title": { "en": "How many legs?" }, "points": 2,
            "options": [ { "key": "l3", "label": { "en": "3" } }, { "key": "l4", "label": { "en": "4" }, "correct": true } ] } ] }
      ]
    }
    """;

    private static IFormCollection Form(params (string Key, string Value)[] fields) =>
        new FormCollection(fields.GroupBy(f => f.Key).ToDictionary(g => g.Key, g => new StringValues(g.Select(x => x.Value).ToArray())));

    private static FormDefinition Def(string json = BranchingJson)
    {
        var (def, issues) = DefinitionValidator.Validate(json, Limits, forPublish: true);
        Assert.Empty(issues);
        return def!;
    }

    [Fact]
    public void Every_template_is_publishable()
    {
        var templates = new Templates();
        Assert.True(templates.All.Count >= 5);
        foreach (var t in templates.All)
        {
            var (_, issues) = DefinitionValidator.Validate(t.Definition.GetRawText(), Limits, forPublish: true);
            Assert.True(issues.Count == 0, $"{t.Id}: {string.Join(", ", issues.Select(i => i.Code))}");
            Assert.False(string.IsNullOrWhiteSpace(t.Name.En));
            Assert.False(string.IsNullOrWhiteSpace(t.Name.Ar));
        }
    }

    [Fact]
    public void The_platform_tour_shows_off_at_least_fifteen_question_types_with_branching_and_piping()
    {
        var tour = new Templates().Find("showcase")!;
        var json = tour.Definition.GetRawText();
        var form = FormDefinition.Parse(json);
        var types = form.Sections.SelectMany(s => s.Questions).Select(q => q.Type).Distinct().Count();
        Assert.True(types >= 15, $"only {types} types");
        Assert.Contains("\"goto\"", json);
        Assert.Contains("{{q:name}}", json);
    }

    [Fact]
    public void Branch_skips_a_required_section_and_drops_its_answers()
    {
        var def = Def();
        // Chose "cat": section b (with required dog_name) is skipped; a stale dog_name value is discarded.
        var parsed = FormLogic.Parse(def, Form(("a.pet", "cat"), ("a.dog_name", "Rex"), ("a.cat_name", "Tom"), ("a.legs", "l4")), Limits);
        Assert.Empty(parsed.Errors);
        Assert.Equal(["a", "c"], parsed.VisitedSections);
        Assert.False(parsed.Answers.ContainsKey("dog_name"));
        Assert.Equal("Tom", parsed.Answers["cat_name"].Single().Text);
        Assert.Equal((2, 2), (parsed.Score, parsed.MaxScore));
    }

    [Fact]
    public void Required_is_enforced_only_on_the_visited_path()
    {
        var def = Def();
        var dog = FormLogic.Parse(def, Form(("a.pet", "dog")), Limits);
        Assert.Equal(["a", "b"], dog.VisitedSections);
        Assert.Equal("Respond.Error.Required", dog.Errors["dog_name"]);
        Assert.False(dog.Errors.ContainsKey("cat_name"));
        Assert.Null(dog.Score); // quiz question was never shown: no score at all
    }

    [Fact]
    public void Unknown_option_values_are_rejected_not_stored()
    {
        var parsed = FormLogic.Parse(Def(), Form(("a.pet", "hamster")), Limits);
        Assert.Equal("Respond.Error.Choice", parsed.Errors["pet"]);
        Assert.False(parsed.Answers.ContainsKey("pet"));
    }

    [Fact]
    public void Wrong_quiz_answer_scores_zero()
    {
        var parsed = FormLogic.Parse(Def(), Form(("a.pet", "cat"), ("a.cat_name", "Tom"), ("a.legs", "l3")), Limits);
        Assert.Equal((0, 2), (parsed.Score, parsed.MaxScore));
    }

    [Theory]
    [InlineData("""{ "sections": [ { "key": "a", "questions": [ { "key": "q", "type": "single", "title": { "en": "x" }, "options": [ { "key": "o1", "label": { "en": "1" }, "goto": "a" }, { "key": "o2", "label": { "en": "2" } } ] } ] } ] }""", "Builder.Error.Branch")]
    [InlineData("""{ "sections": [ { "key": "a", "questions": [ { "key": "q", "type": "teleport", "title": { "en": "x" } } ] } ] }""", "Builder.Error.Type")]
    [InlineData("""{ "sections": [ { "key": "a", "questions": [ { "key": "q", "type": "single", "title": { "en": "x" }, "options": [ { "key": "o1", "label": { "en": "only" } } ] } ] } ] }""", "Builder.Error.FewOptions")]
    [InlineData("""{ "sections": [ { "key": "a", "questions": [ { "key": "end", "type": "short_text", "title": { "en": "x" } } ] } ] }""", "Builder.Error.Key")]
    [InlineData("""{ "sections": [ { "key": "a", "questions": [ { "key": "q", "type": "short_text", "title": { "en": "" } } ] } ] }""", "Builder.Error.QuestionTitle")]
    [InlineData("""{ "sections": [] }""", "Builder.Error.NoSections")]
    public void Validator_blocks_broken_definitions_from_publishing(string sectionsJson, string expectedCode)
    {
        var json = """{ "v": 1, "primary": "en", "languages": ["en"], "title": { "en": "T" }, "settings": { "dedup": "none", "accent": "blue" }, """ + sectionsJson.TrimStart('{');
        var (_, issues) = DefinitionValidator.Validate(json, Limits, forPublish: true);
        Assert.Contains(issues, i => i.Code == expectedCode);
    }

    [Fact]
    public void Validator_rejects_oversized_and_malformed_json()
    {
        Assert.Contains(DefinitionValidator.Validate("{ not json", Limits, false).Issues, i => i.Code == "Builder.Error.Invalid");
        var huge = "{\"title\":{\"en\":\"" + new string('x', Limits.MaxDefinitionBytes) + "\"}}";
        Assert.Contains(DefinitionValidator.Validate(huge, Limits, false).Issues, i => i.Code == "Builder.Error.TooLarge");
    }

    [Fact]
    public void Drafts_may_be_incomplete_but_publishing_may_not()
    {
        var blank = FormDefinition.Blank("en");
        Assert.Empty(DefinitionValidator.Check(blank, Limits, forPublish: true)); // a new survey can be published as is
        blank.Sections[0].Questions[0].Title = new LocalizedText();             // ...but not with an empty question
        Assert.Empty(DefinitionValidator.Check(blank, Limits, forPublish: false));
        Assert.Contains(DefinitionValidator.Check(blank, Limits, forPublish: true), i => i.Code == "Builder.Error.QuestionTitle");
    }

    [Fact]
    public void Ranking_needs_distinct_positions()
    {
        var def = Def("""
        { "v": 1, "primary": "en", "languages": ["en"], "title": { "en": "R" }, "settings": { "dedup": "none", "accent": "blue" },
          "sections": [ { "key": "a", "questions": [ { "key": "r", "type": "ranking", "title": { "en": "Order" }, "required": true,
            "options": [ { "key": "x", "label": { "en": "X" } }, { "key": "y", "label": { "en": "Y" } }, { "key": "z", "label": { "en": "Z" } } ] } ] } ] }
        """);
        Assert.Equal("Respond.Error.Ranking", FormLogic.Parse(def, Form(("a.r.x", "1"), ("a.r.y", "1"), ("a.r.z", "2")), Limits).Errors["r"]);
        var ok = FormLogic.Parse(def, Form(("a.r.x", "2"), ("a.r.y", "3"), ("a.r.z", "1")), Limits);
        Assert.Empty(ok.Errors);
        Assert.Equal(3, ok.Answers["r"].Count);
    }

    [Fact]
    public void Arabic_digits_are_accepted_for_numbers()
    {
        Assert.Equal("1234.5", FormLogic.DigitsToAscii("١٢٣٤.٥"));
        Assert.True(FormLogic.TryNumber(FormLogic.DigitsToAscii("٤٢"), out var n));
        Assert.Equal(42m, n);
    }

    [Fact]
    public void Public_ids_are_unambiguous_and_validated()
    {
        for (var i = 0; i < 200; i++)
        {
            var id = SurveyStore.NewPublicId();
            Assert.Equal(10, id.Length);
            Assert.True(SurveyStore.IsPublicId(id));
            Assert.DoesNotContain('0', id); Assert.DoesNotContain('o', id); Assert.DoesNotContain('l', id); Assert.DoesNotContain('1', id);
        }
        Assert.False(SurveyStore.IsPublicId("../../etc"));
        Assert.False(SurveyStore.IsPublicId("ABCDEFGHJK"));
    }
}
