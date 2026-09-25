using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace LaserDrawing.App;

/// <summary>
/// Turns a button into a press-and-hold control: the begin command runs while the pointer is held down on the
/// button and the end command runs when the press ends — on release, when the pointer leaves the button, when
/// mouse capture is lost, when the window is deactivated, or when the button is disabled mid-press. Every one of
/// those paths must stop the axis, so the end command is idempotent by contract.
/// </summary>
public static class HoldAction
{
    public static readonly DependencyProperty BeginCommandProperty = DependencyProperty.RegisterAttached(
        "BeginCommand", typeof(ICommand), typeof(HoldAction), new PropertyMetadata(null, OnCommandChanged));

    public static readonly DependencyProperty EndCommandProperty = DependencyProperty.RegisterAttached(
        "EndCommand", typeof(ICommand), typeof(HoldAction), new PropertyMetadata(null));

    public static readonly DependencyProperty ParameterProperty = DependencyProperty.RegisterAttached(
        "Parameter", typeof(string), typeof(HoldAction), new PropertyMetadata(""));

    public static void SetBeginCommand(DependencyObject element, ICommand? value) => element.SetValue(BeginCommandProperty, value);

    public static ICommand? GetBeginCommand(DependencyObject element) => (ICommand?)element.GetValue(BeginCommandProperty);

    public static void SetEndCommand(DependencyObject element, ICommand? value) => element.SetValue(EndCommandProperty, value);

    public static ICommand? GetEndCommand(DependencyObject element) => (ICommand?)element.GetValue(EndCommandProperty);

    public static void SetParameter(DependencyObject element, string? value) => element.SetValue(ParameterProperty, value ?? "");

    public static string GetParameter(DependencyObject element) => (string)element.GetValue(ParameterProperty);

    private sealed class Session
    {
        public bool IsHeld;
        public Window? Window;
    }

    private static readonly ConditionalWeakTable<ButtonBase, Session> Sessions = new();

    private static void OnCommandChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not ButtonBase button) return;
        if (args.OldValue is null && args.NewValue is not null) Attach(button);
        else if (args.NewValue is null) Detach(button);
    }

    private static void Attach(ButtonBase button)
    {
        button.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
        button.PreviewMouseLeftButtonUp += OnPreviewMouseLeftButtonUp;
        button.MouseMove += OnMouseMove;
        button.LostMouseCapture += OnLostMouseCapture;
        button.Unloaded += OnUnloaded;
    }

    private static void Detach(ButtonBase button)
    {
        ReleaseCapture(button);
        EndHold(button);
        button.PreviewMouseLeftButtonDown -= OnPreviewMouseLeftButtonDown;
        button.PreviewMouseLeftButtonUp -= OnPreviewMouseLeftButtonUp;
        button.MouseMove -= OnMouseMove;
        button.LostMouseCapture -= OnLostMouseCapture;
        button.Unloaded -= OnUnloaded;
    }

    private static void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ButtonBase button || !button.IsEnabled) return;
        var session = SessionFor(button);
        if (session.IsHeld) return;
        session.IsHeld = true;
        // Capture keeps the release event coming even when the pointer slides off the button, so the axis cannot be
        // left running by moving the mouse away while still holding the primary button.
        button.CaptureMouse();
        WatchWindow(button, session);
        Execute(GetBeginCommand(button), GetParameter(button));
    }

    private static void OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ButtonBase button) return;
        ReleaseCapture(button);
        EndHold(button);
    }

    private static void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not ButtonBase button || !SessionFor(button).IsHeld) return;
        // "Pointer leaves the button" ends the press even while capture routes the events back to us.
        if (!IsInside(button, e.GetPosition(button))) EndHold(button);
    }

    private static void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (sender is ButtonBase button) EndHold(button);
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ButtonBase button) return;
        ReleaseCapture(button);
        EndHold(button);
        // A TabControl unloads its content when switching pages and can load the same button again.
        // Keep the input handlers attached until BeginCommand is actually removed.
    }

    private static void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (sender is not Window window) return;
        foreach (var pair in Sessions)
            if (pair.Value.IsHeld && ReferenceEquals(pair.Value.Window, window)) EndHold(pair.Key);
    }

    private static Session SessionFor(ButtonBase button) => Sessions.GetOrCreateValue(button);

    private static void WatchWindow(ButtonBase button, Session session)
    {
        var window = Window.GetWindow(button);
        if (ReferenceEquals(session.Window, window)) return;
        if (session.Window is { } previous) previous.Deactivated -= OnWindowDeactivated;
        session.Window = window;
        if (window is not null) window.Deactivated += OnWindowDeactivated;
    }

    private static void ReleaseCapture(ButtonBase button)
    {
        if (button.IsMouseCaptured) button.ReleaseMouseCapture();
    }

    private static void EndHold(ButtonBase button)
    {
        var session = SessionFor(button);
        if (session.Window is { } window) window.Deactivated -= OnWindowDeactivated;
        session.Window = null;
        if (!session.IsHeld) return;
        session.IsHeld = false;
        Execute(GetEndCommand(button), GetParameter(button));
    }

    private static void Execute(ICommand? command, string parameter)
    {
        if (command?.CanExecute(parameter) == true) command.Execute(parameter);
    }

    private static bool IsInside(FrameworkElement element, Point point)
    {
        var bounds = new Rect(element.RenderSize);
        return bounds.Contains(point);
    }
}
