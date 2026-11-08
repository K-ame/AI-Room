using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace AIRoom.Shell.Localization
{
    /// <summary>
    /// Attached property that binds a control's visible text to a catalog key and refreshes it when
    /// the language changes. Usage: loc:Loc.Key="nav.home".
    /// </summary>
    public static class Loc
    {
        public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached(
            "Key", typeof(string), typeof(Loc), new PropertyMetadata(null, OnKeyChanged));

        public static readonly DependencyProperty ToolTipProperty = DependencyProperty.RegisterAttached(
            "ToolTip", typeof(string), typeof(Loc), new PropertyMetadata(null, OnToolTipChanged));

        public static void SetKey(DependencyObject element, string value)
        {
            element.SetValue(KeyProperty, value);
        }

        public static string GetKey(DependencyObject element)
        {
            return (string)element.GetValue(KeyProperty);
        }

        public static void SetToolTip(DependencyObject element, string value)
        {
            element.SetValue(ToolTipProperty, value);
        }

        public static string GetToolTip(DependencyObject element)
        {
            return (string)element.GetValue(ToolTipProperty);
        }

        private static void OnKeyChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
        {
            string key = e.NewValue as string;
            if (string.IsNullOrEmpty(key)) return;

            Binding binding = CreateBinding(key);
            if (element is Window window)
                window.SetBinding(Window.TitleProperty, binding);
            else if (element is HeaderedItemsControl headered)
                headered.SetBinding(HeaderedItemsControl.HeaderProperty, binding);
            else if (element is TextBlock textBlock)
                textBlock.SetBinding(TextBlock.TextProperty, binding);
            else if (element is ContentControl contentControl)
                contentControl.SetBinding(ContentControl.ContentProperty, binding);
        }

        private static void OnToolTipChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
        {
            string key = e.NewValue as string;
            if (string.IsNullOrEmpty(key) || !(element is FrameworkElement frameworkElement)) return;
            frameworkElement.SetBinding(FrameworkElement.ToolTipProperty, CreateBinding(key));
        }

        private static Binding CreateBinding(string key)
        {
            return new Binding("[" + key + "]")
            {
                Source = LocalizationManager.Instance,
                Mode = BindingMode.OneWay
            };
        }
    }
}
