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
        private readonly Border _rootBorder;
        private readonly Border _textureOverlay;
        private readonly Border _trackBg;
        private readonly TextBlock _titleText;
        private readonly TextBlock _statsText;
        private readonly Border _barFill;
        private readonly Grid _barTrack;
        private readonly Ellipse _statusDot;
        private readonly Button _compactBtn;
        private readonly Button _openBtn;
        private readonly Button _closeBtn;
        private readonly Action _onCompactClick;
        private readonly Action _onOpenMainClick;
        private readonly Action _onClosedByUser;

        private bool _isLight;
        private ContextWindowTelemetry _lastTelemetry;
        private bool _lastMonitorEnabled = true;

        public FloatingHudWindow(AppSettings settings, Action onCompactClick, Action onOpenMainClick, Action onClosedByUser)
        {
            _onCompactClick = onCompactClick;
            _onOpenMainClick = onOpenMainClick;
            _onClosedByUser = onClosedByUser;
            _isLight = settings != null && string.Equals(settings.ThemeBase, "light", StringComparison.OrdinalIgnoreCase);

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

            _rootBorder = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12)
            };

            var rootLayers = new Grid();

            _textureOverlay = new Border
            {
                CornerRadius = new CornerRadius(12),
                IsHitTestVisible = false
            };
            rootLayers.Children.Add(_textureOverlay);

            var mainGrid = new Grid { Margin = new Thickness(12, 10, 12, 10) };
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var topRow = new Grid();
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _statusDot = new Ellipse
            {
                Width = 8,
                Height = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Grid.SetColumn(_statusDot, 0);
            topRow.Children.Add(_statusDot);

            _titleText = new TextBlock
            {
                Text = "Waiting for Antigravity...",
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_titleText, 1);
            topRow.Children.Add(_titleText);

            _openBtn = MakeMiniIconButton("Open");
            _openBtn.Margin = new Thickness(6, 0, 4, 0);
            _openBtn.Click += (s, e) => { if (_onOpenMainClick != null) _onOpenMainClick(); };
            Grid.SetColumn(_openBtn, 2);
            topRow.Children.Add(_openBtn);

            _closeBtn = MakeMiniIconButton("x");
            _closeBtn.Click += (s, e) => { Hide(); if (_onClosedByUser != null) _onClosedByUser(); };
            Grid.SetColumn(_closeBtn, 3);
            topRow.Children.Add(_closeBtn);

            Grid.SetRow(topRow, 0);
            mainGrid.Children.Add(topRow);

            var midRow = new Grid();
            midRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            midRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            midRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _barTrack = new Grid
            {
                Height = 9,
                VerticalAlignment = VerticalAlignment.Center
            };
            _trackBg = new Border { CornerRadius = new CornerRadius(4.5) };
            _barFill = new Border
            {
                CornerRadius = new CornerRadius(4.5),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = 0
            };
            _barTrack.Children.Add(_trackBg);
            _barTrack.Children.Add(_barFill);
            Grid.SetColumn(_barTrack, 0);
            midRow.Children.Add(_barTrack);

            var ctaGrad = new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#F22442"),
                (Color)ColorConverter.ConvertFromString("#C8102B"),
                90.0);

            _compactBtn = new Button
            {
                Content = "Compact",
                Padding = new Thickness(12, 4, 12, 4),
                Background = ctaGrad,
                Foreground = Brushes.White,
                BorderBrush = BrushFrom("#E51937"),
                BorderThickness = new Thickness(1),
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand,
                Template = BuildFlatButtonTemplate(7, "#1C1C20", "#303036", "#B8B5AD")
            };
            _compactBtn.Click += (s, e) => { if (_onCompactClick != null) _onCompactClick(); };
            Grid.SetColumn(_compactBtn, 2);
            midRow.Children.Add(_compactBtn);

            Grid.SetRow(midRow, 2);
            mainGrid.Children.Add(midRow);

            _statsText = new TextBlock
            {
                Text = "Context: --",
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 11
            };
            Grid.SetRow(_statsText, 4);
            mainGrid.Children.Add(_statsText);

            rootLayers.Children.Add(mainGrid);
            _rootBorder.Child = rootLayers;
            Content = _rootBorder;

            ApplyTheme(_isLight ? "light" : "dark");
        }

        public void ApplyTheme(string themeBase)
        {
            _isLight = string.Equals(themeBase, "light", StringComparison.OrdinalIgnoreCase);

            _rootBorder.Background = BrushFrom(_isLight ? "#F2FCFBF8" : "#EA151518");
            _rootBorder.BorderBrush = BrushFrom(_isLight ? "#CFCAC0" : "#303036");
            _titleText.Foreground = BrushFrom(_isLight ? "#161616" : "#F5F5F4");
            _statsText.Foreground = BrushFrom(_isLight ? "#4F4C46" : "#B8B5AD");
            _trackBg.Background = BrushFrom(_isLight ? "#EAE6DF" : "#1C1C20");

            Brush btnBg = BrushFrom(_isLight ? "#EAE6DF" : "#1C1C20");
            Brush btnBorder = BrushFrom(_isLight ? "#CFCAC0" : "#303036");
            Brush btnFg = BrushFrom(_isLight ? "#4F4C46" : "#B8B5AD");
            _openBtn.Background = btnBg;
            _openBtn.BorderBrush = btnBorder;
            _openBtn.Foreground = btnFg;
            _closeBtn.Background = btnBg;
            _closeBtn.BorderBrush = btnBorder;
            _closeBtn.Foreground = btnFg;

            _compactBtn.Template = BuildFlatButtonTemplate(
                7,
                _isLight ? "#EAE6DF" : "#1C1C20",
                _isLight ? "#CFCAC0" : "#303036",
                _isLight ? "#4F4C46" : "#B8B5AD");

            _textureOverlay.Background = BuildDotTextureBrush(_isLight ? "#0F000000" : "#10FFFFFF");

            if (_lastTelemetry != null)
                UpdateTelemetry(_lastTelemetry, _lastMonitorEnabled);
        }

        private static ControlTemplate BuildFlatButtonTemplate(double radius, string disBg, string disBorder, string disFg)
        {
            var template = new ControlTemplate(typeof(Button));
            var borderFactory = new FrameworkElementFactory(typeof(Border), "bd");
            borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            borderFactory.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
            borderFactory.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            borderFactory.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));

            var cpFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            cpFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cpFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.AppendChild(cpFactory);
            template.VisualTree = borderFactory;

            var disabledTrigger = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabledTrigger.Setters.Add(new Setter(Border.BackgroundProperty, BrushFrom(disBg), "bd"));
            disabledTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, BrushFrom(disBorder), "bd"));
            disabledTrigger.Setters.Add(new Setter(Control.ForegroundProperty, BrushFrom(disFg)));
            template.Triggers.Add(disabledTrigger);

            return template;
        }

        private static Brush BuildDotTextureBrush(string dotHex)
        {
            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(
                BrushFrom(dotHex),
                null,
                new EllipseGeometry(new Point(2.5, 2.5), 0.75, 0.75)));
            return new DrawingBrush(group)
            {
                Viewport = new Rect(0, 0, 16, 16),
                ViewportUnits = BrushMappingMode.Absolute,
                TileMode = TileMode.Tile
            };
        }

        private static Brush BrushFrom(string hex)
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }

        private static Button MakeMiniIconButton(string text)
        {
            return new Button
            {
                Content = text,
                Padding = new Thickness(7, 2, 7, 2),
                BorderThickness = new Thickness(1),
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 10.5,
                Cursor = Cursors.Hand,
                Template = BuildFlatButtonTemplate(5, "#1C1C20", "#303036", "#8E8B84")
            };
        }

        public void UpdateTelemetry(ContextWindowTelemetry t, bool monitorEnabled)
        {
            _lastTelemetry = t;
            _lastMonitorEnabled = monitorEnabled;

            string mutedHex = _isLight ? "#4F4C46" : "#B8B5AD";
            string normalBarHex = _isLight ? "#222224" : "#ECECE9";

            if (!monitorEnabled)
            {
                _titleText.Text = "Context Monitor Paused";
                _statsText.Text = "Enable Context Monitor in Settings";
                _statusDot.Fill = BrushFrom(mutedHex);
                _barFill.Width = 0;
                _compactBtn.IsEnabled = false;
                return;
            }

            if (t == null || !t.Connected)
            {
                _titleText.Text = "Antigravity Offline";
                _statsText.Text = t != null ? t.StatusMessage : "Waiting for language server...";
                _statusDot.Fill = BrushFrom("#E51937");
                _barFill.Width = 0;
                _compactBtn.IsEnabled = false;
                return;
            }

            _statusDot.Fill = BrushFrom(t.IsRunning ? "#E51937" : normalBarHex);
            _titleText.Text = string.Format("{0}  •  {1}", t.ConversationTitle ?? "Active Chat", t.ModelDisplayName ?? "");

            double pct = t.ContextUsedPercent;
            double trackW = _barTrack.ActualWidth > 0 ? _barTrack.ActualWidth : 245;
            _barFill.Width = Math.Max(4, trackW * Math.Min(1.0, pct / 100.0));

            string barHex = pct >= 80 ? "#E51937" : normalBarHex;
            _barFill.Background = BrushFrom(barHex);

            _statsText.Text = string.Format(
                "{0:N0} / {1:N0} tokens ({2:0.0}%)  •  Cache {3:0.0}%{4}",
                t.TotalContextTokens, t.ContextLimitTokens, pct, t.CacheHitPercent,
                t.IsRunning ? "  •  Running" : "");

            _compactBtn.IsEnabled = !string.IsNullOrEmpty(t.CascadeId) && !t.IsRunning;
        }
    }
}
