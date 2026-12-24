using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Brushes = System.Windows.Media.Brushes;
using SystemColors = System.Windows.SystemColors;
using BIMassist.Ava.Core;
using BIMassist.UI.Services;

namespace BIMassist.Ava.Views;

internal sealed class AvaQuantityRunWindow : UserControl
{
    internal event Action<AvaQuantityRecord>? EditPositionRequested;
    private static TextBlock ThemedText(TextBlock text, string brush)
    {
        text.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return text;
    }


    private const string ResultFormat = "0.###";
    private const string PriceFormat = "N2";
    private const double MaxPersistedColumnWidth = 10000; // Width limit shared by the persisted layout and XLSX export.
    private static readonly CultureInfo PriceCulture = CultureInfo.GetCultureInfo("de-DE");
    private const string ComputedHelp = "Der Status wird pro Revit-ElementID gespeichert. Alle Zeilen mit derselben ElementID teilen diesen Status. "
        + "Bei einer ausgewählten Zeile gilt die Änderung für alle ausgewählten Zeilen, sonst nur für die angeklickte Zeile.";
    private readonly ObservableCollection<RunRow> rows = [];
    private readonly ICollectionView rowsView;
    private readonly Action<IReadOnlyList<string>, bool> postSelection;
    private readonly Action postX31;
    private readonly Action postX82;
    private readonly Action<GroupingParameterOption?> postGrouping;
    private readonly Action<bool> postRecalculate;

    private readonly Action<IReadOnlyList<string>, bool, bool>? postSetComputed;
    private readonly TextBlock status;
    private readonly Button missingSelectionDetails;
    private long[] missingSelectionIds = [];
    private Window? missingSelectionWindow;
    private readonly TextBlock financialTotals;
    private readonly TextBlock financialWarning;
    private readonly TextBlock netAmount;
    private readonly TextBlock vatAmount;
    private readonly TextBlock grossAmount;
    private readonly TextBox vatPercent;
    private readonly QuantityGrid grid;
    private readonly Canvas columnSearchStrip = new() { Height = 32, ClipToBounds = true };
    private readonly RectangleGeometry columnSearchClip = new();
    private readonly Dictionary<DataGridColumn, (Grid Slot, TextBox Input, Button Clear)> columnSearchInputs = [];
    private DispatcherOperation? columnSearchRefresh;
    private bool scrollToSearchMatch;
    private ScrollViewer? gridScrollViewer;
    private DataGridColumnHeadersPresenter? headersPresenter;
    private readonly DataGridTextColumn descriptionColumn;
    private readonly ContextMenu cellMenu = new();
    private readonly ContextMenu columnMenu = new();
    private readonly Dictionary<DataGridColumn, HashSet<object>> columnFilters = [];
    private readonly Dictionary<Control, bool> runActions = [];
    private readonly Style filteredHeaderStyle;
    private readonly Button clearFiltersButton;
    private readonly ComboBox groupingSelector;
    private readonly TextBlock runHeading;
    private readonly TextBlock attemptStatus;
    private readonly Button saveAttemptButton;
    private Func<string, Func<string, bool>, bool>? saveAttempt;
    private string? attemptReportText;
    private AvaQuantityAttemptReportWindow? attemptReportWindow;
    private readonly IReadOnlyList<GroupingParameterOption> groupingOptions;
    private bool initializingGrouping;
    private readonly bool actionsEnabled;
    private Button? x31ActionButton, x82ActionButton;

    private readonly Action<AvaQuantityViewSettings>? postSettings;
    private AvaQuantityViewSettings? lastSettings;
    private readonly CheckBox visibleOnly;
    private string? preferredGrouping;
    private bool suppressSettings = true;
    private bool presentationClosed;
    private AvaTemplate? currentTemplate;
    private HashSet<long> computedElementIds = [];
    internal IReadOnlySet<long>? ComputedElementIds => postSetComputed == null ? null : computedElementIds.ToHashSet();
    private DispatcherOperation? columnOrderCapture;
    private readonly List<(DependencyPropertyDescriptor Descriptor, DataGridColumn Column, EventHandler Handler)> columnObservers = [];
    private readonly HashSet<DataGridColumn> manuallySizedColumns = [];

    internal AvaQuantityRunWindow(AvaQuantityRun? run, IReadOnlyList<GroupingParameterOption> groupingOptions,
        Action<IReadOnlyList<string>, bool> postSelection, Action postX31, Action postX82,
        Action<GroupingParameterOption?> postGrouping, Action<bool> postRecalculate, bool actionsEnabled = true,
        bool selectionActionsEnabled = true, bool x31ExportEnabled = false, bool x82ExportEnabled = false,
        AvaQuantityViewSettings? settings = null, Action<AvaQuantityViewSettings>? postSettings = null,
        Action<bool>? postMissing = null, Action<AvaQuantityTable>? postExcel = null,
        Action? openX31Viewer = null, Action? openX82Viewer = null,
        Action? postReadSelection = null, Action<IReadOnlyList<string>, bool, bool>? postSetComputed = null,
        IReadOnlySet<long>? initiallyComputedElementIds = null, Action<bool>? postUncomputedIsolation = null,
        Action? postResetIsolation = null, Action<bool>? postUpdate = null, Action<bool>? postExcluded = null)
    {
        BIMassist.UI.Services.ThemeService.Apply(this);
        Resources[typeof(Button)] = FindResource("OutlineButton");
        this.actionsEnabled = actionsEnabled;

        this.postSettings = postSettings;
        this.postSetComputed = selectionActionsEnabled ? postSetComputed : null;
        if (initiallyComputedElementIds != null) computedElementIds = initiallyComputedElementIds.ToHashSet();
        preferredGrouping = settings?.Grouping;
        this.groupingOptions = groupingOptions;

        this.postSelection = postSelection ?? throw new ArgumentNullException(nameof(postSelection));
        this.postX31 = postX31 ?? throw new ArgumentNullException(nameof(postX31));
        this.postX82 = postX82 ?? throw new ArgumentNullException(nameof(postX82));
        this.postGrouping = postGrouping ?? throw new ArgumentNullException(nameof(postGrouping));
        this.postRecalculate = postRecalculate ?? throw new ArgumentNullException(nameof(postRecalculate));
        MinWidth = 1180;
        MinHeight = 500;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;

        var layout = new Grid { Margin = new Thickness(8) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 2) };
        runHeading = ThemedText(new TextBlock
        {
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 0, 2)
        }, "Brush.TextSecondary");
        heading.Children.Add(runHeading);
        const string missingExplanation = "Fehlende Elemente: Kandidaten in der aktiven Ansicht, die im aktuellen Lauf nicht enthalten sind (nicht zwingend sichtbar).";
        Grid.SetRow(heading, 0);
        layout.Children.Add(heading);

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3) };
        groupingSelector = new ComboBox { Width = 160, MinHeight = 28, Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center, DisplayMemberPath = "DisplayName" };
        groupingSelector.SetBinding(ToolTipProperty, new Binding("SelectedItem.DisplayName") { Source = groupingSelector });

        groupingSelector.SelectionChanged += (_, _) =>
        {
            if (!initializingGrouping && groupingSelector.IsEnabled && groupingSelector.SelectedItem is GroupingChoice choice)
            {
                ApplyGrouping(choice);
                this.postGrouping(choice.Option);
                SettingsChanged();
            }
        };

        visibleOnly = new CheckBox { Content = "Nur sichtbare Elemente", VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Ohne Revit-Auswahl auf den Ansichtsbereich begrenzen. Keine Verdeckungsprüfung.",
            Margin = new Thickness(0, 0, 8, 0), IsThreeState = false, IsChecked = run?.VisibleOnly ?? false };
        var runOptions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2) };
        runOptions.Children.Add(new TextBlock { Text = "Gruppierung:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        runOptions.Children.Add(groupingSelector);
        runOptions.Children.Add(visibleOnly);
        clearFiltersButton = Button("Filter zurücksetzen", ClearFilters);
        clearFiltersButton.IsEnabled = false;
        clearFiltersButton.ToolTip = "Setzt alle Tabellenfilter zurück. Gruppierung, Sortierung und Revit-Ansicht bleiben unverändert.";
        runOptions.Children.Add(clearFiltersButton);
        var resetIsolation = selectionActionsEnabled ? postResetIsolation : null;
        var resetIsolationButton = Button("Isolierung aufheben", () => resetIsolation?.Invoke());
        resetIsolationButton.ToolTip = "Beendet in der aktiven Revit-Ansicht den Modus zum temporären Ausblenden/Isolieren.";
        runOptions.Children.Add(resetIsolationButton);
        if (selectionActionsEnabled && postExcluded != null)
        {
            var exclusionButton = ActionMenuButton("Ausgeschlossene Elemente",
                ("Ausgeschlossene Elemente isolieren", () => postExcluded(true)),
                ("Ausgeschlossene Elemente selektieren", () => postExcluded(false)));
            exclusionButton.ToolTip = "Modellelemente mit Mengenausschluss in der aktiven Ansicht selektieren oder temporär isolieren.";
            runOptions.Children.Add(exclusionButton);
        }
        saveAttemptButton = Button("Ergebnisbericht speichern …", () => SaveAttemptReport());
        saveAttemptButton.Name = "SaveQuantityAttemptReport";
        saveAttemptButton.IsEnabled = false;
        saveAttemptButton.ToolTip = "Speichert den Bericht zum letzten Berechnungsversuch; vorhandene Dateien werden nur nach Bestätigung ersetzt.";
        if (actionsEnabled) runOptions.Children.Add(saveAttemptButton);
        heading.Children.Add(runOptions);
        attemptStatus = ThemedText(new TextBlock { Name = "QuantityAttemptStatus", Visibility = Visibility.Collapsed,
            TextTrimming = TextTrimming.CharacterEllipsis, Cursor = Cursors.Hand,
            ToolTip = "Klicken, um den vollständigen Bericht erneut anzuzeigen." }, "Brush.TextSecondary");
        attemptStatus.MouseLeftButtonUp += (_, _) => ShowAttemptReport();
        heading.Children.Add(attemptStatus);

        var recalculateButton = ActionMenuButton("Mengenermittlung",
            ("Neu berechnen", () => this.postRecalculate(visibleOnly.IsChecked == true)),
            ("Mengen aktualisieren", postUpdate == null ? null : () => postUpdate(visibleOnly.IsChecked == true)));
        recalculateButton.ToolTip = "Neu berechnen ersetzt den Lauf. Mengen aktualisieren ändert bei Revit-Auswahl nur diese Elemente; sonst gilt der gewählte Ansichts-/Modellumfang. Vorlagen- oder LV-Wechsel brechen ein Teilupdate ab, damit Läufe nicht vermischt werden.";
        var selectionButton = ActionMenuButton("Tabellenzeilen",
            ("Ausgewählte Zeilen in Revit isolieren", () => ApplySelection(true)),
            ("Ausgewählte Zeilen in Revit selektieren", () => ApplySelection(false)));
        selectionButton.ToolTip = "Isoliert oder selektiert die Revit-Elemente der ausgewählten Tabellenzeilen.";
        var markSelectionButton = Button("Revit-Auswahl markieren", () => postReadSelection?.Invoke());
        markSelectionButton.ToolTip = "Markiert passende Zeilen, sortiert numerisch nach Element-ID und springt zum ersten Treffer. Tabellenfilter werden bei Bedarf zurückgesetzt; Revit-Auswahl und -Ansicht bleiben unverändert.";
        var x31Button = x31ActionButton = ActionMenuButton("X31 Menge",
            ("Menge exportieren", this.postX31), ("X31 betrachten", openX31Viewer),
            ("Excel exportieren", postExcel == null ? null : () =>
            {
                var table = CaptureTable();
                if (table.Columns.Count == 0) { ShowStatus("Keine sichtbaren Spalten für den Excel-Export. Spaltenauswahl per Rechtsklick in die Tabelle öffnen."); return; }
                if (table.Rows.Count == 0) { ShowStatus("Keine Datensätze für den Excel-Export vorhanden."); return; }
                postExcel(table);
            }));
        x31Button.ToolTip = "Die X31-Bemerkung enthält die unveränderte Revit-ElementID (maximal neun Ziffern).";
        var x82Button = x82ActionButton = ActionMenuButton("X82 LV",
            ("LV exportieren", this.postX82), ("X82 betrachten", openX82Viewer));
        x82Button.ToolTip = "Nur ermittelte LV-Positionen als X82 exportieren: wahlweise mit kumulierten Mengen oder ohne Mengen.";
        var missingButton = ActionMenuButton("Fehlende Elemente",
            ("Fehlende Elemente isolieren", postMissing == null ? null : () => postMissing(true)),
            ("Fehlende Elemente selektieren", postMissing == null ? null : () => postMissing(false)));
        missingButton.ToolTip = missingExplanation;

        var uncomputedButton = ActionMenuButton("Nicht geprüfte Elemente",
            ("Nicht geprüfte Elemente isolieren", postUncomputedIsolation == null ? null : () => postUncomputedIsolation(true)),
            ("Nicht geprüfte Elemente selektieren", postUncomputedIsolation == null ? null : () => postUncomputedIsolation(false)));
        uncomputedButton.ToolTip = "In der aktiven Ansicht – im aktuellen Lauf enthaltene Elemente im Ansichtsbereich, noch nicht als geprüft markiert; nicht zwingend sichtbar.";
        toolbar.Children.Add(recalculateButton);
        toolbar.Children.Add(ToolbarDivider());
        toolbar.Children.Add(selectionButton);
        toolbar.Children.Add(markSelectionButton);
        toolbar.Children.Add(ToolbarDivider());
        toolbar.Children.Add(missingButton);
        toolbar.Children.Add(uncomputedButton);

        toolbar.Children.Add(ToolbarDivider());
        toolbar.Children.Add(x31Button);
        toolbar.Children.Add(x82Button);
        if (!actionsEnabled)
        {
            recalculateButton.IsEnabled = false;
            visibleOnly.IsEnabled = false;
            toolbar.ToolTip = "Neuberechnung wird in dieser Prüfansicht noch nicht angeboten.";
        }
        runActions[groupingSelector] = true;
        runActions[resetIsolationButton] = resetIsolation != null;
        runActions[selectionButton] = selectionActionsEnabled;
        runActions[markSelectionButton] = selectionActionsEnabled && postReadSelection != null;
        runActions[missingButton] = selectionActionsEnabled && postMissing != null;
        runActions[uncomputedButton] = selectionActionsEnabled && postUncomputedIsolation != null;
        runActions[(MenuItem)x31Button.ContextMenu!.Items[0]] = actionsEnabled || x31ExportEnabled;
        runActions[(MenuItem)x82Button.ContextMenu!.Items[0]] = actionsEnabled || x82ExportEnabled;
        runActions[(MenuItem)x31Button.ContextMenu!.Items[2]] = postExcel != null;
        Grid.SetRow(toolbar, 1);
        layout.Children.Add(toolbar);


        grid = new QuantityGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            CanUserSortColumns = true,
            CanUserReorderColumns = true,
            CanUserResizeColumns = true,
            MinColumnWidth = 76, // Keep a usable text area beside the inline search-clear button.
            MaxColumnWidth = MaxPersistedColumnWidth,
            CanUserResizeRows = false,
            RowHeight = double.NaN,
            SelectionMode = DataGridSelectionMode.Extended,
            SelectionUnit = DataGridSelectionUnit.FullRow,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            AlternationCount = 2,
            Margin = new Thickness(0, 0, 0, 4)
        };
        AddColumn("Revit-ElementID", nameof(RunRow.RevitElementId), 130);
        AddColumn("OZ", nameof(RunRow.Ordinal), 100);
        AddColumn("Kurztext", nameof(RunRow.Kurztext), 220);
        AddColumn("Formel mit Parametern", nameof(RunRow.FormulaWithParameters), 260);
        AddColumn("Formel mit Werten", nameof(RunRow.FormulaWithValues), 280);
        AddColumn("Ergebnis", nameof(RunRow.Result), 100);
        AddColumn("Einheit", nameof(RunRow.Unit), 75);
        AddColumn("EP", nameof(RunRow.UnitPrice), 90);
        AddColumn("GP", nameof(RunRow.LinePrice), 90);
        grid.Columns.Add(new ComputedColumn(SnapshotComputedTargets,
            ApplyComputed, this.postSetComputed != null)
        {
            Header = "geprüft", SortMemberPath = nameof(RunRow.IsComputed),
            Binding = new Binding(nameof(RunRow.IsComputed)) { Mode = BindingMode.OneWay },
            Width = new DataGridLength(100), IsReadOnly = true
        });
        AddColumn("Gruppenwert", nameof(RunRow.GroupingValue), 140);
        AddColumn("Familie", nameof(RunRow.FamilyName), 160);
        AddColumn("Familien-Typ", nameof(RunRow.TypeName), 160);
        AddColumn("BGK", nameof(RunRow.Bgk), 100, mandatory: true);
        AddColumn("Typ", nameof(RunRow.BgkTypeNumber), 85, mandatory: true);
        descriptionColumn = AddColumn("Beschreibung", nameof(RunRow.BgkTypeDescription), 120, mandatory: true);

        foreach (var column in grid.Columns.Where(column => column is not MandatoryColumn))
        {
            var item = new MenuItem { Header = column.Header, IsCheckable = true, IsChecked = true, Tag = column };
            item.Click += (_, _) =>
            {
                if (item.Tag is DataGridColumn selectedColumn)
                    selectedColumn.Visibility = item.IsChecked ? Visibility.Visible : Visibility.Collapsed;
            };
            columnMenu.Items.Add(item);
        }
        grid.SetResourceReference(StyleProperty, "Ui.DataGrid");
        grid.SetResourceReference(DataGrid.MinRowHeightProperty, "Size.Row");
        var pricedRowStyle = new Style(typeof(DataGridRow), (Style)FindResource("Ui.DataGridRow"));
        var missingPriceTrigger = new DataTrigger { Binding = new Binding(nameof(RunRow.MissingPrice)), Value = true };
        missingPriceTrigger.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Brush.Error")));
        pricedRowStyle.Triggers.Add(missingPriceTrigger);
        var searchMatchTrigger = new DataTrigger { Binding = new Binding(nameof(RunRow.IsSearchMatch)), Value = true };
        searchMatchTrigger.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Brush.AccentSubtle")));
        // The extra stripe distinguishes searching from WPF selection, even on a selected match.
        searchMatchTrigger.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("Brush.Warning")));
        searchMatchTrigger.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 0, 2)));
        pricedRowStyle.Triggers.Add(searchMatchTrigger);
        grid.RowStyle = pricedRowStyle;
        cellMenu.SetResourceReference(StyleProperty, "Ui.ContextMenu");
        columnMenu.SetResourceReference(StyleProperty, "Ui.ContextMenu");
        // WPF's left thumb resizes the previous visible column. Keep the native part
        // and its visibility logic, but give it no hit area in Mengenermittlung.
        DataGridColumnResize.SetRightEdgeOnly(grid, true);
        var headerStyle = new Style(typeof(DataGridColumnHeader), (Style)FindResource("Ui.DataGridColumnHeader"));
        headerStyle.Setters.Add(new Setter(ContextMenuService.ContextMenuProperty, columnMenu));
        grid.ColumnHeaderStyle = headerStyle;
        filteredHeaderStyle = new Style(typeof(DataGridColumnHeader), headerStyle);
        filteredHeaderStyle.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.Bold));
        filteredHeaderStyle.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Brush.AccentSubtle")));
        filteredHeaderStyle.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Brush.TextPrimary")));
        // Remain recoverable even after the user hides every column header.
        grid.ContextMenu = columnMenu;
        var cellStyle = new Style(typeof(DataGridCell), (Style)FindResource("Ui.DataGridCell"));
        cellStyle.Setters.Add(new Setter(ContextMenuService.ContextMenuProperty, cellMenu));
        grid.CellStyle = cellStyle;
        cellMenu.Opened += BuildCellMenu;
        rowsView = CollectionViewSource.GetDefaultView(rows);
        rowsView.Filter = item => item is RunRow row && columnFilters.All(filter => filter.Value.Contains(FilterValue(row, filter.Key)));
        grid.ItemsSource = rowsView;
        grid.Sorting += SortColumn;
        grid.PreviewMouseDown += EditQuantityRow;
        columnSearchStrip.Clip = columnSearchClip;
        foreach (var column in grid.Columns) AddColumnSearchInput(column);
        Grid.SetRow(columnSearchStrip, 2);
        layout.Children.Add(columnSearchStrip);
        Grid.SetRow(grid, 3);
        layout.Children.Add(grid);
        grid.LayoutUpdated += AlignColumnSearchInputs;

        status = new TextBlock { Name = "QuantityStatus", TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
        var footer = new StackPanel();
        financialTotals = new TextBlock { Name = "QuantityFinancialTotals", Text = "Kostenberechnung:",
            FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var financialLine = new WrapPanel { Margin = new Thickness(0, 0, 0, 2), VerticalAlignment = VerticalAlignment.Center };
        financialLine.Children.Add(financialTotals);
        void AmountGroup(string label, TextBlock amount)
        {
            financialLine.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
            financialLine.Children.Add(amount);
        }
        netAmount = new TextBlock { Name = "QuantityNetAmount", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        vatAmount = new TextBlock { Name = "QuantityVatAmount", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        grossAmount = new TextBlock { Name = "QuantityGrossAmount", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        AmountGroup("Netto-Betrag:", netAmount);
        financialLine.Children.Add(new TextBlock { Text = "Prozentsatz MwSt:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
        vatPercent = new TextBox { Name = "QuantityVatPercent", Text = "19", Width = 62, MinHeight = 26,
            VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
        vatPercent.TextChanged += (_, _) => RefreshFinancialTotals();
        runActions[vatPercent] = true;
        financialLine.Children.Add(vatPercent);
        financialLine.Children.Add(new TextBlock { Text = "%", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        AmountGroup("MwSt-Betrag:", vatAmount);
        AmountGroup("Brutto-Betrag:", grossAmount);
        footer.Children.Add(financialLine);
        financialWarning = ThemedText(new TextBlock { TextWrapping = TextWrapping.Wrap }, "Brush.Error");
        footer.Children.Add(financialWarning);
        missingSelectionDetails = new Button
        {
            Name = "QuantityMissingSelectionDetails", Content = "Fehlende ElementIDs anzeigen (0) …", Visibility = Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 4, 0, 0)
        };
        missingSelectionDetails.Click += (_, _) => ShowMissingSelectionDetails();
        var statusLine = new DockPanel();
        DockPanel.SetDock(missingSelectionDetails, Dock.Right);
        statusLine.Children.Add(missingSelectionDetails);
        statusLine.Children.Add(status);
        footer.Children.Add(statusLine);
        Grid.SetRow(footer, 4);
        layout.Children.Add(footer);
        Content = layout;
        SetRun(run);
        RestoreSettings(settings);
        if (postSettings != null) lastSettings = CaptureSettings();
        foreach (var column in grid.Columns)
        {
            foreach (var property in new[] { DataGridColumn.WidthProperty, DataGridColumn.VisibilityProperty })
            {
                var descriptor = DependencyPropertyDescriptor.FromProperty(property, typeof(DataGridColumn));
                EventHandler handler = (_, _) =>
                {
                    if (!suppressSettings && property == DataGridColumn.WidthProperty) manuallySizedColumns.Add(column);
                    if (property == DataGridColumn.VisibilityProperty) QueueColumnSearch();
                    SettingsChanged();
                };
                descriptor.AddValueChanged(column, handler);
                columnObservers.Add((descriptor, column, handler));
            }
        }
        grid.ColumnDisplayIndexChanged += (_, _) => OnColumnOrderChanged();
        grid.ColumnReordered += (_, _) => OnColumnOrderChanged();
        ((INotifyCollectionChanged)rowsView.SortDescriptions).CollectionChanged += (_, _) => SettingsChanged();
        visibleOnly.Checked += (_, _) => SettingsChanged();
        visibleOnly.Unchecked += (_, _) => SettingsChanged();
        suppressSettings = false;
    }

    private void AddColumnSearchInput(DataGridColumn column)
    {
        var label = $"{column.Header} durchsuchen";
        var help = label + " – markiert Treffer in den angezeigten Zeilen, ohne zu filtern oder auszuwählen."
            + (column is ComputedColumn ? " Suchwerte: Ja oder Nein." : "");
        var slot = new Grid { Height = 28, ClipToBounds = true };
        var input = new TextBox { Margin = new Thickness(1, 0, 1, 0), MinWidth = 0, MinHeight = 0,
            Padding = new Thickness(4, 0, 4, 0), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = help };
        input.SetResourceReference(StyleProperty, "Ui.TextBox");
        AutomationProperties.SetName(input, label);
        AutomationProperties.SetHelpText(input, help);
        var hint = ThemedText(new TextBlock { Text = "Suchen", IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0),
            TextTrimming = TextTrimming.CharacterEllipsis }, "Brush.TextSecondary");
        var clear = new Button { Content = "×", Width = 22, Height = 22, MinHeight = 0, Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 3, 0), IsTabStop = false, Visibility = Visibility.Collapsed,
            ToolTip = $"Suche in {column.Header} leeren (Esc)" };
        clear.SetResourceReference(StyleProperty, "GhostButton");
        AutomationProperties.SetName(clear, $"Suche in {column.Header} leeren");
        clear.Click += (_, _) => { input.Clear(); input.Focus(); };
        input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || input.Text.Length == 0) return;
            input.Clear();
            e.Handled = true;
        };
        input.TextChanged += (_, _) =>
        {
            var hasText = input.Text.Length != 0;
            hint.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
            clear.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
            QueueColumnSearch(bringFirstIntoView: true);
        };
        input.GotKeyboardFocus += (_, _) => BringSearchInputIntoView(slot);
        slot.Children.Add(input);
        slot.Children.Add(hint);
        slot.Children.Add(clear);
        columnSearchInputs.Add(column, (slot, input, clear));
        columnSearchStrip.Children.Add(slot);
    }

    private void AlignColumnSearchInputs(object? sender, EventArgs e)
    {
        if (!grid.IsLoaded) return;
        if (gridScrollViewer == null || !gridScrollViewer.IsDescendantOf(grid))
        {
            gridScrollViewer = VisualChild<ScrollViewer>(grid);
            headersPresenter = null;
        }
        if (gridScrollViewer == null) return;
        if (headersPresenter == null || !headersPresenter.IsDescendantOf(gridScrollViewer))
            headersPresenter = VisualChild<DataGridColumnHeadersPresenter>(gridScrollViewer);
        if (headersPresenter == null) return;

        // Follow the native header viewport and content offset without changing the grid's
        // template, header hit targets, scrollbar, or column virtualization.
        var origin = headersPresenter.TranslatePoint(new System.Windows.Point(), columnSearchStrip).X;
        columnSearchClip.Rect = new Rect(origin, 0, headersPresenter.ActualWidth, columnSearchStrip.ActualHeight);
        var left = origin - gridScrollViewer.ContentHorizontalOffset;
        foreach (var column in ColumnsInPresentationOrder())
        {
            var (slot, input, clear) = columnSearchInputs[column];
            slot.Visibility = column.Visibility;
            if (column.Visibility != Visibility.Visible) continue;
            input.TabIndex = column.DisplayIndex;
            Canvas.SetLeft(slot, left);
            slot.Width = column.ActualWidth;
            var right = left + column.ActualWidth;
            var visibleRight = Math.Min(right, columnSearchClip.Rect.Right);
            var visibleWidth = visibleRight - Math.Max(left, origin);
            // Keep the cross in the visible part of a clipped field when there is room
            // for both it and some text. The field itself stays aligned with its header.
            var clippedRight = input.Text.Length != 0 && visibleWidth >= clear.Width + 16 ? right - visibleRight : 0;
            var margin = new Thickness(0, 0, 3 + clippedRight, 0);
            if (clear.Margin != margin) clear.Margin = margin;
            var padding = new Thickness(4, 0, input.Text.Length == 0 ? 4 : clear.Width + margin.Right + 2, 0);
            if (input.Padding != padding) input.Padding = padding;
            left = right;
        }
    }

    private static T? VisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T result) return result;
            if (VisualChild<T>(child) is { } descendant) return descendant;
        }
        return null;
    }

    private void BringSearchInputIntoView(Grid slot)
    {
        if (gridScrollViewer is not { } scroll) return;
        var viewport = columnSearchClip.Rect;
        var left = Canvas.GetLeft(slot);
        if (!double.IsFinite(left) || viewport.IsEmpty) return;
        // Keyboard traversal may focus a clipped input. Reveal it horizontally only.
        var delta = left < viewport.Left || slot.ActualWidth > viewport.Width ? left - viewport.Left
            : Math.Max(0, left + slot.ActualWidth - viewport.Right);
        if (delta != 0) scroll.ScrollToHorizontalOffset(scroll.ContentHorizontalOffset + delta);
    }

    private void QueueColumnSearch(bool bringFirstIntoView = false)
    {
        if (presentationClosed) return;
        scrollToSearchMatch |= bringFirstIntoView;
        columnSearchRefresh ??= Dispatcher.InvokeAsync(RefreshColumnSearch, DispatcherPriority.Background);
    }

    private void RefreshColumnSearch()
    {
        columnSearchRefresh = null;
        var bringFirstIntoView = scrollToSearchMatch;
        scrollToSearchMatch = false;
        var criteria = columnSearchInputs.Where(entry => entry.Key.Visibility == Visibility.Visible)
            .Select(entry => (Key: ColumnKey(entry.Key.SortMemberPath), Query: entry.Value.Input.Text.Trim()))
            .Where(item => item.Query.Length > 0).ToArray();
        var culture = grid.Language.GetSpecificCulture();
        foreach (var row in rows)
            row.SetSearchMatch(criteria.Length > 0 && criteria.All(item => culture.CompareInfo.IndexOf(
                row.DisplayedSearchText(item.Key, culture), item.Query, CompareOptions.IgnoreCase) >= 0));

        // Items enumerates the current filtered group leaves in their actual visual order.
        // Only a query edit jumps; repainting or manually scrolling must never jump again.
        if (bringFirstIntoView && criteria.Length > 0 && grid.Items.OfType<RunRow>().FirstOrDefault(row => row.IsSearchMatch) is { } first)
            grid.ScrollIntoView(first);
    }

    private void EditQuantityRow(object sender, MouseButtonEventArgs e)
    {
        if (presentationClosed || !grid.IsEnabled || e.ChangedButton != MouseButton.Left || e.ClickCount != 2
            || Keyboard.Modifiers != ModifierKeys.None || EditPositionRequested is not { } edit) return;
        for (var hit = e.OriginalSource as DependencyObject; hit is Visual && hit != grid; hit = VisualTreeHelper.GetParent(hit))
        {
            if (hit is ButtonBase or DataGridColumnHeader) return;
            if (hit is not DataGridCell cell) continue;
            if (cell.Column is not ComputedColumn && cell.DataContext is RunRow row)
            {
                e.Handled = true;
                edit(row.Record);
            }
            return;
        }
    }

    // Flush a pending reorder without pumping the dispatcher. A tab switch can unload
    // and reload this control, so only final detachment should call this method.
    internal void ClosePresentation()
    {
        if (presentationClosed) return;
        if (columnOrderCapture != null)
        {
            columnOrderCapture.Abort();
            columnOrderCapture = null;
            SettingsChanged();
        }
        presentationClosed = true;
        grid.LayoutUpdated -= AlignColumnSearchInputs;
        columnSearchRefresh?.Abort();
        columnSearchRefresh = null;
        IsEnabled = false;
        cellMenu.Opened -= BuildCellMenu;
        cellMenu.IsOpen = columnMenu.IsOpen = false;
        saveAttempt = null;
        SetMissingSelectionIds([]);
        attemptReportWindow?.Close();
        attemptReportWindow = null;
        foreach (var observer in columnObservers)
            observer.Descriptor.RemoveValueChanged(observer.Column, observer.Handler);
        columnObservers.Clear();
    }

    internal int GroupingDescriptionCount => rowsView.GroupDescriptions.Count;
    internal AvaQuantityRun? CurrentRun { get; private set; }

    // Independent of SetRun: a failed, cancelled or empty attempt does not replace the table.
    // The writer is file-only; it must not retain or query Revit objects from this WPF action.
    internal void SetAttemptReport(string summary, string text, Func<string, Func<string, bool>, bool> save)
    {
        if (presentationClosed) return;
        saveAttempt = save ?? throw new ArgumentNullException(nameof(save));
        attemptReportText = text ?? throw new ArgumentNullException(nameof(text));
        attemptStatus.Text = "Letzte Neuberechnung: " + summary;
        attemptStatus.ToolTip = attemptStatus.Text;
        attemptStatus.Visibility = Visibility.Visible;
        saveAttemptButton.IsEnabled = true;
        ShowAttemptReport();
    }

    private void ShowAttemptReport()
    {
        if (presentationClosed || attemptReportText == null || Window.GetWindow(this) is not { } owner) return;
        if (attemptReportWindow is { IsVisible: true } existing)
        {
            existing.UpdateReport(attemptStatus.Text, attemptReportText, () => SaveAttemptReport());
            existing.Activate();
            return;
        }
        var reportWindow = new AvaQuantityAttemptReportWindow(attemptStatus.Text, attemptReportText, () => SaveAttemptReport())
        {
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        BIMassist.UI.Services.ThemeService.Apply(reportWindow);
        attemptReportWindow = reportWindow;
        reportWindow.Closed += (_, _) =>
        {
            if (ReferenceEquals(attemptReportWindow, reportWindow)) attemptReportWindow = null;
        };
        reportWindow.Show();
    }

    internal void SaveAttemptReport(Func<Window, Microsoft.Win32.SaveFileDialog, bool?>? choose = null,
        Func<Window, string, bool>? confirmOverwrite = null)
    {
        var save = saveAttempt;
        if (save == null || Window.GetWindow(this) is not { } owner) return;
        var picker = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Ergebnisbericht speichern", Filter = "Textdatei (*.txt)|*.txt",
            DefaultExt = ".txt", FileName = "Mengenermittlung-Ergebnisbericht.txt", FilterIndex = 1,
            AddExtension = true, CheckPathExists = true, CheckFileExists = false,
            CreatePrompt = false, CreateTestFile = false, OverwritePrompt = false
        };
        try
        {
            var accepted = choose != null ? choose(owner, picker) : picker.ShowDialog(owner);
            if (accepted != true || presentationClosed) return;
            bool ConfirmOverwrite(string path) => confirmOverwrite?.Invoke(owner, path)
                ?? MessageBox.Show(owner,
                    "Die vorhandene Datei wird durch den aktuellen Ergebnisbericht ersetzt.\n\n" + path,
                    "Ergebnisbericht überschreiben?", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    MessageBoxResult.No) == MessageBoxResult.Yes;
            if (!save(picker.FileName, ConfirmOverwrite))
            {
                ShowStatus("Speichern des Ergebnisberichts abgebrochen; die vorhandene Datei blieb unverändert.");
                return;
            }
            ShowStatus("Ergebnisbericht gespeichert: " + picker.FileName);
        }
        catch (Exception ex) { ShowStatus("Ergebnisbericht konnte nicht gespeichert werden: " + ex.Message); }
    }

    internal void SetRun(AvaQuantityRun? run)
    {
        if (presentationClosed) return;
        bool hadRun = CurrentRun != null;
        if (hadRun) preferredGrouping = SelectedGrouping();
        if (!ReferenceEquals(CurrentRun, run)) SetMissingSelectionIds([]);
        CurrentRun = run;
        var previousSuppression = suppressSettings;
        suppressSettings = true;
        initializingGrouping = true;
        try
        {
            cellMenu.IsOpen = false;
            // A recalculated snapshot has a new domain of filter values. Keep layout and sorts, not stale selections.
            columnFilters.Clear();
            UpdateFilterMarkers();
            foreach (var (action, supported) in runActions)
                action.IsEnabled = run != null && supported;
            foreach (var exportButton in new[] { x31ActionButton, x82ActionButton })
                if (exportButton?.ContextMenu is { } menu)
                    exportButton.IsEnabled = menu.Items.OfType<MenuItem>().Any(item => item.IsEnabled);
            currentTemplate = null;
            financialWarning.Text = "";
            rows.Clear();
            if (run == null)
            {
                runHeading.Text = "Noch keine Mengenermittlung gespeichert.";
                runHeading.ToolTip = null;
                groupingSelector.ItemsSource = null;
                ApplyGrouping(null);
                UpdateFilterStatus();
                return;
            }
            var selectedParameter = preferredGrouping
                ?? run.Records.Select(record => record.GroupingParameter).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";
            var compactScope = CompactScope(run.ScopeDescription);
            runHeading.Text = $"{run.ProjectTitle} · Lauf {run.CreatedUtc.ToLocalTime():g} · {compactScope}";
            runHeading.ToolTip = run.ScopeDescription + (string.IsNullOrWhiteSpace(run.ProjectPath) ? "" : "\n" + run.ProjectPath);
            var options = new List<GroupingChoice>
            {
                new("Keine Gruppierung", null, ""),
                new("OZ", null, nameof(RunRow.Ordinal)),
                new("Familie und Typ", null, nameof(RunRow.FamilyAndType))
            };
            foreach (var label in run.Records.SelectMany(record => record.GroupingValues.Keys.Append(record.GroupingParameter))
                .Where(value => !string.IsNullOrWhiteSpace(value) && value != "Familie und Typ").Distinct(StringComparer.Ordinal))
                options.Add(new GroupingChoice(label, groupingOptions.FirstOrDefault(option => option.DisplayLabel == label), nameof(RunRow.GroupingValue)));
            groupingSelector.ItemsSource = options;
            IReadOnlyDictionary<string, LvEntry> pricedEntries = new Dictionary<string, LvEntry>();
            try
            {
                currentTemplate = TemplateJson.Deserialize(run.TemplateJson);
                pricedEntries = currentTemplate.EffectiveLvEntries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
            }
            catch (Exception ex) when (ex is System.IO.InvalidDataException or ArgumentException or OverflowException)
            {
                currentTemplate = null;
                financialWarning.Text = "Kostenberechnung nicht verfügbar: " + ex.Message;
            }
            foreach (var record in run.Records)
            {
                var id = long.TryParse(record.RevitElementId, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var numericId)
                    ? numericId : (long?)null;
                rows.Add(new RunRow(record, pricedEntries.TryGetValue(record.LvItemId, out var entry) && entry.Unit == record.Unit ? entry.UnitPrice : null,
                    id.HasValue && computedElementIds.Contains(id.Value)));
            }
            groupingSelector.SelectedItem = options.FirstOrDefault(choice => choice.DisplayName == selectedParameter) ?? options[0];
            ApplyGrouping(groupingSelector.SelectedItem as GroupingChoice);
            FitContentColumns(hadRun ? grid.Columns : grid.Columns.OfType<DataGridTextColumn>());
            UpdateFilterStatus();
        }
        finally
        {
            initializingGrouping = false;
            suppressSettings = previousSuppression;
        }
    }

    private string SelectedGrouping() => groupingSelector.SelectedItem is GroupingChoice choice && choice.GroupingProperty.Length > 0
        ? choice.DisplayName : "";

    private void FitContentColumns(IEnumerable<DataGridColumn> columns)
    {
        var culture = grid.Language.GetEquivalentCulture();
        var font = new Typeface(grid.FontFamily, grid.FontStyle, FontWeights.SemiBold, grid.FontStretch);
        var dpi = VisualTreeHelper.GetDpi(grid).PixelsPerDip;
        var formatting = TextOptions.GetTextFormattingMode(grid);
        foreach (var column in columns)
        {
            if (manuallySizedColumns.Contains(column)) continue;
            double width = 60;
            var texts = (column is DataGridTextColumn
                    ? rows.Select(row => column.SortMemberPath switch
                    {
                        nameof(RunRow.UnitPrice) => row.UnitPriceText,
                        nameof(RunRow.LinePrice) => row.LinePriceText,
                        var property => row.Cell(ColumnKey(property)) switch
                        {
                            decimal number => FormatNumber(number, property, culture),
                            var value => value?.ToString() ?? ""
                        }
                    })
                    : Enumerable.Empty<string>())
                .Append(column.Header?.ToString() ?? "").Distinct(StringComparer.Ordinal);
            foreach (var text in texts)
            {
                if (string.IsNullOrEmpty(text)) continue;
                var measured = new FormattedText(text, culture, grid.FlowDirection, font, grid.FontSize, Brushes.Black, null, formatting, dpi);
                // Include header sort/filter chrome and every row, including virtualized rows.
                width = Math.Max(width, Math.Ceiling(measured.WidthIncludingTrailingWhitespace + 40));
                if (width >= MaxPersistedColumnWidth) break;
            }
            column.Width = new DataGridLength(Math.Min(width, MaxPersistedColumnWidth));
        }
    }

    private void RefreshFinancialTotals()
    {
        if (CurrentRun == null)
        {
            netAmount.Text = vatAmount.Text = grossAmount.Text = "—";
            SetAmountsError(false);
            financialWarning.Text = "";
            return;
        }
        if (currentTemplate == null)
        {
            netAmount.Text = vatAmount.Text = grossAmount.Text = "nicht verfügbar";
            SetAmountsError(true);
            if (financialWarning.Text.Length == 0) financialWarning.Text = "Kostenberechnung nicht verfügbar.";
            return;
        }
        var culture = PriceCulture;
        if (!decimal.TryParse(vatPercent.Text, NumberStyles.Number, culture, out var percent) || percent is < 0 or > 100)
        {
            netAmount.Text = vatAmount.Text = grossAmount.Text = "ungültig";
            SetAmountsError(true);
            financialWarning.Text = "Ungültiger MwSt-Prozentsatz.";
            return;
        }
        try
        {
            decimal net = 0;
            var missingPrices = 0;
            foreach (RunRow row in rowsView)
            {
                if (row.MissingPrice) missingPrices++;
                else net += row.LinePrice ?? throw new OverflowException("Ein Gesamtpreis liegt außerhalb des Zahlenbereichs.");
            }
            var vat = RoundPrice(net * (percent / 100m));
            var gross = net + vat;
            netAmount.Text = net.ToString("N2", culture) + " €";
            vatAmount.Text = vat.ToString("N2", culture) + " €";
            grossAmount.Text = gross.ToString("N2", culture) + " €";
            SetAmountsError(missingPrices > 0);
            financialWarning.Text = missingPrices > 0
                ? $"{missingPrices} Zeile(n) ohne Einheitspreis; Beträge sind Teilsummen und rot markiert." : "";
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException or ArgumentException)
        {
            netAmount.Text = vatAmount.Text = grossAmount.Text = "nicht verfügbar";
            SetAmountsError(true);
            financialWarning.Text = "Kostenberechnung nicht verfügbar: " + ex.Message;
        }
    }

    private void SetAmountsError(bool error)
    {
        var resource = error ? "Brush.Error" : "Brush.TextPrimary";
        foreach (var amount in new[] { netAmount, vatAmount, grossAmount })
            amount.SetResourceReference(TextBlock.ForegroundProperty, resource);
    }

    internal AvaQuantityViewSettings CaptureSettings() => new()
    {
        Columns = ColumnsInPresentationOrder().Select((column, index) => new AvaQuantityColumnSetting(ColumnKey(column.SortMemberPath), index,
            column.Visibility == Visibility.Visible, DisplayWidth(column), manuallySizedColumns.Contains(column))).ToArray(),
        UsesIndependentColumnOrder = true,
        Sorts = rowsView.SortDescriptions.Select(sort => new AvaQuantitySortSetting(ColumnKey(sort.PropertyName),
            sort.Direction == ListSortDirection.Descending)).ToArray(),
        Grouping = CurrentRun == null ? preferredGrouping ?? "" : SelectedGrouping(),
        VisibleOnly = visibleOnly.IsChecked == true
    };

    internal AvaQuantityTable CaptureTable()
    {
        var columns = ColumnsInPresentationOrder().Where(column => column.Visibility == Visibility.Visible).ToArray();
        return new AvaQuantityTable(columns.Select(column => new AvaQuantityTableColumn(ColumnKey(column.SortMemberPath),
            column.Header?.ToString() ?? "", DisplayWidth(column))).ToArray(),
            rowsView.Cast<RunRow>().Select(row => (IReadOnlyList<object?>)columns
                .Select(column => row.Cell(ColumnKey(column.SortMemberPath))).ToArray()).ToArray());
    }

    private static double DisplayWidth(DataGridColumn column) => column.Width.IsAbsolute ? column.Width.Value
        : double.IsFinite(column.ActualWidth) && column.ActualWidth > 0 ? column.ActualWidth : 100;

    private IEnumerable<DataGridColumn> ColumnsInPresentationOrder() => grid.Columns.OrderBy(column => column.DisplayIndex);

    private static void ApplyColumnOrder(DataGridColumn[] order)
    {
        for (var index = 0; index < order.Length; index++)
            if (order[index].DisplayIndex != index) order[index].DisplayIndex = index;
    }

    private void OnColumnOrderChanged()
    {
        if (presentationClosed || suppressSettings || columnOrderCapture != null) return;
        // WPF raises display-index changes while applying one drag. Capture after the routed
        // reorder completes; every column is independently movable, including price and BGK columns.
        columnOrderCapture = Dispatcher.InvokeAsync(() =>
        {
            columnOrderCapture = null;
            SettingsChanged();
        }, DispatcherPriority.Render);
    }

    private void SettingsChanged()
    {
        if (presentationClosed || suppressSettings || columnOrderCapture != null || postSettings == null) return;
        var state = CaptureSettings();
        if (lastSettings is { } previous && state.Grouping == previous.Grouping && state.VisibleOnly == previous.VisibleOnly
            && state.Sorts.SequenceEqual(previous.Sorts)
            && state.Columns.Select(UserColumnSettings).SequenceEqual(previous.Columns.Select(UserColumnSettings))) return;
        lastSettings = state;
        postSettings(state);
    }

    private static AvaQuantityColumnSetting UserColumnSettings(AvaQuantityColumnSetting column) =>
        column.ManuallySized ? column : column with { Width = 0 };

    private static object FilterValue(RunRow row, DataGridColumn column) => row.Cell(ColumnKey(column.SortMemberPath)) switch
    {
        null => "",
        string text when string.IsNullOrWhiteSpace(text) => "",
        var value => value
    };

    private void BuildCellMenu(object sender, RoutedEventArgs args)
    {
        cellMenu.Items.Clear();
        if (cellMenu.PlacementTarget is not DataGridCell { Column: { } column, DataContext: RunRow }) return;

        void Command(string label, Action action, bool staysOpen = false)
        {
            var item = new MenuItem { Header = label, StaysOpenOnClick = staysOpen };
            item.Click += (_, _) =>
            {
                if (!staysOpen) cellMenu.IsOpen = false;
                action();
            };
            cellMenu.Items.Add(item);
        }

        Command("Aufsteigend sortieren", () => ApplySorts([new(column.SortMemberPath, ListSortDirection.Ascending)]));
        Command("Absteigend sortieren", () => ApplySorts([new(column.SortMemberPath, ListSortDirection.Descending)]));
        cellMenu.Items.Add(new Separator());
        // Use the full run so other filters cannot hide choices needed to broaden this column.
        var values = rows.Select(row => FilterValue(row, column)).Distinct().OrderBy(value => value).ToArray();
        var selected = columnFilters.GetValueOrDefault(column);
        var choices = new List<(MenuItem Item, object Value)>();
        void CheckAll(bool isChecked)
        {
            foreach (var choice in choices) choice.Item.IsChecked = isChecked;
        }
        Command("Alle", () => CheckAll(true), staysOpen: true);
        Command("Keine Werte", () => CheckAll(false), staysOpen: true);
        Command("Anwenden", () =>
        {
            var checkedValues = choices.Where(choice => choice.Item.IsChecked).Select(choice => choice.Value).ToHashSet();
            SetColumnFilter(column, checkedValues.Count == values.Length ? null : checkedValues);
        });
        cellMenu.Items.Add(new Separator());
        var culture = grid.Language.GetSpecificCulture();
        foreach (var value in values)
        {
            var label = value switch
            {
                "" => "(Leer)",
                decimal number => FormatNumber(number, column.SortMemberPath, culture),
                _ => value.ToString()
            };
            // TextBlock preserves underscores instead of interpreting them as access keys.
            var item = new MenuItem { Header = new TextBlock { Text = label, FontStyle = Equals(value, "") ? FontStyles.Italic : FontStyles.Normal },
                IsCheckable = true, StaysOpenOnClick = true, IsChecked = selected?.Contains(value) ?? true };
            choices.Add((item, value));
            cellMenu.Items.Add(item);
        }
    }

    private void SetColumnFilter(DataGridColumn column, HashSet<object>? values)
    {
        if (values == null) columnFilters.Remove(column);
        else columnFilters[column] = values;
        rowsView.Refresh();
        UpdateFilterMarkers();
        UpdateFilterStatus();
    }

    private void ClearFilters()
    {
        if (columnFilters.Count == 0) return;
        cellMenu.IsOpen = false;
        columnFilters.Clear();
        rowsView.Refresh();
        UpdateFilterMarkers();
        UpdateFilterStatus();
    }

    private void UpdateFilterMarkers()
    {
        foreach (var column in grid.Columns)
        {
            if (columnFilters.ContainsKey(column)) column.HeaderStyle = filteredHeaderStyle;
            // A local null overrides the grid's column header style and falls back
            // to WPF's default template, which reintroduces the left resize target.
            else column.ClearValue(DataGridColumn.HeaderStyleProperty);
        }
        clearFiltersButton.IsEnabled = columnFilters.Count > 0;
    }

    private void UpdateFilterStatus()
    {
        var count = columnFilters.Count == 0 ? $"{rows.Count}" : $"{grid.Items.Count} von {rows.Count}";
        status.Text = CurrentRun == null ? "" :
            $"{count} Zeilen · Zelle rechtsklicken: filtern/sortieren · Spaltenkopf rechtsklicken: Spalten wählen";
        if (!actionsEnabled) status.Text += " · Neuberechnung hier nicht verfügbar";
        status.ToolTip = status.Text;
        RefreshFinancialTotals();
    }

    private static string CompactScope(string scope)
    {
        var separator = scope.IndexOf(" — ", StringComparison.Ordinal);
        if (separator < 0) return scope;
        var summary = scope[..separator];
        var detail = scope[(separator + 3)..];
        if (detail.StartsWith("Revit-Ansichtssichtbarkeit in ", StringComparison.Ordinal))
        {
            var start = detail.IndexOf('„');
            var end = start < 0 ? -1 : detail.IndexOf('“', start + 1);
            if (start >= 0 && end > start) detail = "Ansicht " + detail[start..(end + 1)];
        }
        var explanation = detail.IndexOf(" (", StringComparison.Ordinal);
        if (explanation >= 0) detail = detail[..explanation];
        return summary + " · " + detail;
    }

    private void SortColumn(object? sender, DataGridSortingEventArgs args)
    {
        // The DataGrid's default handler adds synthetic group sorts to SortDescriptions.
        // Apply only the user's column sorts to the shared view, including when grouped.
        args.Handled = true;
        var path = args.Column.SortMemberPath;
        var current = rowsView.SortDescriptions.ToList();
        var index = current.FindIndex(sort => sort.PropertyName == path);
        var direction = index >= 0 && current[index].Direction == ListSortDirection.Ascending
            ? ListSortDirection.Descending : ListSortDirection.Ascending;
        var requested = new SortDescription(path, direction);
        if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift) == 0)
            current = [requested];
        else if (index < 0) current.Add(requested);
        else current[index] = requested;
        ApplySorts(current);
    }

    private void ApplySorts(List<SortDescription> current)
    {
        var previousSuppression = suppressSettings;
        suppressSettings = true;
        try
        {
            using (rowsView.DeferRefresh())
            {
                rowsView.SortDescriptions.Clear();
                foreach (var sort in current) rowsView.SortDescriptions.Add(sort);
            }
            foreach (var column in grid.Columns)
            {
                var sortIndex = current.FindIndex(sort => sort.PropertyName == column.SortMemberPath);
                column.SortDirection = sortIndex >= 0 ? current[sortIndex].Direction : null;
            }
        }
        finally { suppressSettings = previousSuppression; }
        SettingsChanged();
    }

    private void RestoreSettings(AvaQuantityViewSettings? settings)
    {
        if (settings == null) return;
        var columns = grid.Columns.ToDictionary(column => ColumnKey(column.SortMemberPath), StringComparer.Ordinal);
        var restored = new HashSet<string>(StringComparer.Ordinal);
        var order = new List<DataGridColumn>();
        foreach (var setting in settings.Columns.OrderBy(column => column.DisplayIndex))
        {
            if (!columns.TryGetValue(setting.Key, out var column) || !restored.Add(setting.Key)) continue;
            if (column is not MandatoryColumn) column.Visibility = setting.Visible ? Visibility.Visible : Visibility.Collapsed;
            // Older descriptions were never resizable; their auto-fitted width is not a user preference.
            if ((column != descriptionColumn || setting.ManuallySized) && double.IsFinite(setting.Width) && setting.Width > 0)
                column.Width = new DataGridLength(setting.Width);
            if (setting.ManuallySized) manuallySizedColumns.Add(column);
            order.Add(column);
        }
        order.AddRange(grid.Columns.Where(column => !restored.Contains(ColumnKey(column.SortMemberPath))));
        if (!IsPreviousDefaultColumnOrder(settings)) ApplyColumnOrder(order.ToArray());
        rowsView.SortDescriptions.Clear();
        foreach (var sort in settings.Sorts)
        {
            if (!columns.TryGetValue(sort.Key, out var column)) continue;
            var direction = sort.Descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
            rowsView.SortDescriptions.Add(new SortDescription(column.SortMemberPath, direction));
            column.SortDirection = direction;
        }
        visibleOnly.IsChecked = settings.VisibleOnly;
        if (grid.ColumnHeaderStyle?.Setters.OfType<Setter>().FirstOrDefault(setter => setter.Property == ContextMenuService.ContextMenuProperty)?.Value is ContextMenu menu)
            foreach (var item in menu.Items.OfType<MenuItem>())
                if (item.Tag is DataGridColumn column) item.IsChecked = column.Visibility == Visibility.Visible;
    }

    private static bool IsPreviousDefaultColumnOrder(AvaQuantityViewSettings settings)
    {
        if (settings.UsesIndependentColumnOrder) return false;
        // Migrate only the exact old built-in orders, without touching unrelated view preferences.
        string[] oldOrder = [nameof(RunRow.Ordinal), nameof(RunRow.Kurztext), nameof(RunRow.RevitElementId),
            nameof(RunRow.FormulaWithParameters), nameof(RunRow.FormulaWithValues), nameof(RunRow.Result),
            nameof(RunRow.UnitPrice), nameof(RunRow.LinePrice), nameof(RunRow.Unit), nameof(RunRow.IsComputed),
            nameof(RunRow.GroupingValue), nameof(RunRow.FamilyName), nameof(RunRow.TypeName), nameof(RunRow.Bgk),
            nameof(RunRow.BgkTypeNumber), nameof(RunRow.BgkTypeDescription)];
        var saved = settings.Columns.OrderBy(column => column.DisplayIndex).Select(column => column.Key);
        return saved.SequenceEqual(oldOrder) || saved.SequenceEqual(oldOrder.Where(key => !IsPriceColumn(key)));
    }

    private void ApplyGrouping(GroupingChoice? choice)
    {
        cellMenu.IsOpen = false;
        // Changing the selector redefines one column; filters on other columns still apply.
        var groupingColumn = grid.Columns.Single(column => column.SortMemberPath == nameof(RunRow.GroupingValue));
        var removedFilter = columnFilters.Remove(groupingColumn);
        using (rowsView.DeferRefresh())
        {
            rowsView.GroupDescriptions.Clear();
            foreach (var row in rows)
                row.SetGrouping(choice);
            if (!string.IsNullOrWhiteSpace(choice?.GroupingProperty))
                rowsView.GroupDescriptions.Add(new PropertyGroupDescription(choice.GroupingProperty));
        }
        QueueColumnSearch();
        if (removedFilter)
        {
            UpdateFilterMarkers();
            UpdateFilterStatus();
        }
    }

    internal void ShowStatus(string message)
    {
        void Present()
        {
            if (presentationClosed) return;
            status.Text = message;
            status.ToolTip = message;
        }
        if (Dispatcher.CheckAccess()) Present();
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            Dispatcher.BeginInvoke(new Action(Present));
    }

    internal bool? PromptX82Quantities()
    {
        if (presentationClosed || Window.GetWindow(this) is not { IsVisible: true } owner) return null;
        var dialog = new Window
        {
            Owner = owner, Title = "X82-LV exportieren", Width = 440, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        BIMassist.UI.Services.ThemeService.Apply(dialog);
        var content = new StackPanel { Margin = new Thickness(14) };
        content.Children.Add(new TextBlock
        {
            Text = "Nur die im aktuellen Lauf ermittelten LV-Positionen werden exportiert. Sollen ihre kumulierten Mengen in die Datei übernommen werden?",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        bool includeQuantities = false;
        void Choose(bool include) { includeQuantities = include; dialog.DialogResult = true; }
        var cancel = Button("Abbrechen", () => dialog.DialogResult = false);
        cancel.IsDefault = cancel.IsCancel = true;
        actions.Children.Add(Button("Kumulierte Mengen", () => Choose(true)));
        actions.Children.Add(Button("Ohne Mengen", () => Choose(false)));
        actions.Children.Add(cancel);
        content.Children.Add(actions);
        dialog.Content = content;
        dialog.Loaded += (_, _) => cancel.Focus();
        return dialog.ShowDialog() == true ? includeQuantities : null;
    }

    private void ApplySelection(bool isolate)
    {
        var selected = grid.SelectedItems.OfType<RunRow>().Select(row => row.RevitElementId)
            .Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToArray();
        if (selected.Length == 0) { ShowStatus("Keine Zeilen mit Revit-ElementID ausgewählt."); return; }
        postSelection(selected, isolate);
    }

    private void SetMissingSelectionIds(long[] ids)
    {
        if (missingSelectionIds.SequenceEqual(ids)) return;
        missingSelectionIds = ids;
        missingSelectionDetails.Visibility = ids.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        missingSelectionDetails.Content = $"Fehlende ElementIDs anzeigen ({ids.Length}) …";
        missingSelectionWindow?.Close();
    }

    private void ShowMissingSelectionDetails()
    {
        if (presentationClosed || missingSelectionIds.Length == 0 || Window.GetWindow(this) is not { IsVisible: true } owner) return;
        if (missingSelectionWindow is { } existing)
        {
            existing.Activate();
            return;
        }
        var details = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(12),
            Text = string.Join(Environment.NewLine, missingSelectionIds.Select(id => id.ToString(CultureInfo.InvariantCulture)))
        };
        AutomationProperties.SetName(details, "Revit-ElementIDs ohne Datensatz");
        var window = new Window
        {
            Title = $"Revit-Auswahl – {missingSelectionIds.Length} Element(e) ohne Datensatz",
            Owner = owner, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 440, Height = 420, MinWidth = 340, MinHeight = 220, Content = details
        };
        BIMassist.UI.Services.ThemeService.Apply(window);
        missingSelectionWindow = window;
        window.Closed += (_, _) => missingSelectionWindow = null;
        window.Show();
        details.Focus();
    }

    internal void MarkRevitSelection(IReadOnlyCollection<long> elementIds)
    {
        if (presentationClosed) return;
        var ids = elementIds.ToHashSet();
        if (ids.Count == 0)
        {
            grid.ReplaceSelectedRows([]);
            SetMissingSelectionIds([]);
            ShowStatus("Keine Elemente in Revit ausgewählt. Die Tabellenmarkierung wurde aufgehoben.");
            return;
        }

        var matches = new HashSet<RunRow>();
        var missingIds = new HashSet<long>(ids);
        // Compare with the complete current run, not the filtered view.
        foreach (var row in rows)
        {
            if (row.RevitElementIdNumber is not { } id || !ids.Contains(id)) continue;
            matches.Add(row);
            missingIds.Remove(id);
        }
        var removedFilters = columnFilters.Where(filter => matches.Any(row => !filter.Value.Contains(FilterValue(row, filter.Key))))
            .Select(filter => filter.Key).ToArray();
        foreach (var column in removedFilters) columnFilters.Remove(column);

        var idSort = new SortDescription(nameof(RunRow.RevitElementIdNumber), ListSortDirection.Ascending);
        if (matches.Count > 0 && !rowsView.SortDescriptions.SequenceEqual([idSort]))
            ApplySorts([idSort]); // Refreshes the view, including any removed filters.
        else if (removedFilters.Length > 0)
            rowsView.Refresh();
        if (removedFilters.Length > 0)
        {
            cellMenu.IsOpen = false;
            UpdateFilterMarkers();
            RefreshFinancialTotals();
        }

        // Grid.Items enumerates the displayed group order, not a global ID order across groups.
        var visibleMatches = grid.Items.Cast<RunRow>().Where(matches.Contains).ToArray();
        grid.ReplaceSelectedRows(visibleMatches);
        if (visibleMatches.Length > 0) grid.ScrollIntoView(visibleMatches[0]);
        SetMissingSelectionIds(missingIds.Order().ToArray());
        ShowStatus($"{visibleMatches.Length} Tabellenzeile(n) markiert. {missingIds.Count} Revit-Element(e) ohne Datensatz im aktuellen Mengenlauf."
            + (removedFilters.Length == 0 ? "" : $" Tabellenfilter zurückgesetzt, damit alle passenden Zeilen sichtbar sind: {string.Join(", ", removedFilters.Select(column => column.Header))}."));
    }

    internal void SetComputedElementIds(IReadOnlyCollection<long> elementIds)
    {
        computedElementIds = elementIds.ToHashSet();
        var changed = false;
        foreach (var row in rows)
        {
            var value = row.RevitElementIdNumber is { } id && computedElementIds.Contains(id);
            changed |= row.IsComputed != value;
            row.SetComputed(value);
        }
        if (!changed) return;
        QueueColumnSearch();
        var filtered = columnFilters.Keys.Any(column => column.SortMemberPath == nameof(RunRow.IsComputed));
        if (filtered || rowsView.SortDescriptions.Any(sort => sort.PropertyName == nameof(RunRow.IsComputed)))
        {
            var selection = grid.SelectedItems.OfType<RunRow>().ToHashSet();
            rowsView.Refresh();
            grid.ReplaceSelectedRows(rowsView.Cast<RunRow>().Where(selection.Contains));
            if (filtered) UpdateFilterStatus();
        }
    }

    internal bool IsComputedElementId(long id) => computedElementIds.Contains(id);

    private RunRow[] SnapshotComputedTargets(RunRow clicked) => grid.SelectedItems.Contains(clicked)
        ? grid.SelectedItems.OfType<RunRow>().ToArray() : [clicked];

    private void ApplyComputed(IEnumerable<RunRow> targets, bool computed)
    {
        if (presentationClosed || CurrentRun == null || postSetComputed == null) return;
        var ids = targets.Select(row => (Id: row.RevitElementIdNumber, Text: row.RevitElementId))
            .Where(item => item.Id.HasValue && item.Id.Value > 0 && IsCanonicalPositiveElementId(item.Text))
            .DistinctBy(item => item.Id).Select(item => item.Text).ToArray();
        if (ids.Length == 0) { ShowStatus("Die Datensätze enthalten keine gültigen Revit-ElementIDs."); return; }
        postSetComputed(ids, computed, true);
    }

    private static bool IsCanonicalPositiveElementId(string text) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0;

    // Display and snapshot the original ID text; sort and match using the full 64-bit value.
    private static string ColumnKey(string sortProperty) => sortProperty == nameof(RunRow.RevitElementIdNumber)
        ? nameof(RunRow.RevitElementId) : sortProperty;

    private static bool IsPriceColumn(string property) => property is nameof(RunRow.UnitPrice) or nameof(RunRow.LinePrice);

    private static decimal RoundPrice(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private static string FormatNumber(decimal value, string property, CultureInfo culture) => IsPriceColumn(property)
        ? value.ToString(PriceFormat, PriceCulture) : value.ToString(ResultFormat, culture);

    private DataGridTextColumn AddColumn(string header, string property, double width, bool mandatory = false)
    {
        DataGridTextColumn column = mandatory ? new MandatoryColumn() : new DataGridTextColumn();
        column.Header = header;
        column.SortMemberPath = property == nameof(RunRow.RevitElementId) ? nameof(RunRow.RevitElementIdNumber) : property;
        column.Binding = new Binding(property switch
        {
            nameof(RunRow.UnitPrice) => nameof(RunRow.UnitPriceText),
            nameof(RunRow.LinePrice) => nameof(RunRow.LinePriceText),
            _ => property
        })
        {
            Mode = BindingMode.OneWay,
            StringFormat = property == nameof(RunRow.Result) ? ResultFormat : null
        };
        var cellText = new Style(typeof(TextBlock), DataGridTextColumn.DefaultElementStyle);
        cellText.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
        if (IsPriceColumn(property)) cellText.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
        column.ElementStyle = cellText;
        column.Width = new DataGridLength(width);
        if (mandatory) column.MinWidth = Math.Min(width, 100);
        column.CanUserReorder = true;
        grid.Columns.Add(column);
        return column;
    }

    private sealed class MandatoryColumn : DataGridTextColumn
    {
        static MandatoryColumn() => VisibilityProperty.OverrideMetadata(typeof(MandatoryColumn),
            new FrameworkPropertyMetadata(Visibility.Visible, null, (_, _) => Visibility.Visible));
    }

    private sealed class QuantityGrid : DataGrid
    {
        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            // Arrow-key navigation focuses the cell, not its checkbox. A focused checkbox
            // already handles Space through ButtonBase; leave that path untouched.
            if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None
                && e.OriginalSource is DataGridCell { Content: ComputedCheckBox { IsEnabled: true } check })
            {
                e.Handled = true;
                if (!e.IsRepeat) check.ToggleFromCell();
                return;
            }
            base.OnPreviewKeyDown(e);
        }

        internal void ReplaceSelectedRows(IEnumerable<RunRow> selected)
        {
            BeginUpdateSelectedItems();
            try
            {
                SelectedItems.Clear();
                foreach (var row in selected) SelectedItems.Add(row);
            }
            finally { EndUpdateSelectedItems(); }
        }
    }

    private sealed class ComputedColumn(Func<RunRow, RunRow[]> snapshot, Action<IEnumerable<RunRow>, bool> request,
        bool canEdit) : DataGridCheckBoxColumn
    {
        protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
        {
            var check = new ComputedCheckBox(snapshot, request)
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = ComputedHelp
            };
            check.SetResourceReference(StyleProperty, "Ui.CheckBox");
            AutomationProperties.SetName(check, "geprüft");
            AutomationProperties.SetHelpText(check, ComputedHelp);
            ToolTipService.SetShowOnDisabled(check, true);
            check.SetBinding(ToggleButton.IsCheckedProperty, Binding);
            if (canEdit) check.SetBinding(IsEnabledProperty, new Binding(nameof(RunRow.HasValidElementId)) { Mode = BindingMode.OneWay });
            else check.IsEnabled = false;
            return check;
        }

        protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem) => GenerateElement(cell, dataItem);
    }

    private sealed class ComputedCheckBox(Func<RunRow, RunRow[]> snapshot, Action<IEnumerable<RunRow>, bool> request) : CheckBox
    {
        private (RunRow Row, RunRow[] Targets)? mouseDown;
        private bool releasingMouse;

        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            // Snapshot before ButtonBase moves focus and before the DataGrid changes selection.
            mouseDown = DataContext is RunRow row ? (row, snapshot(row)) : null;
            base.OnPreviewMouseLeftButtonDown(e);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            releasingMouse = true;
            try { base.OnMouseLeftButtonUp(e); }
            finally { releasingMouse = false; mouseDown = null; }
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            if (!releasingMouse) mouseDown = null;
        }

        internal void ToggleFromCell() => OnToggle();

        protected override void OnToggle()
        {
            if (!IsEnabled || !IsLoaded || DataContext is not RunRow row) return;
            // Mouse release from a recycled row must never act on the replacement row.
            if (releasingMouse)
            {
                if (mouseDown is { } down && ReferenceEquals(down.Row, row)) request(down.Targets, !row.IsComputed);
            }
            else request(snapshot(row), !row.IsComputed);
            // Do not call base: only host readback changes IsChecked, even on rejected writes.
        }
    }

    private static Button Button(string text, Action click)
    {
        var button = new Button { Content = text, MinHeight = 30, Margin = new Thickness(0, 0, 3, 0), Padding = new Thickness(3, 2, 3, 2) };
        button.Click += (_, _) => { if (button.IsEnabled) click(); };
        return button;
    }

    private static Button ActionMenuButton(string text, params (string Caption, Action? Invoke)[] actions)
    {
        var menu = new ContextMenu { Placement = PlacementMode.Bottom };
        ScrollViewer.SetVerticalScrollBarVisibility(menu, ScrollBarVisibility.Hidden);
        Button button = null!;
        button = Button(text + " ▾", () => { menu.PlacementTarget = button; menu.IsOpen = true; });
        foreach (var (caption, invoke) in actions)
        {
            var item = new MenuItem { Header = caption, IsEnabled = invoke != null };
            if (invoke is { } action) item.Click += (_, _) => { if (button.IsEnabled && item.IsEnabled) action(); };
            menu.Items.Add(item);
        }
        button.ContextMenu = menu;
        menu.PlacementTarget = button;
        return button;
    }

    private static Border ToolbarDivider()
    {
        var divider = new Border { Width = 1, Margin = new Thickness(3, 5, 7, 5), Focusable = false };
        divider.SetResourceReference(Border.BackgroundProperty, "Brush.Border");
        return divider;
    }

    private sealed record GroupingChoice(string DisplayName, GroupingParameterOption? Option, string GroupingProperty);

    private sealed class RunRow(AvaQuantityRecord record, decimal? unitPrice, bool isComputed) : INotifyPropertyChanged
    {
        internal AvaQuantityRecord Record => record;
        private GroupingChoice? selectedGrouping;
        private bool computed = isComputed;
        private bool searchMatch;
        private readonly decimal? linePrice = GetLinePrice(record.Result, unitPrice);
        public event PropertyChangedEventHandler? PropertyChanged;
        public void SetGrouping(GroupingChoice? choice)
        {
            selectedGrouping = choice;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GroupingValue)));
        }
        public void SetComputed(bool value)
        {
            if (computed == value) return;
            computed = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsComputed)));
        }
        public bool IsSearchMatch => searchMatch;
        public void SetSearchMatch(bool value)
        {
            if (searchMatch == value) return;
            searchMatch = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSearchMatch)));
        }

        public string DisplayedSearchText(string key, CultureInfo culture) => key switch
        {
            nameof(UnitPrice) => UnitPriceText,
            nameof(LinePrice) => LinePriceText,
            nameof(Result) => FormatNumber(Result, key, culture),
            nameof(IsComputed) => IsComputed ? "Ja" : "Nein",
            _ => Cell(key) as string ?? ""
        };

        public string Ordinal => record.Ordinal;
        public bool MissingPrice => !unitPrice.HasValue;
        public decimal? UnitPrice => unitPrice is { } price ? RoundPrice(price) : null;
        public decimal? LinePrice => linePrice;
        // Presentation only; sorting, filtering and export still use the nullable decimal amounts.
        public string UnitPriceText => UnitPrice is { } price
            ? price.ToString(PriceFormat, PriceCulture) + (string.IsNullOrWhiteSpace(Unit) ? " €" : " €/" + Unit) : "";
        public string LinePriceText => LinePrice is { } price ? price.ToString(PriceFormat, PriceCulture) + " €" : "";
        public bool IsComputed => computed;
        public string Kurztext => record.Kurztext;
        public string Unit => record.Unit;
        public string RevitElementId => record.RevitElementId;
        public long? RevitElementIdNumber => long.TryParse(record.RevitElementId, NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out var id) ? id : null;
        public bool HasValidElementId => IsCanonicalPositiveElementId(RevitElementId);
        public string FormulaWithParameters => AvaQuantityDisplay.FormulaWithParameters(record.FormulaWithParameters);
        public string FormulaWithValues => AvaQuantityDisplay.FormulaWithValues(record.FormulaWithValues);

        public string GroupingValue => selectedGrouping?.GroupingProperty switch
        {
            nameof(Ordinal) => Ordinal,
            nameof(FamilyAndType) => FamilyAndType,
            nameof(GroupingValue) => record.GroupingValues.TryGetValue(selectedGrouping.DisplayName, out var value) ? value
                : selectedGrouping.DisplayName == record.GroupingParameter ? record.GroupingValue : "",
            _ => ""
        };
        public string FamilyAndType => record.FamilyName + " — " + record.TypeName;
        public string FamilyName => record.FamilyName;
        public string TypeName => record.TypeName;
        public string? Bgk => record.Bgk;
        public string? BgkTypeNumber => record.BgkTypeNumber;
        public string? BgkTypeDescription => record.BgkTypeDescription;
        public decimal Result => AvaQuantityDisplay.Round(record.Result);
        public object? Cell(string key) => key switch
        {
            nameof(Ordinal) => Ordinal,
            nameof(Kurztext) => Kurztext,
            nameof(Unit) => Unit,
            nameof(RevitElementId) => RevitElementId,
            nameof(FormulaWithParameters) => FormulaWithParameters,
            nameof(FormulaWithValues) => FormulaWithValues,
            nameof(GroupingValue) => GroupingValue,
            nameof(FamilyName) => FamilyName,
            nameof(TypeName) => TypeName,
            nameof(Bgk) => Bgk,
            nameof(BgkTypeNumber) => BgkTypeNumber,
            nameof(BgkTypeDescription) => BgkTypeDescription,
            nameof(Result) => Result,
            nameof(UnitPrice) => UnitPrice,
            nameof(LinePrice) => LinePrice,
            nameof(IsComputed) => IsComputed,
            _ => throw new InvalidOperationException("Unbekannte Mengenermittlungsspalte: " + key)
        };

        private static decimal? GetLinePrice(decimal quantity, decimal? price)
        {
            if (!price.HasValue) return null;
            try { return RoundPrice(quantity * price.Value); }
            catch (OverflowException) { return null; }
        }
    }
}

internal sealed class AvaQuantityAttemptReportWindow : Window
{
    private readonly TextBlock summary;
    private readonly TextBox details;
    private Action saveReport;

    internal AvaQuantityAttemptReportWindow(string summaryText, string reportText, Action save)
    {
        BIMassist.UI.Services.ThemeService.Apply(this);
        Title = "Mengenermittlung – Ergebnisbericht";
        Width = 1040;
        Height = 720;
        MinWidth = 720;
        MinHeight = 420;
        ShowInTaskbar = false;
        saveReport = save ?? throw new ArgumentNullException(nameof(save));

        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        summary = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        root.Children.Add(summary);
        details = new TextBox
        {
            Name = "AttemptReportDetails",
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            Padding = new Thickness(8)
        };
        Grid.SetRow(details, 1);
        root.Children.Add(details);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var saveButton = new Button { Content = "Bericht als Datei speichern …", MinWidth = 190, MinHeight = 32, Margin = new Thickness(0, 0, 8, 0) };
        saveButton.Click += (_, _) => saveReport();
        actions.Children.Add(saveButton);
        var close = new Button { Content = "Schließen", MinWidth = 100, MinHeight = 32, IsCancel = true };
        close.Click += (_, _) => Close();
        actions.Children.Add(close);
        Grid.SetRow(actions, 2);
        root.Children.Add(actions);
        Content = root;
        UpdateReport(summaryText, reportText, saveReport);
    }

    internal void UpdateReport(string summaryText, string reportText, Action save)
    {
        summary.Text = summaryText;
        details.Text = reportText;
        details.ScrollToHome();
        saveReport = save ?? throw new ArgumentNullException(nameof(save));
    }
}
