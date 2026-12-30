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
/// Minimalist, ultra-clear flat optical-small tray icon engine (v3.7.1):
/// - Pure 3-layer high-contrast geometry engineered for instant 16/24/32px legibility on Win11 light & dark taskbars:
///   1) Clean solid cinnabar-red rounded square (#DC2626) — zero borders, zero gloss clutter
///   2) Crisp pure-white panda head + solid jet-black ears, slanted eyes, and nose — zero outline/glint noise
///   3) Three bold flat gilded-gold incense sticks (| | |) neatly aligned under the chin with clean ember tips
/// - Zero GDI handle leaks: all frames pre-rendered once at startup and cloned.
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
        _normalFrames = new Icon[6];
        for (int i = 0; i < _normalFrames.Length; i++)
        {
            _normalFrames[i] = RenderTrayIcon(frameIndex: i, totalFrames: _normalFrames.Length, mode: TrayVisualMode.NormalWorship);
        }

        _burstFrames = new Icon[4];
        for (int i = 0; i < _burstFrames.Length; i++)
        {
            _burstFrames[i] = RenderTrayIcon(frameIndex: i, totalFrames: _burstFrames.Length, mode: TrayVisualMode.ReorderBurst);
        }

        _hiddenFrame = RenderTrayIcon(frameIndex: 0, totalFrames: 1, mode: TrayVisualMode.IconsHiddenQuiet);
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

    /// <summary>
    /// Renders the minimalist 3-layer flat panda seal icon at any target size (16, 24, 32, etc.).
    /// Shared geometry with the 16/24/32px frames embedded in Assets\PandaSanqing.ico.
    /// </summary>
    public static Bitmap RenderOpticalSmallBitmap(
        int outputSize,
        int frameIndex = 0,
        int totalFrames = 6,
        TrayVisualMode mode = TrayVisualMode.NormalWorship)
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
            float breath = isHidden ? 0.0f : (isBurst ? 1.0f : (float)(0.5 + 0.5 * Math.Sin(phase)));

            var sealRect = new RectangleF(4f, 4f, 120f, 120f);
            using var squircle = RoundedRect(sealRect, 28f);

            // Layer 1: Clean solid rounded square background
            Color bgColor = isHidden
                ? Color.FromArgb(255, 30, 41, 59)   // calm slate (#1E293B)
                : Color.FromArgb(255, 220, 38, 38); // crisp cinnabar red (#DC2626)
            using (var bgBrush = new SolidBrush(bgColor))
            {
                g.FillPath(bgBrush, squircle);
            }

            if (isBurst)
            {
                Color ringColor = frameIndex % 2 == 0
                    ? Color.FromArgb(255, 253, 224, 71)
                    : Color.FromArgb(255, 56, 189, 248);
                using var ringPen = new Pen(ringColor, 5.5f);
                g.DrawPath(ringPen, squircle);
            }

            // Layer 2: Minimalist pure-white panda head + clean solid ink ears, eyes, nose
            using var inkBrush = new SolidBrush(Color.FromArgb(255, 17, 24, 39)); // #111827
            using var whiteBrush = new SolidBrush(Color.FromArgb(255, 255, 255, 255));

            // Round ears: diameter 28, centered at (32, 27) and (96, 27)
            g.FillEllipse(inkBrush, 18f, 13f, 28f, 28f);
            g.FillEllipse(inkBrush, 82f, 13f, 28f, 28f);

            // Clean white oval face (x=21..107, y=22..84, zero black outline)
            g.FillEllipse(whiteBrush, 21f, 22f, 86f, 62f);

            if (isHidden)
            {
                // Two simple closed-eye arcs
                using var closedEyePen = new Pen(Color.FromArgb(255, 17, 24, 39), 6.2f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };
                g.DrawArc(closedEyePen, 35f, 44f, 19f, 13f, 15f, 150f);
                g.DrawArc(closedEyePen, 74f, 44f, 19f, 13f, 15f, 150f);
            }
            else
            {
                // Clean solid slanted eye patches (21x15, ±16°, no white dot noise)
                var st = g.Save();
                g.TranslateTransform(45f, 49f);
                g.RotateTransform(-16f);
                g.FillEllipse(inkBrush, -10.5f, -7.5f, 21f, 15f);
                g.Restore(st);

                st = g.Save();
                g.TranslateTransform(83f, 49f);
                g.RotateTransform(16f);
                g.FillEllipse(inkBrush, -10.5f, -7.5f, 21f, 15f);
                g.Restore(st);
            }

            // Centered small ink nose (12x7.5 at y=61)
            g.FillEllipse(inkBrush, 58f, 61f, 12f, 7.5f);

            // Layer 3: Three bold, flat, uncluttered gold incense sticks neatly below the chin
            if (!isHidden)
            {
                float[] stickX = { 46f, 64f, 82f };
                float[] topY = { 85f, 80f, 85f };
                const float bottomY = 113f;

                using var goldPen = new Pen(Color.FromArgb(255, 253, 224, 71), 7.5f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };
                for (int i = 0; i < 3; i++)
                {
                    g.DrawLine(goldPen, stickX[i], topY[i], stickX[i], bottomY);
                }

                // Clean tiny ember dot at each stick tip (subtle pulse, zero muddy halo)
                int tipGreen = (int)Math.Round(185 + 66 * breath);
                int tipBlue = (int)Math.Round(90 + 140 * breath);
                using var tipBrush = new SolidBrush(Color.FromArgb(255, 255, tipGreen, tipBlue));
                float r = isBurst ? 5.0f : 4.2f;
                for (int i = 0; i < 3; i++)
                {
                    g.FillEllipse(tipBrush, stickX[i] - r, topY[i] - r - 1.5f, r * 2f, r * 2f);
                }
            }
            else
            {
                // Single clean cyan dot indicating desktop icons are hidden
                using var dotBrush = new SolidBrush(Color.FromArgb(255, 56, 189, 248)); // #38BDF8
                g.FillEllipse(dotBrush, 86f, 86f, 24f, 24f);
            }
        }

        int sz = Math.Max(16, outputSize);
        var finalBmp = new Bitmap(sz, sz, PixelFormat.Format32bppArgb);
        using (var g2 = Graphics.FromImage(finalBmp))
        {
            g2.SmoothingMode = SmoothingMode.HighQuality;
            g2.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g2.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g2.CompositingQuality = CompositingQuality.HighQuality;
            g2.Clear(Color.Transparent);
            g2.DrawImage(master, 0, 0, sz, sz);
        }
        return finalBmp;
    }

    private static Icon RenderTrayIcon(int frameIndex, int totalFrames, TrayVisualMode mode)
    {
        using var finalBmp = RenderOpticalSmallBitmap(32, frameIndex, totalFrames, mode);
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
