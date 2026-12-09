using Linkbase.Core.Explore;
using Linkbase.Core.Graph;

namespace Linkbase.Tests;

// The ranking chips of the search phrase when they are asked for something that doesn't fit: no ranking yet, a step the chain
// doesn't have, a number field the counted type lacks, and a list field whose values are suggested one at a time.
public class PatternBuilderRankEdgeTests
{
    private static readonly GraphSchema Schema = new(
        [new GraphConnection("Route", "AT", "Crag")],
        [
            new GraphPropertyInfo("Crag", "name", GraphValueType.Text),
            new GraphPropertyInfo("Crag", "tags", GraphValueType.List),
            new GraphPropertyInfo("Route", "length_m", GraphValueType.Number),
            new GraphPropertyInfo("Route", "pitches", GraphValueType.Number),
        ]);

    private static PatternBuilder Ranked(PatternRank? rank, string? firstLabel = "Crag")
    {
        var builder = new PatternBuilder(Schema);
        builder.Load(new GraphPattern([new PatternNode(firstLabel, []), new PatternNode("Route", [])], [new PatternRel("AT", false)]) { Rank = rank });
        return builder;
    }

    [Fact]
    public void Without_a_ranking_every_ranking_change_does_nothing()
    {
        var builder = Ranked(null);

        builder.SetRankTop(3);
        builder.SetRankGroup(1);
        builder.SetRankCount(0);
        builder.SetRankMeasure(RankMeasure.Sum);
        builder.SetRankKey("length_m");
        builder.SetRankFewest(true);

        Assert.Null(builder.Rank);
    }

    [Fact]
    public void A_step_the_chain_does_not_have_is_ignored_and_the_ends_swap_when_they_meet()
    {
        var builder = Ranked(new PatternRank(0, 1, 5));

        builder.SetRankGroup(7);
        builder.SetRankCount(-1);
        Assert.Equal(new PatternRank(0, 1, 5), builder.Rank);

        builder.SetRankGroup(1);
        Assert.Equal((1, 0), (builder.Rank!.Group, builder.Rank.Count));
        builder.SetRankCount(1);
        Assert.Equal((0, 1), (builder.Rank.Group, builder.Rank.Count));

        builder.SetRankTop(500);
        Assert.Equal(PatternRank.MaxTop, builder.Rank.Top);
    }

    [Fact]
    public void A_number_key_is_chosen_from_the_counted_types_numbers_and_kept_when_the_measure_changes()
    {
        var builder = Ranked(new PatternRank(0, 1, 5));
        Assert.Equal(["length_m", "pitches"], builder.NumberKeys(1));

        // Counting needs no key, so one is refused until a number measure is chosen.
        builder.SetRankKey("pitches");
        Assert.Null(builder.Rank!.Key);

        builder.SetRankMeasure(RankMeasure.Sum);
        Assert.Equal("length_m", builder.Rank.Key);
        builder.SetRankKey("pitches");
        builder.SetRankKey("not_a_field");
        Assert.Equal("pitches", builder.Rank.Key);

        builder.SetRankMeasure(RankMeasure.Highest);
        Assert.Equal(("pitches", RankMeasure.Highest), (builder.Rank.Key, builder.Rank.Measure));

        builder.SetRankMeasure(RankMeasure.Matches);
        Assert.Null(builder.Rank.Key);
    }

    [Fact]
    public void Number_fields_are_only_offered_for_a_step_with_a_type_that_has_them()
    {
        var builder = Ranked(null, firstLabel: null);

        Assert.Empty(builder.NumberKeys(0));
        Assert.Empty(builder.NumberKeys(9));
        Assert.Empty(builder.NumberKeys(-1));
        Assert.Equal(["Anything", "Route"], builder.StepNames);
    }

    [Fact]
    public void A_list_field_is_noticed_while_its_value_is_being_chosen()
    {
        var builder = new PatternBuilder(Schema);
        builder.Apply(builder.Suggest("Crag", [], []).First(s => s.Text == "Crag"));
        Assert.False(builder.PendingIsList);

        builder.Apply(builder.Suggest("tags", [], []).First(s => s.Text == "tags"));

        Assert.True(builder.PendingIsList);
    }

    [Theory]
    [InlineData(GraphValueType.Text, 4)]
    [InlineData(GraphValueType.Image, 4)]
    [InlineData(GraphValueType.Boolean, 1)]
    [InlineData(GraphValueType.Choice, 1)]
    [InlineData(GraphValueType.List, 2)]
    [InlineData(GraphValueType.Date, 5)]
    [InlineData(GraphValueType.Number, 5)]
    public void Each_kind_of_value_offers_its_own_comparisons(GraphValueType type, int count) =>
        Assert.Equal(count, PatternBuilder.OperatorsFor(type).Count());
}
