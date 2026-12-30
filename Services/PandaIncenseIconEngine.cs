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
/// Unified dynamic tray icon engine (v3.7.2 — Option C Warm Gold Guochao):
/// - Directly composites onto the bright embedded Assets\PandaSanqing_256.png artwork
///   so EXE icon, Explorer 16-256px, About badge, and Win11 tray icon are 100% unified and never muddy.
/// - Supersampled 128x128 -> 32x32 HighQualityBicubic with crisp anti-aliased rendering.
/// - 6 calm frames: subtle warm orange-gold breathing ember tips on the exact 3 incense tips
/// - 4 reorder-burst frames: clean pulsing cinnabar/gold border ring + bright embers
/// - 1 quiet hidden-icons frame: gentle cool desaturated tint + crisp #38BDF8 cyan dot
/// Zero GDI handle leaks: all HICONs are cloned and destroyed once at startup.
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

            var squircleRect = new RectangleF(2f, 2f, 124f, 124f);
            using var squircle = RoundedRect(squircleRect, 27f);

            if (baseArt != null)
            {
                if (isHidden)
                {
                    // Gentle cool desaturated slate tone when desktop icons are hidden
                    var cm = new ColorMatrix(new[]
                    {
                        new[] { 0.36f, 0.36f, 0.44f, 0f, 0f },
                        new[] { 0.38f, 0.40f, 0.48f, 0f, 0f },
                        new[] { 0.42f, 0.46f, 0.58f, 0f, 0f },
                        new[] { 0f,    0f,    0f,    0.96f, 0f },
                        new[] { -0.08f, -0.06f, 0.02f, 0f, 1f }
                    });
                    using var ia = new ImageAttributes();
                    ia.SetColorMatrix(cm);
                    g.DrawImage(baseArt, new Rectangle(0, 0, 128, 128), 0, 0, baseArt.Width, baseArt.Height, GraphicsUnit.Pixel, ia);
                }
                else
                {
                    g.DrawImage(baseArt, 0, 0, 128, 128);
                }
            }
            else
            {
                using var bgBrush = new SolidBrush(Color.FromArgb(255, 245, 158, 11));
                g.FillPath(bgBrush, squircle);
            }

            if (!isHidden)
            {
                // Exact incense ember tip coordinates verified on Option C in 128x128 space
                float[] tipX = { 54.5f, 64.0f, 73.5f };
                float[] tipY = { 76.5f, 74.0f, 76.5f };

                int haloAlpha = Math.Clamp((int)((isBurst ? 190 : 120) * pulse), 0, 255);
                int coreAlpha = Math.Clamp((int)(180 + 75 * pulse), 0, 255);

                for (int i = 0; i < 3; i++)
                {
                    float rHalo = (isBurst ? 7.8f : 5.4f) * (0.75f + 0.32f * pulse);
                    using (var halo = new SolidBrush(Color.FromArgb(haloAlpha, 255, 130, 32)))
                        g.FillEllipse(halo, tipX[i] - rHalo, tipY[i] - rHalo, rHalo * 2f, rHalo * 2f);

                    float rCore = isBurst ? 3.2f : 2.3f;
                    using (var core = new SolidBrush(Color.FromArgb(coreAlpha, 255, 248, 210)))
                        g.FillEllipse(core, tipX[i] - rCore, tipY[i] - rCore, rCore * 2f, rCore * 2f);
                }

                if (isBurst)
                {
                    Color ringColor = frameIndex % 2 == 0
                        ? Color.FromArgb(255, 220, 38, 38)
                        : Color.FromArgb(255, 253, 224, 71);
                    using var burstPen = new Pen(ringColor, 6.0f);
                    g.DrawPath(burstPen, squircle);
                }
            }
            else
            {
                // Clean cyan indicator dot for "desktop icons hidden" state
                using var ringBrush = new SolidBrush(Color.FromArgb(245, 15, 23, 42));
                using var dotBrush = new SolidBrush(Color.FromArgb(255, 56, 189, 248));
                g.FillEllipse(ringBrush, 82f, 82f, 42f, 42f);
                g.FillEllipse(dotBrush, 89f, 89f, 28f, 28f);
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
