using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Umsatzschaetzung.Model;

namespace Umsatzschaetzung.App.Ui;

public partial class PurchasesPane : UserControl
{
    readonly PurchaseModel model = new();
    Session? session;

    public PurchasesPane()
    {
        InitializeComponent();
        DataContext = model;
        var view = Search.Attach(model.Groups, g => g.Search);
        view.CollectionChanged += (_, _) => model.Show(view.Cast<PurchaseGroup>());
        // Ahead of the list, which takes some of these keys to select.
        Items.AddHandler(KeyDownEvent, ItemKey, RoutingStrategies.Tunnel);
    }

    public void Attach(Session owner) => session = owner;

    public void Fill(string caseId, Report r) => model.Fill(caseId, r);

    void UnfoldAll(object? sender, RoutedEventArgs e) => model.ToggleAll(true);

    void FoldAll(object? sender, RoutedEventArgs e) => model.ToggleAll(false);

    void ItemTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.DataContext is PurchaseGroup g) model.Toggle(g);
    }

    // The second of two quick clicks comes as this alone: on a heading it folds back what the first unfolded.
    void ItemDoubleTapped(object? sender, TappedEventArgs e)
    {
        ItemTapped(sender, e);
        if (e.Source is Control c && c.FindAncestorOfType<Button>(includeSelf: true) is null) OpenLine(c.DataContext);
    }

    void OpenInvoice(object? sender, RoutedEventArgs e) => OpenLine((sender as Control)?.DataContext);

    void OpenLine(object? item)
    {
        if (item is PurchaseLine line) session?.OpenInvoice(line.InvoiceId);
    }

    void ItemKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        switch (Items.SelectedItem)
        {
            case PurchaseGroup g when e.Key is Key.Enter or Key.Space || e.Key == (g.Open ? Key.Left : Key.Right):
                model.Toggle(g);
                break;
            case PurchaseLine line when e.Key == Key.Enter:
                OpenLine(line);
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
