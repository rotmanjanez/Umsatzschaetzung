using Umsatzschaetzung.App.Ui;
using Umsatzschaetzung.Model;
using Umsatzschaetzung.Service;

namespace Umsatzschaetzung.Tests.Ui;

public sealed class MappingDetailTests
{
    // Only what is billed by the single piece says how heavy a piece is.
    [Theory]
    [InlineData("H87", null, 1200L)]
    [InlineData("DZN", 1200L, null)]
    [InlineData("XCT", 1200L, null)]
    public void ATypedWeightIsThePiecesOnlyWhereOnePieceIsBilled(string unit, long? mapping, long? piece)
    {
        var rs = TestData.Seed();
        var lemon = new Product { Id = "prod.zitrone", Name = "Zitronen", Unit = "GRM" };
        rs.Put(lemon);
        var model = new MappingDetailModel { Manual = true, Product = lemon };
        model.Select(rs, new HashSet<string>(), new InvoiceLine { Name = "Zitronen", UnitCode = unit }, 2000);
        model.Factor = "1200";

        Assert.True(model.Decide(out var factor, out var weight));
        Assert.Equal((mapping, piece), (factor, weight?.Amount));
    }

    // On a slow machine the suggestions come while a product is being picked by hand.
    [Fact]
    public void SuggestionsLeaveAPickByHandAlone()
    {
        var rs = TestData.Seed();
        var lemon = new Product { Id = "prod.zitrone", Name = "Zitronen", Unit = "GRM" };
        rs.Put(lemon);
        var model = new MappingDetailModel();
        model.Clear();
        model.Select(rs, new HashSet<string>(), new InvoiceLine { Name = "Zitronen", UnitCode = "XCT" }, 2000);
        model.Manual = true;
        model.Product = lemon;
        model.Factor = "1200";
        model.SetCandidates([new CandidateRow(new MappingCandidate(new ArticleMapping(), 80, OriginKind.Encoder), "Zucker", false)]);
        Assert.True(model.Manual);
        Assert.Equal((lemon, "1200"), (model.Product, model.Factor));
        Assert.Single(model.Candidates);
    }

    [Fact]
    public void WithoutSuggestionsItIsPickedByHand()
    {
        var model = new MappingDetailModel();
        model.Clear();
        Assert.False(model.Manual);
        model.SetCandidates([]);
        Assert.True(model.Manual);
    }

    [Fact]
    public void TheNextItemStartsWithoutTheLastPick()
    {
        var model = new MappingDetailModel { Manual = true, Product = new Product { Id = "prod.wein", Name = "Rotwein", Unit = "MLT" } };
        model.Clear();
        Assert.Null(model.Product);
        Assert.False(model.Manual);
    }
}
