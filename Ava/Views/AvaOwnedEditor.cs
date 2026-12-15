using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace BIMassist.Ava.Views;

/// <summary>One draft editor per owner. Only the owner's editing surface is disabled, never its HWND or Revit.</summary>
internal sealed class AvaOwnedEditor
{
    private readonly Window owner;
    private Window? child;
    private Action? cancel;

    internal AvaOwnedEditor(Window owner) => this.owner = owner;

    internal bool IsBusy => child != null;

    internal void Cancel() => cancel?.Invoke();

    internal void Show<TWindow, TResult>(Func<TWindow> create, Func<TWindow, TResult?> result,
        Action<TResult> complete, Func<bool>? isCurrent = null, Action<Exception>? reportError = null)
        where TWindow : Window where TResult : class
    {
        if (child != null) return;
        if (!IsLive() || (isCurrent != null && !isCurrent())) return;

        var window = create();
        var surface = owner.Content as UIElement;
        bool wasEnabled = surface?.IsEnabled == true;
        child = window;
        bool windowClosed = false;
        DispatcherOperation? completion = null;
        cancel = Abort;
        owner.Closed += OwnerStopped;
        owner.Dispatcher.ShutdownStarted += OwnerStopped;
        window.Closed += ChildClosed;
        window.KeyDown += CancelOnEscape;

        try
        {
            surface?.SetCurrentValue(UIElement.IsEnabledProperty, false);
            window.Owner = owner;
            window.ShowInTaskbar = false;
            window.Show();
        }
        catch
        {
            Abort();
            throw;
        }

        bool IsLive() => owner.IsVisible && !owner.Dispatcher.HasShutdownStarted && !owner.Dispatcher.HasShutdownFinished;

        void CancelOnEscape(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || window.Content is UIElement { IsEnabled: false }) return;
            e.Handled = true;
            window.Close();
        }

        void ChildClosed(object? sender, EventArgs e)
        {
            windowClosed = true;
            // Let WPF finish closing/activating windows before touching the parent or focusing a row.
            completion = owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                Release();
                if (!IsLive()) return;
                try
                {
                    if ((isCurrent == null || isCurrent()) && result(window) is { } accepted)
                    {
                        try { complete(accepted); }
                        catch (Exception ex) when (EditorUi.IsInputError(ex))
                        {
                            if (reportError != null) reportError(ex); else EditorUi.Error(owner, ex);
                        }
                    }
                }
                finally { if (IsLive()) owner.Activate(); }
            }));
        }

        void OwnerStopped(object? sender, EventArgs e) => Abort();

        void Abort()
        {
            completion?.Abort();
            Release();
            if (!windowClosed && window.IsVisible) window.Close();
        }

        void Release()
        {
            window.Closed -= ChildClosed;
            window.KeyDown -= CancelOnEscape;
            owner.Closed -= OwnerStopped;
            owner.Dispatcher.ShutdownStarted -= OwnerStopped;
            cancel = null;
            child = null;
            surface?.SetCurrentValue(UIElement.IsEnabledProperty, wasEnabled);
        }
    }
}