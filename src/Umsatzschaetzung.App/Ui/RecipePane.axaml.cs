using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Umsatzschaetzung.App.Ui;

// The recipe of this case is edited over the calculation, which stays as it is and shows
// what every change makes of the portions.
public partial class RecipePane : UserControl
{
    readonly Session session;
    readonly RecipeEditor editor;
    readonly Frame frame;

    RecipePane(Session session, RecipeEditor editor, string product)
    {
        InitializeComponent();
        (this.session, this.editor) = (session, editor);
        ProductBox.SetCategoryNames(this, session.CategoryNames);
        ProductBox.SetSimilar(this, session.SimilarProducts);
        Heading.Text = product;
        DataContext = editor;
        frame = Frame.For(this, "Rezeptur für diese Prüfung", width: 600);
        Help.OnF1(frame.Input, () => Help.Calc);
        session.Anchor(frame, ErrorBanner, ErrorText);
    }

    public event Action? ResetConfirmed, Promoted;

    public static RecipePane Open(Control owner, Session session, RecipeEditor editor, string product, Action closed)
    {
        var pane = new RecipePane(session, editor, product);
        pane.frame.Closed += closed;
        pane.frame.Show(owner, modal: true);
        return pane;
    }

    void AddLine(object? sender, RoutedEventArgs e) => editor.Add(null);

    void RemoveLine(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is CaseRecipeRow row) editor.Remove(row);
    }

    async void Reset(object? sender, RoutedEventArgs e)
    {
        if (!await Dialog.Confirm(this,
                "Die Rezeptur dieser Prüfung geht verloren. Danach gilt wieder das Katalogrezept.",
                "Auf Katalog zurücksetzen")) return;
        ResetConfirmed?.Invoke();
        // The button that had the focus is gone with the case's own recipe.
        DoneButton.Focus();
    }

    // The rules open beside the program, which the pane would keep shut off.
    void Promote(object? sender, RoutedEventArgs e)
    {
        frame.Close();
        Promoted?.Invoke();
    }

    void Done(object? sender, RoutedEventArgs e) => frame.Close();

    void DismissError(object? sender, RoutedEventArgs e) => session.Error = "";
}
