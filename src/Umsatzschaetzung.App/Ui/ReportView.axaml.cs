using Avalonia.Controls;
using Avalonia.Interactivity;
using Umsatzschaetzung.App.Platform;
using Umsatzschaetzung.Model;
using Umsatzschaetzung.Reports;
using Umsatzschaetzung.Service;

namespace Umsatzschaetzung.App.Ui;

// Id null is the default of the rules, whichever template that is.
public sealed record TemplateChoice(string? Id, string Label)
{
    public override string ToString() => Label;
}

public sealed class ReportModel : Observable
{
    string note = "", saved = "";
    bool ready, busy;
    List<TemplateChoice> templates = [];
    TemplateChoice? template;

    public List<TemplateChoice> Templates { get => templates; set { if (Set(ref templates, value)) Raise(nameof(ShowTemplates)); } }
    public bool ShowTemplates => templates.Count > 1;
    public TemplateChoice? Template { get => template; set => Set(ref template, value); }

    public bool Ready { get => ready; set { if (Set(ref ready, value)) Raise(nameof(CanSave)); } }
    public bool Busy { get => busy; set { if (Set(ref busy, value)) Raise(nameof(CanSave)); } }
    public bool CanSave => ready && !busy;
    public string Saved { get => saved; set { if (Set(ref saved, value)) Raise(nameof(ShowSaved)); } }
    public bool ShowSaved => saved != "";
    public string Note { get => note; set { if (Set(ref note, value)) Raise(nameof(ShowNote)); } }
    public bool ShowNote => note != "";
}

public partial class ReportView : Screen
{
    public override string Topic => Help.Report;

    const string Unavailable = "Berichtsvorschau nicht verfügbar, Web-Komponente konnte nicht geladen werden";

    readonly ReportModel model = new();
    bool picking, loading, due;
    Stamp? drawn;

    internal IHtmlPreview Web { get; } = App.HtmlPreview();

    protected override int Page => (int)Tab.Report;

    public ReportView(Session session) : base(session)
    {
        InitializeComponent();
        DataContext = model;
        // The report shows all of the case, whichever window changed it.
        Session.CaseChanged += () => { if (IsActive && drawn != Session.Stamp) Load(); };
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ReportModel.Template) && !picking) Pick();
        };
    }

    // The web view starts with the first visit to the Bericht, not with every case opened.
    // Opened before the rules are known, it waits for them instead of being drawn once without and once with them.
    protected override async void OnEnter()
    {
        Preview.Content ??= Web as Control;
        drawn = null;
        if (Session.Rules is null) await LoadRules();
        if (IsActive && drawn is null) Load();
    }

    protected override void Render(RuleSet rules) => Load();

    // The Prüfung keeps a template of its own only while that template exists; otherwise the default applies.
    void ShowTemplates(Case kase)
    {
        picking = true;
        List<TemplateChoice> choices = [];
        if (Session.Rules is { } rs)
            foreach (var t in RulesView.Templates(rs))
                choices.Add(new TemplateChoice(t.Default ? null : t.Id, t.Default ? t.Name + " (Standard)" : t.Name));
        if (!choices.SequenceEqual(model.Templates)) model.Templates = choices;
        model.Template = choices.Find(c => c.Id == kase.TemplateId) ?? choices.FirstOrDefault();
        picking = false;
    }

    async void Pick()
    {
        if (Session.Case is not { } kase || model.Template is not { } choice || kase.TemplateId == choice.Id) return;
        kase.TemplateId = choice.Id;
        await Session.SaveCase(At("template"), CancellationToken.None);
    }

    // One preview at a time: what changes while it is made is in the next one.
    async void Load()
    {
        due = true;
        if (loading) return;
        loading = true;
        while (due && IsActive)
        {
            due = false;
            if (drawn != Session.Stamp) await Draw();
        }
        loading = false;
    }

    async Task Draw()
    {
        if (Session.Case is null) return;
        drawn = Session.Stamp;
        ShowTemplates(Session.Case);
        model.Ready = false;
        model.Note = "Vorschau wird erstellt …";
        var id = Session.Case.Id;
        var shown = await Session.Run(async () =>
        {
            var ct = Ct;
            // The service reads the case from the store, where a change just made may still be on its way.
            await Session.Saved.WaitAsync(ct);
            var html = await Task.Run(async () => (await Session.Service.Reports.Render(id, false, ct)).Html, ct);
            await ShowHtml(html);
            model.Ready = true;
        });
        if (!shown) drawn = null;
        if (IsActive && model.Note == "Vorschau wird erstellt …") model.Note = "Vorschau nicht verfügbar";
    }

    async Task ShowHtml(string html)
    {
        try
        {
            model.Note = await Web.Show(html, TimeSpan.FromSeconds(20), Ct) ? "" : Unavailable;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            model.Note = Unavailable;
        }
    }

    async void SavePdf(object? sender, RoutedEventArgs e)
    {
        if (Session.Case is null) return;
        var caseId = Session.Case.Id;
        model.Saved = "";
        model.Busy = true;
        await Session.Run(async () =>
        {
            await Session.Saved.WaitAsync(Ct);
            if (App.SingleViewPrint is { } print)
            {
                print((await Session.Service.Reports.Render(caseId, false, Ct)).Html);
                return;
            }
            var resp = await Session.Service.Reports.Render(caseId, true, Ct);
            if (resp is not { Pdf: { } pdf, FileName: { } file })
            {
                Session.Fail("PDF konnte nicht erstellt werden");
                return;
            }
            model.Busy = false;
            if (await Session.SaveFile(file, pdf, Session.PdfFilter) is { } name)
                model.Saved = "Gespeichert: " + name;
        });
        model.Busy = false;
    }
}
