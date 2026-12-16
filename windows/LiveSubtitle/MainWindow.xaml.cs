using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace LiveSubtitle;

public partial class MainWindow : Window
{
    readonly SubtitleEngine _engine;
    readonly bool _persist;
    bool _hover;
    bool _snapped;
    static readonly Brush Normal = Freeze(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
    static readonly Brush Selected = Freeze(Color.FromArgb(0x88, 0xD0, 0xE4, 0xFF));

    internal MainWindow(SubtitleEngine engine, bool persist)
    {
        _engine = engine;
        _persist = persist;
        InitializeComponent();
        Title = UiText.Title;
        PcButton.Content = UiText.Pc;
        MicButton.Content = UiText.Mic;
        SmallerButton.Content = UiText.Smaller;
        LargerButton.Content = UiText.Larger;
        CloseButton.Content = "×";
        StartButton.ToolTip = UiText.TipStart;
        PcButton.ToolTip = UiText.Pc;
        MicButton.ToolTip = UiText.Mic;
        SmallerButton.ToolTip = UiText.TipSmaller;
        LargerButton.ToolTip = UiText.TipLarger;
        CloseButton.ToolTip = UiText.TipClose;
        if (TryReadFont(out var font)) _engine.SetFont(font);
        _engine.Updated += Apply;
        _engine.LineCommitted += MaybeSnapshot;
        Apply();
        Loaded += (_, _) => Place();
    }

    void Apply()
    {
        StatusText.Text = _engine.Status;
        StartButton.Content = _engine.Running ? "■" : "▶";
        StartButton.IsEnabled = !_engine.Busy;
        StartButton.ToolTip = _engine.Running ? UiText.TipStop : UiText.TipStart;
        var canPick = !_engine.Running && !_engine.Busy;
        PcButton.IsEnabled = canPick;
        MicButton.IsEnabled = canPick;
        PcButton.Background = _engine.Source == AudioSourceKind.Pc ? Selected : Normal;
        MicButton.Background = _engine.Source == AudioSourceKind.Mic ? Selected : Normal;
        ControlBar.Opacity = !_engine.Running || _hover ? 1 : 0.35;
        Rebuild();
    }

    void Rebuild()
    {
        Lines.Children.Clear();
        var list = _engine.Lines;
        bool speaking = _engine.LiveEn.Length > 0 || _engine.LiveKo.Length > 0;
        for (int i = 0; i < list.Count; i++)
        {
            int age = list.Count - 1 - i + (speaking ? 1 : 0);
            double brightness = Math.Max(0.45, 1 - age * 0.12);
            Lines.Children.Add(Pair(list[i].En, list[i].Ko, brightness, live: false));
        }
        if (speaking)
        {
            var ko = _engine.LiveKo.Length == 0 ? "…" : _engine.LiveKo;
            Lines.Children.Add(Pair(_engine.LiveEn, ko, 1, live: true));
        }
    }

    UIElement Pair(string en, string ko, double brightness, bool live)
    {
        double width = Lines.ActualWidth;
        if (width < 80) width = Math.Max(320, ActualWidth - 40);
        double dpi = 1;
        try { dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip; } catch { /* before layout */ }
        var box = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        box.Children.Add(Line(Fit(en.Length == 0 ? " " : en, width, _engine.FontSize * 0.55, false, dpi), _engine.FontSize * 0.55, false, brightness, live: false));
        box.Children.Add(Line(Fit(ko, width, _engine.FontSize, true, dpi), _engine.FontSize, true, brightness, live));
        return box;
    }

    static string Fit(string text, double width, double size, bool bold, double dpi)
    {
        if (string.IsNullOrEmpty(text)) return text;
        double font = Math.Max(12, size);
        double line = font * 1.65;
        double limit = line * 2;
        if (TextHeight(text, width, font, bold, dpi, line) <= limit + 0.5) return text;
        int lo = 1;
        int hi = text.Length;
        int best = text.Length;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            var candidate = "…" + text[mid..];
            if (TextHeight(candidate, width, font, bold, dpi, line) <= limit + 0.5)
            {
                best = mid;
                hi = mid - 1;
            }
            else lo = mid + 1;
        }
        if (best >= text.Length) return text;
        return "…" + text[best..];
    }

    static double TextHeight(string text, double width, double font, bool bold, double dpi, double line)
    {
        var typeface = new Typeface(
            new FontFamily("Malgun Gothic, Segoe UI"),
            FontStyles.Normal,
            bold ? FontWeights.Bold : FontWeights.Normal,
            FontStretches.Normal);
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            typeface,
            font,
            Brushes.Black,
            dpi)
        {
            MaxTextWidth = Math.Max(40, width),
            LineHeight = line,
            Trimming = TextTrimming.None,
        };
        return formatted.Height;
    }

    static TextBlock Line(string text, double size, bool bold, double brightness, bool live)
    {
        byte alpha = (byte)Math.Clamp((bold ? 1.0 : 0.7) * brightness * 255, 0, 255);
        var color = live
            ? Color.FromArgb(255, 255, 242, 191)
            : Color.FromArgb(alpha, 255, 255, 255);
        double font = Math.Max(12, size);
        double line = font * 1.65;
        var block = new TextBlock
        {
            Text = text,
            FontSize = font,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            Foreground = new SolidColorBrush(color),
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.None,
            LineHeight = line,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            MaxHeight = line * 2,
            Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 3, ShadowDepth = 0, Opacity = 0.75 },
        };
        return block;
    }

    void Place()
    {
        if (_persist && TryReadBounds(out var left, out var top, out var width, out var height))
        {
            Width = width;
            Height = height;
            Left = left;
            Top = top;
            return;
        }
        var area = SystemParameters.WorkArea;
        Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
        Top = area.Bottom - Height - 48;
    }

    bool LooksLikeTwoLines(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        double width = Lines.ActualWidth;
        if (width < 80) width = Math.Max(320, ActualWidth - 40);
        double dpi = 1;
        try { dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip; } catch { /* before layout */ }
        double font = Math.Max(12, _engine.FontSize);
        double line = font * 1.65;
        return TextHeight(text, width, font, bold: true, dpi, line) > line + 1;
    }

    void MaybeSnapshot()
    {
        if (_snapped) return;
        var path = Environment.GetEnvironmentVariable("LIVESUB_SNAPSHOT");
        if (string.IsNullOrWhiteSpace(path) || _engine.Lines.Count == 0) return;
        var korean = _engine.Lines[^1].Ko;
        if (!LooksLikeTwoLines(korean)) return;
        try
        {
            UpdateLayout();
            if (ActualWidth < 2 || ActualHeight < 2) return;
            var dpi = VisualTreeHelper.GetDpi(this);
            int w = Math.Max(1, (int)(ActualWidth * dpi.DpiScaleX));
            int h = Math.Max(1, (int)(ActualHeight * dpi.DpiScaleY));
            var bmp = new RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bmp.Render(this);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            using var fs = File.Create(path);
            enc.Save(fs);
            _snapped = true;
            Log.Write("snapshot_saved");
        }
        catch
        {
            Log.Write("snapshot_failed");
        }
    }

    void OnStart(object sender, RoutedEventArgs e) => _engine.Toggle();
    void OnPc(object sender, RoutedEventArgs e) => _engine.SetSource(AudioSourceKind.Pc);
    void OnMic(object sender, RoutedEventArgs e) => _engine.SetSource(AudioSourceKind.Mic);
    void OnSmaller(object sender, RoutedEventArgs e)
    {
        _engine.SetFont(_engine.FontSize - 4);
        if (_persist) SaveSettings();
    }
    void OnLarger(object sender, RoutedEventArgs e)
    {
        _engine.SetFont(_engine.FontSize + 4);
        if (_persist) SaveSettings();
    }
    void OnClose(object sender, RoutedEventArgs e) => Close();
    void OnEnter(object sender, MouseEventArgs e) { _hover = true; Apply(); }
    void OnLeave(object sender, MouseEventArgs e) { _hover = false; Apply(); }

    void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (FindAncestor<Button>(e.OriginalSource as DependencyObject) != null) return;
        if (FindAncestor<ResizeGrip>(e.OriginalSource as DependencyObject) != null) return;
        try { DragMove(); } catch (InvalidOperationException) { /* mouse already up */ }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_persist) SaveSettings();
        _engine.Dispose();
        base.OnClosed(e);
    }

    static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node != null)
        {
            if (node is T found) return found;
            node = VisualTreeHelper.GetParent(node);
        }
        return null;
    }

    static Brush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    static string SettingsFile() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LiveSubtitle",
        "window.txt");

    bool TryReadFont(out double font)
    {
        font = 30;
        try
        {
            var path = SettingsFile();
            if (!File.Exists(path)) return false;
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.StartsWith("font=", StringComparison.Ordinal) &&
                    double.TryParse(line[5..], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                {
                    font = value;
                    return true;
                }
            }
        }
        catch { /* keep the default */ }
        return false;
    }

    bool TryReadBounds(out double left, out double top, out double width, out double height)
    {
        left = top = 0;
        width = Width;
        height = Height;
        try
        {
            var path = SettingsFile();
            if (!File.Exists(path)) return false;
            double? l = null, t = null, w = null, h = null;
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                int cut = line.IndexOf('=');
                if (cut <= 0) continue;
                var key = line[..cut];
                if (!double.TryParse(line[(cut + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                    continue;
                switch (key)
                {
                    case "left": l = value; break;
                    case "top": t = value; break;
                    case "width": w = value; break;
                    case "height": h = value; break;
                }
            }
            if (l == null || t == null || w == null || h == null) return false;
            if (w < 420 || h < 160 || w > 4000 || h > 4000) return false;
            var virtualLeft = SystemParameters.VirtualScreenLeft;
            var virtualTop = SystemParameters.VirtualScreenTop;
            var virtualRight = virtualLeft + SystemParameters.VirtualScreenWidth;
            var virtualBottom = virtualTop + SystemParameters.VirtualScreenHeight;
            if (l > virtualRight - 80 || t > virtualBottom - 80 || l + w < virtualLeft + 80 || t + h < virtualTop + 80)
                return false;
            left = l.Value;
            top = t.Value;
            width = w.Value;
            height = h.Value;
            return true;
        }
        catch
        {
            return false;
        }
    }

    void SaveSettings()
    {
        try
        {
            var path = SettingsFile();
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var text = string.Create(CultureInfo.InvariantCulture,
                $"font={_engine.FontSize:0}\nleft={Left:0}\ntop={Top:0}\nwidth={Width:0}\nheight={Height:0}\n");
            File.WriteAllText(path, text);
        }
        catch { /* settings are optional */ }
    }
}
