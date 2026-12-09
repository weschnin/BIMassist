using System.Windows;
using BIMassist.Ava.Core;
using W = System.Windows.Controls;

namespace BIMassist.Ava.Views;

/// <summary>Separate read-only details, optionally with a price overlay editor.</summary>
internal sealed class LvPositionDetailsWindow : Window
{
    internal LvPositionDetailsWindow(Catalog<LvEntry> catalog, LvEntry entry, Action<decimal?>? savePrice = null)
    {
        BIMassist.UI.Services.ThemeService.Apply(this);
        Title = (savePrice == null ? "LV-Langtext – " : "Einheitspreis bearbeiten – ") + LvPositionDisplay.Heading(entry);
        Width = 780; Height = 600; MinWidth = 480; MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new W.DockPanel { Margin = new Thickness(14) };
        if (savePrice == null)
        {
            var close = EditorUi.Button("Schließen", Close);
            W.DockPanel.SetDock(close, W.Dock.Bottom); root.Children.Add(close);
        }
        else
        {
            NameScope.SetNameScope(this, new NameScope());
            var fields = new W.StackPanel();
            W.DockPanel.SetDock(fields, W.Dock.Bottom); root.Children.Add(fields);
            var price = EditorUi.Input(entry.UnitPrice?.ToString("0.###", System.Globalization.CultureInfo.GetCultureInfo("de-DE")) ?? "");
            price.Name = "LvMasterPrice"; RegisterName(price.Name, price);
            EditorUi.Field(fields, "Einheitspreis (€ / " + entry.Unit + ")", price);
            fields.Children.Add(EditorUi.Text("Leer = Preis aus Stamm-LV. 0 = Nullpreis. Die Quelldatei bleibt unverändert."));
            var error = EditorUi.Text(""); error.SetResourceReference(W.TextBlock.ForegroundProperty, "Brush.Error");
            fields.Children.Add(error);
            var buttons = new W.WrapPanel(); fields.Children.Add(buttons);
            var accept = EditorUi.Button("Einheitspreis übernehmen", () =>
            {
                try { savePrice(AvaPricing.ParseUnitPrice(price.Text)); DialogResult = true; }
                catch (Exception ex) when (EditorUi.IsInputError(ex)) { error.Text = ex.Message; }
            });
            accept.IsDefault = true; buttons.Children.Add(accept);
            var cancel = EditorUi.Button("Abbrechen", Close); cancel.IsCancel = true; buttons.Children.Add(cancel);
            Loaded += (_, _) => { price.Focus(); price.SelectAll(); };
        }
        root.Children.Add(new W.TextBox
        {
            Text = LvPositionDisplay.Details(catalog, entry), IsReadOnly = true,
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = W.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = W.ScrollBarVisibility.Auto
        });
        Content = root;
    }
}