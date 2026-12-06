using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace BIMassist.Views
{
    // Native auto-sizing only measures realized cells. Fit the full selected BGK while keeping row recycling enabled.
    public static class BgkTypeColumnSizing
    {
        public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
            "IsEnabled", typeof(bool), typeof(BgkTypeColumnSizing), new PropertyMetadata(false, OnEnabledChanged));

        private static readonly DependencyProperty FitterProperty = DependencyProperty.RegisterAttached(
            "Fitter", typeof(Fitter), typeof(BgkTypeColumnSizing));

        private static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.RegisterAttached(
            "IsReadOnly", typeof(bool), typeof(BgkTypeColumnSizing), new PropertyMetadata(false,
                (owner, _) => ((Fitter?)owner.GetValue(FitterProperty))?.Schedule()));

        public static bool GetIsEnabled(DependencyObject target) => (bool)target.GetValue(IsEnabledProperty);
        public static void SetIsEnabled(DependencyObject target, bool value) => target.SetValue(IsEnabledProperty, value);

        private static void OnEnabledChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
        {
            if (target is not DataGrid grid) return;
            if ((bool)args.NewValue)
            {
                var fitter = new Fitter(grid);
                grid.SetValue(FitterProperty, fitter);
                BindingOperations.SetBinding(grid, IsReadOnlyProperty, new Binding(nameof(DataGrid.IsReadOnly)) { Source = grid });
                fitter.Schedule();
            }
            else if (grid.GetValue(FitterProperty) is Fitter fitter)
            {
                grid.ClearValue(FitterProperty);
                BindingOperations.ClearBinding(grid, IsReadOnlyProperty);
                fitter.Dispose();
            }
        }

        private sealed class Fitter : IDisposable
        {
            private const string Designation = nameof(Typmarkierung.Typbezeichnung);
            private readonly DataGrid _grid;
            private readonly HashSet<Typmarkierung> _observed = new();
            private DataGridTextColumn? _column;
            private double _headerMinimum;
            private DispatcherOperation? _pending;

            internal Fitter(DataGrid grid)
            {
                _grid = grid;
                ((INotifyCollectionChanged)grid.Items).CollectionChanged += ItemsChanged;
                grid.Loaded += GridLoaded;
            }

            private void ItemsChanged(object? sender, NotifyCollectionChangedEventArgs args) => Schedule();
            private void GridLoaded(object sender, RoutedEventArgs args) => Schedule();
            private void DesignationChanged(object? sender, PropertyChangedEventArgs args) => Schedule();

            internal void Schedule()
            {
                _pending ??= _grid.Dispatcher.InvokeAsync(Fit, DispatcherPriority.Loaded);
            }

            private void Fit()
            {
                _pending = null;
                if (_column is null)
                {
                    _column = _grid.Columns.OfType<DataGridTextColumn>()
                        .FirstOrDefault(column => column.Binding is Binding binding && binding.Path?.Path == Designation);
                    if (_column is null) return;
                    _headerMinimum = _column.MinWidth;
                }

                var current = new HashSet<Typmarkierung>(_grid.Items.OfType<Typmarkierung>());
                foreach (var removed in _observed.Where(item => !current.Contains(item)).ToArray())
                {
                    PropertyChangedEventManager.RemoveHandler(removed, DesignationChanged, Designation);
                    _observed.Remove(removed);
                }
                var font = new Typeface(_grid.FontFamily, _grid.FontStyle,
                    _grid.IsReadOnly ? FontWeights.Bold : FontWeights.Normal, _grid.FontStretch);
                var culture = _grid.Language.GetEquivalentCulture();
                var pixelsPerDip = VisualTreeHelper.GetDpi(_grid).PixelsPerDip;
                var formatting = TextOptions.GetTextFormattingMode(_grid);
                double minimum = _headerMinimum;
                foreach (var row in current)
                {
                    if (_observed.Add(row)) PropertyChangedEventManager.AddHandler(row, DesignationChanged, Designation);
                    if (string.IsNullOrEmpty(row.Typbezeichnung)) continue;
                    var text = new FormattedText(row.Typbezeichnung, culture, _grid.FlowDirection, font, _grid.FontSize,
                        System.Windows.Media.Brushes.Black, null, formatting, pixelsPerDip);
                    // The native text column adds 2 DIP on each side; round up for layout rounding.
                    minimum = Math.Max(minimum, Math.Ceiling(text.WidthIncludingTrailingWhitespace + 4));
                }
                _column.MinWidth = minimum;
            }

            public void Dispose()
            {
                _pending?.Abort();
                ((INotifyCollectionChanged)_grid.Items).CollectionChanged -= ItemsChanged;
                _grid.Loaded -= GridLoaded;
                foreach (var item in _observed) PropertyChangedEventManager.RemoveHandler(item, DesignationChanged, Designation);
                if (_column is not null) _column.MinWidth = _headerMinimum;
            }
        }
    }
}
