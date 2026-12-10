using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace ClaudeDeck.App.Controls;

/// <summary>
/// The divider between two panes: drag it, or use the left and right arrow keys, to resize the
/// pane before it; double-click to put it back.
/// </summary>
public sealed class PaneSplitter : UserControl
{
    private readonly Border line = new() { Width = 1, HorizontalAlignment = HorizontalAlignment.Center };
    private double startX;
    private bool dragging;

    /// <summary>The hairline drawn down the middle.</summary>
    public Brush Line
    {
        get => line.Background;
        set => line.Background = value;
    }

    /// <summary>The pane should be this much wider (or, negative, narrower) than when the drag began.</summary>
    public event Action<double>? Dragged;
    public event Action? DragStarted;
    public event Action? Reset;

    public PaneSplitter()
    {
        Width = 6;
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        Content = line;
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, "Resize the list. Left and right arrow keys resize it.");

        PointerPressed += (_, e) =>
        {
            dragging = CapturePointer(e.Pointer);
            startX = e.GetCurrentPoint(null).Position.X;
            DragStarted?.Invoke();
        };
        PointerMoved += (_, e) =>
        {
            if (dragging) Dragged?.Invoke(e.GetCurrentPoint(null).Position.X - startX);
        };
        PointerReleased += (_, e) =>
        {
            dragging = false;
            ReleasePointerCapture(e.Pointer);
        };
        DoubleTapped += (_, _) => Reset?.Invoke();
        KeyDown += OnKey;
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Left or VirtualKey.Right)) return;
        DragStarted?.Invoke();
        Dragged?.Invoke(e.Key == VirtualKey.Left ? -16 : 16);
        e.Handled = true;
    }
}
