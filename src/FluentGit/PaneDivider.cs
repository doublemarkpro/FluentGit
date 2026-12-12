using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace FluentGit;

internal sealed class PaneDivider : ContentControl
{
    internal event Action? ResizeCompleted;
    internal PaneDivider(Grid host, bool columns, string name, Func<double> readSize, Action<double> resize)
    {
        Chrome.Name(this, name);
        ToolTipService.SetToolTip(this, name + L.Text("（拖动或使用方向键）"));
        IsTabStop = true;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var handle = new Border { Background = Background };
        Content = handle;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        ProtectedCursor = InputSystemCursor.Create(columns ? InputSystemCursorShape.SizeWestEast : InputSystemCursorShape.SizeNorthSouth);
        if (columns) { Width = 7; HorizontalAlignment = HorizontalAlignment.Right; }
        else { Height = 7; VerticalAlignment = VerticalAlignment.Bottom; }
        double startPosition = 0, startSize = 0;
        uint? captured = null;
        PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(host);
            if (captured != null || !point.Properties.IsLeftButtonPressed || !CapturePointer(e.Pointer)) return;
            captured = e.Pointer.PointerId;
            startPosition = columns ? point.Position.X : point.Position.Y;
            startSize = readSize();
            Focus(FocusState.Pointer);
            e.Handled = true;
        };
        PointerMoved += (_, e) =>
        {
            if (captured != e.Pointer.PointerId) return;
            var p = e.GetCurrentPoint(host).Position;
            resize(startSize + (columns ? p.X : p.Y) - startPosition);
        };
        PointerReleased += (_, e) => { if (captured == e.Pointer.PointerId) ReleasePointerCapture(e.Pointer); };
        PointerCaptureLost += (_, _) =>
        {
            if (captured == null) return;
            captured = null;
            ResizeCompleted?.Invoke();
        };
        GotFocus += (_, _) => { if (FocusState == FocusState.Keyboard) handle.Background = Chrome.Brush(Chrome.Green); };
        LostFocus += (_, _) => handle.Background = Background;
        PointerEntered += (_, _) => handle.Background = Chrome.Brush(Chrome.Line);
        PointerExited += (_, _) => handle.Background = Background;
        KeyDown += (_, e) =>
        {
            int step = e.Key == (columns ? VirtualKey.Left : VirtualKey.Up) ? -12 : e.Key == (columns ? VirtualKey.Right : VirtualKey.Down) ? 12 : 0;
            if (step == 0) return;
            resize(readSize() + step);
            ResizeCompleted?.Invoke();
            e.Handled = true;
        };
    }
}
