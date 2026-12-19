using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace SixEdit.Desktop;

public sealed partial class MainWindow
{
    private bool navigationAnimationConfigured;
    private Transform? detachedNavigationContentTransform;

    private void StabilizeNavigationContent()
    {
        if (navigationAnimationConfigured) return;
        static T? Find<T>(DependencyObject parent, string name) where T : FrameworkElement
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                var child = VisualTreeHelper.GetChild(parent, index);
                if (child is T element && element.Name == name) return element;
                if (Find<T>(child, name) is { } found) return found;
            }
            return null;
        }

        // The pinned WinUI template slides ContentRoot after changing its grid
        // column width. Animate the matching width so its right edge stays put.
        if (Find<SplitView>(Shell, "RootSplitView") is not { } split ||
            VisualTreeHelper.GetChildrenCount(split) == 0 ||
            VisualTreeHelper.GetChild(split, 0) is not FrameworkElement root ||
            Find<Grid>(root, "ContentRoot") is not { } content) return;
        var slides = new Dictionary<bool, DoubleAnimationUsingKeyFrames>();
        foreach (var group in VisualStateManager.GetVisualStateGroups(root))
        foreach (var transition in group.Transitions)
        {
            bool opening = transition.From == "ClosedCompactLeft" && transition.To == "OpenInlineLeft";
            bool closing = transition.From == "OpenInlineLeft" && transition.To == "ClosedCompactLeft";
            if ((!opening && !closing) || transition.Storyboard is not { } storyboard) continue;
            var slide = storyboard.Children.OfType<DoubleAnimationUsingKeyFrames>()
                .FirstOrDefault(animation => Storyboard.GetTargetName(animation) == "ContentTransform" &&
                    Storyboard.GetTargetProperty(animation) == "TranslateX");
            if (slide is not null && slide.KeyFrames.Count > 0) slides[opening] = slide;
        }
        if (slides.Count != 2) return;
        // Keep the template's named transform available to its storyboards, but
        // detach it from rendering. Right-aligned width animation moves only the
        // left edge, without two animation clocks fighting over the right edge.
        detachedNavigationContentTransform = content.RenderTransform;
        content.RenderTransform = null;
        Storyboard? resize = null;
        void Animate(bool opening)
        {
            resize?.Stop();
            if (split.DisplayMode is not (SplitViewDisplayMode.CompactInline or SplitViewDisplayMode.Inline) ||
                !slides.TryGetValue(opening, out var slide)) return;
            double target = Math.Max(0, root.ActualWidth - (opening ? split.OpenPaneLength : split.CompactPaneLength));
            var width = new DoubleAnimationUsingKeyFrames { EnableDependentAnimation = true, FillBehavior = FillBehavior.Stop };
            foreach (var frame in slide.KeyFrames)
            {
                DoubleKeyFrame copy = frame switch
                {
                    SplineDoubleKeyFrame spline => new SplineDoubleKeyFrame
                    {
                        KeySpline = new KeySpline { ControlPoint1 = spline.KeySpline.ControlPoint1, ControlPoint2 = spline.KeySpline.ControlPoint2 }
                    },
                    DiscreteDoubleKeyFrame => new DiscreteDoubleKeyFrame(),
                    _ => new LinearDoubleKeyFrame()
                };
                copy.KeyTime = frame.KeyTime;
                copy.Value = Math.Max(0, target - frame.Value);
                width.KeyFrames.Add(copy);
            }
            Storyboard.SetTarget(width, content);
            Storyboard.SetTargetProperty(width, "Width");
            var alignment = new ObjectAnimationUsingKeyFrames
            {
                FillBehavior = FillBehavior.Stop,
                Duration = new Duration(slide.KeyFrames.Last().KeyTime.TimeSpan)
            };
            alignment.KeyFrames.Add(new DiscreteObjectKeyFrame { Value = HorizontalAlignment.Right, KeyTime = TimeSpan.Zero });
            Storyboard.SetTarget(alignment, content);
            Storyboard.SetTargetProperty(alignment, "HorizontalAlignment");
            resize = new Storyboard();
            resize.Children.Add(width);
            resize.Children.Add(alignment);
            resize.Begin();
        }
        Shell.PaneOpening += (_, _) => Animate(true);
        Shell.PaneClosing += (_, _) => Animate(false);
        navigationAnimationConfigured = true;
    }
}
