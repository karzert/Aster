using Windows.Foundation;

namespace Aster;

public sealed partial class MainWindow
{
    TabButton? tabDrag;
    readonly DispatcherTimer edgeScroll = new() { Interval = TimeSpan.FromMilliseconds(20) };

    // Capture only the tab face. The separate close button and keyboard activation
    // keep the standard WinUI Button behavior.
    sealed class TabButton(MainWindow window, Tab tab) : Button
    {
        public Tab Item => tab;
        public Pointer? Contact;
        public double StartX, CurrentX;
        public int Destination = -1;

        protected override void OnPointerPressed(PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(window.Strip);
            if (window.tabs.Count < 2 || window.tabDrag != null ||
                !point.Properties.IsLeftButtonPressed || !CapturePointer(e.Pointer))
            {
                base.OnPointerPressed(e);
                return;
            }
            window.tabDrag = this;
            Contact = e.Pointer;
            CurrentX = point.Position.X;
            StartX = CurrentX + window.Strip.HorizontalOffset;
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerRoutedEventArgs e)
        {
            if (Contact?.PointerId != e.Pointer.PointerId)
            {
                base.OnPointerMoved(e);
                return;
            }
            var point = e.GetCurrentPoint(window.Strip);
            if (!point.Properties.IsLeftButtonPressed)
                window.EndTabDrag();
            else
                window.MoveTabDrag(point.Position.X);
            e.Handled = true;
        }

        protected override void OnPointerReleased(PointerRoutedEventArgs e)
        {
            if (Contact?.PointerId != e.Pointer.PointerId)
            {
                base.OnPointerReleased(e);
                return;
            }
            var point = e.GetCurrentPoint(window.Strip).Position;
            window.MoveTabDrag(point.X);
            bool click = Destination < 0 && new Rect(0, 0, ActualWidth, ActualHeight).Contains(e.GetCurrentPoint(this).Position);
            window.EndTabDrag(commit: point.Y >= -32 && point.Y <= window.Strip.ActualHeight + 32);
            if (click) window.Select(tab);
            e.Handled = true;
        }

        protected override void OnPointerCaptureLost(PointerRoutedEventArgs e)
        {
            if (Contact?.PointerId == e.Pointer.PointerId) window.EndTabDrag();
            base.OnPointerCaptureLost(e);
        }

        protected override void OnPointerCanceled(PointerRoutedEventArgs e)
        {
            if (Contact?.PointerId == e.Pointer.PointerId) window.EndTabDrag();
            base.OnPointerCanceled(e);
        }
    }

    void MoveTabDrag(double x)
    {
        if (tabDrag is not { } drag) return;
        drag.CurrentX = x;
        if (drag.Destination < 0)
        {
            if (Math.Abs(x + Strip.HorizontalOffset - drag.StartX) < 5) return;
            drag.Destination = tabs.IndexOf(drag.Item);
            Canvas.SetZIndex(drag.Item.Header, 1);
            if (drag.Item != active)
            {
                drag.Item.Header.ClearValue(Grid.BackgroundProperty);
                drag.Item.Header.Style = ThemeStyle("Surface");
            }
            ToolTipService.SetToolTip(drag, null);
        }
        PreviewTabOrder();
        if (Strip.ScrollableWidth > 0 && (x < 28 || x > Strip.ActualWidth - 28))
            edgeScroll.Start();
        else
            edgeScroll.Stop();
    }

    void ScrollTabEdge(object? sender, object e)
    {
        if (tabDrag is not { } drag) return;
        var offset = Math.Clamp(Strip.HorizontalOffset + (drag.CurrentX < 28 ? -14 : 14), 0, Strip.ScrollableWidth);
        if (offset == Strip.HorizontalOffset) edgeScroll.Stop();
        else Strip.ChangeView(offset, null, null, true);
    }

    // Only transform headers during the gesture. Reparenting a captured control
    // would lose pointer capture and can also change the keyboard focus.
    void PreviewTabOrder()
    {
        if (tabDrag is not { Destination: >= 0 } drag) return;
        var source = tabs.IndexOf(drag.Item);
        var step = drag.Item.Header.ActualWidth + Tabs.Spacing;
        var delta = Math.Clamp(drag.CurrentX - drag.StartX + Strip.HorizontalOffset,
            -source * step, (tabs.Count - 1 - source) * step);
        drag.Destination = source + (int)Math.Round(delta / step, MidpointRounding.AwayFromZero);
        for (int i = 0; i < tabs.Count; i++)
        {
            var header = tabs[i].Header;
            double shift = 0;
            if (i == source) shift = delta;
            else if (i > source && i <= drag.Destination) shift = -step;
            else if (i < source && i >= drag.Destination) shift = step;
            if (header.RenderTransform is TranslateTransform move) move.X = shift;
            else if (shift != 0) header.RenderTransform = new TranslateTransform { X = shift };
        }
    }

    void EndTabDrag(bool commit = false)
    {
        if (tabDrag is not { } drag) return;
        tabDrag = null;
        edgeScroll.Stop();
        var pointer = drag.Contact;
        drag.Contact = null;
        if (pointer != null) drag.ReleasePointerCapture(pointer);
        var destination = drag.Destination;
        if (destination < 0) return;
        drag.Destination = -1;
        var tab = drag.Item;
        Canvas.SetZIndex(tab.Header, 0);
        if (tab != active) tab.Header.Style = null;
        UpdateTab(tab);
        foreach (var item in tabs) item.Header.RenderTransform = null;
        var source = tabs.IndexOf(tab);
        if (!commit || destination == source) return;
        tabs.RemoveAt(source);
        tabs.Insert(destination, tab);
        Tabs.Children.RemoveAt(source);
        Tabs.Children.Insert(destination, tab.Header);
        Remember();
    }
}
