using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Global WPF color-emoji renderer backed by Emoji Folder Icon's SkiaSharp/HarfBuzz
    /// engine (<see cref="EmojiFolderIconService.TryRenderEmojiIcon"/>).
    /// Automatically upgrades emojis across all <see cref="TextBlock"/>s, <see cref="ContentPresenter"/>s
    /// (Buttons, MenuItems, CheckBoxes, ListBoxItems, ComboBoxItems, ToolTips), data-bound text,
    /// and multi-Run blocks (preserving Hyperlinks) across the entire Smart DE interface while
    /// keeping monochrome UI chrome symbols (✕, ✓, ★, ☆, ☰, ✎, Segoe MDL2/Fluent icons) crisp.
    /// </summary>
    public static class AppColorEmojiService
    {
        private static bool _initialized;

        private static readonly DependencyPropertyDescriptor? TextDescriptor =
            DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));

        private static readonly DependencyPropertyDescriptor? ContentDescriptor =
            DependencyPropertyDescriptor.FromProperty(ContentPresenter.ContentProperty, typeof(ContentPresenter));

        private static readonly DependencyPropertyDescriptor? AccessTextDescriptor =
            DependencyPropertyDescriptor.FromProperty(AccessText.TextProperty, typeof(AccessText));

        private sealed class HookState
        {
            public bool IsUpdating;
            public bool HasColorEmojiInlines;
            public bool BindingMigrated;
            public string? LastRenderedText;
            public string? LastStrippedText;
            public EventHandler? TextChangedHandler;
            public ContentPresenter? Presenter;
            public EventHandler? PresenterContentHandler;
            public AccessText? AccessOwner;
            public EventHandler? AccessTextHandler;
        }

        public static readonly DependencyProperty IsEnabledProperty =
            DependencyProperty.RegisterAttached(
                "IsEnabled",
                typeof(bool),
                typeof(AppColorEmojiService),
                new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.Inherits));

        public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);
        public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

        private static readonly DependencyProperty HookStateProperty =
            DependencyProperty.RegisterAttached(
                "HookState",
                typeof(HookState),
                typeof(AppColorEmojiService),
                new PropertyMetadata(null));

        private static readonly DependencyProperty BoundSourceTextProperty =
            DependencyProperty.RegisterAttached(
                "BoundSourceText",
                typeof(object),
                typeof(AppColorEmojiService),
                new PropertyMetadata(null, OnBoundSourceTextChanged));

        private static readonly List<WeakReference<ColorEmojiTextBoxAdorner>> ActiveTextBoxAdorners = new();

        private static readonly DependencyProperty TextBoxAdornerProperty =
            DependencyProperty.RegisterAttached(
                "TextBoxAdorner",
                typeof(ColorEmojiTextBoxAdorner),
                typeof(AppColorEmojiService),
                new PropertyMetadata(null));

        public static void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            EventManager.RegisterClassHandler(
                typeof(TextBlock),
                FrameworkElement.LoadedEvent,
                new RoutedEventHandler(OnTextBlockLoaded),
                handledEventsToo: true);

            EventManager.RegisterClassHandler(
                typeof(TextBlock),
                FrameworkElement.UnloadedEvent,
                new RoutedEventHandler(OnTextBlockUnloaded),
                handledEventsToo: true);

            // Live full-color emoji rendering while typing/editing in every TextBox across the app
            EventManager.RegisterClassHandler(
                typeof(TextBox),
                FrameworkElement.LoadedEvent,
                new RoutedEventHandler(OnTextBoxLoaded),
                handledEventsToo: true);

            EventManager.RegisterClassHandler(
                typeof(TextBox),
                FrameworkElement.UnloadedEvent,
                new RoutedEventHandler(OnTextBoxUnloaded),
                handledEventsToo: true);

            EventManager.RegisterClassHandler(
                typeof(TextBox),
                TextBoxBase.TextChangedEvent,
                new TextChangedEventHandler(OnTextBoxTextChanged),
                handledEventsToo: true);

            EventManager.RegisterClassHandler(
                typeof(TextBox),
                TextBoxBase.SelectionChangedEvent,
                new RoutedEventHandler(OnTextBoxVisualChanged),
                handledEventsToo: true);

            EventManager.RegisterClassHandler(
                typeof(TextBox),
                FrameworkElement.SizeChangedEvent,
                new SizeChangedEventHandler(OnTextBoxSizeChanged),
                handledEventsToo: true);

            EventManager.RegisterClassHandler(
                typeof(TextBox),
                ScrollViewer.ScrollChangedEvent,
                new ScrollChangedEventHandler(OnTextBoxScrollChanged),
                handledEventsToo: true);

            EventManager.RegisterClassHandler(
                typeof(TextBox),
                UIElement.GotKeyboardFocusEvent,
                new RoutedEventHandler(OnTextBoxVisualChanged),
                handledEventsToo: true);

            EventManager.RegisterClassHandler(
                typeof(TextBox),
                UIElement.LostKeyboardFocusEvent,
                new RoutedEventHandler(OnTextBoxVisualChanged),
                handledEventsToo: true);

            ThemeEngine.ThemeChanged += () =>
            {
                Application.Current?.Dispatcher?.BeginInvoke(() =>
                {
                    for (int i = ActiveTextBoxAdorners.Count - 1; i >= 0; i--)
                    {
                        if (ActiveTextBoxAdorners[i].TryGetTarget(out var adorner))
                            adorner.InvalidateVisual();
                        else
                            ActiveTextBoxAdorners.RemoveAt(i);
                    }
                });
            };
        }

        /// <summary>
        /// Appends styled text to a FlowDocument/Paragraph InlineCollection (such as the
        /// dropdown terminal RichTextBox), replacing any color emojis with Emoji Folder Icon bitmaps.
        /// </summary>
        public static void AppendColoredInlines(InlineCollection target, string segment, double fontSize, Brush foreground, FontWeight weight)
        {
            if (string.IsNullOrEmpty(segment)) return;
            if (!ContainsColorEmoji(segment))
            {
                target.Add(new Run(segment) { Foreground = foreground, FontWeight = weight });
                return;
            }
            var inlines = BuildInlines(segment, fontSize, foreground, weight, null, out _);
            foreach (var inline in inlines)
                target.Add(inline);
        }

        private static bool ShouldSkipTextBox(TextBox tb)
        {
            if (!GetIsEnabled(tb)) return true;
            string? font = tb.FontFamily?.Source;
            if (!string.IsNullOrEmpty(font) &&
                (font.Contains("MDL2", StringComparison.OrdinalIgnoreCase) ||
                 font.Contains("Fluent Icons", StringComparison.OrdinalIgnoreCase) ||
                 font.Contains("Marlett", StringComparison.OrdinalIgnoreCase) ||
                 font.Contains("Webdings", StringComparison.OrdinalIgnoreCase) ||
                 font.Contains("Wingdings", StringComparison.OrdinalIgnoreCase)))
                return true;
            return false;
        }

        private static void OnTextBoxLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is not TextBox tb || ShouldSkipTextBox(tb)) return;
            if (ContainsColorEmoji(tb.Text))
                EnsureTextBoxAdorner(tb)?.InvalidateVisual();
        }

        private static void OnTextBoxUnloaded(object sender, RoutedEventArgs e)
        {
            if (sender is not TextBox tb) return;
            DetachTextBoxAdorner(tb);
        }

        private static void OnTextBoxTextChanged(object sender, TextChangedEventArgs e)
        {
            if (sender is not TextBox tb || ShouldSkipTextBox(tb)) return;
            var existing = (ColorEmojiTextBoxAdorner?)tb.GetValue(TextBoxAdornerProperty);
            if (ContainsColorEmoji(tb.Text))
            {
                var adorner = existing ?? EnsureTextBoxAdorner(tb);
                if (adorner != null)
                {
                    adorner.InvalidateVisual();
                    tb.Dispatcher.BeginInvoke(adorner.InvalidateVisual, System.Windows.Threading.DispatcherPriority.Render);
                }
            }
            else if (existing != null)
            {
                existing.InvalidateVisual();
            }
        }

        private static void OnTextBoxVisualChanged(object sender, RoutedEventArgs e)
        {
            if (sender is not TextBox tb) return;
            var adorner = (ColorEmojiTextBoxAdorner?)tb.GetValue(TextBoxAdornerProperty);
            if (adorner != null && ContainsColorEmoji(tb.Text))
                adorner.InvalidateVisual();
        }

        private static void OnTextBoxSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is not TextBox tb) return;
            var adorner = (ColorEmojiTextBoxAdorner?)tb.GetValue(TextBoxAdornerProperty);
            if (adorner != null && ContainsColorEmoji(tb.Text))
                adorner.InvalidateVisual();
        }

        private static void OnTextBoxScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (sender is not TextBox tb) return;
            var adorner = (ColorEmojiTextBoxAdorner?)tb.GetValue(TextBoxAdornerProperty);
            if (adorner != null && ContainsColorEmoji(tb.Text))
                adorner.InvalidateVisual();
        }

        public static ColorEmojiTextBoxAdorner? EnsureTextBoxAdorner(TextBox tb)
        {
            if (tb.GetValue(TextBoxAdornerProperty) is ColorEmojiTextBoxAdorner existing)
                return existing;

            try
            {
                var layer = AdornerLayer.GetAdornerLayer(tb);
                if (layer == null) return null;

                var adorner = new ColorEmojiTextBoxAdorner(tb) { HostLayer = layer };
                layer.Add(adorner);
                tb.SetValue(TextBoxAdornerProperty, adorner);
                ActiveTextBoxAdorners.Add(new WeakReference<ColorEmojiTextBoxAdorner>(adorner));
                return adorner;
            }
            catch { return null; }
        }

        private static void DetachTextBoxAdorner(TextBox tb)
        {
            try
            {
                if (tb.GetValue(TextBoxAdornerProperty) is not ColorEmojiTextBoxAdorner adorner)
                    return;
                tb.ClearValue(TextBoxAdornerProperty);
                var layer = adorner.HostLayer ?? AdornerLayer.GetAdornerLayer(tb);
                layer?.Remove(adorner);
                adorner.HostLayer = null;
                for (int i = ActiveTextBoxAdorners.Count - 1; i >= 0; i--)
                {
                    if (!ActiveTextBoxAdorners[i].TryGetTarget(out var target) || ReferenceEquals(target, adorner))
                        ActiveTextBoxAdorners.RemoveAt(i);
                }
            }
            catch { }
        }

        /// <summary>
        /// Non-interactive WPF Adorner that overlays crisp full-color Emoji Folder Icon
        /// bitmaps directly over monochrome emoji glyphs inside any <see cref="TextBox"/>
        /// while preserving native caret, selection, copy/paste, undo/redo, wrapping, and scrolling.
        /// </summary>
        public sealed class ColorEmojiTextBoxAdorner : Adorner
        {
            private readonly TextBox _textBox;
            internal AdornerLayer? HostLayer { get; set; }

            public ColorEmojiTextBoxAdorner(TextBox adornedElement) : base(adornedElement)
            {
                _textBox = adornedElement;
                IsHitTestVisible = false;
                RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
                SnapsToDevicePixels = true;
            }

            protected override void OnRender(DrawingContext dc)
            {
                base.OnRender(dc);
                if (!_textBox.IsVisible) return;

                string text = _textBox.Text;
                if (string.IsNullOrEmpty(text) || !ContainsColorEmoji(text))
                    return;

                try
                {
                    Rect clipRect = ResolveViewportClip(_textBox);
                    if (clipRect.Width <= 1 || clipRect.Height <= 1) return;

                    int rangeStart = 0;
                    int rangeEnd = text.Length;
                    int firstLine = _textBox.GetFirstVisibleLineIndex();
                    int lastLine = _textBox.GetLastVisibleLineIndex();
                    if (firstLine >= 0 && lastLine >= firstLine)
                    {
                        int s = _textBox.GetCharacterIndexFromLineIndex(firstLine);
                        int eLineStart = _textBox.GetCharacterIndexFromLineIndex(lastLine);
                        int eLineLen = _textBox.GetLineLength(lastLine);
                        if (s >= 0 && eLineStart >= 0 && eLineLen >= 0)
                        {
                            rangeStart = Math.Clamp(s, 0, text.Length);
                            rangeEnd = Math.Clamp(eLineStart + eLineLen, rangeStart, text.Length);
                        }
                    }

                    if (rangeEnd <= rangeStart) return;
                    string slice = rangeStart == 0 && rangeEnd == text.Length
                        ? text
                        : text.Substring(rangeStart, rangeEnd - rangeStart);
                    if (!ContainsColorEmoji(slice)) return;

                    var maskBrush = ResolveOpaqueMaskBrush(_textBox);
                    Brush? selBrush = null;
                    int selStart = _textBox.SelectionStart;
                    int selEnd = selStart + _textBox.SelectionLength;
                    if (_textBox.SelectionLength > 0 && _textBox.SelectionBrush != null)
                    {
                        selBrush = _textBox.SelectionBrush.Clone();
                        selBrush.Opacity = Math.Clamp(_textBox.SelectionOpacity, 0.15, 0.85);
                        selBrush.Freeze();
                    }

                    bool hasCaret = _textBox.IsKeyboardFocused && _textBox.SelectionLength == 0;
                    int caretIndex = hasCaret ? _textBox.CaretIndex : -1;

                    dc.PushClip(new RectangleGeometry(clipRect));
                    try
                    {
                        var enumerator = StringInfo.GetTextElementEnumerator(slice);
                        while (enumerator.MoveNext())
                        {
                            string elem = enumerator.GetTextElement();
                            if (!IsColorEmojiElement(elem)) continue;

                            int charIdx = rangeStart + enumerator.ElementIndex;
                            int elemEndIdx = Math.Min(charIdx + elem.Length - 1, text.Length - 1);

                            Rect startRect = _textBox.GetRectFromCharacterIndex(charIdx, trailingEdge: false);
                            Rect endRect = _textBox.GetRectFromCharacterIndex(elemEndIdx, trailingEdge: true);
                            if (startRect.IsEmpty || endRect.IsEmpty ||
                                double.IsNaN(startRect.Left) || double.IsInfinity(startRect.Left) ||
                                startRect.Height <= 0)
                                continue;

                            double x = Math.Min(startRect.Left, endRect.Left);
                            double y = startRect.Top;
                            double glyphH = startRect.Height;
                            double glyphW = Math.Abs(endRect.Top - startRect.Top) > glyphH * 0.5
                                ? glyphH
                                : Math.Max(Math.Abs(endRect.Right - startRect.Left), glyphH * 0.85);

                            if (x + glyphW < clipRect.Left || x > clipRect.Right ||
                                y + glyphH < clipRect.Top || y > clipRect.Bottom)
                                continue;

                            double iconSide = Math.Clamp(Math.Min(glyphW, glyphH) * 0.94, 11.0, 48.0);
                            int renderPx = iconSide <= 22.0 ? 64 : 96;
                            var bmp = EmojiFolderIconService.TryRenderEmojiIcon(elem, renderPx);
                            if (bmp == null) continue;

                            double maskL = x;
                            double maskR = x + glyphW;
                            if (hasCaret)
                            {
                                if (caretIndex == charIdx) maskL += 1.2;
                                if (caretIndex == charIdx + elem.Length) maskR -= 1.2;
                            }
                            if (maskR > maskL + 0.5)
                            {
                                var maskRect = new Rect(maskL, y + 0.5, maskR - maskL, Math.Max(1.0, glyphH - 1.0));
                                dc.DrawRectangle(maskBrush, null, maskRect);
                                if (selBrush != null && charIdx >= selStart && charIdx < selEnd)
                                    dc.DrawRectangle(selBrush, null, maskRect);
                            }

                            double ix = x + (glyphW - iconSide) / 2.0;
                            double iy = y + (glyphH - iconSide) / 2.0;
                            dc.DrawImage(bmp, new Rect(ix, iy, iconSide, iconSide));
                        }
                    }
                    finally
                    {
                        dc.Pop();
                    }
                }
                catch { }
            }

            private static Rect ResolveViewportClip(TextBox tb)
            {
                try
                {
                    if (tb.Template?.FindName("PART_ContentHost", tb) is FrameworkElement host &&
                        host.ActualWidth > 1 && host.ActualHeight > 1)
                    {
                        var origin = host.TranslatePoint(new Point(0, 0), tb);
                        return new Rect(origin, new Size(host.ActualWidth, host.ActualHeight));
                    }
                }
                catch { }
                return new Rect(0, 0, tb.ActualWidth, tb.ActualHeight);
            }

            private static SolidColorBrush ResolveOpaqueMaskBrush(TextBox tb)
            {
                Color baseBg = ThemeEngine.GetEffectiveBackgroundColor();
                Color? found = TryExtractSolidColor(tb.Background);

                if (found == null || found.Value.A < 12)
                {
                    DependencyObject? cur = VisualTreeHelper.GetParent(tb);
                    int depth = 0;
                    while (cur != null && depth++ < 10)
                    {
                        Brush? b = cur switch
                        {
                            Border border => border.Background,
                            Panel panel => panel.Background,
                            Control ctrl => ctrl.Background,
                            _ => null
                        };
                        var col = TryExtractSolidColor(b);
                        if (col.HasValue && col.Value.A >= 12)
                        {
                            found = col;
                            break;
                        }
                        cur = VisualTreeHelper.GetParent(cur);
                    }
                }

                Color c = found ?? baseBg;
                if (c.A < 255)
                {
                    double a = c.A / 255.0;
                    c = Color.FromRgb(
                        (byte)Math.Clamp(c.R * a + baseBg.R * (1.0 - a), 0, 255),
                        (byte)Math.Clamp(c.G * a + baseBg.G * (1.0 - a), 0, 255),
                        (byte)Math.Clamp(c.B * a + baseBg.B * (1.0 - a), 0, 255));
                }
                else
                {
                    c = Color.FromRgb(c.R, c.G, c.B);
                }

                var brush = new SolidColorBrush(c);
                brush.Freeze();
                return brush;
            }

            private static Color? TryExtractSolidColor(Brush? brush)
            {
                if (brush is SolidColorBrush sb)
                    return sb.Color;
                if (brush is LinearGradientBrush lg && lg.GradientStops.Count > 0)
                    return lg.GradientStops[0].Color;
                return null;
            }
        }

        private static void OnTextBlockLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is not TextBlock tb) return;
            if (ShouldSkip(tb)) return;

            try
            {
                var state = GetOrCreateState(tb);

                if (tb.TemplatedParent is ContentPresenter cp)
                {
                    HookContentPresenter(tb, cp, state);
                    if (cp.Content is string cpStr)
                        ApplyTextToTextBlock(tb, state, cpStr);
                    return;
                }

                if (VisualTreeHelper.GetParent(tb) is AccessText accessText)
                {
                    HookAccessText(tb, accessText, state);
                    TransformExistingInlines(tb, state);
                    return;
                }

                // Multi-inline XAML TextBlocks (e.g. Run + Hyperlink): transform emoji Runs in place
                if (!state.HasColorEmojiInlines && HasNonPlainInlines(tb))
                {
                    TransformExistingInlines(tb, state);
                    return;
                }

                HookTextProperty(tb, state);

                if (state.BindingMigrated)
                {
                    ApplyTextToTextBlock(tb, state, tb.GetValue(BoundSourceTextProperty)?.ToString() ?? "");
                    return;
                }

                string currentText = tb.Text;
                if (state.HasColorEmojiInlines &&
                    string.Equals(currentText, state.LastStrippedText, StringComparison.Ordinal))
                {
                    // Emojis are already rendered as InlineUIContainers; WPF's tb.Text getter omits them.
                    return;
                }
                if (ContainsColorEmoji(currentText))
                {
                    if (!TryMigrateBinding(tb, state))
                        ApplyTextToTextBlock(tb, state, currentText);
                }
                else if (state.HasColorEmojiInlines)
                {
                    ApplyTextToTextBlock(tb, state, currentText);
                }
            }
            catch { }
        }

        private static void OnTextBlockUnloaded(object sender, RoutedEventArgs e)
        {
            if (sender is not TextBlock tb) return;
            try
            {
                var state = (HookState?)tb.GetValue(HookStateProperty);
                if (state == null) return;

                if (state.TextChangedHandler != null && TextDescriptor != null)
                {
                    TextDescriptor.RemoveValueChanged(tb, state.TextChangedHandler);
                    state.TextChangedHandler = null;
                }
                if (state.Presenter != null && state.PresenterContentHandler != null && ContentDescriptor != null)
                {
                    ContentDescriptor.RemoveValueChanged(state.Presenter, state.PresenterContentHandler);
                    state.PresenterContentHandler = null;
                    state.Presenter = null;
                }
                if (state.AccessOwner != null && state.AccessTextHandler != null && AccessTextDescriptor != null)
                {
                    AccessTextDescriptor.RemoveValueChanged(state.AccessOwner, state.AccessTextHandler);
                    state.AccessTextHandler = null;
                    state.AccessOwner = null;
                }
            }
            catch { }
        }

        private static HookState GetOrCreateState(TextBlock tb)
        {
            var state = (HookState?)tb.GetValue(HookStateProperty);
            if (state == null)
            {
                state = new HookState();
                tb.SetValue(HookStateProperty, state);
            }
            return state;
        }

        private static void HookContentPresenter(TextBlock tb, ContentPresenter cp, HookState state)
        {
            if (state.PresenterContentHandler != null && ReferenceEquals(state.Presenter, cp))
                return;

            if (state.Presenter != null && state.PresenterContentHandler != null && ContentDescriptor != null)
                ContentDescriptor.RemoveValueChanged(state.Presenter, state.PresenterContentHandler);

            state.Presenter = cp;
            state.PresenterContentHandler = (_, _) =>
            {
                if (state.IsUpdating || ShouldSkip(tb)) return;
                try
                {
                    if (cp.Content is string s)
                        ApplyTextToTextBlock(tb, state, s);
                    else if (state.HasColorEmojiInlines)
                    {
                        state.IsUpdating = true;
                        try
                        {
                            tb.Inlines.Clear();
                            state.HasColorEmojiInlines = false;
                            state.LastRenderedText = null;
                        }
                        finally { state.IsUpdating = false; }
                    }
                }
                catch { }
            };
            ContentDescriptor?.AddValueChanged(cp, state.PresenterContentHandler);
        }

        private static void HookAccessText(TextBlock tb, AccessText accessText, HookState state)
        {
            if (state.AccessTextHandler != null && ReferenceEquals(state.AccessOwner, accessText))
                return;

            if (state.AccessOwner != null && state.AccessTextHandler != null && AccessTextDescriptor != null)
                AccessTextDescriptor.RemoveValueChanged(state.AccessOwner, state.AccessTextHandler);

            state.AccessOwner = accessText;
            state.AccessTextHandler = (_, _) =>
            {
                if (state.IsUpdating || ShouldSkip(tb)) return;
                tb.Dispatcher.BeginInvoke(() =>
                {
                    try { TransformExistingInlines(tb, state); }
                    catch { }
                }, System.Windows.Threading.DispatcherPriority.Loaded);
            };
            AccessTextDescriptor?.AddValueChanged(accessText, state.AccessTextHandler);
        }

        private static void HookTextProperty(TextBlock tb, HookState state)
        {
            if (state.TextChangedHandler != null || TextDescriptor == null) return;

            state.TextChangedHandler = (_, _) =>
            {
                if (state.IsUpdating || state.BindingMigrated || ShouldSkip(tb)) return;
                try
                {
                    string text = tb.Text;
                    if (ContainsColorEmoji(text))
                    {
                        if (!TryMigrateBinding(tb, state))
                            ApplyTextToTextBlock(tb, state, text);
                    }
                    else
                    {
                        state.HasColorEmojiInlines = false;
                        state.LastRenderedText = text;
                    }
                }
                catch { }
            };
            TextDescriptor.AddValueChanged(tb, state.TextChangedHandler);
        }

        private static bool TryMigrateBinding(TextBlock tb, HookState state)
        {
            if (state.BindingMigrated) return true;
            var bindingBase = BindingOperations.GetBindingBase(tb, TextBlock.TextProperty);
            if (bindingBase == null) return false;

            if (bindingBase is Binding b && b.Mode is BindingMode.TwoWay or BindingMode.OneWayToSource)
                return false;

            state.BindingMigrated = true;
            BindingOperations.SetBinding(tb, BoundSourceTextProperty, bindingBase);
            // BoundSourceTextProperty callback immediately renders if evaluated; ensure initial render
            string val = tb.GetValue(BoundSourceTextProperty)?.ToString() ?? tb.Text;
            ApplyTextToTextBlock(tb, state, val);
            return true;
        }

        private static void OnBoundSourceTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not TextBlock tb || ShouldSkip(tb)) return;
            var state = GetOrCreateState(tb);
            if (state.IsUpdating) return;
            try
            {
                ApplyTextToTextBlock(tb, state, e.NewValue?.ToString() ?? "");
            }
            catch { }
        }

        private static bool ShouldSkip(TextBlock tb)
        {
            if (!GetIsEnabled(tb)) return true;

            string? font = tb.FontFamily?.Source;
            if (!string.IsNullOrEmpty(font))
            {
                if (font.Contains("MDL2", StringComparison.OrdinalIgnoreCase) ||
                    font.Contains("Fluent Icons", StringComparison.OrdinalIgnoreCase) ||
                    font.Contains("Cascadia", StringComparison.OrdinalIgnoreCase) ||
                    font.Contains("Consolas", StringComparison.OrdinalIgnoreCase) ||
                    font.Contains("Courier", StringComparison.OrdinalIgnoreCase) ||
                    font.Contains("Marlett", StringComparison.OrdinalIgnoreCase) ||
                    font.Contains("Webdings", StringComparison.OrdinalIgnoreCase) ||
                    font.Contains("Wingdings", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool HasNonPlainInlines(TextBlock tb)
        {
            if (tb.Inlines.Count == 0) return false;
            if (tb.Inlines.Count > 1) return true;
            return tb.Inlines.FirstInline is not Run;
        }

        private static void TransformExistingInlines(TextBlock tb, HookState state)
        {
            if (state.IsUpdating) return;
            var snapshot = new List<Inline>(tb.Inlines);
            bool anyChanged = false;

            foreach (var inline in snapshot)
            {
                if (inline is Run r && ContainsColorEmoji(r.Text))
                {
                    anyChanged = true;
                    break;
                }
            }
            if (!anyChanged) return;

            state.IsUpdating = true;
            try
            {
                foreach (var inline in snapshot)
                {
                    if (inline is not Run run || !ContainsColorEmoji(run.Text))
                        continue;

                    var replacement = BuildInlines(
                        run.Text,
                        run.FontSize > 0 ? run.FontSize : tb.FontSize,
                        run.Foreground,
                        run.FontWeight,
                        run.FontStyle,
                        out bool insertedEmoji);

                    if (!insertedEmoji) continue;

                    foreach (var part in replacement)
                        tb.Inlines.InsertBefore(run, part);
                    tb.Inlines.Remove(run);
                    state.HasColorEmojiInlines = true;
                }
            }
            finally { state.IsUpdating = false; }
        }

        public static void ApplyTextToTextBlock(TextBlock tb, string text)
            => ApplyTextToTextBlock(tb, GetOrCreateState(tb), text);

        private static void ApplyTextToTextBlock(TextBlock tb, HookState state, string text)
        {
            text ??= "";
            if (state.IsUpdating) return;
            if (string.Equals(state.LastRenderedText, text, StringComparison.Ordinal) &&
                (state.HasColorEmojiInlines || !ContainsColorEmoji(text)))
                return;

            if (!ContainsColorEmoji(text))
            {
                if (state.HasColorEmojiInlines || state.BindingMigrated)
                {
                    state.IsUpdating = true;
                    try
                    {
                        tb.Inlines.Clear();
                        if (text.Length > 0)
                            tb.Inlines.Add(new Run(text));
                        state.HasColorEmojiInlines = false;
                        state.LastRenderedText = text;
                        state.LastStrippedText = null;
                    }
                    finally { state.IsUpdating = false; }
                }
                else
                {
                    state.LastRenderedText = text;
                }
                return;
            }

            var inlines = BuildInlines(text, tb.FontSize, null, null, null, out bool insertedEmoji);
            if (!insertedEmoji)
            {
                state.LastRenderedText = text;
                return;
            }

            state.IsUpdating = true;
            try
            {
                tb.Inlines.Clear();
                foreach (var inline in inlines)
                    tb.Inlines.Add(inline);
                state.HasColorEmojiInlines = true;
                state.LastRenderedText = text;
                state.LastStrippedText = tb.Text;
            }
            finally { state.IsUpdating = false; }
        }

        private static List<Inline> BuildInlines(
            string text,
            double fontSize,
            Brush? runForeground,
            FontWeight? runWeight,
            FontStyle? runStyle,
            out bool insertedEmoji)
        {
            insertedEmoji = false;
            var result = new List<Inline>();
            var textBuf = new StringBuilder();

            double baseFontSize = fontSize > 0 && !double.IsNaN(fontSize) ? fontSize : 12.0;
            double iconDip = Math.Clamp(baseFontSize * 1.18, 12.0, 44.0);
            int renderPx = iconDip <= 22.0 ? 64 : 96;

            // Collect grapheme elements first so we know if the whole string is emoji-only
            var elements = new List<(string Text, bool IsEmoji)>();
            bool hasNonEmojiText = false;
            var enumerator = StringInfo.GetTextElementEnumerator(text);
            while (enumerator.MoveNext())
            {
                string elem = enumerator.GetTextElement();
                bool isEmoji = IsColorEmojiElement(elem);
                if (!isEmoji && !string.IsNullOrWhiteSpace(elem))
                    hasNonEmojiText = true;
                elements.Add((elem, isEmoji));
            }

            void FlushText()
            {
                if (textBuf.Length == 0) return;
                var run = new Run(textBuf.ToString());
                if (runForeground != null) run.Foreground = runForeground;
                if (runWeight.HasValue) run.FontWeight = runWeight.Value;
                if (runStyle.HasValue) run.FontStyle = runStyle.Value;
                result.Add(run);
                textBuf.Clear();
            }

            double bottomOffset = hasNonEmojiText ? -Math.Round(iconDip * 0.14) : 0;

            foreach (var (elem, isEmoji) in elements)
            {
                if (!isEmoji)
                {
                    textBuf.Append(elem);
                    continue;
                }

                var bmp = EmojiFolderIconService.TryRenderEmojiIcon(elem, renderPx);
                if (bmp == null)
                {
                    textBuf.Append(elem);
                    continue;
                }

                FlushText();
                var img = new Image
                {
                    Source = bmp,
                    Width = iconDip,
                    Height = iconDip,
                    Stretch = Stretch.Uniform,
                    VerticalAlignment = VerticalAlignment.Center,
                    SnapsToDevicePixels = true,
                    IsHitTestVisible = false,
                    Margin = new Thickness(0, 0, 0, bottomOffset)
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

                var container = new InlineUIContainer(img)
                {
                    BaselineAlignment = BaselineAlignment.Center
                };
                result.Add(container);
                insertedEmoji = true;
            }

            FlushText();
            return result;
        }

        /// <summary>
        /// Fast zero-allocation check indicating whether <paramref name="text"/> contains
        /// at least one color emoji that should be rendered with Emoji Folder Icon's engine.
        /// </summary>
        public static bool ContainsColorEmoji(string? text)
        {
            if (string.IsNullOrEmpty(text)) return false;

            bool maybeEmoji = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c >= 0xD800 && c <= 0xDBFF)
                {
                    if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    {
                        int cp = char.ConvertToUtf32(c, text[i + 1]);
                        i++;
                        if (cp >= 0x1F000 && cp <= 0x1FAFF)
                            return true;
                    }
                    continue;
                }
                if (c == '\uFE0F' || c == '\u20E3')
                {
                    maybeEmoji = true;
                    break;
                }
                if (c >= 0x231A && c <= 0x2B55 && IsBmpDefaultColorEmoji(c))
                {
                    maybeEmoji = true;
                    break;
                }
            }

            if (!maybeEmoji) return false;

            var enumerator = StringInfo.GetTextElementEnumerator(text);
            while (enumerator.MoveNext())
            {
                if (IsColorEmojiElement(enumerator.GetTextElement()))
                    return true;
            }
            return false;
        }

        public static bool IsColorEmojiElement(string element)
        {
            if (string.IsNullOrEmpty(element)) return false;

            // Explicit text presentation selector overrides emoji rendering
            if (element.Contains('\uFE0E')) return false;

            // Keycap sequence (0️⃣..9️⃣, #️⃣, *️⃣)
            if (element.Contains('\u20E3')) return true;

            int firstCp = char.IsHighSurrogate(element[0]) && element.Length >= 2 && char.IsLowSurrogate(element[1])
                ? char.ConvertToUtf32(element[0], element[1])
                : element[0];

            // Never touch Private Use Area (Segoe MDL2 Assets / Fluent Icons)
            if (firstCp >= 0xE000 && firstCp <= 0xF8FF)
                return false;

            // All supplementary-plane emojis (Smileys, People, Animals, Food, Travel, Objects, Flags, Extended-A, Skin tones)
            if (firstCp >= 0x1F000 && firstCp <= 0x1FAFF)
                return true;

            // Explicit Emoji Presentation Selector (U+FE0F) on BMP emoji symbols
            if (element.Contains('\uFE0F'))
            {
                if (firstCp >= 0x203C && firstCp <= 0x3299)
                    return true;
            }

            // Default BMP Emoji_Presentation=Yes symbols (even without U+FE0F),
            // intentionally excluding monochrome UI chrome glyphs (✕, ✓, ★, ☆, ☰, ✎, ❐, ✂, arrows, media transport)
            return firstCp <= 0xFFFF && IsBmpDefaultColorEmoji((char)firstCp);
        }

        private static bool IsBmpDefaultColorEmoji(char c) => c switch
        {
            // Clocks & hourglasses
            '\u231A' or '\u231B' or '\u23F0' or '\u23F1' or '\u23F2' or '\u23F3' => true,
            // Weather, sun, clouds, umbrella, coffee, lightning, snowman, warning
            '\u2600' or '\u2601' or '\u2602' or '\u2603' or '\u2604' or
            '\u2614' or '\u2615' or '\u26A0' or '\u26A1' or
            '\u26BD' or '\u26BE' or '\u26C4' or '\u26C5' or '\u26C8' or
            '\u26F2' or '\u26F3' or '\u26F5' or '\u26FA' or '\u26FD' => true,
            // Airplane, envelope, hands, pencil, check/cross boxes, sparkles, snowflake, questions/exclamations, heart, circle, star
            '\u2705' or '\u2708' or '\u2709' or '\u270A' or '\u270B' or '\u270C' or '\u270D' or '\u270F' or
            '\u2728' or '\u2744' or '\u274C' or '\u274E' or
            '\u2753' or '\u2754' or '\u2755' or '\u2757' or
            '\u2763' or '\u2764' or '\u2B50' or '\u2B55' => true,
            _ => false
        };
    }
}
