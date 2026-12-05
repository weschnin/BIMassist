using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Xml.Linq;

/// <summary>Source/geometry gates only; Run does not show windows or call Revit.</summary>
internal static class VectorMigrationSpecs
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly Regex Raster = new(@"\.(png|jpe?g|bmp|gif|ico|tiff?)(?:$|[?#])", RegexOptions.IgnoreCase);
    private static readonly Regex Resource = new(@"^\{(?:Dynamic|Static)Resource\s+(Icon\.[\w.]+)\}$");

    public static void Run()
    {
        var root = RepositoryRoot();
        var views = Directory.GetFiles(Path.Combine(root, "Views"), "*.xaml")
            .ToDictionary(path => Path.GetFileName(path)!, path => XDocument.Load(path), StringComparer.Ordinal);
        var iconsPath = Path.Combine(root, "UI", "DesignSystem", "Icons", "Icons.xaml");
        var icons = XDocument.Load(iconsPath).Root!.Elements(Wpf + "Geometry")
            .ToDictionary(e => (string)e.Attribute(Xaml + "Key")!, e => e.Value, StringComparer.Ordinal);
        foreach (var icon in icons)
            Assert(!Geometry.Parse(icon.Value).IsEmpty(), icon.Key + " is nonempty, valid WPF geometry");

        foreach (var view in views)
        {
            var document = view.Value;
            foreach (var element in document.Descendants())
            {
                foreach (var attribute in element.Attributes().Where(a => !a.IsNamespaceDeclaration))
                {
                    if (Raster.IsMatch(attribute.Value))
                    {
                        // Deliberate native OS/title-bar ImageSource exception, never button content.
                        Assert(view.Key == "Einstellungen.xaml" && element == document.Root &&
                            element.Name == Wpf + "Window" && attribute.Name.LocalName == "Icon" &&
                            attribute.Value == "/BIMassist;component/Resources/settings_32px.png",
                            view.Key + ": raster UI content outside the single native Window.Icon exception");
                    }
                    var match = Resource.Match(attribute.Value);
                    if (match.Success)
                        Assert(icons.ContainsKey(match.Groups[1].Value), view.Key + ": missing " + attribute.Value);
                }
                if (element.Name.LocalName is "Button" or "ToggleButton" or "MenuItem")
                {
                    Assert(!element.Descendants().Any(e => e.Name.LocalName is "Image" or "BitmapImage" or "ImageBrush"),
                        view.Key + ": standard action content must use vectors, not raster images");
                    if (element.Descendants().Any(e => e.Name.LocalName == "VectorIcon") && element.Attribute("Content") == null)
                    {
                        Assert(!string.IsNullOrWhiteSpace((string?)element.Attribute("AutomationProperties.Name")),
                            view.Key + ": icon-only action must have an automation name");
                        Assert(!string.IsNullOrWhiteSpace((string?)element.Attribute("ToolTip")),
                            view.Key + ": icon-only action must retain its tooltip");
                    }
                }
                if (element.Name.LocalName == "VectorIcon")
                {
                    var geometryValues = element.Attributes().Where(a => a.Name.LocalName == "Geometry").Select(a => a.Value)
                        .Concat(element.Descendants(Wpf + "Setter").Where(e => (string?)e.Attribute("Property") == "Geometry")
                            .Select(e => (string?)e.Attribute("Value") ?? "")).ToArray();
                    Assert(geometryValues.Length > 0 && geometryValues.All(v => Resource.IsMatch(v)),
                        view.Key + ": standard action geometry must come from the central icon dictionary");
                }
            }
        }

        var main = views["Hauptfenster.xaml"];
        Assert(main.Descendants(Wpf + "ResourceDictionary").Any(e =>
            (string?)e.Attribute("Source") == "/BIMassist;component/UI/DesignSystem/DesignSystem.xaml"),
            "BGK root preloads its action resources before InitializeComponent returns");
        var kit = XDocument.Load(Path.Combine(root, "UI", "DesignSystem", "DesignSystem.xaml"));
        Assert(kit.Descendants(Wpf + "ResourceDictionary").Any(e => (string?)e.Attribute("Source") == "Icons/Icons.xaml"),
            "production kit includes Icons.xaml, without test-only resource supplementation");

        const string node = "{Binding SelectedNode, UpdateSourceTrigger=PropertyChanged}";
        const string type = "{Binding SelectedItem, ElementName=Typmarkierung, UpdateSourceTrigger=PropertyChanged}";
        foreach (var command in new[] { "AddLabel", "ItemUp", "ItemDown", "ItemCopy", "ItemDelete", "ItemToParent", "ItemToSub", "ExpandCloseNodesCmd", "AddTypenmarkierung" })
            Action(main, command, node);
        foreach (var command in new[] { "CopyTypenmarkierung", "MoveUpTypenmarkierung", "MoveDownTypenmarkierung", "DelTypenmarkierung", "SendValues" })
            Action(main, command, type);
        Action(main, "Generate3DText", "{Binding SelectedItems, ElementName=Typmarkierung}");
        Action(main, "ImportBgkFromReference", null);
        Action(main, "ClearSelectedBgk", null);
        Action(main, "LoadOwnDataFromConfiguredPathCommand", null);
        Action(main, "Einstellungen", null);
        Action(main, "AllSubNodesProtectionCmd", "{Binding SelectedNode}");
        var saves = main.Descendants(Wpf + "Button").Where(e => (string?)e.Attribute("Command") == "{Binding SaveOwnDataCommand}").ToArray();
        Assert(saves.Length == 2 && saves.Select(e => (string?)e.Attribute("CommandParameter")).OrderBy(v => v)
            .SequenceEqual(new[] { "False", "True" }), "Save and Save As remain distinct commands");
        var protection = Named(main, "ProtectedToggleButton");
        Assert((string?)protection.Attribute("IsChecked") == "{Binding SelectedNode.NodeProtection, Mode=OneWay}",
            "protection remains command-owned, not a TwoWay mutation");
        Assert((string?)Named(main, "SelectAllBgkTypes").Attribute("Click") == "SelectAllBgkTypes_Click", "select-all handler");
        Assert((string?)Named(main, "ClearBgkTypes").Attribute("Click") == "ClearBgkTypes_Click", "clear-selection handler");
        var checkbox = Named(main, "SelectBgkType");
        Assert((string?)checkbox.Attribute("PreviewMouseLeftButtonDown") == "SelectBgkType_PreviewMouseLeftButtonDown" &&
            (string?)checkbox.Attribute("PreviewKeyDown") == "SelectBgkType_PreviewKeyDown", "type-selection mouse and keyboard handlers");
        Assert((string?)checkbox.Attribute("IsChecked") == "{Binding IsSelected, RelativeSource={RelativeSource AncestorType={x:Type DataGridRow}}, Mode=OneWay}",
            "type checkbox reflects the DataGrid selection without independent mutation");

        foreach (var pair in new Dictionary<string, string>
        {
            ["ItemCopy"] = "Icon.Copy", ["CopyTypenmarkierung"] = "Icon.Copy",
            ["ItemUp"] = "Icon.ArrowUp", ["MoveUpTypenmarkierung"] = "Icon.ArrowUp",
            ["ItemDown"] = "Icon.ArrowDown", ["MoveDownTypenmarkierung"] = "Icon.ArrowDown"
        })
            Assert((string?)Action(main, pair.Key).Descendants().Single(e => e.Name.LocalName == "VectorIcon").Attribute("Geometry") ==
                "{DynamicResource " + pair.Value + "}", pair.Key + " uses the matching shared icon");
        var lockValues = protection.Descendants(Wpf + "Setter").Where(e => (string?)e.Attribute("Property") == "Geometry").ToArray();
        Assert(lockValues.Length == 2 && (string?)lockValues[0].Attribute("Value") == "{DynamicResource Icon.Unlock}" &&
            (string?)lockValues[1].Attribute("Value") == "{DynamicResource Icon.Lock}", "protection retains unlocked/locked state visuals");
        foreach (var name in new[] { "SelectAllBgkTypes", "ClearBgkTypes" })
            Assert((string?)Named(main, name).Attribute("Width") == "Auto", name + " text must not inherit the icon-only fixed width");
        foreach (var command in new[] { "AddLabel", "ItemUp", "ItemDown", "ItemCopy", "ItemDelete", "ItemToParent", "ItemToSub", "AddTypenmarkierung", "CopyTypenmarkierung", "MoveUpTypenmarkierung", "MoveDownTypenmarkierung", "DelTypenmarkierung" })
            Assert((string?)Action(main, command).Attribute("IsEnabled") ==
                "{Binding SelectedNode.IsEffectivelyProtected, Converter={StaticResource BooleanNegationConverter}, FallbackValue=True}",
                command + ": inherited write-protection guard remains unchanged");
        foreach (var view in new[] { main, views["Einstellungen.xaml"] })
        foreach (var input in view.Descendants().Where(e => e.Name.LocalName is "TextBox" or "TextBoxOwnControl" or "Menu"))
        {
            var height = (string?)input.Attribute("Height");
            Assert(height == null || height == "Auto" || double.Parse(height, System.Globalization.CultureInfo.InvariantCulture) >= 28,
                "inputs/menu must not be constrained below the kit compact height");
        }
        Assert((string?)Named(main, "txtSearchEntry").Parent!.Attribute("Height") != "24",
            "search container must not clip its compact input");

        var settings = views["Einstellungen.xaml"];
        Action(settings, "OpenOwnDataCommand", "True");
        Action(settings, "CloseSettingsWindow", null);
        var status = Named(settings, "ThemeStatus");
        var selector = Named(settings, "ThemeSelector");
        Assert(status.Name == Wpf + "TextBlock" && status.PreviousNode == selector, "ThemeStatus follows ThemeSelector");
        Assert((string?)status.Attribute("Foreground") == "{DynamicResource Brush.Warning}" &&
            (string?)status.Attribute("TextWrapping") == "Wrap" && (string?)status.Attribute("Visibility") == "Collapsed" &&
            (string?)status.Attribute("AutomationProperties.LiveSetting") == "Polite", "accessible, initially hidden theme-persistence warning");
        Console.WriteLine($"PASS: vector migration source contracts across {views.Count} XAML roots; {icons.Count} valid original geometries; native Window.Icon exception only.");
    }

    private static XElement Action(XDocument document, string command) => document.Descendants()
        .Where(e => e.Name.LocalName is "Button" or "ToggleButton")
        .Single(e => (string?)e.Attribute("Command") == "{Binding " + command + "}");

    private static XElement Action(XDocument document, string command, string? parameter)
    {
        var action = Action(document, command);
        Assert((string?)action.Attribute("CommandParameter") == parameter, command + ": unchanged command parameter");
        return action;
    }

    private static XElement Named(XDocument document, string name) => document.Descendants()
        .Single(e => (string?)e.Attribute(Xaml + "Name") == name || (string?)e.Attribute("Name") == name);

    private static string RepositoryRoot([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", ".."));

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
