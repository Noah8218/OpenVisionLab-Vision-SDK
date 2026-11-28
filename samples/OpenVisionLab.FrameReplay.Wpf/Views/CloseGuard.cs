using System.ComponentModel;
using System.Windows;
using System.Windows.Input;

namespace OpenVisionLab.FrameReplay.Views;

// Generic View lifecycle plumbing: the bound command owns shutdown policy and returns AllowClose.
public static class CloseGuard
{
    public static readonly DependencyProperty RequestCommandProperty = DependencyProperty.RegisterAttached("RequestCommand", typeof(ICommand), typeof(CloseGuard), new PropertyMetadata(null, RequestChanged));
    public static readonly DependencyProperty AllowCloseProperty = DependencyProperty.RegisterAttached("AllowClose", typeof(bool), typeof(CloseGuard), new PropertyMetadata(false, AllowChanged));
    public static void SetRequestCommand(DependencyObject target, ICommand value) => target.SetValue(RequestCommandProperty, value);
    public static ICommand GetRequestCommand(DependencyObject target) => (ICommand)target.GetValue(RequestCommandProperty);
    public static void SetAllowClose(DependencyObject target, bool value) => target.SetValue(AllowCloseProperty, value);
    public static bool GetAllowClose(DependencyObject target) => (bool)target.GetValue(AllowCloseProperty);
    private static void RequestChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        if (target is not Window window) return;
        window.Closing -= Closing; window.Closed -= Closed;
        if (e.NewValue != null) { window.Closing += Closing; window.Closed += Closed; }
    }
    private static void Closing(object? sender, CancelEventArgs e)
    {
        if (sender is not Window window || GetAllowClose(window)) return;
        e.Cancel = true;
        ICommand command = GetRequestCommand(window);
        if (command?.CanExecute(null) == true) command.Execute(null);
    }
    private static void AllowChanged(DependencyObject target, DependencyPropertyChangedEventArgs e) { if (target is Window window && (bool)e.NewValue && window.IsLoaded) window.Close(); }
    private static void Closed(object? sender, EventArgs e) { if (sender is Window window) { window.Closing -= Closing; window.Closed -= Closed; } }
}
