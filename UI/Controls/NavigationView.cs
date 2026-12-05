using System.Collections;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace BIMassist.UI.Controls;

/// <summary>Native list navigation. Consumers bind items, selection and independent page content.</summary>
public sealed class NavigationView : UserControl
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(nameof(ItemsSource), typeof(IEnumerable), typeof(NavigationView), new PropertyMetadata(null));
    public static readonly DependencyProperty SelectedItemProperty = DependencyProperty.Register(nameof(SelectedItem), typeof(object), typeof(NavigationView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
    public static readonly DependencyProperty PageContentProperty = DependencyProperty.Register(nameof(PageContent), typeof(object), typeof(NavigationView));
    public static readonly DependencyProperty IsPaneOpenProperty = DependencyProperty.Register(nameof(IsPaneOpen), typeof(bool), typeof(NavigationView), new PropertyMetadata(true, PaneChanged));
    public static readonly DependencyProperty ItemTemplateProperty = DependencyProperty.Register(nameof(ItemTemplate), typeof(DataTemplate), typeof(NavigationView));
    public IEnumerable? ItemsSource { get => (IEnumerable?)GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }
    public object? SelectedItem { get => GetValue(SelectedItemProperty); set => SetValue(SelectedItemProperty, value); }
    public object? PageContent { get => GetValue(PageContentProperty); set => SetValue(PageContentProperty, value); }
    public bool IsPaneOpen { get => (bool)GetValue(IsPaneOpenProperty); set => SetValue(IsPaneOpenProperty, value); }
    public DataTemplate? ItemTemplate { get => (DataTemplate?)GetValue(ItemTemplateProperty); set => SetValue(ItemTemplateProperty, value); }
    public ItemCollection Items => list.Items;
    public event SelectionChangedEventHandler? SelectionChanged;
    private readonly ListBox list = new() { BorderThickness = new Thickness(0), Margin = new Thickness(8) };
    private readonly ColumnDefinition pane = new() { Width = new GridLength(204) };
    private readonly Button toggle = new() { ToolTip = "Expand or collapse navigation", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(8), MinWidth = 36 };

    public NavigationView()
    {
        Focusable = false;
        var root = new Grid(); root.ColumnDefinitions.Add(pane); root.ColumnDefinitions.Add(new ColumnDefinition());
        var sidebar = new DockPanel(); sidebar.SetResourceReference(BackgroundProperty, "Brush.Surface");
        AutomationProperties.SetName(toggle, "Collapse navigation"); toggle.SetResourceReference(StyleProperty, "GhostButton");
        var icon = new VectorIcon(); icon.SetResourceReference(VectorIcon.GeometryProperty, "Icon.List"); toggle.Content = icon;
        toggle.Click += (_, _) => SetCurrentValue(IsPaneOpenProperty, !IsPaneOpen);
        DockPanel.SetDock(toggle, Dock.Top); sidebar.Children.Add(toggle); sidebar.Children.Add(list);
        AutomationProperties.SetName(list, "Gallery pages");
        list.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(ItemsSource)) { Source = this });
        list.SetBinding(ItemsControl.ItemTemplateProperty, new Binding(nameof(ItemTemplate)) { Source = this });
        list.SetResourceReference(StyleProperty, "NavigationSidebar");
        list.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "NavigationItem");
        list.SetBinding(ListBox.SelectedItemProperty, new Binding(nameof(SelectedItem)) { Source = this, Mode = BindingMode.TwoWay });
        list.SelectionChanged += (_, e) => SelectionChanged?.Invoke(this, e);
        var content = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        content.SetBinding(ContentControl.ContentProperty, new Binding(nameof(PageContent)) { Source = this });
        Grid.SetColumn(content, 1); root.Children.Add(sidebar); root.Children.Add(content); Content = root;
    }
    private static void PaneChanged(DependencyObject source, DependencyPropertyChangedEventArgs args)
    {
        var view = (NavigationView)source;
        view.pane.Width = new GridLength((bool)args.NewValue ? 204 : 56);

        AutomationProperties.SetName(view.toggle, (bool)args.NewValue ? "Collapse navigation" : "Expand navigation");
    }
}
