using System.IO;
using System.Windows;
using System.Windows.Input;
using Binding = System.Windows.Data.Binding;
using BIMassist.Ava.Core;
using W = System.Windows.Controls;

namespace BIMassist.Ava.Views;

/// <summary>File-only AVA editor. No Revit API objects, model access, binding or transactions.</summary>
public sealed class AvaTemplateWindow : Window
{
    private TemplateEditor editor = new();
    internal string BgkRevitCatalogIdentity => new BgkCatalogSnapshot(TemplateJson.Serialize(editor.Document)).Identity;
    private readonly AvaOwnedEditor childEditors;
    private readonly AvaWorkspace workspace;
    private readonly List<W.Button> bgkRevitButtons = [];
    private W.Button? bgkMappingButton;
    private readonly W.TextBlock bgkRevitStatus = EditorUi.Text("");
    private readonly IReadOnlyList<string> manualUnitChoices;
    private readonly W.TextBlock workspaceWarning = EditorUi.Text("");
    private readonly W.TextBox profileName = EditorUi.Input();
    private readonly W.TextBox profileVersion = EditorUi.Input();
    private readonly W.TextBox reviewScope = EditorUi.Input();
    private readonly W.TextBlock identity = EditorUi.Text("");
    private readonly W.TextBlock bgkSource = EditorUi.Text("");
    private readonly W.TextBlock typeSource = EditorUi.Text("");
    private readonly W.TextBlock lvSourceInfo = EditorUi.Text("");
    private readonly W.TextBlock parameterSourceInfo = EditorUi.Text("");
    private readonly W.TextBlock activeTemplatePath = EditorUi.Text("");
    private readonly W.Button bgkExpandAll;
    private readonly W.Button bgkCollapseAll;
    private readonly W.Button lvExpandAll;
    private readonly W.Button lvCollapseAll;
    private readonly W.TabItem mappingTab = new() { Header = "Zuordnungen" };
    private readonly W.TabItem quantityTab = new() { Header = "Mengenermittlung" };
    private readonly W.Button validationButton;
    private bool closing;
    private bool closed;

    internal Action<BgkRevitRequest>? PostBgkRevitAction { get; set; }
    internal bool BgkRevitActionsEnabled
    {
        set
        {
            foreach (var button in bgkRevitButtons) button.IsEnabled = value;
            ShowBgkStatus(value ? "" : "BGK zuweisen und löschen sind in einem aktiven Revit-Projekt oder einer geöffneten Familie verfügbar.");
        }
    }
    internal bool BgkAssignmentActionsEnabled
    {
        set
        {
            foreach (var button in bgkRevitButtons)
                if (button.Name is "ApplyBgkToSelection" or "ClearBgkFromSelection") button.IsEnabled = value;
        }
    }
    internal void ShowBgkStatus(string message) => bgkRevitStatus.Text = message;
    internal bool IsStopping => shuttingDown || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished || Environment.HasShutdownStarted;
    internal void ShowStatus(string message) => status.Text = message;

    internal void SetQuantityContent(UIElement? content)
    {
        if (quantityTab.Content is AvaQuantityRunWindow previous) previous.EditPositionRequested -= EditMeasuredPosition;
        quantityTab.Content = content ?? EditorUi.Text("Für die Mengenermittlung ein Revit-Projekt öffnen und LV/AVA dort aufrufen.");
        if (content is AvaQuantityRunWindow current) current.EditPositionRequested += EditMeasuredPosition;
    }

    private void EditMeasuredPosition(AvaQuantityRecord record)
    {
        if (closed || closing || IsStopping || childEditors.IsBusy || !quantityTab.IsSelected) return;
        var matches = editor.Document.Mappings.Where(rule => rule.Id == record.MatchedRuleId).Take(2).ToArray();
        if (matches.Length == 1)
        {
            var rule = matches[0];
            var positions = rule.Positions.Where(position => position.Id == record.MatchedPositionId).Take(2).ToArray();
            if (positions.Length == 1 && string.Equals(positions[0].LvItemId, record.LvItemId, StringComparison.Ordinal))
            {
                EditPosition(rule, positions[0]);
                return;
            }
        }
        (quantityTab.Content as AvaQuantityRunWindow)?.ShowStatus(
            "Die Leistungsposition dieses Mengendatensatzes ist in der aktuellen Vorlage nicht eindeutig zugeordnet. Bitte die Mengenermittlung neu berechnen.");
    }

    internal void ShowQuantityTab() => quantityTab.IsSelected = true;

    // Capture the in-memory editor state at the click; calculation must neither
    // reopen the last unrelated file nor save or discard the current edits.
    internal AvaTakeoffTemplateSnapshot CaptureTakeoffTemplate() => new(
        TemplateJson.Serialize(editor.Document), editor.FilePath, editor.IsDirty);

    internal (SourceStamp Stamp, string? KnownPath, string? TemplatePath, string? ImportedTemplatePath) CaptureQuantityExportSource()
    {
        var stamp = editor.Document.LvCatalog.Source;
        var knownPath = importedLvSource is { } imported && imported.Stamp == stamp ? imported.Path : null;
        return (stamp, knownPath, editor.FilePath, importedTemplatePath);
    }

    internal void CloseForShutdown()
    {
        shuttingDown = true;
        if (!closed && !closing) Close();
    }
    private readonly W.TextBlock status = EditorUi.Text("");
    private readonly W.TreeView mappings = CatalogTree();
    private readonly W.TextBox mappingSearch = EditorUi.Input();
    private readonly Dictionary<(string Key, string? Bgk, string? Type), bool> mappingExpansion = new();
    private bool mappingResultsFiltered, clearingMappingSearch;

    private readonly W.TreeView bgkCatalogTree = CatalogTree();
    private readonly W.TreeView lvCatalogTree = CatalogTree();
    private readonly AvaTreeNavigation bgkNavigation, lvNavigation, mappingNavigation;
    private readonly Dictionary<(string Kind, string Id, string? Parent), bool> bgkCatalogTreeExpansion = new();
    private readonly Dictionary<(string Kind, string Id, string? Parent), bool> lvCatalogTreeExpansion = new();
    private readonly W.DataGrid checklist = Table();
    private readonly W.DataGrid diagnostics = Table();
    private readonly W.DataGrid catalog = Table();
    private readonly W.TextBox bgkCatalogSearch = EditorUi.Input();
    private readonly W.TextBox lvCatalogSearch = EditorUi.Input();
    private readonly W.TextBox parameterCatalogSearch = EditorUi.Input();
    private bool refreshing;
    private bool refreshingBgkCatalogTree;
    private bool refreshingLvCatalogTree;
    private bool shuttingDown;

    // Replace only human interactions in STA tests; all real editor/save/Closing paths still run.
    internal Func<MessageBoxResult>? PendingPrompt { get; set; }
    internal Func<string?>? SavePathSelector { get; set; }
    internal Func<string, bool>? OverwritePrompt { get; set; }
    internal Func<int, bool>? DraftPrompt { get; set; }
    internal Func<string, bool>? RemovalPrompt { get; set; }
    internal Func<string, MessageBoxResult>? LvReplacementPrompt { get; set; }
    internal Func<bool, string?>? LvCatalogImportPathSelector { get; set; }
    internal Func<bool, string?>? LvCatalogExportPathSelector { get; set; }
    internal string? LvExportProjectPath { get; set; }
    private (SourceStamp Stamp, string Path)? importedLvSource;
    private string? importedTemplatePath;
    internal Func<MappingRule, MappingRule?>? DiagnosticMappingEditor { get; set; }
    internal Func<MappingRule, MappingRule?>? BgkCatalogMappingEditor { get; set; }
    internal Func<BgkEntry, BgkEntry?>? BgkEditPrompt { get; set; }
    internal Func<BgkEntry, string?, BgkEntry?>? BgkEditTargetPrompt { get; set; }


    internal Action<Exception>? ErrorReporter { get; set; }

    public AvaTemplateWindow() : this(new AvaWorkspace()) { }

    public AvaTemplateWindow(IReadOnlyList<string> manualUnitChoices) : this(new AvaWorkspace(), manualUnitChoices) { }

    /// <summary>Inject a workspace with an isolated settings path for file-only hosts and tests.</summary>
    public AvaTemplateWindow(AvaWorkspace workspace) : this(workspace, UnitCatalog.AllUnits) { }

    public AvaTemplateWindow(AvaWorkspace workspace, IReadOnlyList<string> manualUnitChoices)
    {
        BIMassist.UI.Services.ThemeService.Apply(this);
        Resources[typeof(W.Button)] = FindResource("OutlineButton");
        this.workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        this.manualUnitChoices = manualUnitChoices ?? throw new ArgumentNullException(nameof(manualUnitChoices));
        childEditors = new(this);
        PreviewKeyDown += (_, e) => HandleDeleteKey(e);
        bool CanRestoreTree() => !closed && !closing && !IsStopping && !childEditors.IsBusy;
        bgkNavigation = new(this, bgkCatalogTree, CanRestoreTree);
        lvNavigation = new(this, lvCatalogTree, CanRestoreTree);
        mappingNavigation = new(this, mappings, CanRestoreTree);

        bgkExpandAll = EditorUi.Button("Alles aufklappen", () => ExpandCatalogs(bgkCatalogTree, bgkCatalogTreeExpansion, true));
        bgkCollapseAll = EditorUi.Button("Alles zuklappen", () => ExpandCatalogs(bgkCatalogTree, bgkCatalogTreeExpansion, false));
        lvExpandAll = EditorUi.Button("Alles aufklappen", () => ExpandCatalogs(lvCatalogTree, lvCatalogTreeExpansion, true));
        lvCollapseAll = EditorUi.Button("Alles zuklappen", () => ExpandCatalogs(lvCatalogTree, lvCatalogTreeExpansion, false));
        NameScope.SetNameScope(this, new NameScope());
        Title = "LV/AVA"; Width = 1560; Height = 820; MinWidth = 1240; MinHeight = 680;
        ResizeMode = ResizeMode.CanResize; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new W.DockPanel { Margin = new Thickness(16) };
        void RestoreTrees() { bgkNavigation.Queue(); lvNavigation.Queue(); mappingNavigation.Queue(); }
        root.IsEnabledChanged += (_, e) => { if (e.NewValue is true) RestoreTrees(); };
        Activated += (_, _) => RestoreTrees();
        Deactivated += (_, _) =>
        {
            bgkNavigation.Deactivating(); lvNavigation.Deactivating(); mappingNavigation.Deactivating();
        };
        var topbar = new W.DockPanel(); W.DockPanel.SetDock(topbar, W.Dock.Top); root.Children.Add(topbar);
        var appearance = new W.StackPanel { Orientation = W.Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 7), VerticalAlignment = VerticalAlignment.Top };
        W.DockPanel.SetDock(appearance, W.Dock.Right); topbar.Children.Add(appearance);
        appearance.Children.Add(new W.TextBlock { Text = "Design", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        var themeSelector = EditorUi.Choice(new[] { (BIMassist.UI.Services.UiTheme.Light, "Hell"), (BIMassist.UI.Services.UiTheme.Dark, "Dunkel") }, BIMassist.UI.Services.ThemeService.Current);
        themeSelector.Name = "AvaThemeSelector"; themeSelector.MinWidth = 95; RegisterName(themeSelector.Name, themeSelector);
        appearance.Children.Add(themeSelector);
        themeSelector.SelectionChanged += (_, _) =>
        {
            if (themeSelector.SelectedItem is not W.ComboBoxItem { Tag: BIMassist.UI.Services.UiTheme theme }
                || theme == BIMassist.UI.Services.ThemeService.Current) return;
            if (!BIMassist.UI.Services.ThemeService.TrySetTheme(theme, out var error)) ShowStatus(error!);
        };
        Activated += (_, _) => themeSelector.SelectedItem = themeSelector.Items.OfType<W.ComboBoxItem>()
            .Single(item => Equals(item.Tag, BIMassist.UI.Services.ThemeService.Current));
        AddHandler(BIMassist.UI.Services.ThemeService.ThemeChangedEvent, new RoutedEventHandler((_, _) =>
            themeSelector.SelectedItem = themeSelector.Items.OfType<W.ComboBoxItem>()
                .Single(item => Equals(item.Tag, BIMassist.UI.Services.ThemeService.Current))));
        var toolbar = new W.WrapPanel(); topbar.Children.Add(toolbar);
        toolbar.Children.Add(EditorUi.Button("Neu", () => { if (ConfirmPending()) { editor.New(); importedTemplatePath = null; childEditors.Cancel(); ResetMappingTree(); Refresh(); } }));
        toolbar.Children.Add(EditorUi.Button("Öffnen…", Open));
        toolbar.Children.Add(EditorUi.Button("Speichern", () => Save(false)));
        toolbar.Children.Add(EditorUi.Button("Speichern unter…", () => Save(true)));


        activeTemplatePath.Name = "TemplateFilePath"; RegisterName(activeTemplatePath.Name, activeTemplatePath);
        var templatePathBorder = new W.Border
        {
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0, 0, 0, 8),
            Child = activeTemplatePath
        };
        templatePathBorder.SetResourceReference(W.Border.BorderBrushProperty, "Brush.Border");
        W.DockPanel.SetDock(templatePathBorder, W.Dock.Top); root.Children.Add(templatePathBorder);
        var notice = EditorUi.Text("Die Prüfliste wird aus der Vorlage abgeleitet. Die Mengenermittlung berechnet mit dem aktuellen Bearbeitungsstand der Vorlage; die Vorlagendatei wird dabei nicht gespeichert.");
        W.DockPanel.SetDock(notice, W.Dock.Top); root.Children.Add(notice);
        workspaceWarning.Name = "WorkspaceWarning"; RegisterName(workspaceWarning.Name, workspaceWarning);
        workspaceWarning.Visibility = Visibility.Collapsed;
        workspaceWarning.SetResourceReference(W.TextBlock.ForegroundProperty, "Brush.Warning");
        W.DockPanel.SetDock(workspaceWarning, W.Dock.Top); root.Children.Add(workspaceWarning);
        W.DockPanel.SetDock(status, W.Dock.Bottom); root.Children.Add(status);
        var tabs = new W.TabControl { Name = "EditorTabs" }; RegisterName(tabs.Name, tabs); root.Children.Add(tabs);
        var bgkTab = new W.TabItem { Header = "BGK-Katalog", Content = CatalogTab("bgk") };
        var lvTab = new W.TabItem { Header = "LV-Katalog", Content = CatalogTab("lv") };
        tabs.Items.Add(bgkTab);
        tabs.Items.Add(lvTab);
        mappingTab.Content = MappingTab();
        tabs.Items.Add(mappingTab);
        AddColumn(checklist, "Art", "Kind", 130); AddColumn(checklist, "Gilt für", "AppliesTo", 290); AddColumn(checklist, "Abgeleitete Anforderung", "Requirement", 1, true);
        diagnostics.RowHeight = double.NaN; // Override the shared single-line row height so wrapped cells can grow.
        AddColumn(diagnostics, "Schweregrad", nameof(Diagnostic.SeverityLabel), 115);
        AddColumn(diagnostics, "Bereich (BGK, Typ)", nameof(Diagnostic.Path), 230);
        AddColumn(diagnostics, "Diagnose", nameof(Diagnostic.Summary), 1, true);
        var validation = new W.Grid();
        validation.RowDefinitions.Add(new W.RowDefinition { Height = new GridLength(2, GridUnitType.Star) });
        validation.RowDefinitions.Add(new W.RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
        var detailPanel = new W.DockPanel { Margin = new Thickness(6, 4, 6, 6) };
        var detailHeading = EditorUi.Text("Vollständige Diagnose – oben eine Zeile auswählen");
        W.DockPanel.SetDock(detailHeading, W.Dock.Top); detailPanel.Children.Add(detailHeading);
        var detailButtons = new W.StackPanel { Orientation = W.Orientation.Horizontal };
        var firstRule = EditorUi.Button("Erste Regel bearbeiten", () => { if (diagnostics.SelectedItem is Diagnostic finding) EditDiagnosticMapping(finding); });
        var secondRule = EditorUi.Button("Zweite Regel bearbeiten", () => { if (diagnostics.SelectedItem is Diagnostic finding) EditDiagnosticMapping(finding, second: true); });
        secondRule.Name = "ValidationSecondRule"; RegisterName(secondRule.Name, secondRule);
        detailButtons.Children.Add(firstRule); detailButtons.Children.Add(secondRule);
        W.DockPanel.SetDock(detailButtons, W.Dock.Bottom); detailPanel.Children.Add(detailButtons);
        var details = new W.TextBox { Name = "ValidationDetails", IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = W.ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top };
        RegisterName(details.Name, details);
        System.Windows.Automation.AutomationProperties.SetName(details, "Vollständige Diagnose");
        detailPanel.Children.Add(details);
        detailButtons.Visibility = Visibility.Collapsed;
        diagnostics.SelectionChanged += (_, _) =>
        {
            var finding = diagnostics.SelectedItem as Diagnostic;
            detailHeading.Text = finding == null ? "Vollständige Diagnose – oben eine Zeile auswählen"
                : $"Vollständige Diagnose – {finding.SeverityLabel}: {finding.Path}";
            detailHeading.ToolTip = finding?.Code;
            details.Text = finding?.Message ?? "";
            details.Select(0, 0);
            details.ScrollToHome();
            detailButtons.Visibility = finding?.SecondRuleId != null ? Visibility.Visible : Visibility.Collapsed;
        };
        validation.Children.Add(diagnostics);
        W.Grid.SetRow(detailPanel, 1); validation.Children.Add(detailPanel);
        validationButton = AddWindowButton("ShowValidation", "Validierung", validation);
        validationButton.Margin = new Thickness(12, 0, 7, 7);
        AddWindowButton("ShowProfile", "Profil / Prüfumfang", ProfileTab());
        AddWindowButton("ShowParameterCatalog", "Parameter-Katalog", CatalogTab("parameters"));
        AddWindowButton("ShowChecklist", "Abgeleitete Prüfliste", checklist);
        SetQuantityContent(null);
        tabs.Items.Add(quantityTab);

        // Style only the visible labels, leaving string headers and content typography intact.
        var tabLabel = new FrameworkElementFactory(typeof(W.TextBlock));
        tabLabel.SetBinding(W.TextBlock.TextProperty, new Binding());
        tabLabel.SetResourceReference(W.TextBlock.FontSizeProperty, "FontSize.Heading");
        tabLabel.SetValue(W.TextBlock.FontWeightProperty, FontWeights.Bold);
        var tabAncestor = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(W.TabItem), 1);
        tabLabel.SetBinding(W.TextBlock.FontFamilyProperty, new Binding(nameof(W.TabItem.FontFamily)) { RelativeSource = tabAncestor });
        tabLabel.SetBinding(W.TextBlock.ForegroundProperty, new Binding(nameof(W.TabItem.Foreground)) { RelativeSource = tabAncestor });
        var tabHeaderTemplate = new DataTemplate { VisualTree = tabLabel };
        foreach (var tab in new[] { bgkTab, lvTab, mappingTab, quantityTab }) tab.HeaderTemplate = tabHeaderTemplate;

        diagnostics.MouseDoubleClick += (_, e) =>
        {
            if (diagnostics.SelectedItem is Diagnostic diagnostic) { EditDiagnosticMapping(diagnostic); e.Handled = true; }
        };
        Action? restoreBgkViewport = null, restoreLvViewport = null;
        tabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, tabs)) return;
            if (e.RemovedItems.Contains(bgkTab)) restoreBgkViewport = EditorUi.RememberTreeScroll(bgkCatalogTree);
            if (e.RemovedItems.Contains(lvTab)) restoreLvViewport = EditorUi.RememberTreeScroll(lvCatalogTree);
            if (e.AddedItems.Contains(bgkTab) && restoreBgkViewport != null)
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, restoreBgkViewport);
            if (e.AddedItems.Contains(lvTab) && restoreLvViewport != null)
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, restoreLvViewport);
            RefreshDerived();
        };
        profileName.Name = "ProfileName"; RegisterName(profileName.Name, profileName);
        reviewScope.Name = "ReviewScope"; RegisterName(reviewScope.Name, reviewScope);
        profileName.TextChanged += (_, _) => { if (!refreshing) { editor.Document.Name = profileName.Text; MarkTitle(); } };
        profileVersion.TextChanged += (_, _) => { if (!refreshing) { editor.Document.Version = profileVersion.Text; MarkTitle(); } };
        reviewScope.TextChanged += (_, _) => { if (!refreshing) { editor.Document.ReviewScope = reviewScope.Text; MarkTitle(); } };
        // ShutdownStarted is raised before HasShutdownStarted becomes true.
        EventHandler markShutdown = (_, _) => shuttingDown = true;
        Dispatcher.ShutdownStarted += markShutdown;
        Closed += (_, _) =>
        {
            Dispatcher.ShutdownStarted -= markShutdown;
            closed = true;
        };
        Closing += (_, e) =>
        {
            // Never prompt or start a save when Revit/the dispatcher is tearing down.
            closing = true;
            try { if (!IsStopping && !ConfirmPending() && !IsStopping) e.Cancel = true; }
            finally { closing = false; }
        };
        Content = root;
        Loaded += LoadWorkspace;
        Refresh();

        W.Button AddWindowButton(string name, string title, UIElement content)
        {
            Window? window = null;
            var button = EditorUi.Button(title, () =>
            {
                if (!IsVisible || closed || closing || IsStopping || childEditors.IsBusy) return;
                if (window != null) { window.Activate(); return; }
                RefreshDerived();
                var child = new Window
                {
                    Title = title, Owner = this, ShowInTaskbar = false,
                    Width = 1040, Height = 620, MinWidth = 680, MinHeight = 400,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = content
                };
                BIMassist.UI.Services.ThemeService.Apply(child);
                child.Resources[typeof(W.Button)] = child.FindResource("OutlineButton");
                child.Closed += (_, _) => { child.Content = null; window = null; };
                window = child;
                child.Show();
            });
            button.Name = name;
            RegisterName(name, button);
            toolbar.Children.Add(button);
            return button;
        }
    }
    private void LoadWorkspace(object sender, RoutedEventArgs e)
    {
        // A window can receive Loaded again after visual-tree changes. Only the first
        // actual open may replace the fresh editor; never overwrite subsequent edits.
        Loaded -= LoadWorkspace;
        if (workspace.HasRememberedTemplate)
        {
            try { editor.OpenDraft(workspace.LoadLastForEditing(), workspace.LastTemplatePath!); ResetMappingTree(); }
            catch (Exception ex) when (EditorUi.IsInputError(ex))
            {
                workspaceWarning.Text = ex.Message; workspaceWarning.Visibility = Visibility.Visible;
            }
        }
        Refresh();
    }
    private UIElement ProfileTab()
    {
        var panel = new W.StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(identity);
        EditorUi.Field(panel, "Vorlagenname", profileName); EditorUi.Field(panel, "Fachliche Vorlagenversion (JSON-Schema ist separat versioniert)", profileVersion);
        reviewScope.AcceptsReturn = true; reviewScope.TextWrapping = TextWrapping.Wrap; reviewScope.MinHeight = 85; reviewScope.VerticalScrollBarVisibility = W.ScrollBarVisibility.Auto;
        EditorUi.Field(panel, "Unabhängiger Prüfumfang / Kategorien (auch Elemente OHNE BGK einbeziehen)", reviewScope);
        panel.Children.Add(EditorUi.Text("Dieser Text beschreibt den späteren Prüfumfang; er ist noch kein ausführbarer Kategorienfilter. Eine BGK-Auswahl allein kann fehlende Kennzeichnungen nicht finden."));
        panel.Children.Add(bgkSource); panel.Children.Add(SourceButton("BGK-Identifikationsquelle bearbeiten…", true));
        panel.Children.Add(typeSource); panel.Children.Add(SourceButton("Typnummer-Identifikationsquelle bearbeiten…", false));
        panel.Children.Add(EditorUi.Text("Standard entsprechend dem vorhandenen Übertragen-Ablauf: BGK = ASSEMBLY_CODE am Typ; Typnummer = ALL_MODEL_TYPE_COMMENTS am Typ. Diese Vorgaben sind keine Erkennung der tatsächlich vorhandenen Modellparameter. Alternativ sind exakte gemeinsame GUIDs oder eindeutige Parameter nach Name, Spezifikation und Instanz/Typ möglich."));
        panel.Children.Add(EditorUi.Text("Grenzen dieses Moduls: keine Elementsuche, Mengenberechnung, Umrechnung, Rundung, Aggregation, Bindungsprüfung oder Schreibvorgänge in Revit. Regeln sind manuell, Bedingungen ausschließlich UND; mehrere Regeln haben keine Priorität. Katalogimporte lesen nur die unterstützten Formate, keine vollständige GAEB-XSD-Prüfung. Proprietäre Quellsnapshots werden in Ihre JSON-Datei eingebettet: Weitergabe nur mit entsprechenden Rechten."));
        return EditorUi.Scroll(panel);

        W.Button SourceButton(string text, bool isBgk)
        {
            var button = EditorUi.Button(text, () => EditIdentification(isBgk));
            button.HorizontalAlignment = HorizontalAlignment.Left;
            return button;
        }
    }
    private static W.Button TemplateButton(string caption, Action action, bool destructive)
    {
        var button = EditorUi.Button(caption, action);
        if (destructive) button.SetResourceReference(StyleProperty, "DangerButton");
        if (destructive)
            button.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Delete || !button.IsEnabled) return;
                e.Handled = true;
                action();
            };
        return button;
    }

    private void HandleDeleteKey(KeyEventArgs e)
    {
        if (e.Key != Key.Delete || childEditors.IsBusy || closed || closing || IsStopping) return;
        if (bgkCatalogTree.IsKeyboardFocusWithin && FindName("BgkCatalogRemoveButton") is W.Button bgk && bgk.IsEnabled)
        {
            e.Handled = true; bgkNavigation.Run(RemoveSelectedBgk); return;
        }
        if (lvCatalogTree.IsKeyboardFocusWithin)
        {
            if (FindName("LvTitleRemove") is W.Button title && title.IsEnabled)
            { e.Handled = true; lvNavigation.Run(RemoveLvProjectTitle); return; }
            if (FindName("LvSupplementRemove") is W.Button position && position.IsEnabled)
            { e.Handled = true; lvNavigation.Run(RemoveLvSupplement); return; }
        }
        if (mappings.IsKeyboardFocusWithin && FindName("MappingRemoveButton") is W.Button mapping && mapping.IsEnabled)
        { e.Handled = true; mappingNavigation.Run(() => EditorUi.Guard(this, RemoveSelectedMapping)); }
    }

    private static W.Button TreeButton(AvaTreeNavigation navigation, string caption, Action action, bool destructive = false)
    {
        W.Button button = null!;
        button = TemplateButton(caption, () => navigation.Run(action, button), destructive);
        return button;
    }

    private static void SetGlyphActionName(W.Button button, string actionName)
    {
        button.ToolTip = actionName;
        System.Windows.Automation.AutomationProperties.SetName(button, actionName);
    }

    private UIElement CatalogTab(string kind)
    {
        var panel = new W.DockPanel { Margin = new Thickness(12) };
        var buttons = new W.WrapPanel(); W.DockPanel.SetDock(buttons, W.Dock.Top); panel.Children.Add(buttons);
        var search = kind switch { "bgk" => bgkCatalogSearch, "lv" => lvCatalogSearch, _ => parameterCatalogSearch };

        W.WrapPanel? lvFiles = null;
        W.DockPanel Group(string name, string label, W.WrapPanel content)
        {
            var group = new W.DockPanel { Name = name };
            RegisterName(name, group);
            var heading = new W.TextBlock { Text = label, Width = 105, VerticalAlignment = VerticalAlignment.Center };
            W.DockPanel.SetDock(heading, W.Dock.Left);
            group.Children.Add(heading);
            group.Children.Add(content);
            return group;
        }
        if (kind == "lv")
        {
            lvFiles = new W.WrapPanel();
            buttons.Children.Add(Group("LvActionsFiles", "LV-Dateien", lvFiles));
            var sourceImport = TreeButton(lvNavigation, "LV X82 importieren…", () => ImportLvCatalog(false));
            sourceImport.Name = "LvImportSource";
            sourceImport.ToolTip = "Liest das Quell-LV neu ein und prüft vor der Bestätigung alle abhängigen Zuordnungen und Ergänzungen.";
            RegisterName(sourceImport.Name, sourceImport);
            lvFiles.Children.Add(sourceImport);
            var supplementImport = TreeButton(lvNavigation, "LV-Ergänzungen aus X82 importieren…", () => ImportLvCatalog(true));
            supplementImport.Name = "LvImportSupplements";
            supplementImport.ToolTip = "Ergänzt nur eindeutig einordenbare Projekt-Titel und Positionen; das Quell-LV bleibt unverändert.";
            RegisterName(supplementImport.Name, supplementImport);
            lvFiles.Children.Add(supplementImport);
        }
        else if (kind != "bgk")
            buttons.Children.Add(EditorUi.Button("Parameter-TXT importieren…", () => ImportCatalog(kind)));
        if (kind == "bgk")
        {
            buttons.Children.Add(TreeButton(bgkNavigation, "BGK hinzufügen…", AddBgkEntry));
            buttons.Children.Add(TreeButton(bgkNavigation, "BGK bearbeiten…", EditSelectedBgk));
            var bgkRemove = TreeButton(bgkNavigation, "BGK / Typ entfernen…", RemoveSelectedBgk, destructive: true);
            bgkRemove.Name = "BgkCatalogRemoveButton"; RegisterName(bgkRemove.Name, bgkRemove);
            buttons.Children.Add(bgkRemove);
            bgkMappingButton = TreeButton(bgkNavigation, "Zuordnung erstellen/bearbeiten…", EditMappingFromCatalog);
            bgkMappingButton.Name = "BgkCatalogMappingButton";
            RegisterName(bgkMappingButton.Name, bgkMappingButton);
            bgkMappingButton.IsEnabled = false;
            buttons.Children.Add(bgkMappingButton);
            bgkCatalogTree.SelectedItemChanged += (_, _) => UpdateBgkMappingButton();
            var modelActions = new W.StackPanel(); W.DockPanel.SetDock(modelActions, W.Dock.Top); panel.Children.Add(modelActions);
            var assignmentActions = new W.WrapPanel();
            var elementActions = new W.WrapPanel();
            modelActions.Children.Add(Group("BgkModelAssignments", "Zuordnung", assignmentActions));
            modelActions.Children.Add(Group("BgkModelElements", "Elemente", elementActions));
            void AddModelAction(W.WrapPanel group, string name, string label, string tip, Action run, bool destructive = false)
            {
                var button = TreeButton(bgkNavigation, label, run, destructive);
                button.Name = name; button.ToolTip = tip; button.IsEnabled = false;
                RegisterName(name, button); bgkRevitButtons.Add(button); group.Children.Add(button);
            }
            void AddModelMenu(W.WrapPanel group, string name, string label, string tip, params (string Caption, Action Run)[] choices)
            {
                var actions = choices.Select<(string Caption, Action Run), (string Caption, Action? Invoke)>(choice =>
                    (choice.Caption, () => bgkNavigation.Run(choice.Run))).ToArray();
                var button = EditorUi.ActionMenuButton(label, actions);
                button.Name = name; button.ToolTip = tip; button.IsEnabled = false;
                RegisterName(name, button); bgkRevitButtons.Add(button); group.Children.Add(button);
            }
            AddModelAction(assignmentActions, "ApplyBgkToSelection", "BGK zuweisen", "Weist BGK-Daten den Typen ausgewählter Projektelemente oder nur dem aktuellen Typ der geöffneten Familie zu.",
                () => PostSelectedBgk(type => new BgkRevitRequest.Assign(type)));
            AddModelAction(assignmentActions, "ClearBgkFromSelection", "BGK-Daten löschen", "Leert nach Bestätigung die BGK-Typwerte der ausgewählten Projektelemente oder nur des aktuellen Typs der geöffneten Familie. Der Katalog bleibt unverändert.",
                () => PostBgk(new BgkRevitRequest.Clear()), destructive: true);
            AddModelAction(assignmentActions, "ImportBgkFromReference", "BGK aus Referenzprojekt übernehmen", "Wählt ein anderes geöffnetes Revit-Projekt und übernimmt nach Bestätigung abweichende, nicht leere Baugruppencode-, Typnummer- und Beschreibungswerte für exakt passende Familientypen. Das Referenzprojekt und der BGK-Katalog bleiben unverändert.",
                () => PostBgk(new BgkRevitRequest.ChooseReference()));
            AddModelMenu(elementActions, "ReviewInvalidBgk", "Elemente ohne gültige BGK",
                "Isoliert oder wählt sichtbare Modellelemente ohne gültige BGK-/Typdaten aus. Die dauerhafte Sichtbarkeit bleibt unverändert.",
                ("Elemente ohne gültige BGK isolieren", () => PostBgk(new BgkRevitRequest.IsolateInvalidBgk(new(TemplateJson.Serialize(editor.Document))))),
                ("Elemente ohne gültige BGK auswählen", () => PostBgk(new BgkRevitRequest.SelectInvalidBgk(new(TemplateJson.Serialize(editor.Document))))));
            AddModelAction(elementActions, "GenerateBgk3DText", "3DText generieren…", "Erstellt oder ergänzt die 3DText-Familie für einen oder mehrere Typen des ausgewählten BGK.",
                PostSelectedBgkTypes);
            AddModelMenu(elementActions, "QuantityExclusion", "Mengenausschluss",
                "Setzt das umkehrbare Mengenausschlussmerkmal für alle ausgewählten Instanzen vollständig ausgewählter Typen oder stellt den vorherigen Wert wieder her.",
                ("Für Mengenermittlung ausschließen…", () => PostBgk(new BgkRevitRequest.SetQuantityExclusion(true))),
                ("Mengenausschluss aufheben…", () => PostBgk(new BgkRevitRequest.SetQuantityExclusion(false))));
            AddModelMenu(elementActions, "ReviewExcludedElements", "Ausgeschlossene Elemente",
                "Isoliert oder wählt Modellelemente mit Mengenausschluss in der aktiven Ansicht.",
                ("Ausgeschlossene Elemente isolieren", () => PostBgk(new BgkRevitRequest.SelectQuantityExcluded(true))),
                ("Ausgeschlossene Elemente auswählen", () => PostBgk(new BgkRevitRequest.SelectQuantityExcluded(false))));
            bgkRevitStatus.Name = "BgkRevitStatus"; RegisterName(bgkRevitStatus.Name, bgkRevitStatus);
            W.DockPanel.SetDock(bgkRevitStatus, W.Dock.Top); panel.Children.Add(bgkRevitStatus);
            BgkRevitActionsEnabled = false;
        }
        else if (kind == "lv")
        {
            var actions = new W.StackPanel(); W.DockPanel.SetDock(actions, W.Dock.Top); panel.Children.Add(actions);
            var titleActions = new W.WrapPanel();
            var positionActions = new W.WrapPanel();
            actions.Children.Add(Group("LvActionsTitles", "LV-Titel", titleActions));
            actions.Children.Add(Group("LvActionsPositions", "LV-Positionen", positionActions));
            void AddAction(W.WrapPanel group, string name, string label, Action action, string? actionName = null, bool destructive = false)
            {
                var button = TreeButton(lvNavigation, label, action, destructive); button.Name = name; button.IsEnabled = false;
                if (actionName != null) SetGlyphActionName(button, actionName);
                RegisterName(name, button); group.Children.Add(button);
            }
            AddAction(titleActions, "LvTitleAdd", "Titel hinzufügen…", AddLvProjectTitle);
            AddAction(titleActions, "LvTitleEdit", "Titel bearbeiten…", EditLvProjectTitle);
            AddAction(titleActions, "LvTitleRemove", "Titel löschen…", RemoveLvProjectTitle, destructive: true);
            AddAction(positionActions, "LvSupplementAdd", "Position hinzufügen…", () => AddLvSupplement(duplicate: false));
            AddAction(positionActions, "LvSupplementEdit", "Position bearbeiten…", EditSelectedLvPosition);
            AddAction(positionActions, "LvSupplementDuplicate", "Position duplizieren…", () => AddLvSupplement(duplicate: true));
            AddAction(positionActions, "LvSupplementUp", "↑", () => MoveLvSupplement(-1), "LV-Position nach oben");
            AddAction(positionActions, "LvSupplementDown", "↓", () => MoveLvSupplement(1), "LV-Position nach unten");
            AddAction(positionActions, "LvSupplementRemove", "Position löschen…", RemoveLvSupplement, destructive: true);
            void AddExport(string name, string label, bool supplementsOnly)
            {
                var button = TreeButton(lvNavigation, label, () => ExportLvCatalog(supplementsOnly));
                button.Name = name;
                button.ToolTip = "Erstellt eine neue X82-Datei ohne Mengen. Vorhandene Dateien werden nicht ersetzt.";
                RegisterName(name, button);
                lvFiles!.Children.Add(button);
            }
            AddExport("LvExportSupplements", "LV Ergänzungen exportieren", true);
            AddExport("LvExportComplete", "Komplettes LV-Katalog exportieren", false);
            lvCatalogTree.SelectedItemChanged += (_, _) => { if (!refreshingLvCatalogTree) UpdateLvSupplementActions(); };
        }
        if (kind != "bgk")
        {
            var sourceInfo = kind == "lv" ? lvSourceInfo : parameterSourceInfo;
            sourceInfo.Margin = new Thickness(4);
            W.DockPanel.SetDock(sourceInfo, W.Dock.Top); panel.Children.Add(sourceInfo);
            var divider = new W.Separator { Margin = new Thickness(0, 2, 0, 2) };
            W.DockPanel.SetDock(divider, W.Dock.Top); panel.Children.Add(divider);
        }
        var searchLabel = EditorUi.Text(kind switch
        {
            "bgk" => "BGK durchsuchen", "lv" => "LV durchsuchen", _ => "Parameter-Quelle durchsuchen"
        });
        if (kind is not ("bgk" or "lv"))
        {
            W.DockPanel.SetDock(searchLabel, W.Dock.Top); panel.Children.Add(searchLabel);
            search.Margin = new Thickness(0, 2, 0, 8);
            W.DockPanel.SetDock(search, W.Dock.Top); panel.Children.Add(search);
        }
        search.ToolTip = "Katalog durchsuchen – exakte Schlüssel werden nicht verändert.";
        search.TextChanged += (_, _) => RefreshCatalog(kind);
        if (kind is "bgk" or "lv")
        {
            var expand = kind == "bgk" ? bgkExpandAll : lvExpandAll;
            var collapse = kind == "bgk" ? bgkCollapseAll : lvCollapseAll;
            string prefix = kind == "bgk" ? "Bgk" : "Lv";
            expand.Name = prefix + "CatalogExpandAll"; RegisterName(expand.Name, expand);
            collapse.Name = prefix + "CatalogCollapseAll"; RegisterName(collapse.Name, collapse);
            AddTreeSearchRow(panel, searchLabel, search, expand, collapse);
            var tree = kind == "bgk" ? bgkCatalogTree : lvCatalogTree;
            string treeName = kind == "bgk" ? "CatalogTree" : "LvCatalogTree";
            tree.Name = treeName; RegisterName(tree.Name, tree);
            if (kind == "bgk")
            {
                tree.MouseDoubleClick += (_, e) =>
                {
                    if (tree.SelectedItem is W.TreeViewItem { Tag: CatalogTreeNode node }
                        && (node.Key.StartsWith("bgk:", StringComparison.Ordinal) || node.Key.StartsWith("typ:", StringComparison.Ordinal)))
                    { bgkNavigation.Run(EditSelectedBgk); e.Handled = true; }
                };
                panel.Children.Add(tree);
            }
            else
            {
                tree.ToolTip = "Das Stamm-LV bleibt unverändert. Projekt-Titel und -Positionen sind fett. Beim Hinzufügen stehen nur die nach der LV-Gliederung zulässigen Ebenen zur Auswahl.";
                panel.Children.Add(tree);
            }
        }
        else
        {
            AddColumn(catalog, "Schlüssel / GUID", "Key", 270); AddColumn(catalog, "Spezifikation", "Detail", 190); AddColumn(catalog, "Parametername", "Description", 1, true); AddColumn(catalog, "Gruppe", "Unit", 150);
            catalog.Name = "ParameterCatalogGrid"; RegisterName(catalog.Name, catalog);
            panel.Children.Add(catalog);
        }
        return panel;
    }
    private CatalogTreeNode? SelectedCatalogLv => (lvCatalogTree.SelectedItem as W.TreeViewItem)?.Tag as CatalogTreeNode;

    private static void AddTreeSearchRow(W.DockPanel panel, W.TextBlock label, W.TextBox search, W.Button expand, W.Button collapse)
    {
        // One row leaves room for the tree even when other toolbars wrap at minimum width.
        var row = new W.DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        label.Margin = search.Margin = new Thickness(0, 0, 8, 0);
        label.VerticalAlignment = search.VerticalAlignment = VerticalAlignment.Center;
        System.Windows.Automation.AutomationProperties.SetName(search, label.Text);
        var buttons = new W.WrapPanel();
        buttons.Children.Add(expand); buttons.Children.Add(collapse);
        W.DockPanel.SetDock(row, W.Dock.Top); panel.Children.Add(row);
        W.DockPanel.SetDock(label, W.Dock.Left); row.Children.Add(label);
        W.DockPanel.SetDock(buttons, W.Dock.Right); row.Children.Add(buttons);
        row.Children.Add(search);
    }

    private void UpdateLvSupplementActions()
    {
        var selected = SelectedCatalogLv;
        bool canAdd = selected?.CanAddLvSupplement == true && !selected.IsUnresolvedLvSupplement;
        bool isPlacedSupplement = selected?.IsLvSupplement == true && !selected.IsUnresolvedLvSupplement;
        void Enable(string name, bool enabled)
        {
            if (FindName(name) is W.Button button) button.IsEnabled = enabled;
        }
        Enable("LvTitleAdd", selected?.LvTitlePlacements.Count > 0);
        Enable("LvTitleEdit", selected?.IsLvProjectTitle == true);
        Enable("LvTitleRemove", selected?.IsLvProjectTitle == true);
        Enable("LvSupplementAdd", canAdd);
        if (FindName("LvSupplementAdd") is W.Button add)
        {
            add.ToolTip = selected?.LvPositionPlacementHint;
            W.ToolTipService.SetShowOnDisabled(add, true);
        }
        Enable("LvSupplementEdit", selected?.IsLvSupplement == true || selected?.Key.StartsWith("item:", StringComparison.Ordinal) == true);
        Enable("LvSupplementDuplicate", canAdd && IsPlacedLvPosition(selected!));
        Enable("LvSupplementRemove", selected?.IsLvSupplement == true);
        Enable("LvSupplementUp", isPlacedSupplement && editor.CanMoveLvSupplement(selected!.SourceId, -1));
        Enable("LvSupplementDown", isPlacedSupplement && editor.CanMoveLvSupplement(selected!.SourceId, 1));
        bool hasSource = !string.IsNullOrWhiteSpace(editor.Document.LvCatalog.Source.X82SnapshotBase64);
        Enable("LvExportSupplements", hasSource && editor.Document.LvSupplements is { Count: > 0 });
        Enable("LvExportComplete", hasSource);
    }

    private void ExportLvCatalog(bool supplementsOnly)
    {
        if (closing || IsStopping) return;
        try
        {
            var originalEditor = editor;
            var document = editor.Document;
            string? path;
            if (LvCatalogExportPathSelector is { } selector) path = selector(supplementsOnly);
            else
            {
                var picker = AvaFileDialogs.SaveLvCatalog(supplementsOnly);
                if (picker.ShowDialog(this) != true) return;
                path = picker.FileName;
            }
            if (string.IsNullOrWhiteSpace(path) || closing || !IsSaveCurrent(originalEditor, document)) return;
            EnsureSaveExtension(path, ".x82");
            path = Path.GetFullPath(path);
            var destination = AvaExportDestination.Choose(path, ProtectedSavePaths(), ConfirmFileReplacement,
                document.LvCatalog.Source, () => ProtectedSavePaths());
            if (destination == null || closing || !IsSaveCurrent(originalEditor, document)) return;
            X82QuantityWriter.SaveCatalog(path, document, supplementsOnly, out var vatNotice, ProtectedSavePaths(), destination);
            status.Text = (supplementsOnly
                ? "LV-Ergänzungen ohne Mengen als X82-Datei gespeichert."
                : "Vollständiger LV-Katalog ohne Mengen als X82-Datei gespeichert.")
                + (vatNotice == null ? "" : "\n" + vatNotice) + "\n" + path;
        }
        catch (Exception ex) when (IsSaveError(ex))
        {
            ReportError(ex);
        }
    }

    private IReadOnlyList<LvSupplementTitleChoice> LvSupplementTargets()
    {
        var choices = new List<LvSupplementTitleChoice>();
        void Visit(IEnumerable<CatalogTreeNode> nodes)
        {
            foreach (var node in nodes)
            {
                if (!node.Key.StartsWith("item:", StringComparison.Ordinal) && node.CanAddLvSupplement && node.LvTitle is { } anchor
                    && !choices.Any(choice => choice.Title.Key == anchor.Key))
                    choices.Add(new(anchor, node.Label));
                Visit(node.Children);
            }
        }
        Visit(CatalogTreeModel.BuildLv(editor.Document, includeUnresolved: true));
        return choices;
    }

    private void AddLvProjectTitle()
    {
        if (SelectedCatalogLv?.LvTitlePlacements is not { Count: > 0 } placements) return;
        var draft = new LvProjectTitle("BIMassistTitel" + Guid.NewGuid().ToString("N"), placements[0].Parent, "", "");
        OpenLvProjectTitleEditor(draft, true, placements);
    }

    private void EditLvProjectTitle()
    {
        if (SelectedCatalogLv is not { IsLvProjectTitle: true } node) return;
        if (editor.Document.LvProjectTitles?.SingleOrDefault(t => t.Id == node.SourceId) is { } title)
            OpenLvProjectTitleEditor(title, false, []);
    }

    private void OpenLvProjectTitleEditor(LvProjectTitle draft, bool create, IReadOnlyList<LvProjectTitlePlacement> placements)
    {
        ShowEditor(() => new LvProjectTitleEditorWindow(draft, create, placements, value => editor.ValidateLvProjectTitleChange(value, create)),
            child => child.Result, value =>
            {
                if (create) editor.AddLvProjectTitle(value);
                else editor.EditLvProjectTitle(value.Id, value.Number, value.Text);
                Refresh();
                RevealLvCatalogRow(value.Id, projectTitle: true);
            });
    }

    private void RemoveLvProjectTitle()
    {
        if (SelectedCatalogLv is not { IsLvProjectTitle: true } node) return;
        try
        {
            var source = editor.Document;
            var impact = editor.ProjectTitleRemovalImpact(node.SourceId);
            if (impact.BlockReason is { } problem) throw new InvalidDataException(problem);
            string message = $"„{node.Label}“ löschen?\nBetroffen: {impact.Titles} Projekt-Titel (einschließlich dieses Titels) und {impact.Supplements} Projekt-Position(en). Das Stamm-LV und die Zuordnungen bleiben unverändert.";
            if (!ConfirmLvRemoval(message, "Projekt-Titel löschen", source)) return;
            editor.RemoveLvProjectTitle(node.SourceId, removeSubtree: true);
            Refresh();
        }
        catch (Exception ex) when (EditorUi.IsInputError(ex)) { ReportError(ex); }
    }

    private static bool IsPlacedLvPosition(CatalogTreeNode node) => node.Key.StartsWith("item:", StringComparison.Ordinal);

    private void AddLvSupplement(bool duplicate)
    {
        var selected = SelectedCatalogLv;
        if (closed || closing || IsStopping || selected?.CanAddLvSupplement != true || selected.IsUnresolvedLvSupplement
            || selected.LvTitle is not { } anchor || (duplicate && !IsPlacedLvPosition(selected))) return;
        var document = editor.Document;
        var selectedSupplement = selected.IsLvSupplement
            ? document.LvSupplements?.SingleOrDefault(supplement => supplement.Id == selected.SourceId && !supplement.IsUnresolved)
            : null;
        if (selected.IsLvSupplement && selectedSupplement == null) return;
        string afterSource = selectedSupplement?.AfterSourceItemId
            ?? (IsPlacedLvPosition(selected) ? selected.SourceId : "");
        var supplement = new LvSupplement("BIMassistLV" + Guid.NewGuid().ToString("N"), anchor, afterSource, "", "", "", "");
        if (duplicate)
        {
            if (document.EffectiveLvEntries.SingleOrDefault(entry => entry.Id == selected.SourceId) is not { } position) return;
            supplement = supplement with { Text = position.Text, Unit = position.Unit, UnitPrice = position.UnitPrice,
                Description = selectedSupplement?.Description ?? LvPositionDisplay.LongText(document.LvCatalog, position) };
        }
        OpenLvSupplementEditor(supplement, true, selectedSupplement?.Id, duplicate);
    }

    private void EditSelectedLvPosition()
    {
        if (closing || IsStopping || SelectedCatalogLv is not { } node) return;
        if (node.IsLvSupplement) { EditLvSupplement(node.SourceId); return; }
        if (!node.Key.StartsWith("item:", StringComparison.Ordinal)) return;
        var document = editor.Document;
        if (document.EffectiveLvEntries.FirstOrDefault(entry => entry.Id == node.SourceId) is not { } position) return;
        var dialog = new LvPositionDetailsWindow(document.LvCatalog, position, value =>
        {
            if (closing || IsStopping || !ReferenceEquals(document, editor.Document))
                throw new InvalidDataException("Die AVA-Vorlage ist nicht mehr aktiv.");
            if (value != position.UnitPrice) editor.SetLvUnitPrice(position.Id, value);
        }) { Owner = this };
        if (dialog.ShowDialog() == true && !closing && !IsStopping) Refresh();
    }

    private void EditLvSupplement(string id)
    {
        var supplement = editor.Document.LvSupplements?.SingleOrDefault(item => item.Id == id);
        if (supplement != null) OpenLvSupplementEditor(supplement, false);
    }

    private void OpenLvSupplementEditor(LvSupplement draft, bool create, string? afterSupplementId = null, bool duplicate = false)
    {
        var document = editor.Document;
        var dialog = new LvSupplementEditorWindow(draft, create, LvSupplementTargets(), value =>
        {
            if (closed || closing || IsStopping || !ReferenceEquals(document, editor.Document))
                throw new InvalidDataException("Die AVA-Vorlage ist nicht mehr aktiv.");
            if (create) editor.AddLvSupplement(value, afterSupplementId);
            else editor.EditLvSupplement(value);
        }) { Owner = this };
        if (duplicate) dialog.Title = "LV-Position duplizieren";
        dialog.ShowDialog();
        if (dialog.Result == null || closed || closing || IsStopping) return;
        Refresh();
        if (create) RevealAddedLvSupplement(draft.Id);
    }

    private void RevealAddedLvSupplement(string id) => RevealLvCatalogRow(id, projectTitle: false);

    private void RevealLvCatalogRow(string id, bool projectTitle)
    {
        List<W.TreeViewItem>? FindPath(W.ItemsControl parent)
        {
            foreach (var row in parent.Items.OfType<W.TreeViewItem>())
            {
                if (row.Tag is CatalogTreeNode node && node.SourceId == id
                    && (projectTitle ? node.IsLvProjectTitle : node.IsLvSupplement && !node.IsUnresolvedLvSupplement))
                    return [row];
                if (FindPath(row) is { } path)
                {
                    path.Add(row);
                    return path;
                }
            }
            return null;
        }

        var path = FindPath(lvCatalogTree);
        if (path == null && lvCatalogSearch.Text.Length > 0)
        {
            lvCatalogSearch.Clear(); // Its TextChanged handler rebuilds the tree without the hiding filter.
            path = FindPath(lvCatalogTree);
        }
        if (path == null) return;
        var target = path[0];
        // The themed tree virtualizes at every depth. A prebuilt TreeViewItem may be
        // selected by WPF while its header still doesn't have a visual parent.
        W.ItemsControl parent = lvCatalogTree;
        foreach (var row in path.AsEnumerable().Reverse())
        {
            if (parent is W.TreeViewItem ancestor) ancestor.IsExpanded = true;
            parent.ApplyTemplate();
            parent.UpdateLayout();
            int index = parent.Items.IndexOf(row);
            if (FindItemsPanel(parent) is { } panel && index >= 0) panel.BringIndexIntoViewPublic(index);
            parent.UpdateLayout();
            parent = row;
        }
        target.IsSelected = true;
        target.BringIntoView();
        target.Focus();

        static W.VirtualizingStackPanel? FindItemsPanel(DependencyObject visual)
        {
            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(visual);
            for (int i = 0; i < count; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(visual, i);
                if (child is W.VirtualizingStackPanel { IsItemsHost: true } panel) return panel;
                if (child is not W.ItemsControl && FindItemsPanel(child) is { } nested) return nested;
            }
            return null;
        }
    }

    private void MoveLvSupplement(int offset)
    {
        if (SelectedCatalogLv is not { IsLvSupplement: true, IsUnresolvedLvSupplement: false } node) return;
        editor.MoveLvSupplement(node.SourceId, offset);
        Refresh();
    }

    private void RemoveLvSupplement()
    {
        if (SelectedCatalogLv is not { IsLvSupplement: true } node) return;
        try
        {
            var source = editor.Document;
            var impact = editor.LvRemovalImpact([node.SourceId]);
            string message = $"„{node.Label}“ und {impact.Positions} Leistungsposition(en) aus Zuordnungen entfernen?\nBetroffene Regeln: {impact.Rules}; Mengenregeln: {impact.QuantityRules}; dadurch leere Regeln: {impact.EmptiedRules}; Bedingungen entfallen: {impact.RemovedConditions}.";
            if (!ConfirmLvRemoval(message, "LV-Ergänzung löschen", source)) return;
            editor.RemoveLvSupplement(node.SourceId, removeMappedPositions: true);
            Refresh();
        }
        catch (Exception ex) when (EditorUi.IsInputError(ex)) { ReportError(ex); }
    }

    private bool ConfirmLvRemoval(string message, string title, AvaTemplate source)
    {
        bool confirmed = RemovalPrompt?.Invoke(message) ?? (MessageBox.Show(this, message, title,
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes);
        return confirmed && !closed && !closing && !IsStopping && ReferenceEquals(source, editor.Document);
    }

    private UIElement MappingTab()

    {
        var panel = new W.DockPanel { Margin = new Thickness(12) };
        var hint = EditorUi.Text("BGK oder Typ auswählen und eine Zuordnung hinzufügen. Doppelklick bearbeitet den Eintrag; Entfernen ändert nur die Zuordnungen, nicht den BGK-Katalog.");
        W.DockPanel.SetDock(hint, W.Dock.Top); panel.Children.Add(hint);
        var buttons = new W.WrapPanel(); W.DockPanel.SetDock(buttons, W.Dock.Top); panel.Children.Add(buttons);
        var add = TreeButton(mappingNavigation, "Zuordnung hinzufügen…", () => EditMapping(false));
        add.IsEnabled = false;
        buttons.Children.Add(add);
        mappings.SelectedItemChanged += (_, _) => add.IsEnabled = SelectedMappingTarget() != null;
        buttons.Children.Add(TreeButton(mappingNavigation, "Ausgewählte bearbeiten…", () => EditMapping(true)));
        buttons.Children.Add(TreeButton(mappingNavigation, "Leistungsposition hinzufügen…", () => EditPosition(false)));
        buttons.Children.Add(TreeButton(mappingNavigation, "Zuordnung duplizieren", () => EditorUi.Guard(this, DuplicateSelectedMapping)));
        var mappingRemove = TreeButton(mappingNavigation, "Zuordnung löschen", () => EditorUi.Guard(this, RemoveSelectedMapping), destructive: true);
        mappingRemove.Name = "MappingRemoveButton"; RegisterName(mappingRemove.Name, mappingRemove);
        buttons.Children.Add(mappingRemove);
        void AddMove(string name, string glyph, string actionName, int offset)
        {
            var button = TreeButton(mappingNavigation, glyph, () => MoveSelectedMapping(offset));
            SetGlyphActionName(button, actionName);
            button.Name = name; RegisterName(name, button); buttons.Children.Add(button);
        }
        AddMove("MoveMappingUp", "↑", "Zuordnung nach oben", -1);
        AddMove("MoveMappingDown", "↓", "Zuordnung nach unten", 1);

        var expand = EditorUi.Button("Alle aufklappen", () => ExpandMappings(true));
        var collapse = EditorUi.Button("Alle zuklappen", () => ExpandMappings(false));
        expand.Name = "MappingExpandAll"; RegisterName(expand.Name, expand);
        collapse.Name = "MappingCollapseAll"; RegisterName(collapse.Name, collapse);
        mappingSearch.Name = "MappingSearch"; RegisterName(mappingSearch.Name, mappingSearch);
        mappingSearch.ToolTip = "Durchsucht BGK, Typen, Zuordnungen und Leistungspositionen.";
        mappingSearch.TextChanged += (_, _) => { if (!clearingMappingSearch) RefreshMappings(); };
        AddTreeSearchRow(panel, EditorUi.Text("Zuordnungen durchsuchen"), mappingSearch, expand, collapse);
        mappings.Name = "MappingsTree"; RegisterName(mappings.Name, mappings);
        mappings.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source
                || W.ItemsControl.ContainerFromElement(null, source) is not W.TreeViewItem { Tag: MappingTreeNode node } row) return;
            row.IsSelected = true;
            e.Handled = true;
            mappingNavigation.Run(() =>
            {
                if (node.Kind is "BGK" or "Typ" && node.BgkKey is { } key) EditBgkEntry(key, node.TypeNumber);
                else if (node.Rule != null) EditMapping(true);
            });
        };
        panel.Children.Add(mappings); return panel;
    }
    internal static MappingRule DuplicateMappingRule(MappingRule source)
    {
        var copy = TemplateJson.Copy(source);
        copy.Id = Guid.NewGuid();
        foreach (var condition in copy.Conditions) condition.Id = Guid.NewGuid();
        foreach (var position in copy.Positions) position.Id = Guid.NewGuid();
        return copy;
    }
    private bool ConfirmRemoval(string question) => RemovalPrompt?.Invoke(question)
        ?? System.Windows.MessageBox.Show(this, question, "AVA", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    private void RemoveSelectedMapping()
    {
        var selected = SelectedMapping;
        if (selected == null) return;
        var mappingsToRemove = selected.Kind switch
        {
            "BGK" when selected.BgkKey is { } key => editor.Document.Mappings.Where(rule => IsWithinBgk(rule.BgkKey, key)).ToList(),
            "Typ" => editor.Document.Mappings.Where(rule => rule.BgkKey == selected.BgkKey && rule.TypeNumber == selected.TypeNumber).ToList(),
            "Zuordnung" when selected.Rule != null => [selected.Rule],
            "Position" when selected.Rule != null && selected.Position != null && selected.Rule.Positions.Count == 1 => [selected.Rule],
            _ => []
        };
        if (mappingsToRemove.Count > 0)
        {
            var positionCount = mappingsToRemove.Sum(rule => rule.Positions.Count);
            var conditionCount = mappingsToRemove.Sum(rule => rule.Conditions.Count);
            var isSubtree = selected.Kind is "BGK" or "Typ";
            var question = isSubtree
                ? $"Unter „{selected.Label}“ {mappingsToRemove.Count} Zuordnungen mit {conditionCount} Bedingungen, {positionCount} Leistungspositionen und ihren Mengen löschen? Der BGK-Katalog bleibt unverändert."
                : selected.Kind == "Position"
                    ? $"Diese Leistungsposition ist die letzte in ihrer Zuordnung. Beim Entfernen werden auch die gesamte Zuordnung, {conditionCount} {(conditionCount == 1 ? "Bedingung" : "Bedingungen")} und ihre Mengenangabe gelöscht. Wirklich fortfahren?"
                    : "Diese Zuordnung mit allen Bedingungen, Leistungspositionen und Mengen entfernen?";
            if (!ConfirmRemoval(question)) return;
            editor.RemoveMappings(mappingsToRemove.Select(rule => rule.Id));
            Refresh();
            return;
        }
        if (selected.Kind is "BGK" or "Typ")
        {
            status.Text = $"Unter „{selected.Label}“ sind keine Zuordnungen vorhanden. Der BGK-Katalog bleibt unverändert.";
            return;
        }
        if (selected.Kind == "Position" && selected.Rule != null && selected.Position != null)
        {
            if (!ConfirmRemoval("Diese Leistungsposition einschließlich ihrer Mengenangabe entfernen?")) return;
            var copy = TemplateJson.Copy(selected.Rule);
            copy.Positions.RemoveAll(position => position.Id == selected.Position.Id);
            editor.UpsertMapping(copy);
            Refresh();
        }
    }
    private static bool IsWithinBgk(string candidate, string selected) =>
        candidate == selected || candidate.StartsWith(selected + "-", StringComparison.Ordinal);

    private void DuplicateSelectedMapping()
    {
        if (SelectedMapping?.Rule is not { } source) return;
        var duplicate = DuplicateMappingRule(source);
        editor.UpsertMapping(duplicate);
        RefreshMappings("rule:" + duplicate.Id, reveal: true);
        RefreshDerived(); MarkTitle();
    }
    private void MoveSelectedMapping(int offset)
    {
        if (SelectedMapping is not { Kind: "Zuordnung", Rule: { } selected }) return;
        var rules = editor.Document.Mappings;
        int index = rules.FindIndex(rule => rule.Id == selected.Id);
        if (index < 0) return;
        var siblings = rules.Where(rule => rule.BgkKey == selected.BgkKey && rule.TypeNumber == selected.TypeNumber).ToList();
        int siblingIndex = siblings.FindIndex(rule => rule.Id == selected.Id);
        int targetSibling = siblingIndex + offset;
        if (targetSibling < 0 || targetSibling >= siblings.Count) return;
        int target = rules.FindIndex(rule => rule.Id == siblings[targetSibling].Id);
        (rules[index], rules[target]) = (rules[target], rules[index]);
        Refresh();
    }
    private void EditDiagnosticMapping(Diagnostic diagnostic, bool second = false)
    {
        if (childEditors.IsBusy) return;
        var ruleId = second ? diagnostic.SecondRuleId : diagnostic.FirstRuleId;
        if (ruleId == null && !second && diagnostic.Code != "MULTIPLE_RULES")
        {
            int start = diagnostic.Path.IndexOf('[');
            int end = start >= 0 ? diagnostic.Path.IndexOf(']', start + 1) : -1;
            if (start >= 0 && end >= 0 && Guid.TryParse(diagnostic.Path[(start + 1)..end], out var parsed)) ruleId = parsed;
        }
        var rule = ruleId == null ? null : editor.Document.Mappings.SingleOrDefault(candidate => candidate.Id == ruleId);
        if (rule == null) return;
        if (DiagnosticMappingEditor != null)
        {
            if (DiagnosticMappingEditor(rule) is { } result) EditorUi.Guard(this, () => Commit(result));
        }
        else
            ShowEditor(() => new MappingEditorWindow(editor.Document, rule, manualUnitChoices, null, null, editor.AllowsInvalidDraft), child => child.Result, Commit);

        void Commit(MappingRule result) { editor.UpsertMapping(result); Refresh(); }
    }

    private void ShowEditor<TWindow, TResult>(Func<TWindow> create, Func<TWindow, TResult?> result, Action<TResult> complete)
        where TWindow : Window where TResult : class
    {
        var document = editor.Document;
        childEditors.Show(create, result, complete,
            () => !closed && !closing && !IsStopping && ReferenceEquals(document, editor.Document), ReportError);
    }

    private void EditIdentification(bool bgk)
    {
        var document = editor.Document;
        ShowEditor(() => new ParameterSourceWindow(document, bgk ? document.BgkIdentification : document.TypeIdentification, source =>
        {
            var candidate = TemplateJson.Copy(document); if (bgk) candidate.BgkIdentification = source; else candidate.TypeIdentification = source; editor.EnsureEditableCandidate(candidate);
        }), child => child.Result, result => { editor.SetIdentification(bgk, result); Refresh(); });
    }
    private void EditMapping(bool edit)
    {
        if (childEditors.IsBusy) return;
        if (edit && SelectedMapping?.Rule == null) return;
        var target = edit ? null : SelectedMappingTarget();
        if (!edit && target == null)
        {
            status.Text = "Zuerst eine BGK mit Typen oder einen Typ im Register Zuordnungen auswählen.";
            return;
        }
        if (!HasMappingCatalogs()) return;
        if (edit && SelectedMapping?.Position != null) { EditPosition(true); return; }
        var existing = edit ? SelectedMapping!.Rule : null;
        ShowEditor(() => new MappingEditorWindow(editor.Document, existing, manualUnitChoices,
            target?.BgkKey, target?.TypeNumber, editor.AllowsInvalidDraft), child => child.Result, CommitAndRevealMapping);
    }
    private bool HasMappingCatalogs()
    {
        if (editor.Document.BgkCatalog.Entries.Count > 0 && editor.Document.EffectiveLvEntries.Any()) return true;
        ReportError(new InvalidDataException("Zuerst BGK-XML und LV-X82 importieren."));
        return false;
    }
    private void CommitAndRevealMapping(MappingRule result)
    {
        editor.UpsertMapping(result);
        mappingTab.IsSelected = true;
        RefreshMappings("rule:" + result.Id, reveal: true);
        RefreshDerived(); MarkTitle();
    }
    private MappingTreeNode? SelectedMapping => (mappings.SelectedItem as W.TreeViewItem)?.Tag as MappingTreeNode;
    private (string BgkKey, string? TypeNumber)? SelectedMappingTarget()
    {
        if (SelectedMapping is not { BgkKey: { } key, TypeNumber: var number }) return null;
        var entry = editor.Document.BgkCatalog.Entries.SingleOrDefault(group => group.Key == key);
        return entry != null && entry.Types.Any(type => number == null || type.Number == number) ? (key, number) : null;
    }
    private void UpdateBgkMappingButton()
    {
        if (bgkMappingButton != null) bgkMappingButton.IsEnabled = SelectedCatalogMappingTarget() != null;
    }
    private (BgkEntry Entry, string? TypeNumber)? SelectedCatalogMappingTarget()
    {
        if (bgkCatalogTree.SelectedItem is not W.TreeViewItem { Tag: CatalogTreeNode node }) return null;
        string? bgkKey = node.BgkKey ?? (node.Key.StartsWith("bgk:", StringComparison.Ordinal) ? node.SourceId : null);
        string? typeNumber = node.BgkKey != null ? node.SourceId : null;
        var entry = editor.Document.BgkCatalog.Entries.SingleOrDefault(candidate => candidate.Key == bgkKey);
        return entry != null && (typeNumber == null || entry.Types.Any(type => type.Number == typeNumber)) ? (entry, typeNumber) : null;
    }
    private void EditMappingFromCatalog()
    {
        if (childEditors.IsBusy || SelectedCatalogMappingTarget() is not { } target) return;
        var (entry, typeNumber) = target;
        string bgkKey = entry.Key;
        string kind = typeNumber == null ? "BGK" : "Typ";
        var matches = editor.Document.Mappings.Where(rule => rule.BgkKey == bgkKey
            && (typeNumber == null || rule.TypeNumber == typeNumber)).ToArray();
        mappingTab.IsSelected = true;
        RefreshMappings(node => node.Kind == kind && node.BgkKey == bgkKey && node.TypeNumber == typeNumber,
            reveal: true, expandTarget: true);
        if (entry.Types.Count == 0)
        {
            status.Text = "Diese BGK hat keine eigenen Typen. Zum Zuordnen eine BGK mit Typen oder einen Typ auswählen.";
            return;
        }
        if (typeNumber == null)
        {
            if (matches.Length == 0) EditMapping(false);
            else status.Text = "Zum Bearbeiten einen Typ und seine Zuordnung auswählen. Neue Regeln über „Zuordnung hinzufügen…“ anlegen.";
            return;
        }
        if (matches.Length > 1)
        {
            status.Text = "Für diesen BGK-Typ bestehen mehrere Zuordnungen. Bitte die gewünschte Regel im Register Zuordnungen auswählen.";
            return;
        }
        if (!HasMappingCatalogs()) return;
        var existing = matches.SingleOrDefault();
        if (BgkCatalogMappingEditor != null)
        {
            var draft = existing ?? new MappingRule { BgkKey = bgkKey, TypeNumber = typeNumber };
            if (BgkCatalogMappingEditor(TemplateJson.Copy(draft)) is { } result)
            {
                try { CommitAndRevealMapping(result); }
                catch (Exception ex) when (EditorUi.IsInputError(ex)) { ReportError(ex); }
            }
            return;
        }
        ShowEditor(() => new MappingEditorWindow(editor.Document, existing, manualUnitChoices, bgkKey, typeNumber, editor.AllowsInvalidDraft),
            child => child.Result, CommitAndRevealMapping);
    }
    private void EditPosition(bool edit)
    {
        if (childEditors.IsBusy) return;
        var selected = SelectedMapping;
        if (selected?.Rule is not { } rule) { EditorUi.Error(this, new InvalidDataException("Zuerst eine Zuordnung oder ihre Leistungsposition auswählen.")); return; }
        if (edit && selected.Position == null) return;
        EditPosition(rule, edit ? selected.Position : null);
    }

    private void EditPosition(MappingRule rule, MappingPosition? current)
    {
        var unavailable = rule.Positions.Where(p => p.Id != current?.Id).Select(p => p.LvItemId).ToHashSet(StringComparer.Ordinal);
        ShowEditor(() => new PositionEditorWindow(editor.Document, current, unavailable), child => child.Result, result => {
            var copy = TemplateJson.Copy(rule);
            int index = copy.Positions.FindIndex(position => position.Id == result.Id);
            if (index >= 0) copy.Positions[index] = result;
            else if (!copy.Positions.Any(position => position.LvItemId == result.LvItemId)) copy.Positions.Add(result);
            editor.UpsertMapping(copy); Refresh();
        });
    }


    private void ResetMappingTree()
    {
        mappings.Items.Clear(); mappingExpansion.Clear();
        bgkCatalogTree.Items.Clear(); bgkCatalogTreeExpansion.Clear();
        lvCatalogTree.Items.Clear(); lvCatalogTreeExpansion.Clear();
        bgkNavigation.Reset(); lvNavigation.Reset(); mappingNavigation.Reset();
    }
    internal void RefreshMappings(string? selectKey = null, bool reveal = false) =>
        RefreshMappings(selectKey == null ? null : node => node.Key == selectKey, reveal);

    private void RefreshMappings(Func<MappingTreeNode, bool>? target, bool reveal, bool expandTarget = false)
    {
        var selected = mappingNavigation.BeforeRebuild();
        void Remember(W.ItemsControl parent)
        {
            foreach (W.TreeViewItem item in parent.Items) { mappingExpansion[((MappingTreeNode)item.Tag).Identity] = item.IsExpanded; Remember(item); }
        }
        if (!mappingResultsFiltered) Remember(mappings);
        var nodes = MappingTreeModel.Build(editor.Document);
        mappingResultsFiltered = !string.IsNullOrWhiteSpace(mappingSearch.Text);
        if (mappingResultsFiltered)
        {
            MappingTreeNode? FindTarget(IEnumerable<MappingTreeNode> branch)
            {
                if (target != null)
                    foreach (var node in branch)
                    {
                        if (target(node)) return node;
                        if (FindTarget(node.Children) is { } nested) return nested;
                    }
                return null;
            }
            int? childCount = expandTarget ? FindTarget(nodes)?.Children.Count : null;
            CatalogTreeModel.FilterHierarchy(nodes, mappingSearch.Text, node => node.Label, node => node.Children);
            if (reveal && target != null && (FindTarget(nodes) is not { } visibleTarget
                || (childCount.HasValue && childCount != visibleTarget.Children.Count)))
            {
                clearingMappingSearch = true;
                try { mappingSearch.Clear(); }
                finally { clearingMappingSearch = false; }
                mappingResultsFiltered = false;
                nodes = MappingTreeModel.Build(editor.Document);
            }
        }
        W.TreeViewItem Create(MappingTreeNode node)
        {
            var item = new W.TreeViewItem { Tag = node,
                Padding = TreeRowPadding,
                Header = TreeRowHeader(node.Label, node.Kind is "BGK" or "Typ" ? FontWeights.SemiBold : FontWeights.Normal),
                ToolTip = node.Position == null ? node.Rule?.Id.ToString() : "LV-ID: " + node.Position.LvItemId + " | Position: " + node.Position.Id };
            EditorUi.SelectTreeItemOnClick(item);
            return item;
        }
        AvaTreeNavigation.Reconcile(mappings, nodes, node => node.Identity,
            (row, node) => row.Tag is MappingTreeNode current && Equals(current.Identity, node.Identity),
            Create,
            (row, node) =>
            {
                row.Tag = node;
                row.IsExpanded = mappingResultsFiltered ? node.Children.Count > 0 : mappingExpansion.GetValueOrDefault(node.Identity);
                row.ToolTip = node.Position == null ? node.Rule?.Id.ToString() : "LV-ID: " + node.Position.LvItemId + " | Position: " + node.Position.Id;
                if (row.Header is W.TextBlock header)
                {
                    header.Text = node.Label;
                    header.FontWeight = node.Kind is "BGK" or "Typ" ? FontWeights.SemiBold : FontWeights.Normal;
                }
            },
            node => node.Children);
        var selection = target == null ? null : AvaTreeNavigation.Rows(mappings).FirstOrDefault(row => row.Tag is MappingTreeNode node && target(node));
        if (selection is { } row)
        {
            if (expandTarget && row.Items.Count > 0) row.IsExpanded = true;
            if (reveal) mappingNavigation.Reveal(row);
            else
            {
                row.IsSelected = true;
                row.BringIntoView();
            }
        }
        else mappingNavigation.AfterRebuild(selected, allowAncestor: !mappingResultsFiltered);
    }
    private void ExpandMappings(bool expand)
    {
        void Apply(W.ItemsControl parent) { foreach (W.TreeViewItem item in parent.Items) { item.IsExpanded = expand; Apply(item); } }
        Apply(mappings);
    }
    private void ExpandCatalogs(W.TreeView tree, Dictionary<(string Kind, string Id, string? Parent), bool> expansion, bool expand)
    {
        bool keepRootOpen = ReferenceEquals(tree, lvCatalogTree);
        if (!keepRootOpen)
            foreach (var key in expansion.Keys.ToArray()) expansion[key] = expand;
        void Apply(W.ItemsControl parent)
        {
            foreach (W.TreeViewItem item in parent.Items)
            {
                bool open = expand || (keepRootOpen && ReferenceEquals(tree, parent));
                item.IsExpanded = open;
                if (item.Tag is CatalogTreeNode node) expansion[node.Identity] = open;
                Apply(item);
            }
        }
        Apply(tree);
    }
    private void Open()
    {
        var dialog = AvaFileDialogs.OpenTemplate();
        if (dialog.ShowDialog(this) != true) return;
        OpenPath(dialog.FileName, import: false);
    }
    internal bool OpenPath(string path, bool import)
    {
        try
        {
            // Validate before asking to discard edits, then re-read after a pending
            // save: opening the same file must not commit its pre-save snapshot.
            TemplateEditor ReadCandidate()
            {
                var replacement = new TemplateEditor();
                if (import) replacement.ImportDraftJson(TemplateJson.Serialize(TemplateJson.Load(path)));
                else
                {
                    string fullPath = Path.GetFullPath(path);
                    replacement.OpenDraft(TemplateJson.LoadSnapshot(fullPath), fullPath);
                }
                return replacement;
            }
            var candidate = ReadCandidate();
            bool hadPendingEdits = editor.IsDirty;
            if (!ConfirmPending()) return false;
            if (hadPendingEdits) candidate = ReadCandidate();
            if (!import) workspace.RememberValidatedPath(candidate.FilePath!);
            editor = candidate;
            importedTemplatePath = import ? Path.GetFullPath(path) : null;
            childEditors.Cancel();
            ResetMappingTree();
            workspaceWarning.Text = ""; workspaceWarning.Visibility = Visibility.Collapsed;
            Refresh(); return true;
        }
        catch (Exception ex) when (EditorUi.IsInputError(ex)) { ReportError(ex); return false; }
    }
    private bool Save(bool saveAs)
    {
        try
        {
            var originalEditor = editor;
            var document = editor.Document;
            TemplateEditor.EnsureValid(document);
            string json = TemplateJson.Serialize(document);
            string? path = originalEditor.FilePath;
            string? workingPath = !saveAs && path != null ? Path.GetFullPath(path) : null;
            // Check the bytes from the open or last publish before requesting draft consent,
            // then use the same checked snapshot again at publication (no locks held in the UI).
            var destination = workingPath == null ? null : AvaTemplateDestination.ChooseWorking(workingPath, document,
                ProtectedSavePaths(workingPath), originalEditor.WorkingFileHash, () => ProtectedSavePaths(workingPath));
            var warnings = TemplateValidator.Validate(document).Count(d => d.Severity == DiagnosticSeverity.Warning);
            if (warnings > 0 && !(DraftPrompt?.Invoke(warnings) ?? (System.Windows.MessageBox.Show(this, $"{warnings} Hinweise in der Validierung. Als Entwurf speichern?", "AVA-Vorlage", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes))) return false;
            if (workingPath == null)
            {
                if (SavePathSelector != null) path = SavePathSelector();
                else { var dialog = SaveDialog("AVA-Vorlage speichern"); if (dialog.ShowDialog(this) != true) return false; path = dialog.FileName; }
                if (string.IsNullOrWhiteSpace(path)) return false;
                EnsureSaveExtension(path, ".json");
            }
            if (!IsSaveCurrent(originalEditor, document)) return false;
            string selectedPath = Path.GetFullPath(path!);
            destination ??= ChooseSaveDestination(selectedPath, document, allowTemplateTargets: saveAs);
            if (destination == null || !IsSaveCurrent(originalEditor, document) || TemplateJson.Serialize(document) != json) return false;

            // Until both writes succeed, retain the previous editing path and dirty baseline.
            var candidate = new TemplateEditor(); candidate.ImportJson(json);
            candidate.SaveAs(selectedPath, destination, ProtectedSavePaths(workingPath, allowTemplateTargets: saveAs));
            if (workingPath != null) originalEditor.NoteWorkingFilePublication(candidate);
            try { workspace.RememberValidatedPath(selectedPath); }
            catch (Exception ex) when (IsSaveError(ex))
            {
                throw new IOException("Vorlage gespeichert unter „" + selectedPath + "“, aber der Arbeitsbereich konnte nicht aktualisiert werden: " + ex.Message, ex);
            }
            editor = candidate;
            workspaceWarning.Text = ""; workspaceWarning.Visibility = Visibility.Collapsed;
            Refresh(); return true;
        }
        catch (Exception ex) when (IsSaveError(ex)) { ReportError(ex); RefreshDerived(); return false; }
    }


    // Non-UI entry point for portable-copy validation; no workspace action invokes it.
    internal void ExportPath(string path)
    {
        if (closed || closing || IsStopping) return;
        EnsureSaveExtension(path, ".json");
        var originalEditor = editor;
        var document = editor.Document;
        path = Path.GetFullPath(path);
        var destination = ChooseSaveDestination(path, document);
        if (destination == null || !IsSaveCurrent(originalEditor, document)) return;
        editor.Export(path, destination, ProtectedSavePaths());
        status.Text = "JSON-Kopie exportiert und zurückgelesen. Aktueller Speicherpfad / Änderungsstatus bleiben unverändert.";
    }

    private bool IsSaveCurrent(TemplateEditor originalEditor, AvaTemplate document) =>
        !closed && !IsStopping && ReferenceEquals(editor, originalEditor) && ReferenceEquals(editor.Document, document);

    private static bool IsSaveError(Exception ex) => EditorUi.IsInputError(ex) ||
        ex is NotSupportedException or System.Security.SecurityException or System.Xml.XmlException;

    private static void EnsureSaveExtension(string path, string extension)
    {
        if (!string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Wählen Sie einen Dateinamen mit der Erweiterung " + extension + ".");
    }

    private string?[] ProtectedSavePaths(string? workingPath = null, bool allowTemplateTargets = false)
    {
        var sourcePath = importedLvSource is { } imported && imported.Stamp == editor.Document.LvCatalog.Source
            ? imported.Path : null;
        // Save As is an explicit, target-specific user choice: existing AVA templates,
        // including the current one, may be replaced after confirmation. Settings, source
        // catalogs and the bound Revit project remain protected.
        string? ProtectTemplate(string? path) => allowTemplateTargets ? null : workingPath != null && path != null &&
            string.Equals(Path.GetFullPath(path), workingPath, StringComparison.OrdinalIgnoreCase) ? null : path;
        return AvaExportDestination.UserSettingsPaths().Concat([workspace.SettingsPath, ProtectTemplate(workspace.LastTemplatePath),
            ProtectTemplate(editor.FilePath), allowTemplateTargets ? null : importedTemplatePath, sourcePath, LvExportProjectPath]).ToArray();
    }

    private AvaTemplateDestination? ChooseSaveDestination(string path, AvaTemplate document, bool allowTemplateTargets = false) =>
        AvaTemplateDestination.Choose(path, document, ProtectedSavePaths(allowTemplateTargets: allowTemplateTargets), ConfirmFileReplacement,
            () => ProtectedSavePaths(allowTemplateTargets: allowTemplateTargets));

    private bool ConfirmFileReplacement(string path) => OverwritePrompt?.Invoke(path) ??
        (System.Windows.MessageBox.Show(this, "Die vorhandene Datei ersetzen?\n\n" + path, "AVA – Datei ersetzen?", MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes);
    private void PostSelectedBgk(Func<BgkRevitType, BgkRevitRequest> makeRequest)
    {
        // The parent BGK and the selected type carry their original IDs. Never
        // parse their labels or split a concatenated key (type numbers can contain ':').
        if (bgkCatalogTree.SelectedItem is W.TreeViewItem { Tag: CatalogTreeNode typeNode } row
            && typeNode.Key.StartsWith("typ:", StringComparison.Ordinal)
            && W.ItemsControl.ItemsControlFromItemContainer(row) is W.TreeViewItem { Tag: CatalogTreeNode parent }
            && parent.Key.StartsWith("bgk:", StringComparison.Ordinal)
            && editor.Document.BgkCatalog.Entries.SingleOrDefault(entry => entry.Key == parent.SourceId) is { } bgk
            && bgk.Types.SingleOrDefault(type => type.Number == typeNode.SourceId) is { } type)
        {
            PostBgk(makeRequest(new(bgk.Key, bgk.Description, type.Number, type.Description)));
            return;
        }
        ShowBgkStatus("Bitte einen Typ im BGK-Katalog auswählen.");
    }
    private void PostSelectedBgkTypes()
    {
        if (bgkCatalogTree.SelectedItem is W.TreeViewItem { Tag: CatalogTreeNode typeNode } row
            && typeNode.Key.StartsWith("typ:", StringComparison.Ordinal)
            && W.ItemsControl.ItemsControlFromItemContainer(row) is W.TreeViewItem { Tag: CatalogTreeNode parent }
            && parent.Key.StartsWith("bgk:", StringComparison.Ordinal)
            && editor.Document.BgkCatalog.Entries.SingleOrDefault(entry => entry.Key == parent.SourceId) is { } bgk)
        {
            var types = bgk.Types.OrderBy(type => type.Number, StringComparer.Ordinal)
                .Select(type => new BgkRevitType(bgk.Key, bgk.Description, type.Number, type.Description)).ToArray();
            if (types.Length > 0)
            {
                PostBgk(new BgkRevitRequest.ChooseTextSize(types));
                return;
            }
        }
        ShowBgkStatus("Bitte einen BGK-Typ auswählen.");
    }
    private void PostBgk(BgkRevitRequest request)
    {
        if (!closed && !closing && !IsStopping) PostBgkRevitAction?.Invoke(request);
    }
    private Microsoft.Win32.SaveFileDialog SaveDialog(string title) => AvaFileDialogs.SaveTemplate(title, editor.FilePath);
    private bool ConfirmPending()
    {
        if (!editor.IsDirty) return true;
        var answer = PendingPrompt?.Invoke() ?? System.Windows.MessageBox.Show(this, "Ungespeicherte Änderungen speichern?\nJa: speichern · Nein: verwerfen · Abbrechen: weiter bearbeiten", "AVA-Vorlage", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return !IsStopping && (answer == MessageBoxResult.No || answer == MessageBoxResult.Yes && Save(false));
    }
    private void ImportCatalog(string kind)
    {
        var dialog = AvaFileDialogs.OpenCatalog(kind);
        if (dialog.ShowDialog(this) != true) return;
        EditorUi.Guard(this, () =>
        {
            using var stream = File.OpenRead(dialog.FileName);
            // Parse all input before changing editor state. Each setter validates references on a copy.
            Action replace = kind switch
            {
                _ => Prepared(CatalogReaders.ReadSharedParameters(stream, dialog.FileName), editor.ReplaceParameters)
            };
            if (System.Windows.MessageBox.Show(this, "Den entsprechenden Quellkatalog vollständig ersetzen? Bestehende Zuordnungen werden nicht automatisch geändert; ungültige Referenzen verhindern den Import. Die Quelldatei bleibt unverändert.", "Katalog importieren", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            replace(); Refresh();
        });
    }

    private void ImportLvCatalog(bool supplementsOnly)
    {
        if (!CanImportLv()) return;
        var target = editor.Document;
        var targetJson = TemplateJson.Serialize(target);
        var targetPath = editor.FilePath;
        try
        {
            string? path;
            if (LvCatalogImportPathSelector != null) path = LvCatalogImportPathSelector(supplementsOnly);
            else
            {
                var dialog = AvaFileDialogs.OpenCatalog(supplementsOnly ? "lv-supplements" : "lv");
                path = dialog.ShowDialog(this) == true ? dialog.FileName : null;
            }
            if (path == null || !CanImportLv()) return;
            if (!ReferenceEquals(target, editor.Document) || targetPath != editor.FilePath || targetJson != TemplateJson.Serialize(target))
                throw new InvalidDataException("Die Vorlage wurde während der Dateiauswahl geändert. Bitte den Import neu starten.");
            path = Path.GetFullPath(path);
            Catalog<LvEntry> Read()
            {
                using var stream = File.OpenRead(path);
                return CatalogReaders.ReadX82(stream, path);
            }
            var imported = Read();
            IDisposable RecheckInput()
            {
                var stream = File.OpenRead(path);
                try
                {
                    if (CatalogReaders.ReadX82(stream, path).Source != imported.Source)
                        throw new InvalidDataException("Die X82-Datei wurde seit der Vorschau geändert. Bitte den Import neu starten.");
                    return stream; // Deny writes/deletes until the verified preview is applied.
                }
                catch { stream.Dispose(); throw; }
            }
            if (supplementsOnly)
            {
                var plan = LvCatalogImport.AddSupplements(editor, imported);
                if (!ConfirmLvImport(plan, "LV-Ergänzungen importieren?", LvReplacementPrompt,
                    "LV-Ergänzungen im Entwurf übernommen. Zum dauerhaften Speichern „Speichern“ verwenden.", RecheckInput)) return;
                if (plan.FirstImportedPositionId is { } position) RevealAddedLvSupplement(position);
                else if (plan.FirstImportedTitleId is { } title) RevealLvCatalogRow(title, projectTitle: true);
            }
            else if (ReplaceLvCatalog(imported, RecheckInput)) importedLvSource = (imported.Source, path);
        }
        catch (Exception ex) { if (CanImportLv()) ReportError(ex); }
    }

    private bool CanImportLv() => !closed && !closing && !IsStopping && !childEditors.IsBusy;

    internal bool ReplaceLvCatalog(Catalog<LvEntry> catalog, Func<IDisposable>? recheckInput = null) => CanImportLv()
        && ConfirmLvImport(LvCatalogImport.ReplaceSource(editor, catalog), "Quell-LV ersetzen?", LvReplacementPrompt,
            "Quell-LV im Entwurf ersetzt. Zum dauerhaften Speichern „Speichern“ verwenden.", recheckInput);

    private bool ConfirmLvImport(LvCatalogImport plan, string title, Func<string, MessageBoxResult>? prompt,
        string applied, Func<IDisposable>? recheckInput)
    {
        if (!plan.HasChanges)
        {
            if (plan.HasConflicts)
            {
                if (prompt != null) _ = prompt(plan.Preview);
                else ShowLvImportPreview(title, plan.Preview, allowApply: false);
            }
            status.Text = plan.HasConflicts ? "Keine LV-Einträge übernommen; vorhandene Daten bleiben unverändert." : plan.Preview;
            return false;
        }
        bool confirmed = prompt != null ? prompt(plan.Preview) == MessageBoxResult.Yes : ShowLvImportPreview(title, plan.Preview);
        if (!confirmed || !CanImportLv()) return false;
        using (recheckInput?.Invoke()) plan.Apply(editor);
        Refresh();
        status.Text = applied;
        return true;
    }

    private bool ShowLvImportPreview(string title, string preview, bool allowApply = true)
    {
        var dialog = new Window { Owner = this, Title = title, Width = 690, Height = 470,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        BIMassist.UI.Services.ThemeService.Apply(dialog);
        var layout = new W.DockPanel { Margin = new Thickness(14) };
        var actions = new W.StackPanel { Orientation = W.Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var yes = EditorUi.Button("Ja, übernehmen", () => dialog.DialogResult = true);
        var no = EditorUi.Button(allowApply ? "Nein, nichts ändern" : "Schließen", () => dialog.DialogResult = false);
        no.IsDefault = true;
        no.IsCancel = true;
        W.DockPanel.SetDock(actions, W.Dock.Bottom);
        layout.Children.Add(actions);
        if (allowApply) actions.Children.Add(yes);
        actions.Children.Add(no);
        layout.Children.Add(new W.TextBox { Text = preview, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = W.ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 0, 8) });
        dialog.Content = layout;
        dialog.Loaded += (_, _) => no.Focus();
        return dialog.ShowDialog() == true;
    }
    private void AddBgkEntry()
    {
        ShowEditor(() => new BgkEntryEditorWindow(null), child => child.Result, entry =>
        {
            editor.ReplaceBgk(BgkCatalogEditor.Add(editor.Document.BgkCatalog, entry));
            Refresh();
            RevealBgkCatalogRow(entry.Key);
        });
    }
    private void RevealBgkCatalogRow(string key)
    {
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            if (closed || closing || IsStopping) return;
        W.TreeViewItem? Find(W.ItemsControl parent)
        {
            foreach (var row in parent.Items.OfType<W.TreeViewItem>())
            {
                if (row.Tag is CatalogTreeNode node && node.Key == "bgk:" + key) return row;
                if (Find(row) is { } nested) return nested;
            }
            return null;
        }
        var target = Find(bgkCatalogTree);
        if (target == null && bgkCatalogSearch.Text.Length > 0)
        {
            bgkCatalogSearch.Clear();
            target = Find(bgkCatalogTree);
        }
        if (target == null) return;
        bgkNavigation.Reveal(target);
        ShowBgkStatus("BGK „" + key + "“ in die AVA-Vorlage übernommen. Zum dauerhaften Speichern „Speichern“ verwenden.");
        }));
    }
    private void EditSelectedBgk()
    {
        if (bgkCatalogTree.SelectedItem is not W.TreeViewItem { Tag: CatalogTreeNode selected } row)
        { EditorUi.Error(this, new InvalidDataException("Zuerst eine BGK oder einen Typ im BGK-Katalog auswählen.")); return; }
        if (selected.Key.StartsWith("bgk:", StringComparison.Ordinal)) EditBgkEntry(selected.SourceId, null);
        else if (selected.Key.StartsWith("typ:", StringComparison.Ordinal)
            && W.ItemsControl.ItemsControlFromItemContainer(row) is W.TreeViewItem { Tag: CatalogTreeNode parent }
            && parent.Key.StartsWith("bgk:", StringComparison.Ordinal))
            EditBgkEntry(parent.SourceId, selected.SourceId);
    }
    private void EditBgkEntry(string key, string? selectedTypeNumber)
    {
        if (childEditors.IsBusy) return;
        var current = editor.Document.BgkCatalog.Entries.SingleOrDefault(entry => entry.Key == key);
        if (current == null) return;
        if (BgkEditTargetPrompt != null || BgkEditPrompt != null)
        {
            var updated = BgkEditTargetPrompt != null ? BgkEditTargetPrompt(current, selectedTypeNumber) : BgkEditPrompt!(current);
            if (updated != null) EditorUi.Guard(this, () => Commit(updated));
        }
        else
        {
            BgkEntryEditorWindow? draftEditor = null;
            ShowEditor(() => draftEditor = new BgkEntryEditorWindow(current, selectedTypeNumber), child => child.Result,
                updated => Commit(updated, draftEditor!.TypeNumberRenames));
        }

        void Commit(BgkEntry updated, IReadOnlyDictionary<string, string>? typeNumberRenames = null)
        {
            editor.UpdateBgkEntry(key, updated, typeNumberRenames);
            Refresh();
        }
    }
    private void RemoveSelectedBgk()
    {
        if (bgkCatalogTree.SelectedItem is not W.TreeViewItem { Tag: CatalogTreeNode selected })
        { EditorUi.Error(this, new InvalidDataException("Zuerst eine BGK oder einen Typ im BGK-Katalog auswählen.")); return; }
        string bgkKey = selected.BgkKey ?? selected.SourceId;
        string? typeNumber = selected.BgkKey != null ? selected.SourceId : null;
        var subtree = editor.Document.BgkCatalog.Entries.Where(entry => entry.Key == bgkKey
            || typeNumber == null && entry.Key.StartsWith(bgkKey + "-", StringComparison.Ordinal)).ToList();
        var keySet = subtree.Select(entry => entry.Key).ToHashSet(StringComparer.Ordinal);
        var referenced = editor.Document.Mappings.Where(rule => keySet.Contains(rule.BgkKey)
            && (typeNumber == null || rule.TypeNumber == typeNumber)).ToList();
        if (referenced.Count > 0)
        {
            EditorUi.Error(this, new InvalidDataException($"Löschen nicht möglich: {referenced.Count} Zuordnung(en) verwenden diesen BGK-/Typ-Schlüssel. Entfernen Sie zuerst die betroffenen Zuordnungen; Mengenregeln werden nicht stillschweigend gelöscht."));
            return;
        }
        int typeCount = typeNumber == null ? subtree.Sum(entry => entry.Types.Count) : 1;
        string subject = typeNumber == null
            ? $"BGK-Unterbaum „{selected.Label}“ mit {subtree.Count} BGK-Einträgen und {typeCount} Typen"
            : "Typ „" + selected.Label + "“";
        if (!ConfirmRemoval(subject + " aus dem Katalog entfernen?")) return;
        EditorUi.Guard(this, () =>
        {
            editor.ReplaceBgk(BgkCatalogEditor.Remove(editor.Document.BgkCatalog, bgkKey, typeNumber, editor.Document.Mappings));
            Refresh();
        });
    }
    private static Action Prepared<T>(T parsed, Action<T> setter) => () => setter(parsed);
    private void ReportError(Exception ex) { if (ErrorReporter != null) ErrorReporter(ex); else EditorUi.Error(this, ex); }
    private void MarkTitle() => Title = "LV/AVA – " + editor.Document.Name + (editor.IsDirty ? " *" : "");
    private void Refresh()
    {
        refreshing = true;
        try
        {
            profileName.Text = editor.Document.Name; profileVersion.Text = editor.Document.Version; reviewScope.Text = editor.Document.ReviewScope;
            identity.Text = $"Profil-ID: {editor.Document.ProfileId}   |   Schema: {editor.Document.SchemaVersion}   |   Datei: {editor.FilePath ?? "noch nicht gespeichert"}";
            bgkSource.Text = "BGK: " + editor.Document.BgkIdentification; typeSource.Text = "Typnummer: " + editor.Document.TypeIdentification;
            string Describe<T>(string label, Catalog<T> c) => c.Source.Format == "BIMassist manuell bearbeitet"
                ? $"{label}: {c.Entries.Count} Einträge | manuell bearbeitet aus {c.Source.FileName} | kein gültiger Hash für die ursprüngliche Quelldatei"
                : $"{label}: {c.Entries.Count} Einträge | {c.Source.FileName} | {c.Source.Format}\nSHA-256: {c.Source.Sha256}";
            lvSourceInfo.Text = Describe("LV-Quelle", editor.Document.LvCatalog);
            parameterSourceInfo.Text = Describe("Parameter-Quelle", editor.Document.ParameterCatalog);
            activeTemplatePath.Text = "Aktive AVA-Vorlage: " + (editor.FilePath ?? "noch nicht gespeichert");
            RefreshMappings();
            RefreshCatalogs(); RefreshDerived();
            MarkTitle();
        }
        finally { refreshing = false; }
    }
    private void RefreshDerived()
    {
        var findings = TemplateValidator.Validate(editor.Document);
        diagnostics.ItemsSource = findings; checklist.ItemsSource = ChecklistBuilder.Build(editor.Document);
        validationButton.Content = findings.Count == 0 ? "Validierung" : $"Validierung ({findings.Count})";
        if (findings.Count > 0) validationButton.SetResourceReference(W.Control.BorderBrushProperty, "Brush.Warning");
        else validationButton.ClearValue(W.Control.BorderBrushProperty);
        status.Text = $"{editor.Document.Mappings.Count} Zuordnungen · {editor.Document.Mappings.Sum(m => m.Positions.Count)} Leistungspositionen · {findings.Count(d => d.Severity == DiagnosticSeverity.Error)} Fehler · {findings.Count(d => d.Severity == DiagnosticSeverity.Warning)} Hinweise · Prüfliste = Anforderungen, keine Modellbefunde";
    }
    private void RefreshCatalogs()
    {
        RefreshCatalog("bgk"); RefreshCatalog("lv"); RefreshCatalog("parameters");
    }

    private static readonly Thickness TreeRowPadding = new(2, 4, 8, 4);
    private static W.TextBlock TreeRowHeader(string label, FontWeight weight) => new()
    {
        Text = label, FontWeight = weight, TextWrapping = TextWrapping.Wrap, MaxWidth = 1000,
        // A capped, stretched header centers itself in a wide row. Keep the cap for wrapping, not alignment.
        HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 3, 4)
    };

    private void RefreshCatalog(string kind)
    {
        var filter = kind switch { "bgk" => bgkCatalogSearch.Text, "lv" => lvCatalogSearch.Text, _ => parameterCatalogSearch.Text };
        if (kind is "bgk" or "lv")
        {
            var isBgk = kind == "bgk";
            var tree = isBgk ? bgkCatalogTree : lvCatalogTree;
            var navigation = isBgk ? bgkNavigation : lvNavigation;
            var selected = navigation.BeforeRebuild();
            var expansion = isBgk ? bgkCatalogTreeExpansion : lvCatalogTreeExpansion;
            var nodes = isBgk ? CatalogTreeModel.BuildBgk(editor.Document, filter) : CatalogTreeModel.BuildLv(editor.Document, filter, includeUnresolved: true);
            FontWeight CatalogWeight(CatalogTreeNode node) => isBgk
                ? (node.Key.StartsWith("bgk:", StringComparison.Ordinal) || node.Key.StartsWith("typ:", StringComparison.Ordinal)
                    ? FontWeights.SemiBold : FontWeights.Normal)
                : (node.IsLvSupplement || node.IsLvProjectTitle ? FontWeights.Bold : FontWeights.Normal);
            if (isBgk) refreshingBgkCatalogTree = true; else refreshingLvCatalogTree = true;
            try
            {
                W.TreeViewItem Create(CatalogTreeNode node)
                {
                    var item = new W.TreeViewItem
                    {
                        Tag = node,
                        Padding = TreeRowPadding,
                        Header = TreeRowHeader(node.Label, CatalogWeight(node)),
                        IsExpanded = expansion.GetValueOrDefault(node.Identity)
                    };
                    EditorUi.SelectTreeItemOnClick(item);
                    if (!isBgk && node.Key.StartsWith("item:", StringComparison.Ordinal))
                        item.MouseDoubleClick += (_, args) =>
                        {
                            if (args.Handled) return;
                            lvNavigation.Run(() =>
                            {
                                if (node.IsLvSupplement) EditLvSupplement(node.SourceId);
                                else if (editor.Document.EffectiveLvEntries.FirstOrDefault(candidate => candidate.Id == node.SourceId) is { } entry)
                                    new LvPositionDetailsWindow(editor.Document.LvCatalog, entry) { Owner = this }.Show();
                            });
                            args.Handled = true;
                        };
                    item.Expanded += (_, e) => { if (ReferenceEquals(e.OriginalSource, item) && !(isBgk ? refreshingBgkCatalogTree : refreshingLvCatalogTree)) expansion[node.Identity] = true; };
                    item.Collapsed += (_, e) => { if (ReferenceEquals(e.OriginalSource, item) && !(isBgk ? refreshingBgkCatalogTree : refreshingLvCatalogTree)) expansion[node.Identity] = false; };
                    return item;
                }
                AvaTreeNavigation.Reconcile(tree, nodes, node => node.Identity,
                    (row, node) => row.Tag is CatalogTreeNode current && Equals(current.Identity, node.Identity),
                    Create,
                    (row, node) =>
                    {
                        row.Tag = node;
                        if (row.Header is W.TextBlock header)
                        {
                            header.Text = node.Label;
                            header.FontWeight = CatalogWeight(node);
                        }
                    },
                    node => node.Children);
                if (!isBgk && tree.Items.Count > 0 && !tree.Items.OfType<W.TreeViewItem>().Any(item => expansion.ContainsKey(((CatalogTreeNode)item.Tag).Identity)))
                    foreach (W.TreeViewItem root in tree.Items) root.IsExpanded = true;
                navigation.AfterRebuild(selected, allowAncestor: string.IsNullOrWhiteSpace(filter));
                if (isBgk) UpdateBgkMappingButton();
            }
            finally
            {
                if (isBgk) refreshingBgkCatalogTree = false;
                else { refreshingLvCatalogTree = false; UpdateLvSupplementActions(); }
            }
            return;
        }
        var rows = editor.Document.ParameterCatalog.Entries.Select(p => new CatalogRow(p.Guid.ToString(), p.Spec, p.Name, p.Group));
        catalog.ItemsSource = rows.Where(r => r.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
    }
    private static W.TreeView CatalogTree() => new() { Margin = new Thickness(38, 6, 6, 6), Padding = new Thickness(0, 4, 4, 4) };
    private static W.DataGrid Table() => new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, CanUserDeleteRows = false, SelectionMode = W.DataGridSelectionMode.Single, HeadersVisibility = W.DataGridHeadersVisibility.Column, GridLinesVisibility = W.DataGridGridLinesVisibility.Horizontal, Margin = new Thickness(6), EnableRowVirtualization = true };
    private void AddColumn(W.DataGrid grid, string header, string path, double width, bool star = false)
    {
        var style = new Style(typeof(W.TextBlock), (Style)FindResource("Ui.TextBlock")); style.Setters.Add(new Setter(W.TextBlock.TextWrappingProperty, TextWrapping.Wrap)); style.Setters.Add(new Setter(W.TextBlock.MarginProperty, new Thickness(4)));
        if (grid == diagnostics && path == nameof(Diagnostic.Summary))
            style.Setters.Add(new Setter(W.ToolTipService.ToolTipProperty, new Binding(nameof(Diagnostic.Message))));
        grid.Columns.Add(new W.DataGridTextColumn { Header = header, Binding = new Binding(path), Width = new W.DataGridLength(width, star ? W.DataGridLengthUnitType.Star : W.DataGridLengthUnitType.Pixel), MinWidth = 50, ElementStyle = style });
    }

    private sealed record CatalogRow(string Key, string Detail, string Description, string Unit);
}
