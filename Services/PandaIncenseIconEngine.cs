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
/// Pre-rendered zero-leak optical-small dynamic tray icon engine (v3.7.0 国潮朱砂印章底):
/// - Dedicated high-contrast silhouette designed specifically for 16/24/32px Win11 taskbar & tray readability:
///   vivid cinnabar-red rounded seal + bright gilded-gold inner border + bold pure-white panda head + 3 glowing gold incense sticks.
/// - Supersampled 128x128 -> 32x32 HighQualityBicubic for razor-sharp HiDPI rendering on both light and dark taskbars.
/// - Large app surfaces (AboutWindow, Settings, Explorer 48-256px) continue to use the rich Cyber-Taoist illustration.
/// - All HICONs are cloned and destroyed once at startup; runtime ticking allocates zero GDI handles.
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
    /// Renders the high-contrast "国潮朱砂印章底" optical-small icon at any target size (16, 24, 32, etc.).
    /// Shared design with the 16/24/32px frames embedded inside Assets\PandaSanqing.ico.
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
            float pulse = isHidden ? 0.0f : (isBurst ? 1.0f : (float)(0.62 + 0.38 * Math.Sin(phase)));

            var sealRect = new RectangleF(4f, 4f, 120f, 120f);
            using var squircle = RoundedRect(sealRect, 26f);

            // 1. Seal background: vivid cinnabar-red (Normal/Burst) or deep obsidian-slate (Quiet/Hidden)
            if (isHidden)
            {
                using var bgBrush = new LinearGradientBrush(
                    new PointF(0, 0), new PointF(128, 128),
                    Color.FromArgb(255, 30, 41, 59),
                    Color.FromArgb(255, 11, 18, 32));
                g.FillPath(bgBrush, squircle);
            }
            else
            {
                using var bgBrush = new LinearGradientBrush(
                    new PointF(4, 4), new PointF(124, 124),
                    isBurst ? Color.FromArgb(255, 244, 63, 94) : Color.FromArgb(255, 239, 35, 60),
                    isBurst ? Color.FromArgb(255, 185, 28, 28) : Color.FromArgb(255, 153, 27, 27));
                g.FillPath(bgBrush, squircle);

                // Subtle top-left gloss on the cinnabar seal for crisp jewel-like depth
                using var topGloss = new LinearGradientBrush(
                    new PointF(0, 4), new PointF(0, 56),
                    Color.FromArgb(62, 255, 255, 255),
                    Color.FromArgb(0, 255, 255, 255));
                using var glossClip = RoundedRect(new RectangleF(6f, 6f, 116f, 52f), 22f);
                g.FillPath(topGloss, glossClip);
            }

            // 2. Crisp high-contrast border (pops unmistakably on BOTH light & dark Win11 taskbars)
            Color borderColor = isHidden
                ? Color.FromArgb(255, 56, 189, 248)
                : isBurst
                    ? (frameIndex % 2 == 0 ? Color.FromArgb(255, 253, 224, 71) : Color.FromArgb(255, 34, 211, 238))
                    : Color.FromArgb(255, 253, 224, 71);
            using (var borderPen = new Pen(borderColor, isBurst ? 7.0f : 5.5f))
            {
                g.DrawPath(borderPen, squircle);
            }

            // 3. Bold pure-white panda head silhouette + jet-black ears (occupies ~72% of seal)
            using (var inkBrush = new SolidBrush(Color.FromArgb(255, 15, 23, 42)))
            {
                // Left & right round ears
                g.FillEllipse(inkBrush, 17f, 13f, 30f, 30f);
                g.FillEllipse(inkBrush, 81f, 13f, 30f, 30f);
            }

            // Slight dark rim behind white head to keep contrast surgical
            var faceRect = new RectangleF(20f, 23f, 88f, 70f);
            using (var whiteBrush = new SolidBrush(Color.FromArgb(255, 255, 255, 255)))
            using (var outlinePen = new Pen(Color.FromArgb(255, 17, 24, 39), 4.0f))
            {
                g.FillEllipse(whiteBrush, faceRect);
                g.DrawEllipse(outlinePen, faceRect);
            }

            // 4. Eyes & Nose
            if (isHidden)
            {
                // Calm meditating closed eyes
                using var eyePen = new Pen(Color.FromArgb(255, 15, 23, 42), 7.0f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };
                g.DrawArc(eyePen, 34f, 44f, 20f, 16f, 15f, 150f);
                g.DrawArc(eyePen, 74f, 44f, 20f, 16f, 15f, 150f);
            }
            else
            {
                // Bold slanted panda eye patches
                using (var patchBrush = new SolidBrush(Color.FromArgb(255, 15, 23, 42)))
                {
                    var st = g.Save();
                    g.TranslateTransform(44f, 52f);
                    g.RotateTransform(-18f);
                    g.FillEllipse(patchBrush, -13f, -10.5f, 26f, 21f);
                    g.Restore(st);

                    st = g.Save();
                    g.TranslateTransform(84f, 52f);
                    g.RotateTransform(18f);
                    g.FillEllipse(patchBrush, -13f, -10.5f, 26f, 21f);
                    g.Restore(st);
                }

                // Bright white eye highlights (friendly, alive, prevents skull look at 16px)
                using var glintBrush = new SolidBrush(Color.FromArgb(255, 255, 255, 255));
                g.FillEllipse(glintBrush, 41.5f, 46.5f, 7.5f, 7.5f);
                g.FillEllipse(glintBrush, 80.5f, 46.5f, 7.5f, 7.5f);
            }

            // Bold centered nose
            using (var noseBrush = new SolidBrush(Color.FromArgb(255, 15, 23, 42)))
            {
                g.FillEllipse(noseBrush, 56f, 61f, 16f, 10.5f);
            }

            // 5. Three bold gilded-gold incense sticks (|||) or quiet cyan dot
            if (!isHidden)
            {
                float drift = (float)(Math.Sin(phase) * 3.0);

                // Subtle rising cyan spirit smoke wisps flanking the upper ears (stay clear of eyes)
                using (var smokePen = new Pen(Color.FromArgb((int)((isBurst ? 225 : 175) * pulse), 103, 232, 249), isBurst ? 5.2f : 4.2f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                })
                {
                    g.DrawBezier(smokePen, 26f, 77f, 16f + drift, 67f, 18f - drift, 56f, 14f, 46f);
                    g.DrawBezier(smokePen, 102f, 77f, 112f - drift, 67f, 110f + drift, 56f, 114f, 46f);
                }

                float[] stickX = { 44f, 64f, 84f };
                float[] tipY = { 79f, 73f, 79f };
                const float bottomY = 117f;

                // Dark espresso backing shadow makes bright gold sticks pop over the white chin
                using (var shadowPen = new Pen(Color.FromArgb(230, 69, 26, 3), 11.5f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                })
                {
                    for (int i = 0; i < 3; i++)
                    {
                        g.DrawLine(shadowPen, stickX[i], tipY[i] + 3f, stickX[i], bottomY);
                    }
                }

                // Bright gilded-gold incense shafts
                using (var goldPen = new Pen(Color.FromArgb(255, 253, 224, 71), 6.8f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                })
                {
                    for (int i = 0; i < 3; i++)
                    {
                        g.DrawLine(goldPen, stickX[i], tipY[i] + 3f, stickX[i], bottomY);
                    }
                }

                // Glowing incense ember tips
                for (int i = 0; i < 3; i++)
                {
                    float rHalo = (isBurst ? 11.5f : 9.0f) * (0.85f + 0.22f * pulse);
                    using (var halo = new SolidBrush(Color.FromArgb((int)(195 * pulse), 251, 146, 60)))
                        g.FillEllipse(halo, stickX[i] - rHalo, tipY[i] - rHalo, rHalo * 2f, rHalo * 2f);

                    float rCore = isBurst ? 5.6f : 4.8f;
                    using (var ember = new SolidBrush(Color.FromArgb(255, 255, 251, 235)))
                        g.FillEllipse(ember, stickX[i] - rCore, tipY[i] - rCore, rCore * 2f, rCore * 2f);
                }
            }
            else
            {
                // Quiet cyan badge dot indicating desktop icons are hidden
                using var ringBrush = new SolidBrush(Color.FromArgb(255, 11, 18, 32));
                using var dotBrush = new SolidBrush(Color.FromArgb(255, 34, 211, 238));
                g.FillEllipse(ringBrush, 80f, 80f, 44f, 44f);
                g.FillEllipse(dotBrush, 89f, 89f, 26f, 26f);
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
