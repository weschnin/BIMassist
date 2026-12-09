using System.Windows;
using BIMassist.Ava.Core;
using W = System.Windows.Controls;

namespace BIMassist.Ava.Views;

internal sealed record LvSupplementTitleChoice(LvTitleAnchor Title, string Label);

internal sealed class LvSupplementEditorWindow : Window
{
    internal LvSupplementEditorWindow(LvSupplement draft, bool create, IReadOnlyList<LvSupplementTitleChoice> targets,
        Action<LvSupplement> validate)
    {
        BIMassist.UI.Services.ThemeService.Apply(this);
        Title = create ? "LV-Position hinzufügen" : "LV-Position bearbeiten";
        Width = 660; Height = 580; MinWidth = 480; MinHeight = 390;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this, new NameScope());
        var root = new W.DockPanel { Margin = new Thickness(14) };
        var buttons = new W.WrapPanel(); W.DockPanel.SetDock(buttons, W.Dock.Bottom); root.Children.Add(buttons);
        var error = EditorUi.Text(""); error.SetResourceReference(W.TextBlock.ForegroundProperty, "Brush.Error");
        W.DockPanel.SetDock(error, W.Dock.Bottom); root.Children.Add(error);
        var fields = new W.StackPanel(); W.DockPanel.SetDock(fields, W.Dock.Top); root.Children.Add(fields);
        W.TextBox Input(string name, string text)
        {
            var box = EditorUi.Input(text); box.Name = name; RegisterName(name, box); return box;
        }
        var number = Input("LvSupplementNumber", draft.Number);
        var text = Input("LvSupplementText", draft.Text);
        var unit = Input("LvSupplementUnit", draft.Unit);
        var price = Input("LvSupplementPrice", draft.UnitPrice?.ToString("0.###", System.Globalization.CultureInfo.GetCultureInfo("de-DE")) ?? "");
        unit.IsReadOnly = !create;
        var description = Input("LvSupplementDescription", draft.Description);
        description.AcceptsReturn = true; description.TextWrapping = TextWrapping.Wrap;
        description.VerticalScrollBarVisibility = W.ScrollBarVisibility.Auto;
        var selection = new W.ComboBox { ItemsSource = targets, DisplayMemberPath = nameof(LvSupplementTitleChoice.Label),
            Margin = new Thickness(0, 0, 0, 8), MinHeight = 29 };
        if (draft.IsUnresolved)
        {
            fields.Children.Add(EditorUi.Text("Nicht eingeordnet. Ohne Auswahl eines neuen Titels bleiben die bisherigen Angaben und Zuordnungen erhalten."));
            if (targets.Count > 0) EditorUi.Field(fields, "Neu einordnen unter (optional)", selection);
        }
        var prefix = EditorUi.Text(""); fields.Children.Add(prefix);
        void UpdatePrefix()
        {
            var target = (selection.SelectedItem as LvSupplementTitleChoice)?.Title ?? draft.Title;
            prefix.Text = target.NumberParts.Count == 0 ? "OZ ohne Titelpräfix" : "Titelpräfix der OZ: " + string.Join(".", target.NumberParts) + ".";
        }
        selection.SelectionChanged += (_, _) => UpdatePrefix(); UpdatePrefix();
        EditorUi.Field(fields, "OZ (Positionsnummer, optional mit Index, z. B. 0020.A)", number);
        EditorUi.Field(fields, "Kurztext", text);
        EditorUi.Field(fields, "Einheit", unit);
        EditorUi.Field(fields, "Einheitspreis (€/Einheit; leer = fehlend, 0 = Nullpreis)", price);
        var longLabel = EditorUi.Text("Langtext"); W.DockPanel.SetDock(longLabel, W.Dock.Top); root.Children.Add(longLabel);
        root.Children.Add(description);
        var accept = EditorUi.Button("Position übernehmen", () =>
        {
            try
            {
                var current = draft with { Number = number.Text.Trim(), Text = text.Text.Trim(), Unit = create ? unit.Text.Trim() : draft.Unit,
                    Description = description.Text, UnitPrice = AvaPricing.ParseUnitPrice(price.Text) };
                if (selection.SelectedItem is LvSupplementTitleChoice target)
                    current = current with { Title = target.Title, AfterSourceItemId = "", IsUnresolved = false };
                validate(current);
                Result = current; Close();
            }
            catch (Exception ex) when (EditorUi.IsInputError(ex)) { error.Text = ex.Message; }
        });
        accept.IsDefault = true; buttons.Children.Add(accept);
        var cancel = EditorUi.Button("Abbrechen", Close); cancel.IsCancel = true; buttons.Children.Add(cancel);
        Content = root;
        Loaded += (_, _) => number.Focus();
    }

    internal LvSupplement? Result { get; private set; }
}

internal sealed class LvProjectTitleEditorWindow : Window
{
    internal LvProjectTitleEditorWindow(LvProjectTitle draft, bool create, IReadOnlyList<LvProjectTitlePlacement> placements,
        Action<LvProjectTitle> validate)
    {
        BIMassist.UI.Services.ThemeService.Apply(this);
        Title = create ? "LV-Titel hinzufügen" : "LV-Titel bearbeiten";
        Width = 530; SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this, new NameScope());
        var fields = new W.StackPanel { Margin = new Thickness(14) };
        W.ComboBox? selection = null;
        if (placements.Count > 1)
        {
            selection = new W.ComboBox { Name = "LvTitlePlacement", ItemsSource = placements,
                DisplayMemberPath = nameof(LvProjectTitlePlacement.Label), Margin = new Thickness(0, 0, 0, 8), MinHeight = 29 };
            RegisterName(selection.Name, selection);
            EditorUi.Field(fields, "Einordnung", selection);
        }
        else if (placements.SingleOrDefault() is { } target) fields.Children.Add(EditorUi.Text(target.Label));
        if (draft.IsUnresolved) fields.Children.Add(EditorUi.Text("Nicht eingeordnet. Ohne gültigen Eltern-Titel bleibt die Teil-OZ unverändert."));
        var prefix = EditorUi.Text(""); fields.Children.Add(prefix);
        void UpdatePrefix()
        {
            var parent = (selection?.SelectedItem as LvProjectTitlePlacement)?.Parent ?? (selection == null ? draft.Parent : null);
            prefix.Text = parent == null ? "Bitte wählen Sie die Einordnung."
                : parent.NumberParts.Count == 0 ? "OZ ohne Titelpräfix" : "OZ-Präfix: " + string.Join(".", parent.NumberParts) + ".";
        }
        if (selection != null) selection.SelectionChanged += (_, _) => UpdatePrefix();
        UpdatePrefix();
        var number = EditorUi.Input(draft.Number); number.Name = "LvTitleNumber"; RegisterName(number.Name, number);
        number.IsReadOnly = draft.IsUnresolved;
        var text = EditorUi.Input(draft.Text); text.Name = "LvTitleText"; RegisterName(text.Name, text);
        EditorUi.Field(fields, "Teil-OZ des Titels", number);
        EditorUi.Field(fields, "Kurztext", text);
        var error = EditorUi.Text(""); error.SetResourceReference(W.TextBlock.ForegroundProperty, "Brush.Error"); fields.Children.Add(error);
        var buttons = new W.WrapPanel(); fields.Children.Add(buttons);
        var accept = EditorUi.Button("Titel übernehmen", () =>
        {
            var placement = selection?.SelectedItem as LvProjectTitlePlacement;
            if (selection != null && placement == null) { error.Text = "Bitte wählen Sie die Einordnung des Titels."; return; }
            var value = draft with { Parent = placement?.Parent ?? draft.Parent,
                Number = draft.IsUnresolved ? draft.Number : number.Text.Trim(), Text = text.Text.Trim() };
            try
            {
                validate(value);
                Result = value;
                Close();
            }
            catch (Exception ex) when (EditorUi.IsInputError(ex)) { error.Text = ex.Message; }
        });
        accept.Name = "LvTitleAccept"; RegisterName(accept.Name, accept);
        accept.IsDefault = true; buttons.Children.Add(accept);
        buttons.Children.Add(EditorUi.Button("Abbrechen", Close));
        Content = fields;
        Loaded += (_, _) => { if (selection != null) selection.Focus(); else if (draft.IsUnresolved) text.Focus(); else number.Focus(); };
    }

    internal LvProjectTitle? Result { get; private set; }
}
