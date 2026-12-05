using System.Windows;
using BIMassist.Ava.Core;
using W = System.Windows.Controls;

namespace BIMassist.Ava.Views;

internal sealed record LvSupplementTitleChoice(LvTitleAnchor Title, string Label);

internal sealed class LvSupplementEditorWindow : Window
{
    internal LvSupplementEditorWindow(LvSupplement draft, bool create, IReadOnlyList<LvSupplementTitleChoice> targets,
        Action<LvSupplement> apply)
    {
        BIMassist.UI.Services.ThemeService.Apply(this);
        Title = create ? "Projekt-Ergänzung hinzufügen" : "Projekt-Ergänzung bearbeiten";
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
        var longLabel = EditorUi.Text("Langtext"); W.DockPanel.SetDock(longLabel, W.Dock.Top); root.Children.Add(longLabel);
        root.Children.Add(description);
        var accept = EditorUi.Button("Ergänzung übernehmen", () =>
        {
            var current = draft with { Number = number.Text.Trim(), Text = text.Text.Trim(), Unit = unit.Text.Trim(), Description = description.Text };
            if (selection.SelectedItem is LvSupplementTitleChoice target)
                current = current with { Title = target.Title, AfterSourceItemId = "", IsUnresolved = false };
            try
            {
                apply(current);
                Result = current; DialogResult = true;
            }
            catch (Exception ex) when (EditorUi.IsInputError(ex)) { error.Text = ex.Message; }
        });
        accept.IsDefault = true; buttons.Children.Add(accept);
        var cancel = EditorUi.Button("Abbrechen", () => DialogResult = false); cancel.IsCancel = true; buttons.Children.Add(cancel);
        Content = root;
        Loaded += (_, _) => number.Focus();
    }

    internal LvSupplement? Result { get; private set; }
}

internal sealed class LvProjectTitleEditorWindow : Window
{
    internal LvProjectTitleEditorWindow(LvProjectTitle draft, string parentLabel, Action<LvProjectTitle> apply)
    {
        BIMassist.UI.Services.ThemeService.Apply(this);
        Title = "Projekt-Titel hinzufügen";
        Width = 530; SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this, new NameScope());
        var fields = new W.StackPanel { Margin = new Thickness(14) };
        fields.Children.Add(EditorUi.Text("Unter: " + parentLabel));
        var number = EditorUi.Input(""); number.Name = "LvTitleNumber"; RegisterName(number.Name, number);
        var text = EditorUi.Input(""); text.Name = "LvTitleText"; RegisterName(text.Name, text);
        EditorUi.Field(fields, "Teil-OZ des neuen Titels", number);
        EditorUi.Field(fields, "Kurztext", text);
        var error = EditorUi.Text(""); error.SetResourceReference(W.TextBlock.ForegroundProperty, "Brush.Error"); fields.Children.Add(error);
        var buttons = new W.WrapPanel(); fields.Children.Add(buttons);
        var accept = EditorUi.Button("Titel übernehmen", () =>
        {
            try
            {
                apply(draft with { Number = number.Text.Trim(), Text = text.Text.Trim() });
                DialogResult = true;
            }
            catch (Exception ex) when (EditorUi.IsInputError(ex)) { error.Text = ex.Message; }
        });
        accept.Name = "LvTitleAccept"; RegisterName(accept.Name, accept);
        accept.IsDefault = true; buttons.Children.Add(accept);
        var cancel = EditorUi.Button("Abbrechen", () => DialogResult = false); cancel.IsCancel = true; buttons.Children.Add(cancel);
        Content = fields;
        Loaded += (_, _) => number.Focus();
    }
}
