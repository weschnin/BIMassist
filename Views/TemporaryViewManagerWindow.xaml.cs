using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using BIMassist.Core;
using BIMassist.Services;

namespace BIMassist.Views;

/// <summary>Native WPF only; all data and delegates are detached from Revit API objects.</summary>
public partial class TemporaryViewManagerWindow : Window
{
    private readonly ObservableCollection<TemporaryViewSnapshot> items = new();
    private readonly ICollectionView itemsView;
    private Action<TemporaryViewRequest>? queue;
    private Action? closed;
    private bool isClosed;
    internal Func<string, string?> PromptName { get; set; }
    internal Func<string, bool> Confirm { get; set; }

    public TemporaryViewManagerWindow(bool saving, Action<TemporaryViewRequest> queue, Action closed)
    {
        InitializeComponent();
        BIMassist.UI.Services.ThemeService.Apply(this);
        this.queue = queue; this.closed = closed;
        PromptName = AskName;
        Confirm = text => System.Windows.MessageBox.Show(this, text, "Temporäre Ansichten",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        itemsView = CollectionViewSource.GetDefaultView(items);
        SnapshotList.ItemsSource = itemsView;
        SortOrder.SelectedIndex = 0;
        Heading.Text = saving ? "Temporäre Ansicht speichern" : "Temporäre Ansicht wiederherstellen";
        Closed += OnClosed;
    }

    public void Update(IReadOnlyList<TemporaryViewSnapshot>? snapshots, string message, bool busy)
    {
        if (isClosed || Dispatcher.HasShutdownStarted) return;
        Dispatcher.VerifyAccess();
        if (snapshots != null)
        {
            var selected = (SnapshotList.SelectedItem as TemporaryViewSnapshot)?.StorageUniqueId;
            items.Clear();
            foreach (var row in snapshots) items.Add(row);
            SnapshotList.SelectedItem = items.FirstOrDefault(row => row.StorageUniqueId == selected);
        }
        StatusText.Text = message;
        Actions.IsEnabled = !busy;
    }
    private void SortChanged(object sender, SelectionChangedEventArgs args)
    {
        if (itemsView != null && SortOrder.SelectedIndex >= 0)
            SnapshotListSorting.Apply(itemsView, SortOrder.SelectedIndex == 1 ? ListSortDirection.Descending : ListSortDirection.Ascending);
    }
    private TemporaryViewSnapshot? Selected()
    {
        var row = SnapshotList.SelectedItem as TemporaryViewSnapshot;
        if (row == null) StatusText.Text = "Bitte zuerst einen Eintrag auswählen.";
        return row;
    }
    private string? AskName(string current)
    {
        var prompt = new NamePromptWindow { Owner = this };
        prompt.Title = "Temporäre Ansicht speichern";
        if (prompt.FindName("PromptText") is TextBlock label)
            label.Text = "Bezeichnung für die temporäre Ansicht:";
        if (prompt.FindName("NameBox") is TextBox box) box.Text = current;
        return prompt.ShowDialog() == true ? prompt.EnteredName : null;
    }
    private void NewClicked(object sender, RoutedEventArgs args)
    {
        var name = PromptName("")?.Trim();
        if (!string.IsNullOrEmpty(name)) queue?.Invoke(new(TemporaryViewAction.Save, Name: name));
    }
    private void ReplaceClicked(object sender, RoutedEventArgs args)
    {
        var row = Selected();
        if (row != null && Confirm("Snapshot durch die sichtbaren Elemente der aktiven Ansicht ersetzen?\n\n" + row.Name))
            queue?.Invoke(new(TemporaryViewAction.Replace, row));
    }
    private void RestoreClicked(object sender, RoutedEventArgs args)
    {
        if (!Actions.IsEnabled) return;
        var row = Selected();
        if (row != null) queue?.Invoke(new(TemporaryViewAction.Restore, row));
    }
    private void RenameClicked(object sender, RoutedEventArgs args)
    {
        var row = Selected(); if (row == null) return;
        var name = PromptName(row.Name)?.Trim();
        if (!string.IsNullOrEmpty(name)) queue?.Invoke(new(TemporaryViewAction.Rename, row, name));
    }
    private void DeleteClicked(object sender, RoutedEventArgs args)
    {
        var row = Selected();
        if (row != null && Confirm("Diesen Snapshot löschen?\n\n" + row.Name)) queue?.Invoke(new(TemporaryViewAction.Delete, row));
    }
    private void RefreshClicked(object sender, RoutedEventArgs args) => queue?.Invoke(new(TemporaryViewAction.Refresh));
    private void CloseClicked(object sender, RoutedEventArgs args) => Close();
    private void OnClosed(object? sender, EventArgs args)
    {
        isClosed = true;
        Closed -= OnClosed;
        queue = null;
        var callback = closed; closed = null;
        PromptName = _ => null; Confirm = _ => false;
        callback?.Invoke();
    }
}
