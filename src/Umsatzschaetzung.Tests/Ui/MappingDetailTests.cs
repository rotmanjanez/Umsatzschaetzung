using Umsatzschaetzung.App.Ui;
using Umsatzschaetzung.Model;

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
}
