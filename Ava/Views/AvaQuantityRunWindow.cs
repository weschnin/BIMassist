using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Brushes = System.Windows.Media.Brushes;
using SystemColors = System.Windows.SystemColors;
using BIMassist.Ava.Core;

namespace BIMassist.Ava.Views;

internal sealed class AvaQuantityRunWindow : Window
{
    private static TextBlock ThemedText(TextBlock text, string brush)
    {
        text.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return text;
    }


    private const string ResultFormat = "0.###";
    private readonly ObservableCollection<RunRow> rows = [];
    private readonly ICollectionView rowsView;
    private readonly Action<IReadOnlyList<string>, bool> postSelection;
    private readonly Action postX31;
    private readonly Action postX82;
    private readonly Action<GroupingParameterOption?> postGrouping;
    private readonly Action<bool> postRecalculate;
    private readonly TextBlock status;
    private readonly TextBlock financialTotals;
    private readonly QuantityGrid grid;
    private readonly DataGridTextColumn descriptionColumn;
    private readonly ContextMenu cellMenu = new();
    private readonly Dictionary<DataGridColumn, HashSet<object>> columnFilters = [];
    private readonly Style filteredHeaderStyle;
    private readonly Button clearFiltersButton;
    private readonly ComboBox groupingSelector;
    private readonly TextBlock runHeading;
    private readonly IReadOnlyList<GroupingParameterOption> groupingOptions;
    private bool initializingGrouping;
    private readonly bool actionsEnabled;

    private readonly Action<AvaQuantityViewSettings>? postSettings;
    private readonly CheckBox visibleOnly;
    private readonly string? initialGrouping;
    private bool suppressSettings = true;
    private bool hasRun;
    private DispatcherOperation? repairColumnOrder;
    private readonly List<(DependencyPropertyDescriptor Descriptor, DataGridColumn Column, EventHandler Handler)> columnObservers = [];

    internal AvaQuantityRunWindow(AvaQuantityRun run, IReadOnlyList<GroupingParameterOption> groupingOptions,
        Action<IReadOnlyList<string>, bool> postSelection, Action postX31, Action postX82,
        Action<GroupingParameterOption?> postGrouping, Action<bool> postRecalculate, bool actionsEnabled = true,
        bool selectionActionsEnabled = true, bool x31ExportEnabled = false, bool x82ExportEnabled = false,
        AvaQuantityViewSettings? settings = null, Action<AvaQuantityViewSettings>? postSettings = null,
        Action<bool>? postMissing = null, Action<AvaQuantityTable>? postExcel = null,
        Action? openX31Viewer = null, Action? openX82Viewer = null, Action? openTemplate = null,
        Action? postReadSelection = null)
    {
        BIMassist.UI.Services.ThemeService.Apply(this);
        this.actionsEnabled = actionsEnabled;
        this.postSettings = postSettings;
        initialGrouping = settings?.Grouping;
        this.groupingOptions = groupingOptions;

        this.postSelection = postSelection ?? throw new ArgumentNullException(nameof(postSelection));
        this.postX31 = postX31 ?? throw new ArgumentNullException(nameof(postX31));
        this.postX82 = postX82 ?? throw new ArgumentNullException(nameof(postX82));
        this.postGrouping = postGrouping ?? throw new ArgumentNullException(nameof(postGrouping));
        this.postRecalculate = postRecalculate ?? throw new ArgumentNullException(nameof(postRecalculate));
        Title = "Mengenermittlung";
        Width = 1560;
        Height = 760;
        MinWidth = 1180;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var layout = new Grid { Margin = new Thickness(12) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        heading.Children.Add(new TextBlock { Text = "Mengenermittlung", FontSize = 18, FontWeight = FontWeights.SemiBold });
        runHeading = ThemedText(new TextBlock
        {
            TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = run.ProjectPath,
            Margin = new Thickness(0, 3, 0, 0)
        }, "Brush.TextSecondary");
        heading.Children.Add(runHeading);
        const string missingExplanation = "Fehlende Elemente: Kandidaten in der aktiven Ansicht, die im aktuellen Lauf nicht enthalten sind (nicht zwingend sichtbar).";
        heading.Children.Add(ThemedText(new TextBlock { Text = missingExplanation, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0) }, "Brush.TextSecondary"));
        Grid.SetRow(heading, 0);
        layout.Children.Add(heading);

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        toolbar.Children.Add(new TextBlock { Text = "Gruppierung:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        groupingSelector = new ComboBox { Width = 160, MinHeight = 28, Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center, DisplayMemberPath = "DisplayName" };
        groupingSelector.SetBinding(ToolTipProperty, new Binding("SelectedItem.DisplayName") { Source = groupingSelector });

        groupingSelector.SelectionChanged += (_, _) =>
        {
            if (!initializingGrouping && groupingSelector.SelectedItem is GroupingChoice choice)
            {
                ApplyGrouping(choice);
                this.postGrouping(choice.Option);
                SettingsChanged();
            }
        };
        toolbar.Children.Add(groupingSelector);

        visibleOnly = new CheckBox { Content = "Nur sichtbare Elemente", VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Bei der Neuberechnung nur sichtbare Elemente der aktiven Ansicht berücksichtigen.",
            Margin = new Thickness(0, 0, 8, 0), IsThreeState = false, IsChecked = run.VisibleOnly };

        var recalculateButton = Button("Neu berechnen", () => this.postRecalculate(visibleOnly.IsChecked == true), 100);
        var selectButton = Button("Selektieren", () => ApplySelection(false), 80);
        var isolateButton = Button("Isolieren", () => ApplySelection(true), 70);
        var markSelectionButton = Button("Revit-Auswahl markieren", () => postReadSelection?.Invoke(), 150);
        markSelectionButton.IsEnabled = selectionActionsEnabled && postReadSelection != null;
        markSelectionButton.ToolTip = "Markiert alle passenden, nicht ausgefilterten Zeilen. Die Revit-Auswahl und -Ansicht bleiben unverändert.";
        var x31Button = Button("X31 exportieren", this.postX31, 120);
        x31Button.ToolTip = "Die X31-Bemerkung enthält die unveränderte Revit-ElementID (maximal neun Ziffern).";
        var x82Button = Button("X82 exportieren", this.postX82, 120);
        x82Button.ToolTip = "Ermittelte LV-Positionen und Mengen als X82 ohne eingebettetes Aufmaß exportieren.";
        var selectMissing = Button("Fehlende selektieren", () => postMissing?.Invoke(false), 120);
        var isolateMissing = Button("Fehlende isolieren", () => postMissing?.Invoke(true), 110);
        selectMissing.ToolTip = missingExplanation;
        isolateMissing.ToolTip = missingExplanation;
        selectMissing.IsEnabled = selectionActionsEnabled && postMissing != null;
        isolateMissing.IsEnabled = selectionActionsEnabled && postMissing != null;
        toolbar.Children.Add(visibleOnly);
        toolbar.Children.Add(recalculateButton);
        toolbar.Children.Add(selectButton);
        toolbar.Children.Add(isolateButton);
        toolbar.Children.Add(markSelectionButton);
        toolbar.Children.Add(selectMissing);
        toolbar.Children.Add(isolateMissing);
        clearFiltersButton = Button("Filter zurücksetzen", ClearFilters, 120);
        clearFiltersButton.IsEnabled = false;
        var files = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        files.Children.Add(clearFiltersButton);
        files.Children.Add(ToolbarLabel("Exportieren:"));
        files.Children.Add(x31Button);
        files.Children.Add(x82Button);
        var excelButton = Button("Excel exportieren", () =>
        {
            var table = CaptureTable();
            if (table.Columns.Count == 0) { ShowStatus("Keine sichtbaren Spalten für den Excel-Export. Spaltenauswahl per Rechtsklick in die Tabelle öffnen."); return; }
            if (table.Rows.Count == 0) { ShowStatus("Keine Datensätze für den Excel-Export vorhanden."); return; }
            postExcel?.Invoke(table);
        }, 120);
        excelButton.IsEnabled = postExcel != null;
        files.Children.Add(excelButton);
        if (!actionsEnabled)
        {
            recalculateButton.IsEnabled = false;
            x31Button.IsEnabled = x31ExportEnabled;
            x82Button.IsEnabled = x82ExportEnabled;
            visibleOnly.IsEnabled = false;
            toolbar.ToolTip = "Neuberechnung wird in dieser Prüfansicht noch nicht angeboten.";
        }
        if (!selectionActionsEnabled)
        {
            selectButton.IsEnabled = false;
            isolateButton.IsEnabled = false;
        }
        Grid.SetRow(toolbar, 1);
        layout.Children.Add(toolbar);
        files.Children.Add(ToolbarLabel("Öffnen:"));
        var x31Viewer = Button("X31 Viewer", () => openX31Viewer?.Invoke(), 90);
        var x82Viewer = Button("X82 Viewer", () => openX82Viewer?.Invoke(), 90);
        x31Viewer.IsEnabled = openX31Viewer != null;
        x82Viewer.IsEnabled = openX82Viewer != null;
        x31Viewer.ToolTip = "X31-Datei ohne Modellprüfung öffnen; keine Zeilenauswahl erforderlich.";
        x82Viewer.ToolTip = "X82-Datei im bestehenden LV-Viewer öffnen; keine Zeilenauswahl erforderlich.";
        files.Children.Add(x31Viewer);
        files.Children.Add(x82Viewer);
        if (openTemplate != null)
            files.Children.Add(Button("AVA-Vorlage öffnen", openTemplate, 125));
        Grid.SetRow(files, 2);
        layout.Children.Add(files);

        grid = new QuantityGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            CanUserSortColumns = true,
            CanUserReorderColumns = true,
            CanUserResizeRows = false,
            SelectionMode = DataGridSelectionMode.Extended,
            SelectionUnit = DataGridSelectionUnit.FullRow,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            AlternationCount = 2,
            Margin = new Thickness(0, 0, 0, 8)
        };
        AddColumn("OZ", nameof(RunRow.Ordinal), 100);
        AddColumn("Kurztext", nameof(RunRow.Kurztext), 220);
        AddColumn("Einheit", nameof(RunRow.Unit), 75);
        AddColumn("Revit-ElementID", nameof(RunRow.RevitElementId), 130);
        AddColumn("Formel mit Parametern", nameof(RunRow.FormulaWithParameters), 260);
        AddColumn("Formel mit Werten", nameof(RunRow.FormulaWithValues), 280);
        AddColumn("Ergebnis", nameof(RunRow.Result), 100);
        AddColumn("Gruppierungswert", nameof(RunRow.GroupingValue), 140);
        AddColumn("Familie", nameof(RunRow.FamilyName), 160);
        AddColumn("Revit-Typ", nameof(RunRow.TypeName), 160);
        AddColumn("BGK", nameof(RunRow.Bgk), 100, mandatory: true);
        AddColumn("Typ", nameof(RunRow.BgkTypeNumber), 85, mandatory: true);
        descriptionColumn = AddColumn("Beschreibung", nameof(RunRow.BgkTypeDescription), 120, mandatory: true);
        descriptionColumn.CanUserResize = false;
        var descriptionText = new Style(typeof(TextBlock), DataGridTextColumn.DefaultElementStyle);
        // The spreadsheet/settings formats cap widths; exceptionally long text stays readable by wrapping.
        descriptionText.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
        descriptionColumn.ElementStyle = descriptionText;
        var columnMenu = new ContextMenu();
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
        var pricedRowStyle = new Style(typeof(DataGridRow), (Style)FindResource("Ui.DataGridRow"));
        var missingPriceTrigger = new DataTrigger { Binding = new Binding(nameof(RunRow.MissingPrice)), Value = true };
        missingPriceTrigger.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Brush.Error")));
        pricedRowStyle.Triggers.Add(missingPriceTrigger);
        grid.RowStyle = pricedRowStyle;
        cellMenu.SetResourceReference(StyleProperty, "Ui.ContextMenu");
        columnMenu.SetResourceReference(StyleProperty, "Ui.ContextMenu");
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
        Grid.SetRow(grid, 3);
        layout.Children.Add(grid);

        status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        var footer = new StackPanel();
        financialTotals = new TextBlock { Name = "QuantityFinancialTotals", TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0) };
        footer.Children.Add(financialTotals);
        footer.Children.Add(status);
        Grid.SetRow(footer, 4);
        layout.Children.Add(footer);
        Content = layout;
        SetRun(run);
        RestoreSettings(settings);
        foreach (var column in grid.Columns)
        {
            foreach (var property in new[] { DataGridColumn.WidthProperty, DataGridColumn.VisibilityProperty })
            {
                var descriptor = DependencyPropertyDescriptor.FromProperty(property, typeof(DataGridColumn));
                EventHandler handler = (_, _) => SettingsChanged();
                descriptor.AddValueChanged(column, handler);
                columnObservers.Add((descriptor, column, handler));
            }
        }
        grid.ColumnDisplayIndexChanged += (_, _) => OnColumnOrderChanged();
        ((INotifyCollectionChanged)rowsView.SortDescriptions).CollectionChanged += (_, _) => SettingsChanged();
        visibleOnly.Checked += (_, _) => SettingsChanged();
        visibleOnly.Unchecked += (_, _) => SettingsChanged();
        Closed += (_, _) =>
        {
            cellMenu.IsOpen = false;
            repairColumnOrder?.Abort();
            SettingsChanged();
            foreach (var observer in columnObservers)
                observer.Descriptor.RemoveValueChanged(observer.Column, observer.Handler);
            columnObservers.Clear();
        };
        suppressSettings = false;
    }

    internal int GroupingDescriptionCount => rowsView.GroupDescriptions.Count;
    internal AvaQuantityRun CurrentRun { get; private set; } = null!;

    internal void SetRun(AvaQuantityRun run)
    {
        CurrentRun = run ?? throw new ArgumentNullException(nameof(run));
        var selectedParameter = hasRun ? SelectedGrouping() : initialGrouping
            ?? run.Records.Select(record => record.GroupingParameter).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";
        var previousSuppression = suppressSettings;
        suppressSettings = true;
        initializingGrouping = true;
        try
        {
            cellMenu.IsOpen = false;
            // A recalculated snapshot has a new domain of filter values. Keep layout and sorts, not stale selections.
            columnFilters.Clear();
            UpdateFilterMarkers();
            runHeading.Text = $"Projekt: {run.ProjectTitle}    Letzter Lauf: {run.CreatedUtc.ToLocalTime():g}    Umfang: {run.ScopeDescription}";
            runHeading.ToolTip = run.ProjectPath;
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
            rows.Clear();
            IReadOnlyDictionary<string, LvEntry> pricedEntries = new Dictionary<string, LvEntry>();
            try
            {
                var template = TemplateJson.Deserialize(run.TemplateJson);
                pricedEntries = template.EffectiveLvEntries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
                var summary = AvaPricing.Calculate(template, run.Records.Select(record => (record.LvItemId, record.Unit, record.Result)));
                var culture = CultureInfo.GetCultureInfo("de-DE");
                financialTotals.Text = $"Netto: {summary.Net.ToString("N2", culture)} €    Brutto: "
                    + (summary.Gross is { } gross ? gross.ToString("N2", culture) + " €" : "nicht verfügbar (MwSt im Stamm-LV fehlt)")
                    + (summary.MissingPriceRows > 0 ? $"    Teilsummen ohne {summary.MissingPriceRows} Zeile(n): EP im LV-Katalog über „LV-Position bearbeiten…“ ergänzen und neu berechnen." : "")
                    + "    Grundlage: gesamter Lauf, unabhängig von Tabellenfiltern; MwSt aus Stamm-LV.";
                financialTotals.SetResourceReference(TextBlock.ForegroundProperty,
                    summary.MissingPriceRows > 0 || summary.UnknownVatRows > 0 ? "Brush.Error" : "Brush.TextPrimary");
            }
            catch (Exception ex) when (ex is System.IO.InvalidDataException or ArgumentException or OverflowException)
            {
                financialTotals.Text = "Netto / Brutto nicht verfügbar: " + ex.Message;
                financialTotals.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Error");
            }
            foreach (var record in run.Records)
                rows.Add(new RunRow(record, pricedEntries.TryGetValue(record.LvItemId, out var entry) && entry.Unit == record.Unit ? entry.UnitPrice : null));
            groupingSelector.SelectedItem = options.FirstOrDefault(choice => choice.DisplayName == selectedParameter) ?? options[0];
            ApplyGrouping(groupingSelector.SelectedItem as GroupingChoice);
            FitContentColumns(hasRun ? new[] { descriptionColumn } : grid.Columns.OfType<DataGridTextColumn>());
            hasRun = true;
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

    private void FitContentColumns(IEnumerable<DataGridTextColumn> columns)
    {
        const double maxWidth = 10000; // Width limit shared by the persisted layout and XLSX export.
        var culture = grid.Language.GetEquivalentCulture();
        var font = new Typeface(grid.FontFamily, grid.FontStyle, FontWeights.SemiBold, grid.FontStretch);
        var dpi = VisualTreeHelper.GetDpi(grid).PixelsPerDip;
        var formatting = TextOptions.GetTextFormattingMode(grid);
        foreach (var column in columns)
        {
            double width = 60;
            var texts = rows.Select(row => row.Cell(ColumnKey(column.SortMemberPath)) is { } value
                ? value is decimal number ? number.ToString(ResultFormat, culture) : value.ToString() ?? "" : "")
                .Append(column.Header?.ToString() ?? "").Distinct(StringComparer.Ordinal);
            foreach (var text in texts)
            {
                if (string.IsNullOrEmpty(text)) continue;
                var measured = new FormattedText(text, culture, grid.FlowDirection, font, grid.FontSize, Brushes.Black, null, formatting, dpi);
                // Include header sort/filter chrome and every row, including virtualized rows.
                width = Math.Max(width, Math.Ceiling(measured.WidthIncludingTrailingWhitespace + 40));
                if (width >= maxWidth) break;
            }
            column.Width = new DataGridLength(Math.Min(width, maxWidth));
        }
    }

    internal AvaQuantityViewSettings CaptureSettings() => new()
    {
        Columns = ColumnsInPresentationOrder().Select((column, index) => new AvaQuantityColumnSetting(ColumnKey(column.SortMemberPath), index,
            column.Visibility == Visibility.Visible, DisplayWidth(column))).ToArray(),
        Sorts = rowsView.SortDescriptions.Select(sort => new AvaQuantitySortSetting(ColumnKey(sort.PropertyName),
            sort.Direction == ListSortDirection.Descending)).ToArray(),
        Grouping = SelectedGrouping(),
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

    private IEnumerable<DataGridColumn> ColumnsInPresentationOrder() => grid.Columns
        .Where(column => column is not MandatoryColumn).OrderBy(column => column.DisplayIndex)
        .Concat(grid.Columns.OfType<MandatoryColumn>());

    private void OnColumnOrderChanged()
    {
        if (suppressSettings || repairColumnOrder != null) return;
        // A movable column can be dragged past a non-draggable column. WPF is still
        // updating display indices inside this event; repair and capture once it returns.
        repairColumnOrder = Dispatcher.InvokeAsync(() =>
        {
            try
            {
                if (ColumnsInPresentationOrder().Where((column, index) => column.DisplayIndex != index).Any())
                    foreach (var column in grid.Columns.OfType<MandatoryColumn>())
                        column.DisplayIndex = grid.Columns.Count - 1;
            }
            finally { repairColumnOrder = null; }
            SettingsChanged();
        }, DispatcherPriority.Render);
    }

    private void SettingsChanged()
    {
        if (!suppressSettings) postSettings?.Invoke(CaptureSettings());
    }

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
                decimal number => number.ToString(ResultFormat, culture),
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
            column.HeaderStyle = columnFilters.ContainsKey(column) ? filteredHeaderStyle : null;
        clearFiltersButton.IsEnabled = columnFilters.Count > 0;
    }

    private void UpdateFilterStatus()
    {
        var count = columnFilters.Count == 0 ? $"{rows.Count}" : $"{grid.Items.Count} von {rows.Count}";
        status.Text = $"{count} Mengenermittlungsdatensätze im letzten Lauf. Rechtsklick auf eine Zelle zum Filtern und Sortieren; Rechtsklick auf einen Spaltenkopf zur Spaltenauswahl."
            + (actionsEnabled ? "" : " Neuberechnung ist in dieser Ansicht noch nicht angeboten.");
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
            if (column != descriptionColumn && double.IsFinite(setting.Width) && setting.Width > 0) column.Width = new DataGridLength(setting.Width);
            if (column is not MandatoryColumn) order.Add(column);
        }
        order.AddRange(grid.Columns.Where(column => column is not MandatoryColumn && !restored.Contains(ColumnKey(column.SortMemberPath))));
        order.AddRange(grid.Columns.OfType<MandatoryColumn>());
        for (var index = 0; index < order.Count; index++) order[index].DisplayIndex = index;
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
        if (removedFilter)
        {
            UpdateFilterMarkers();
            UpdateFilterStatus();
        }
    }

    internal void ShowStatus(string message)
    {
        if (Dispatcher.CheckAccess()) status.Text = message;
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            Dispatcher.BeginInvoke(new Action(() => status.Text = message));
    }

    private void ApplySelection(bool isolate)
    {
        var selected = grid.SelectedItems.OfType<RunRow>().Select(row => row.RevitElementId)
            .Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToArray();
        if (selected.Length == 0) { ShowStatus("Keine Zeilen mit Revit-ElementID ausgewählt."); return; }
        postSelection(selected, isolate);
    }

    internal void MarkRevitSelection(IReadOnlyCollection<long> elementIds)
    {
        var ids = elementIds.ToHashSet();
        var matched = new HashSet<long>();
        var matchesInRun = 0;
        foreach (var row in rows)
        {
            if (row.RevitElementIdNumber is not { } id || !ids.Contains(id)) continue;
            matched.Add(id);
            matchesInRun++;
        }
        var visibleMatches = rowsView.Cast<RunRow>()
            .Where(row => row.RevitElementIdNumber is { } id && ids.Contains(id)).ToArray();
        grid.ReplaceSelectedRows(visibleMatches);
        ShowStatus(ids.Count == 0 ? "Keine Elemente in Revit ausgewählt. Die Tabellenmarkierung wurde aufgehoben."
            : $"{visibleMatches.Length} Tabellenzeile(n) markiert. {matchesInRun - visibleMatches.Length} passende Zeile(n) ausgefiltert. "
                + $"{ids.Count - matched.Count} Revit-Element(e) ohne Datensatz.");
    }

    // Display and snapshot the original ID text; sort and match using the full 64-bit value.
    private static string ColumnKey(string sortProperty) => sortProperty == nameof(RunRow.RevitElementIdNumber)
        ? nameof(RunRow.RevitElementId) : sortProperty;

    private DataGridTextColumn AddColumn(string header, string property, double width, bool mandatory = false)
    {
        DataGridTextColumn column = mandatory ? new MandatoryColumn() : new DataGridTextColumn();
        column.Header = header;
        column.SortMemberPath = property == nameof(RunRow.RevitElementId) ? nameof(RunRow.RevitElementIdNumber) : property;
        column.Binding = new Binding(property) { Mode = BindingMode.OneWay, StringFormat = property == nameof(RunRow.Result) ? ResultFormat : null };
        column.Width = new DataGridLength(width);
        if (mandatory) column.MinWidth = Math.Min(width, 100);
        column.CanUserReorder = !mandatory;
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

    private static Button Button(string text, Action click, double width)
    {
        var button = new Button { Content = text, MinWidth = width, MinHeight = 30, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(8, 2, 8, 2) };
        button.Click += (_, _) => click();
        return button;
    }

    private static TextBlock ToolbarLabel(string text) => new()
    {
        Text = text, Margin = new Thickness(8, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center
    };

    private sealed record GroupingChoice(string DisplayName, GroupingParameterOption? Option, string GroupingProperty);

    private sealed class RunRow(AvaQuantityRecord record, decimal? unitPrice) : INotifyPropertyChanged
    {
        private GroupingChoice? selectedGrouping;
        public event PropertyChangedEventHandler? PropertyChanged;
        public void SetGrouping(GroupingChoice? choice)
        {
            selectedGrouping = choice;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GroupingValue)));
        }

        public string Ordinal => record.Ordinal;
        public bool MissingPrice => !unitPrice.HasValue;
        public string Kurztext => record.Kurztext;
        public string Unit => record.Unit;
        public string RevitElementId => record.RevitElementId;
        public long? RevitElementIdNumber => long.TryParse(record.RevitElementId, NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out var id) ? id : null;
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
            _ => throw new InvalidOperationException("Unbekannte Mengenermittlungsspalte: " + key)
        };
    }
}
