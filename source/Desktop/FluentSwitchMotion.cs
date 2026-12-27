using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MROToolkit.Desktop;

public static class FluentSwitchMotion
{
    private const double NormalScale = 0.6;
    private const double HoverScale = 0.7;
    private const double PressedScale = 0.5;
    private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(167);
    private static readonly ConditionalWeakTable<CheckBox, SwitchState> States = new();

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(FluentSwitchMotion),
        new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject element) =>
        (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) =>
        element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs args)
    {
        if (dependencyObject is not CheckBox box)
        {
            return;
        }

        if (args.NewValue is true)
        {
            if (States.TryGetValue(box, out _))
            {
                return;
            }
            SwitchState state = new(box);
            States.Add(box, state);
            state.Attach();
            return;
        }

        if (States.TryGetValue(box, out SwitchState? existing))
        {
            existing.Detach();
            States.Remove(box);
        }
    }

    private sealed class SwitchState
    {
        private readonly CheckBox _box;
        private FrameworkElement? _knob;
        private FrameworkElement? _track;
        private ScaleTransform? _scale;
        private TranslateTransform? _translate;
        private double _travel;

        internal SwitchState(CheckBox box)
        {
            _box = box;
        }

        internal void Attach()
        {
            _box.Loaded += OnLoaded;
            _box.Unloaded += OnUnloaded;
            _box.MouseEnter += OnMouseStateChanged;
            _box.MouseLeave += OnMouseStateChanged;
            _box.MouseLeftButtonDown += OnMouseButtonStateChanged;
            _box.MouseLeftButtonUp += OnMouseButtonStateChanged;
            _box.LostMouseCapture += OnMouseStateChanged;
            _box.KeyDown += OnKeyStateChanged;
            _box.KeyUp += OnKeyStateChanged;
            _box.LostKeyboardFocus += OnLostKeyboardFocus;
            _box.Checked += OnCheckedChanged;
            _box.Unchecked += OnCheckedChanged;
            _box.IsEnabledChanged += OnEnabledChanged;
            if (_box.IsLoaded)
            {
                BindTemplateParts();
            }
        }

        internal void Detach()
        {
            _box.Loaded -= OnLoaded;
            _box.Unloaded -= OnUnloaded;
            _box.MouseEnter -= OnMouseStateChanged;
            _box.MouseLeave -= OnMouseStateChanged;
            _box.MouseLeftButtonDown -= OnMouseButtonStateChanged;
            _box.MouseLeftButtonUp -= OnMouseButtonStateChanged;
            _box.LostMouseCapture -= OnMouseStateChanged;
            _box.KeyDown -= OnKeyStateChanged;
            _box.KeyUp -= OnKeyStateChanged;
            _box.LostKeyboardFocus -= OnLostKeyboardFocus;
            _box.Checked -= OnCheckedChanged;
            _box.Unchecked -= OnCheckedChanged;
            _box.IsEnabledChanged -= OnEnabledChanged;
            ClearTemplateParts();
        }

        private void OnLoaded(object sender, RoutedEventArgs e) => BindTemplateParts();

        private void OnUnloaded(object sender, RoutedEventArgs e) => ClearTemplateParts();

        private void BindTemplateParts()
        {
            _box.ApplyTemplate();
            _track = _box.Template?.FindName("PART_Track", _box) as FrameworkElement;
            _knob = _box.Template?.FindName("PART_Knob", _box) as FrameworkElement;
            if (_track == null || _knob == null)
            {
                ClearTemplateParts();
                return;
            }

            double trackWidth = double.IsNaN(_track.Width) ? _track.ActualWidth : _track.Width;
            double knobWidth = double.IsNaN(_knob.Width) ? _knob.ActualWidth : _knob.Width;
            _travel = Math.Max(0, trackWidth - knobWidth);
            _knob.RenderTransformOrigin = new Point(0.5, 0.5);
            _scale = new ScaleTransform(NormalScale, NormalScale);
            _translate = new TranslateTransform(_box.IsChecked == true ? _travel : 0, 0);
            TransformGroup group = new();
            group.Children.Add(_scale);
            group.Children.Add(_translate);
            _knob.RenderTransform = group;
            Update(animate: false);
        }

        private void ClearTemplateParts()
        {
            _track = null;
            _knob = null;
            _scale = null;
            _translate = null;
        }

        private void OnMouseStateChanged(object sender, MouseEventArgs e) => Update(animate: true);

        private void OnMouseButtonStateChanged(object sender, MouseButtonEventArgs e) => Update(animate: true);

        private void OnKeyStateChanged(object sender, KeyEventArgs e) => Update(animate: true);

        private void OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => Update(animate: true);

        private void OnCheckedChanged(object sender, RoutedEventArgs e) => Update(animate: true);

        private void OnEnabledChanged(object sender, DependencyPropertyChangedEventArgs e) => Update(animate: true);

        private void Update(bool animate)
        {
            if (_scale == null || _translate == null)
            {
                return;
            }

            double targetScale = _box.IsPressed
                ? PressedScale
                : _box.IsMouseOver && _box.IsEnabled ? HoverScale : NormalScale;
            double targetX = _box.IsChecked == true ? _travel : 0;
            Animate(_scale, ScaleTransform.ScaleXProperty, targetScale, animate);
            Animate(_scale, ScaleTransform.ScaleYProperty, targetScale, animate);
            Animate(_translate, TranslateTransform.XProperty, targetX, animate);
        }

        private static void Animate(Transform transform, DependencyProperty property, double target, bool animate)
        {
            double current = (double)transform.GetValue(property);
            transform.BeginAnimation(property, null);
            transform.SetValue(property, target);
            if (!animate || Math.Abs(current - target) < 0.001)
            {
                return;
            }

            DoubleAnimation animation = new(current, target, Duration)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            transform.BeginAnimation(property, animation);
        }
    }
}
