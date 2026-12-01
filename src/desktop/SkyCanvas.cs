using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace OccultOUC
{
    internal sealed class SkyCanvas : Control
    {
        Bitmap background;
        Color? nightInk;
        SkyPanel panel;
        Measurement[] rows = new Measurement[0];
        public string Selection;
        public event Action<string> Picked;
        public event Action<double,double> PixelPicked;
        static readonly Color[] colors = { Color.LightPink, Color.SandyBrown, Color.LightBlue, Color.LightGreen };
        const TextFormatFlags TextFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

        public SkyCanvas()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Color.FromArgb(20, 28, 35);
            Dock = DockStyle.Fill;
        }

        public void SetInk(Color? ink)
        {
            nightInk = ink;
            BackColor = ink.HasValue ? Color.Black : Color.FromArgb(20, 28, 35);
            if (ink.HasValue) ForeColor = ink.Value; else ResetForeColor();
            if (background != null) SetPalette(background);
            Invalidate();
        }

        void SetPalette(Bitmap bitmap)
        {
            var palette = bitmap.Palette;
            Color tint = nightInk ?? Color.White;
            for (int i = 0; i < 256; ++i)
                palette.Entries[i] = Color.FromArgb(i*tint.R/255, i*tint.G/255, i*tint.B/255);
            bitmap.Palette = palette;
        }

        Bitmap Grayscale(SkyPanel source)
        {
            if (source == null || source.width == 0 || source.height == 0) return null;
            var bitmap = new Bitmap(source.width, source.height, PixelFormat.Format8bppIndexed);
            try
            {
                SetPalette(bitmap);
                var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height),
                    ImageLockMode.WriteOnly, PixelFormat.Format8bppIndexed);
                try
                {
                    if (data.Stride == source.width)
                        Marshal.Copy(source.pixels, 0, data.Scan0, source.pixels.Length);
                    else
                        for (int y = 0; y < source.height; ++y)
                            Marshal.Copy(source.pixels, y * source.width, IntPtr.Add(data.Scan0, y * data.Stride), source.width);
                }
                finally { bitmap.UnlockBits(data); }
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }

        public void ShowPanel(SkyPanel next)
        {
            var nextBitmap = Grayscale(next);
            if (background != null) background.Dispose();
            background = nextBitmap;
            panel = next;
            rows = next == null ? new Measurement[0] : next.Rows.OrderBy(r => r.Rank).ToArray();
            Invalidate();
        }

        Rectangle ImageBounds()
        {
            if (background == null || ClientSize.Width < 1 || ClientSize.Height < 1) return Rectangle.Empty;
            double scale = Math.Min((double)ClientSize.Width / background.Width, (double)ClientSize.Height / background.Height);
            int w = Math.Max(1, (int)Math.Round(background.Width * scale));
            int h = Math.Max(1, (int)Math.Round(background.Height * scale));
            return new Rectangle((ClientSize.Width - w) / 2, (ClientSize.Height - h) / 2, w, h);
        }

        Point Center(Rectangle area, Measurement row)
        {
            return new Point(area.Left + (int)((row.x_px + .5) * area.Width / panel.meta.shape[1]),
                area.Top + (int)((row.y_px + .5) * area.Height / panel.meta.shape[0]));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Rectangle area = ImageBounds();
            if (area.IsEmpty)
            {
                TextRenderer.DrawText(e.Graphics, "等待图像", Font, ClientRectangle, nightInk ?? Color.Silver,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            Graphics g = e.Graphics;
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.DrawImage(background, area);
            var labels = new List<Rectangle>();
            int ordinary = 0;
            foreach (Measurement row in rows)
            {
                Point p = Center(area, row);
                if (!area.Contains(p)) continue;
                int rank = row.Rank;
                using (var pen = new Pen(nightInk ?? colors[rank])) {
                if (row.Asteroid)
                {
                    g.DrawLine(pen, p.X - 6, p.Y, p.X + 6, p.Y);
                    g.DrawLine(pen, p.X, p.Y - 6, p.X, p.Y + 6);
                }
                else if(row.aperture_radius.HasValue) {
                    float r=(float)(row.aperture_radius.Value*area.Width/panel.meta.shape[1]);
                    g.DrawEllipse(pen,p.X-r,p.Y-r,2*r,2*r);
                    if(PixelPicked!=null && row.kind!="guide")using(var dashed=new Pen(pen.Color,1){DashStyle=DashStyle.Dash}) {
                        g.DrawEllipse(dashed,p.X-1.8f*r,p.Y-1.8f*r,3.6f*r,3.6f*r);
                        g.DrawEllipse(dashed,p.X-3*r,p.Y-3*r,6*r,6*r);
                    }
                }
                else g.DrawEllipse(pen, p.X - 4, p.Y - 4, 8, 8);
                if (Selection == row.Key) g.DrawEllipse(nightInk.HasValue ? pen : Pens.White, p.X - 8, p.Y - 8, 16, 16);
                }
                if (rank == 3 && ++ordinary > 80) continue;
                string label = row.Label();
                Size size = TextRenderer.MeasureText(g, label, Font, Size.Empty, TextFlags);
                if (size.Width > area.Width || size.Height > area.Height) continue;
                for (int i = 0; i < 4; ++i)
                {
                    int x = (i & 2) == 0 ? p.X + 7 : p.X - size.Width - 7;
                    int y = (i & 1) == 0 ? p.Y - size.Height - 2 : p.Y + 3;
                    var box = new Rectangle(Math.Max(area.Left, Math.Min(area.Right - size.Width, x)),
                        Math.Max(area.Top, Math.Min(area.Bottom - size.Height, y)), size.Width, size.Height);
                    if (labels.Any(b => b.IntersectsWith(box))) continue;
                    labels.Add(box);
                    TextRenderer.DrawText(g, label, Font, box, nightInk ?? colors[rank], BackColor, TextFlags);
                    break;
                }
            }
        }

        internal string Nearest(Point position)
        {
            Rectangle area = ImageBounds();
            if (!area.Contains(position)) return null;
            string best = null;
            double distance = 16 * 16;
            foreach (Measurement row in rows)
            {
                Point p = Center(area, row);
                double dx = p.X - position.X, dy = p.Y - position.Y;
                double d = dx * dx + dy * dy;
                if (d < distance) { distance = d; best = row.Key; }
            }
            return best;
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            Rectangle area=ImageBounds();
            if(e.Button==MouseButtons.Left && PixelPicked!=null && area.Contains(e.Location))
                PixelPicked((e.X-area.Left)*(double)panel.meta.shape[1]/area.Width-.5,(e.Y-area.Top)*(double)panel.meta.shape[0]/area.Height-.5);
            string key = Nearest(e.Location);
            if (key != null && Picked != null) Picked(key);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && background != null) background.Dispose();
            base.Dispose(disposing);
        }
    }
}
