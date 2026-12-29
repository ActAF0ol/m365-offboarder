using System;
using System.Windows;
using System.Windows.Controls;

namespace M365Offboarder.Controls
{
    /// Stacks its children inside a ScrollViewer. The last one gets the height that is left, but never less than its MinHeight: then the rest scrolls.
    /// MinHeight has to be bound to the ViewportHeight of the ScrollViewer.
    public class FillPanel : Panel
    {
        protected override Size MeasureOverride(Size available)
        {
            double used = 0, width = 0;
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                UIElement child = InternalChildren[i];
                bool last = i == InternalChildren.Count - 1;
                child.Measure(new Size(available.Width, last ? Rest(child, MinHeight, used) : double.PositiveInfinity));
                used += last ? Rest(child, MinHeight, used) : child.DesiredSize.Height;
                width = Math.Max(width, child.DesiredSize.Width);
            }
            return new Size(width, used);
        }

        protected override Size ArrangeOverride(Size size)
        {
            double top = 0;
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                UIElement child = InternalChildren[i];
                double height = i == InternalChildren.Count - 1 ? Rest(child, size.Height, top) : child.DesiredSize.Height;
                child.Arrange(new Rect(0, top, size.Width, height));
                top += height;
            }
            return size;
        }

        private static double Rest(UIElement child, double all, double used)
        {
            FrameworkElement e = child as FrameworkElement;
            return Math.Max(e == null ? 0 : e.MinHeight + e.Margin.Top + e.Margin.Bottom, Math.Floor(all - used));
        }
    }
}