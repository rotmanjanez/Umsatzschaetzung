using Umsatzschaetzung.App.Ui;
using Umsatzschaetzung.Model;

namespace Umsatzschaetzung.Tests.Ui;

public sealed class RecipeEditorTests
{
    static readonly Product Schnitzel = new() { Id = "prod.schnitzel", Name = "Schnitzel", Unit = "H87" };
    static readonly Product Zucker = new() { Id = "prod.zucker", Name = "Zucker", Unit = "GRM" };

    static RecipeEditor Editor()
    {
        var editor = new RecipeEditor("prod.teller");
        editor.Fill([new PartLine { PartId = Schnitzel.Id, Amount = 1, Unit = "H87" }], 1, [Schnitzel, Zucker]);
        return editor;
    }

    [Fact]
    public void FillingIsNoEdit()
    {
        var editor = Editor();
        var edits = 0;
        editor.Edited += () => edits++;
        editor.Fill([new PartLine { PartId = Zucker.Id, Amount = 5, Unit = "GRM" }], 2, [Schnitzel, Zucker]);
        Assert.Equal(0, edits);
        Assert.Equal(Zucker.Id, Assert.Single(editor.Lines()).PartId);
        editor.Remove(editor.Rows[0]);
        Assert.Equal(1, edits);
    }

    // The unit box forgets its choice with its items and takes it back only from an index that changes.
    [Fact]
    public void AnotherPartHandsTheUnitToTheBoxAgain()
    {
        var row = Editor().Rows[0];
        List<int> seen = [];
        row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(PartRow.UnitIndex)) seen.Add(row.UnitIndex); };
        row.Part = Zucker;
        Assert.Equal([-1, 0], seen);
        Assert.Equal("GRM", row.Line?.Unit);
    }

    // Only lines nobody has touched may give way to a newer catalog recipe.
    [Fact]
    public void ALineAddedOrChangedIsNoLongerUntouched()
    {
        var editor = Editor();
        Assert.True(editor.Untouched);
        editor.Add(null);
        Assert.False(editor.Untouched);
        editor.Remove(editor.Rows[1]);
        Assert.True(editor.Untouched);
        editor.Rows[0].Amount = "2";
        Assert.False(editor.Untouched);
    }

    [Fact]
    public void AProductWithoutAnAmountIsMarked()
    {
        var editor = Editor();
        editor.Rows[0].Amount = "";
        Assert.True(editor.Rows[0].AmountInvalid);
        editor.Add(null);
        Assert.False(editor.Rows[1].AmountInvalid);
    }
}
