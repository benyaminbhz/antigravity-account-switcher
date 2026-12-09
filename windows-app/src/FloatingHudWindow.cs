using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace AntigravitySwitcher
{
    public class FloatingHudWindow : Window
    {
        private readonly TextBlock _titleText;
        private readonly TextBlock _statsText;
        private readonly Border _barFill;
        private readonly Grid _barTrack;
        private readonly Ellipse _statusDot;
        private readonly Button _compactBtn;
        private readonly Action _onCompactClick;
        private readonly Action _onOpenMainClick;
        private readonly Action _onClosedByUser;

        public FloatingHudWindow(AppSettings settings, Action onCompactClick, Action onOpenMainClick, Action onClosedByUser)
        {
            _onCompactClick = onCompactClick;
            _onOpenMainClick = onOpenMainClick;
            _onClosedByUser = onClosedByUser;

            Title = "Context HUD";
            Width = 390;
            Height = 96;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;

            if (settings != null && settings.HudLeft >= 0 && settings.HudTop >= 0)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = settings.HudLeft;
                Top = settings.HudTop;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = SystemParameters.WorkArea.Right - Width - 24;
                Top = SystemParameters.WorkArea.Bottom - Height - 24;
            }

            MouseLeftButtonDown += (s, e) =>
            {
                if (e.ButtonState == MouseButtonState.Pressed)
                {
                    try { DragMove(); } catch { }
                }
            };

            var root = new Border
            {
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EC0F172A")),
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#334155")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 10, 12, 10)
            };

            var mainGrid = new Grid();
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Top row: status dot + title + Expand + Close
            var topRow = new Grid();
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _statusDot = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#10B981")),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Grid.SetColumn(_statusDot, 0);
            topRow.Children.Add(_statusDot);

            _titleText = new TextBlock
            {
                Text = "Waiting for Antigravity...",
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F8FAFC")),
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_titleText, 1);
            topRow.Children.Add(_titleText);

            var openBtn = MakeMiniIconButton("Open", "#94A3B8", "#1E293B");
            openBtn.Margin = new Thickness(6, 0, 4, 0);
            openBtn.Click += (s, e) => { if (_onOpenMainClick != null) _onOpenMainClick(); };
            Grid.SetColumn(openBtn, 2);
            topRow.Children.Add(openBtn);

            var closeBtn = MakeMiniIconButton("×", "#94A3B8", "#334155");
            closeBtn.Click += (s, e) => { Hide(); if (_onClosedByUser != null) _onClosedByUser(); };
            Grid.SetColumn(closeBtn, 3);
            topRow.Children.Add(closeBtn);

            Grid.SetRow(topRow, 0);
            mainGrid.Children.Add(topRow);

            // Middle row: Progress bar + Compact button
            var midRow = new Grid();
            midRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            midRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            midRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _barTrack = new Grid
            {
                Height = 10,
                VerticalAlignment = VerticalAlignment.Center
            };
            var trackBg = new Border
            {
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E293B")),
                CornerRadius = new CornerRadius(5)
            };
            _barFill = new Border
            {
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#38BDF8")),
                CornerRadius = new CornerRadius(5),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = 0
            };
            _barTrack.Children.Add(trackBg);
            _barTrack.Children.Add(_barFill);
            Grid.SetColumn(_barTrack, 0);
            midRow.Children.Add(_barTrack);

            _compactBtn = new Button
            {
                Content = "⚡ Compact",
                Padding = new Thickness(10, 3, 10, 4),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4F46E5")),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand
            };
            _compactBtn.Resources.Add(typeof(Border), CreateRoundedStyle(6));
            _compactBtn.Click += (s, e) => { if (_onCompactClick != null) _onCompactClick(); };
            Grid.SetColumn(_compactBtn, 2);
            midRow.Children.Add(_compactBtn);

            Grid.SetRow(midRow, 2);
            mainGrid.Children.Add(midRow);

            // Bottom stats text
            _statsText = new TextBlock
            {
                Text = "Context: --",
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#94A3B8")),
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 11
            };
            Grid.SetRow(_statsText, 4);
            mainGrid.Children.Add(_statsText);

            root.Child = mainGrid;
            Content = root;
        }

        private static Style CreateRoundedStyle(double radius)
        {
            var st = new Style(typeof(Border));
            st.Setters.Add(new Setter(Border.CornerRadiusProperty, new CornerRadius(radius)));
            return st;
        }

        private static Button MakeMiniIconButton(string text, string fgHex, string bgHex)
        {
            var b = new Button
            {
                Content = text,
                Padding = new Thickness(6, 1, 6, 2),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(bgHex)),
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fgHex)),
                BorderThickness = new Thickness(0),
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 10.5,
                Cursor = Cursors.Hand
            };
            b.Resources.Add(typeof(Border), CreateRoundedStyle(4));
            return b;
        }

        public void UpdateTelemetry(ContextWindowTelemetry t, bool monitorEnabled)
        {
            if (!monitorEnabled)
            {
                _titleText.Text = "Context Monitor Paused";
                _statsText.Text = "Toggle Context Monitor ON in main window";
                _statusDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#64748B"));
                _barFill.Width = 0;
                _compactBtn.IsEnabled = false;
                return;
            }

            if (t == null || !t.Connected)
            {
                _titleText.Text = "Antigravity Offline";
                _statsText.Text = t != null ? t.StatusMessage : "Waiting for language server...";
                _statusDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EF4444"));
                _barFill.Width = 0;
                _compactBtn.IsEnabled = false;
                return;
            }

            _statusDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(
                t.IsRunning ? "#F59E0B" : "#10B981"));
            _titleText.Text = string.Format("{0}  •  {1}", t.ConversationTitle ?? "Active Chat", t.ModelDisplayName ?? "");

            double pct = t.ContextUsedPercent;
            double trackW = _barTrack.ActualWidth > 0 ? _barTrack.ActualWidth : 245;
            _barFill.Width = Math.Max(4, trackW * Math.Min(1.0, pct / 100.0));

            string barHex = pct >= 80 ? "#EF4444" : (pct >= 55 ? "#F59E0B" : "#38BDF8");
            _barFill.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(barHex));

            _statsText.Text = string.Format(
                "{0:N0} / {1:N0} tokens ({2:0.0}%)  •  Cache {3:0.0}%{4}",
                t.TotalContextTokens, t.ContextLimitTokens, pct, t.CacheHitPercent,
                t.IsRunning ? "  •  Generating..." : "");

            _compactBtn.IsEnabled = !string.IsNullOrEmpty(t.CascadeId) && !t.IsRunning;
        }
    }
}
