using System;
using System.Windows;
using System.Windows.Controls;
using GrouvyaDesktop.Models;

namespace GrouvyaDesktop.Views
{
    /// <summary>
    /// A recycling ListBox for the Start Menu's mixed app and section rows.
    /// Row visuals are created only when WPF realizes a visible container.
    /// </summary>
    public sealed class VirtualizingAppListBox : ListBox
    {
        public Func<object, FrameworkElement>? RowFactory { get; set; }

        protected override bool IsItemItsOwnContainerOverride(object item) => item is ListBoxItem;

        protected override DependencyObject GetContainerForItemOverride() => new ListBoxItem();

        protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
        {
            base.PrepareContainerForItemOverride(element, item);
            if (element is not ListBoxItem container) return;

            container.Content = RowFactory?.Invoke(item) ?? item;
            // App tiles can live inside a custom grouped row (created by RowFactory),
            // so disabling non-AppEntry containers here also disables every tile
            // nested in that row and prevents its mouse handlers from firing.
            container.IsEnabled = true;
            container.Focusable = item is AppEntry;
            container.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        }

        protected override void ClearContainerForItemOverride(DependencyObject element, object item)
        {
            base.ClearContainerForItemOverride(element, item);
            if (element is ListBoxItem container)
            {
                container.Content = null;
                container.IsEnabled = true;
            }
        }
    }
}
