using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MROToolkit.Desktop;

public static class FluentSliderMotion
{
    private const double NormalScale = 0.86;
    private const double HoverScale = 1.167;
    private const double PressedScale = 0.71;
    private const double DisabledScale = 1.167;
    private static readonly TimeSpan FastDuration = TimeSpan.FromMilliseconds(167);
    private static readonly TimeSpan NormalDuration = TimeSpan.FromMilliseconds(250);
    private static readonly ConditionalWeakTable<Slider, SliderState> States = new();

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(FluentSliderMotion),
        new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject element) =>
        (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) =>
        element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs args)
    {
        if (dependencyObject is not Slider slider)
        {
            return;
        }

        if (args.NewValue is true)
        {
            if (States.TryGetValue(slider, out _))
            {
                return;
            }

            SliderState state = new(slider);
            States.Add(slider, state);
            state.Attach();
            return;
        }

        if (States.TryGetValue(slider, out SliderState? existing))
        {
            existing.Detach();
            States.Remove(slider);
        }
    }

    private sealed class SliderState
    {
        private readonly Slider _slider;
        private Thumb? _thumb;
        private ScaleTransform? _scale;
        private bool _dragging;

        internal SliderState(Slider slider)
        {
            _slider = slider;
        }

        internal void Attach()
        {
            _slider.Loaded += OnLoaded;
            _slider.Unloaded += OnUnloaded;
            _slider.MouseEnter += OnMouseStateChanged;
            _slider.MouseLeave += OnMouseStateChanged;
            _slider.IsEnabledChanged += OnEnabledChanged;
            if (_slider.IsLoaded)
            {
                BindTemplateParts();
            }
        }

        internal void Detach()
        {
            _slider.Loaded -= OnLoaded;
            _slider.Unloaded -= OnUnloaded;
            _slider.MouseEnter -= OnMouseStateChanged;
            _slider.MouseLeave -= OnMouseStateChanged;
            _slider.IsEnabledChanged -= OnEnabledChanged;
            ClearTemplateParts();
        }

        private void OnLoaded(object sender, RoutedEventArgs e) => BindTemplateParts();

        private void OnUnloaded(object sender, RoutedEventArgs e) => ClearTemplateParts();

        private void BindTemplateParts()
        {
            ClearTemplateParts();
            _slider.ApplyTemplate();
            if (_slider.Template?.FindName("PART_Thumb", _slider) is not Thumb thumb)
            {
                return;
            }

            thumb.ApplyTemplate();
            if (thumb.Template?.FindName("PART_ThumbInner", thumb) is not FrameworkElement inner ||
                inner.RenderTransform is not ScaleTransform scale)
            {
                return;
            }

            ScaleTransform animatedScale = scale.IsFrozen ? scale.Clone() : scale;
            if (!ReferenceEquals(animatedScale, scale))
            {
                inner.RenderTransform = animatedScale;
            }

            _thumb = thumb;
            _scale = animatedScale;
            _thumb.DragStarted += OnDragStarted;
            _thumb.DragCompleted += OnDragCompleted;
            Update(animate: false);
        }

        private void ClearTemplateParts()
        {
            if (_thumb != null)
            {
                _thumb.DragStarted -= OnDragStarted;
                _thumb.DragCompleted -= OnDragCompleted;
            }

            _thumb = null;
            _scale = null;
            _dragging = false;
        }

        private void OnMouseStateChanged(object sender, MouseEventArgs e) => Update(animate: true);

        private void OnEnabledChanged(object sender, DependencyPropertyChangedEventArgs e) => Update(animate: true);

        private void OnDragStarted(object sender, DragStartedEventArgs e)
        {
            _dragging = true;
            Update(animate: true);
        }

        private void OnDragCompleted(object sender, DragCompletedEventArgs e)
        {
            _dragging = false;
            Update(animate: true);
        }

        private void Update(bool animate)
        {
            if (_scale == null)
            {
                return;
            }

            double targetScale;
            TimeSpan duration;
            if (!_slider.IsEnabled)
            {
                targetScale = DisabledScale;
                duration = FastDuration;
            }
            else if (_dragging || _thumb?.IsDragging == true)
            {
                targetScale = PressedScale;
                duration = NormalDuration;
            }
            else if (_slider.IsMouseOver || _thumb?.IsMouseOver == true)
            {
                targetScale = HoverScale;
                duration = NormalDuration;
            }
            else
            {
                targetScale = NormalScale;
                duration = FastDuration;
            }

            Animate(_scale, ScaleTransform.ScaleXProperty, targetScale, duration, animate);
            Animate(_scale, ScaleTransform.ScaleYProperty, targetScale, duration, animate);
        }

        private static void Animate(
            ScaleTransform transform,
            DependencyProperty property,
            double target,
            TimeSpan duration,
            bool animate)
        {
            double current = (double)transform.GetValue(property);
            transform.BeginAnimation(property, null);
            transform.SetValue(property, target);
            if (!animate || Math.Abs(current - target) < 0.001)
            {
                return;
            }

            DoubleAnimation animation = new(current, target, duration)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            transform.BeginAnimation(property, animation);
        }
    }
}
