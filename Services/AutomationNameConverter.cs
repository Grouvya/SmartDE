using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;

namespace GrouvyaDesktop.Services
{
    /// <summary>Uses a control's visible tooltip when available, otherwise
    /// derives its UI Automation name from the displayed text.</summary>
    public sealed class AutomationNameConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not FrameworkElement element) return DependencyProperty.UnsetValue;
            string? tooltip = ExtractText(element.ToolTip, 0);
            if (!string.IsNullOrWhiteSpace(tooltip)) return tooltip;

            object? content = element switch
            {
                TextBox textBox => textBox.Text,
                ComboBox comboBox => comboBox.SelectionBoxItem,
                ContentControl contentControl => contentControl.Content,
                _ => null
            };
            string? label = ExtractText(content, 0);
            return string.IsNullOrWhiteSpace(label) ? DependencyProperty.UnsetValue : label;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            Binding.DoNothing;

        private static string? ExtractText(object? value, int depth)
        {
            if (depth > 5 || value == null) return null;
            if (value is string text) return text.Trim();
            if (value is TextBlock textBlock) return textBlock.Text.Trim();
            if (value is AccessText accessText) return accessText.Text.Trim();
            if (value is Run run) return run.Text.Trim();
            if (value is ContentControl control) return ExtractText(control.Content, depth + 1);
            if (value is Panel panel)
            {
                foreach (UIElement child in panel.Children)
                {
                    string? childText = ExtractText(child, depth + 1);
                    if (!string.IsNullOrWhiteSpace(childText)) return childText;
                }
            }
            if (value is FrameworkElement element)
            {
                foreach (object child in LogicalTreeHelper.GetChildren(element))
                {
                    string? childText = ExtractText(child, depth + 1);
                    if (!string.IsNullOrWhiteSpace(childText)) return childText;
                }
            }
            return null;
        }
    }
}
