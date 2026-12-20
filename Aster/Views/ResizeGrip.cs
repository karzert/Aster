using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;

namespace Aster;

internal sealed partial class ResizeGrip : UserControl
{
    public ResizeGrip(bool vertical, Action<double> move, Action? finish = null)
    {
        ProtectedCursor = InputSystemCursor.Create(vertical ? InputSystemCursorShape.SizeWestEast : InputSystemCursorShape.SizeNorthSouth);
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        if (vertical) Width = 6; else Height = 6;
        MinWidth = MinHeight = 0;
        IsTabStop = true;
        var bar = new Border { Background = Brush("DividerStrokeColorDefaultBrush") };
        Content = bar;
        Tip(this, "拖动或使用方向键调整大小");
        PointerEntered += (_, _) => bar.Background = Brush("AccentFillColorDefaultBrush");
        PointerExited += (_, _) => bar.Background = Brush("DividerStrokeColorDefaultBrush");
        double last = 0;
        double Position(PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(null).Position;
            return vertical ? point.X : point.Y;
        }
        uint? pointer = null;
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || !CapturePointer(e.Pointer))
                return;
            pointer = e.Pointer.PointerId;
            last = Position(e);
            e.Handled = true;
        };
        PointerMoved += (_, e) =>
        {
            if (pointer != e.Pointer.PointerId) return;
            var next = Position(e);
            move(next - last);
            last = next;
        };
        PointerReleased += (_, e) => ReleasePointerCapture(e.Pointer);
        PointerCaptureLost += (_, _) => { pointer = null; finish?.Invoke(); };
        KeyDown += (_, e) =>
        {
            if (e.Key == (vertical ? Windows.System.VirtualKey.Left : Windows.System.VirtualKey.Up))
                move(-12);
            else if (e.Key == (vertical ? Windows.System.VirtualKey.Right : Windows.System.VirtualKey.Down))
                move(12);
            else return;
            finish?.Invoke();
            e.Handled = true;
        };
    }
}
