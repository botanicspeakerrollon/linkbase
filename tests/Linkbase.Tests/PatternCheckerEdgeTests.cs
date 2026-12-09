using Linkbase.Core.Ask;
using Linkbase.Core.Explore;
using Linkbase.Core.Graph;

namespace Linkbase.Tests;

// What a question's pattern may not do: too many conditions, values that don't fit the field, links the model doesn't have,
// and the unfilled lists a pattern read from JSON can arrive with.
public class PatternCheckerEdgeTests
{
    private static readonly GraphSchema Schema = new(
        [
            new GraphConnection("Route", "AT", "Crag"),
            new GraphConnection("Person", "WORKS_ON", "Route"),
        ],
        [
            new GraphPropertyInfo("Crag", "name", GraphValueType.Text),
            new GraphPropertyInfo("Route", "name", GraphValueType.Text),
            new GraphPropertyInfo("Route", "length_m", GraphValueType.Number),
            new GraphPropertyInfo("Route", "first_climbed", GraphValueType.Date),
            new GraphPropertyInfo("Route", "closed", GraphValueType.Boolean),
            new GraphPropertyInfo("Person", "name", GraphValueType.Text),
        ])
    {
        LinkProperties = [new GraphLinkPropertyInfo("WORKS_ON", "days", GraphValueType.Number)],
    };

    private static PatternFilter Filter(string key, FilterOperator op, string value) => new(key, op, value);

    private static GraphPattern Route(params PatternFilter[] filters) => new([new PatternNode("Route", filters)], []);

    private static string Fails(GraphPattern pattern, string question = "routes") =>
        Assert.Throws<QuestionFailedException>(() => PatternChecker.Check(pattern, Schema, question)).Message;

    [Fact]
    public void A_pattern_read_from_json_may_leave_its_filter_lists_unset()
    {
        var pattern = new GraphPattern(
            [new PatternNode("Person", null!), new PatternNode("Route", null!)],
            [new PatternRel("WORKS_ON", true) { Filters = null! }]);

        var result = PatternChecker.Check(pattern, Schema, "routes");

        Assert.Empty(result.Nodes[0].Filters);
        Assert.Empty(result.Rels[0].Filters);
    }

    [Fact]
    public void Too_many_conditions_on_a_type_or_a_link_are_refused()
    {
        var many = Enumerable.Repeat(Filter("length_m", FilterOperator.GreaterThan, "1"), PatternChecker.MaxFiltersPerNode + 1).ToArray();

        Assert.Contains("too many conditions", Fails(Route(many)));
        Assert.Contains("too many conditions", Fails(new GraphPattern(
            [new PatternNode("Person", []), new PatternNode("Route", [])],
            [new PatternRel("WORKS_ON", true) { Filters = [.. many.Select(f => f with { Key = "days" })] }])));
    }

    [Fact]
    public void A_type_or_link_the_model_does_not_have_is_refused()
    {
        Assert.Contains("no type called 'Spaceship'", Fails(new GraphPattern([new PatternNode("Spaceship", [])], [])));
        Assert.Contains("no 'AT' link between Crag and Route", Fails(new GraphPattern([new PatternNode("Crag", []), new PatternNode("Route", [])], [new PatternRel("AT", true)])));
        Assert.Contains("no 'NEAR' link between those and those", Fails(new GraphPattern([new PatternNode(null, []), new PatternNode(null, [])], [new PatternRel("NEAR", true)])));
        Assert.Contains("no 'WORKS_ON' link between Route and those", Fails(new GraphPattern([new PatternNode("Route", []), new PatternNode(null, [])], [new PatternRel("WORKS_ON", true)])));
    }

    [Fact]
    public void A_link_between_types_left_open_is_checked_in_either_direction()
    {
        var forwards = new GraphPattern([new PatternNode(null, []), new PatternNode("Crag", [])], [new PatternRel("AT", true)]);
        var backwards = new GraphPattern([new PatternNode("Crag", []), new PatternNode(null, [])], [new PatternRel("AT", false)]);

        Assert.Single(PatternChecker.Check(forwards, Schema, "x").Rels);
        Assert.Single(PatternChecker.Check(backwards, Schema, "x").Rels);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_condition_with_no_value_is_refused(string value) =>
        Assert.Contains("no usable value", Fails(Route(Filter("name", FilterOperator.Contains, value))));

    [Fact]
    public void A_condition_with_a_missing_value_is_refused_too() =>
        Assert.Contains("no usable value", Fails(Route(new PatternFilter("name", FilterOperator.Contains, null!))));

    [Fact]
    public void A_link_condition_with_no_usable_value_is_refused()
    {
        var pattern = new GraphPattern(
            [new PatternNode("Person", []), new PatternNode("Route", [])],
            [new PatternRel("WORKS_ON", true) { Filters = [Filter("days", FilterOperator.Equals, " ")] }]);

        Assert.Contains("no usable value", Fails(pattern));
    }

    [Theory]
    [InlineData("length_m", FilterOperator.GreaterThan, "long", "isn't a number")]
    [InlineData("first_climbed", FilterOperator.Equals, "last week", "isn't a date")]
    [InlineData("closed", FilterOperator.Equals, "maybe", "is true or false")]
    [InlineData("length_m", FilterOperator.Contains, "20", "doesn't work on length_m")]
    [InlineData("height", FilterOperator.Equals, "20", "has no field 'height'")]
    public void A_value_that_does_not_fit_its_field_is_refused(string key, FilterOperator op, string value, string says) =>
        Assert.Contains(says, Fails(Route(Filter(key, op, value)), $"routes {value}"));

    [Fact]
    public void True_and_false_pass_for_a_yes_no_field_in_any_case()
    {
        Assert.Single(PatternChecker.Check(Route(Filter("closed", FilterOperator.Equals, "TRUE")), Schema, "closed routes").Nodes[0].Filters);
        Assert.Single(PatternChecker.Check(Route(Filter("closed", FilterOperator.Equals, "false")), Schema, "open routes").Nodes[0].Filters);
    }

    [Fact]
    public void A_field_on_a_node_of_any_type_is_found_on_whichever_type_has_it()
    {
        var pattern = new GraphPattern([new PatternNode(null, [Filter("closed", FilterOperator.Equals, "true")])], []);

        Assert.Single(PatternChecker.Check(pattern, Schema, "closed").Nodes[0].Filters);
        Assert.Contains("No type has no field", Fails(new GraphPattern([new PatternNode(null, [Filter("height", FilterOperator.Equals, "1")])], []), "1"));
    }

    [Fact]
    public void Free_text_must_be_in_the_question()
    {
        var any = Route(Filter(PatternFilter.AnyField, FilterOperator.Contains, "granite"));

        Assert.Contains("isn't in the question", Fails(any, "routes"));
        Assert.Single(PatternChecker.Check(any, Schema, "granite routes").Nodes[0].Filters);
    }
}
