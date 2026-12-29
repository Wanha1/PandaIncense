using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DeskWorkbench.Services;

public enum TrayVisualMode
{
    NormalWorship,
    IconsHiddenQuiet,
    ReorderBurst
}

/// <summary>
/// Pre-rendered zero-leak dynamic tray icon engine (v3.5.0 Cyber Taoism × Guochao):
/// - Composites directly onto the embedded HiDPI Cyber-Taoist PandaSanqing_256.png artwork
///   so exe icon, About badge, and taskbar tray icon are 100% visually unified.
/// - Supersampled 128x128 -> 32x32 HighQualityBicubic for razor-sharp HiDPI taskbar rendering.
/// - 6 calm worship frames: breathing cinnabar-gold incense embers + drifting cyber-jade spirit glow
/// - 4 reorder-burst frames: radiant gilded-gold & cyber-jade Bagua rim burst
/// - 1 quiet hidden-icons frame: dimmed obsidian-indigo tint with serene cyber-jade indicator dot
/// All HICONs are cloned and destroyed once at startup; runtime ticking allocates zero GDI handles.
/// </summary>
public sealed class PandaIncenseIconEngine : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly Icon[] _normalFrames;
    private readonly Icon[] _burstFrames;
    private readonly Icon _hiddenFrame;
    private int _frameIndex;
    private int _burstTicksRemaining;
    private bool _disposed;

    public TrayVisualMode Mode { get; private set; } = TrayVisualMode.NormalWorship;
    public bool IsBurstActive => _burstTicksRemaining > 0;

    public PandaIncenseIconEngine()
    {
        using var baseArt = LoadEmbeddedBaseArtwork();

        _normalFrames = new Icon[6];
        for (int i = 0; i < _normalFrames.Length; i++)
        {
            _normalFrames[i] = RenderTrayIcon(baseArt, frameIndex: i, totalFrames: _normalFrames.Length, mode: TrayVisualMode.NormalWorship);
        }

        _burstFrames = new Icon[4];
        for (int i = 0; i < _burstFrames.Length; i++)
        {
            _burstFrames[i] = RenderTrayIcon(baseArt, frameIndex: i, totalFrames: _burstFrames.Length, mode: TrayVisualMode.ReorderBurst);
        }

        _hiddenFrame = RenderTrayIcon(baseArt, frameIndex: 0, totalFrames: 1, mode: TrayVisualMode.IconsHiddenQuiet);
    }

    public Icon CurrentIcon
    {
        get
        {
            if (_disposed) throw new ObjectDisposedException(nameof(PandaIncenseIconEngine));
            if (_burstTicksRemaining > 0)
                return _burstFrames[_frameIndex % _burstFrames.Length];
            if (Mode == TrayVisualMode.IconsHiddenQuiet)
                return _hiddenFrame;
            return _normalFrames[_frameIndex % _normalFrames.Length];
        }
    }

    public Icon StaticFrame => _normalFrames[0];

    public void SetIconsHidden(bool iconsHidden)
    {
        Mode = iconsHidden ? TrayVisualMode.IconsHiddenQuiet : TrayVisualMode.NormalWorship;
    }

    public void TriggerReorderBurst(int ticks = 6)
    {
        _burstTicksRemaining = Math.Max(ticks, 2);
        _frameIndex = 0;
    }

    public Icon AdvanceFrame(bool animationEnabled)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PandaIncenseIconEngine));

        if (_burstTicksRemaining > 0)
        {
            _burstTicksRemaining--;
            _frameIndex = (_frameIndex + 1) % _burstFrames.Length;
            return _burstFrames[_frameIndex];
        }

        if (Mode == TrayVisualMode.IconsHiddenQuiet)
        {
            return _hiddenFrame;
        }

        if (!animationEnabled)
        {
            return _normalFrames[0];
        }

        _frameIndex = (_frameIndex + 1) % _normalFrames.Length;
        return _normalFrames[_frameIndex];
    }

    private static Bitmap? LoadEmbeddedBaseArtwork()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Assets/PandaSanqing_256.png", UriKind.Absolute);
            var sri = System.Windows.Application.GetResourceStream(uri);
            if (sri?.Stream != null)
            {
                using var stream = sri.Stream;
                using var loaded = new Bitmap(stream);
                return new Bitmap(loaded);
            }
        }
        catch { }
        return null;
    }

    private static Icon RenderTrayIcon(Bitmap? baseArt, int frameIndex, int totalFrames, TrayVisualMode mode)
    {
        using var master = new Bitmap(128, 128, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(master))
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.Clear(Color.Transparent);

            double phase = totalFrames > 0 ? (frameIndex / (double)totalFrames) * Math.PI * 2.0 : 0.0;
            bool isHidden = mode == TrayVisualMode.IconsHiddenQuiet;
            bool isBurst = mode == TrayVisualMode.ReorderBurst;
            float pulse = isHidden ? 0.0f : (isBurst ? 1.0f : (float)(0.55 + 0.45 * Math.Sin(phase)));

            var outerRect = new RectangleF(3, 3, 122, 122);
            using var squircle = RoundedRect(outerRect, 26f);

            if (baseArt != null)
            {
                if (isHidden)
                {
                    // Calm dimmed midnight-slate matrix when desktop icons are hidden
                    var cm = new ColorMatrix(new[]
                    {
                        new[] { 0.34f, 0.34f, 0.42f, 0f, 0f },
                        new[] { 0.34f, 0.36f, 0.44f, 0f, 0f },
                        new[] { 0.38f, 0.42f, 0.56f, 0f, 0f },
                        new[] { 0f,    0f,    0f,    0.94f, 0f },
                        new[] { -0.06f, -0.04f, 0.03f, 0f, 1f }
                    });
                    using var ia = new ImageAttributes();
                    ia.SetColorMatrix(cm);
                    g.DrawImage(baseArt, new Rectangle(2, 2, 124, 124), 0, 0, baseArt.Width, baseArt.Height, GraphicsUnit.Pixel, ia);
                }
                else
                {
                    g.DrawImage(baseArt, 2, 2, 124, 124);
                }
            }
            else
            {
                // Fallback Cyber-Taoist squircle if resource stream unavailable
                using var bgBrush = new LinearGradientBrush(
                    new PointF(0, 0), new PointF(128, 128),
                    Color.FromArgb(255, 11, 18, 34),
                    Color.FromArgb(255, 22, 34, 58));
                g.FillPath(bgBrush, squircle);
            }

            if (!isHidden)
            {
                // 3 breathing cinnabar-gold incense ember tips aligned to PandaSanqing_256.png (128px space)
                float[] tipX = { 56.5f, 64.0f, 71.5f };
                float[] tipY = { 78.5f, 75.5f, 78.5f };

                // Subtle rising cyber-jade spirit shimmer on Three Pure Ones top halo
                using (var haloPath = new GraphicsPath())
                {
                    haloPath.AddEllipse(34, 16, 60, 44);
                    using var pgb = new PathGradientBrush(haloPath)
                    {
                        CenterColor = Color.FromArgb((int)((isBurst ? 115 : 52) * pulse), 34, 211, 238),
                        SurroundColors = new[] { Color.FromArgb(0, 34, 211, 238) }
                    };
                    g.FillPath(pgb, haloPath);
                }

                // Glowing incense embers (pulse gently in worship, flare bright during ReorderBurst)
                for (int i = 0; i < 3; i++)
                {
                    float rOuter = (isBurst ? 9.5f : 6.2f) * (0.78f + 0.30f * pulse);
                    using (var halo = new SolidBrush(Color.FromArgb((int)(145 * pulse), 255, 140, 36)))
                        g.FillEllipse(halo, tipX[i] - rOuter, tipY[i] - rOuter, rOuter * 2f, rOuter * 2f);

                    float rMid = isBurst ? 4.4f : 3.2f;
                    using (var ember = new SolidBrush(Color.FromArgb(235, 255, 68, 42)))
                        g.FillEllipse(ember, tipX[i] - rMid, tipY[i] - rMid, rMid * 2f, rMid * 2f);

                    using (var core = new SolidBrush(Color.FromArgb(255, 255, 248, 200)))
                        g.FillEllipse(core, tipX[i] - 1.5f, tipY[i] - 1.5f, 3.0f, 3.0f);
                }

                // Subtle animated cyber-jade wisp drift above outer tips
                float drift = (float)(Math.Sin(phase) * 3.5);
                using var wispPen = new Pen(Color.FromArgb((int)(110 * pulse), 34, 211, 238), isBurst ? 4.2f : 3.0f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };
                g.DrawBezier(wispPen, 48f, 70f, 38f + drift, 61f, 34f - drift, 53f, 29f, 44f);
                g.DrawBezier(wispPen, 80f, 70f, 90f - drift, 61f, 94f + drift, 53f, 99f, 44f);

                if (isBurst)
                {
                    // Radiant Sanqing gold-cyan neon rim during One-Click Reorder
                    using var burstRim = new Pen(
                        frameIndex % 2 == 0
                            ? Color.FromArgb(250, 245, 196, 81)
                            : Color.FromArgb(250, 34, 211, 238),
                        6.5f);
                    g.DrawPath(burstRim, squircle);
                }
            }
            else
            {
                // Clean cyber-jade "Quiet / Icons Hidden" badge dot at bottom-right
                using var ringBrush = new SolidBrush(Color.FromArgb(245, 10, 15, 28));
                using var dotBrush = new SolidBrush(Color.FromArgb(255, 34, 211, 238));
                g.FillEllipse(ringBrush, 84, 84, 38, 38);
                g.FillEllipse(dotBrush, 91, 91, 24, 24);
            }
        }

        using var finalBmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
        using (var g2 = Graphics.FromImage(finalBmp))
        {
            g2.SmoothingMode = SmoothingMode.HighQuality;
            g2.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g2.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g2.CompositingQuality = CompositingQuality.HighQuality;
            g2.Clear(Color.Transparent);
            g2.DrawImage(master, 0, 0, 32, 32);
        }

        IntPtr hIcon = finalBmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(hIcon);
            return (Icon)tmp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = radius * 2f;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var ic in _normalFrames) { try { ic.Dispose(); } catch { } }
        foreach (var ic in _burstFrames) { try { ic.Dispose(); } catch { } }
        try { _hiddenFrame.Dispose(); } catch { }
    }
}
