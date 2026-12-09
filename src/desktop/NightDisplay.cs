using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace OccultOUC
{
    internal static class NightDisplay
    {
        public static Color? Ink(int mode, int brightness)
        {
            if (mode == 0) return null;
            return mode == 2 ? Color.FromArgb(brightness, 0, 0) : Color.FromArgb(brightness, brightness, brightness);
        }

        [DllImport("uxtheme", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr window, string theme, string classes);

        public static void Apply(Control control, Color? ink)
        {
            bool switchMode = (control.BackColor.ToArgb() == Color.Black.ToArgb()) != ink.HasValue;
            var canvas = control as SkyCanvas;
            if (canvas != null) canvas.SetInk(ink);
            else if (ink.HasValue) { control.BackColor = Color.Black; control.ForeColor = ink.Value; }
            else { control.ResetBackColor(); control.ResetForeColor(); }
            var combo = control as NightComboBox;
            if (combo != null) combo.Night = ink.HasValue;
            var tabs = control as NightTabs;
            if (tabs != null) tabs.SetNight(ink.HasValue);
            var slider = control as BrightnessSlider;
            if (slider != null) slider.Ink = ink;
            var number = control as NightNumber;
            if (number != null) number.SetInk(ink);
            var window = control as ObservingForm;
            if (window != null) window.NightFrame(ink.HasValue);
            var button = control as ButtonBase;
            if (button != null) {
                button.FlatStyle = ink.HasValue ? FlatStyle.Flat : FlatStyle.Standard;
                button.UseVisualStyleBackColor = !ink.HasValue;
                if (ink.HasValue) {
                    button.FlatAppearance.BorderColor = ink.Value;
                    button.FlatAppearance.MouseDownBackColor = button.FlatAppearance.MouseOverBackColor = Color.Black;
                }
            }
            var edit = control as TextBox;
            if (edit != null) {
                edit.BorderStyle = ink.HasValue ? BorderStyle.FixedSingle : BorderStyle.Fixed3D;
                if (edit.Multiline) edit.ScrollBars = ink.HasValue ? ScrollBars.None : ScrollBars.Vertical;
            }
            if (switchMode && (control is ScrollableControl || control is ListBox))
                SetWindowTheme(control.Handle, ink.HasValue ? "DarkMode_Explorer" : null, null);
            foreach (Control child in control.Controls) Apply(child, ink);
            control.Invalidate();
        }

        public static void Focus(Graphics g, Rectangle area, Color ink)
        {
            if (area.Width < 2 || area.Height < 2) return;
            using (var pen=new Pen(ink) { DashStyle=System.Drawing.Drawing2D.DashStyle.Dot })
                g.DrawRectangle(pen, area.X, area.Y, area.Width-1, area.Height-1);
        }
    }

    internal class ObservingForm : Form
    {
        Panel caption;
        Label captionText;
        FormBorderStyle dayBorder;
        Padding dayPadding;
        [DllImport("user32")] static extern bool ReleaseCapture();
        [DllImport("user32")] static extern IntPtr SendMessage(IntPtr window,int message,IntPtr w,IntPtr l);

        internal void NightFrame(bool night)
        {
            if (night == (caption!=null)) return;
            SuspendLayout();
            try {
                if (!night) {
                    Controls.Remove(caption); caption.Dispose(); caption=null; captionText=null;
                    FormBorderStyle=dayBorder; Padding=dayPadding;
                    return;
                }
                dayBorder=FormBorderStyle; dayPadding=Padding;
                FormBorderStyle=FormBorderStyle.None;
                Padding=new Padding(dayPadding.Left+4,dayPadding.Top+4,dayPadding.Right+4,dayPadding.Bottom+4);
                caption=new Panel { Dock=DockStyle.Top, Height=Math.Max(26,Font.Height+9) };
                captionText=new Label { Dock=DockStyle.Fill, Text=Text, TextAlign=ContentAlignment.MiddleLeft, AutoEllipsis=true };
                captionText.MouseDown+=delegate(object s, MouseEventArgs e) {
                    if (e.Button!=MouseButtons.Left) return;
                    if (e.Clicks==2 && MaximizeBox) { ToggleSize(); return; }
                    ReleaseCapture(); SendMessage(Handle,0xA1,(IntPtr)2,IntPtr.Zero);
                };
                caption.Controls.Add(captionText);
                if (MinimizeBox) CaptionButton("−","最小化",()=>WindowState=FormWindowState.Minimized);
                if (MaximizeBox) CaptionButton("□","最大化或还原",ToggleSize);
                CaptionButton("×","关闭",Close);
                Controls.Add(caption); caption.SendToBack();
            } finally { ResumeLayout(true); }
        }

        void ToggleSize()
        {
            if (WindowState==FormWindowState.Maximized) WindowState=FormWindowState.Normal;
            else { MaximizedBounds=Screen.FromControl(this).WorkingArea; WindowState=FormWindowState.Maximized; }
        }
        void CaptionButton(string text, string name, Action click)
        {
            var button=new NightButton { Text=text, AccessibleName=name, Dock=DockStyle.Right, Width=36, TabStop=false };
            button.Click+=delegate {click();}; caption.Controls.Add(button);
        }
        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e); if (captionText!=null) captionText.Text=Text;
        }
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg!=0x84 || caption==null || WindowState!=FormWindowState.Normal ||
                (dayBorder!=FormBorderStyle.Sizable && dayBorder!=FormBorderStyle.SizableToolWindow)) return;
            int coords=unchecked((int)m.LParam.ToInt64());
            Point p=PointToClient(new Point((short)coords,(short)(coords>>16)));
            bool left=p.X<4, right=p.X>=ClientSize.Width-4, top=p.Y<4, bottom=p.Y>=ClientSize.Height-4;
            if (top) m.Result=(IntPtr)(left?13:right?14:12);
            else if (bottom) m.Result=(IntPtr)(left?16:right?17:15);
            else if (left || right) m.Result=(IntPtr)(left?10:11);
        }
    }

    internal sealed class NightTabs : TabControl
    {
        bool night;
        public void SetNight(bool value)
        {
            if (night==value) return;
            night=value; SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, value);
            Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (!night) { base.OnPaint(e); return; }
            e.Graphics.Clear(Color.Black);
            using (var pen=new Pen(ForeColor)) for (int i=0;i<TabCount;i++) {
                var r=GetTabRect(i);
                TextRenderer.DrawText(e.Graphics,TabPages[i].Text,Font,r,ForeColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (i==SelectedIndex) e.Graphics.DrawLine(pen,r.Left+2,r.Bottom-1,r.Right-2,r.Bottom-1);
                if (Focused && i==SelectedIndex) NightDisplay.Focus(e.Graphics,r,ForeColor);
            }
        }
    }

    // Native drop-down buttons and selected items otherwise use the OS accent colour.
    internal sealed class NightComboBox : ComboBox
    {
        bool night;
        public bool Night {
            set {
                if (night == value) return;
                night = value;
                DrawMode = night ? DrawMode.OwnerDrawFixed : DrawMode.Normal;
                FlatStyle = night ? FlatStyle.Flat : FlatStyle.Standard;
            }
        }
        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (!night) { base.OnDrawItem(e); return; }
            e.Graphics.FillRectangle(Brushes.Black, e.Bounds);
            if (e.Index < 0 || e.Index >= Items.Count) return;
            TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, e.Bounds, ForeColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if ((e.State & DrawItemState.Selected) != 0)
                using (var pen = new Pen(ForeColor)) e.Graphics.DrawRectangle(pen, e.Bounds.X, e.Bounds.Y, e.Bounds.Width-1, e.Bounds.Height-1);
        }
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (!night || (m.Msg != 15 && m.Msg != 0x317 && m.Msg != 0x318) || Width < 18) return;
            using (var g = m.Msg == 15 || m.WParam == IntPtr.Zero ? Graphics.FromHwnd(Handle) : Graphics.FromHdc(m.WParam))
            using (var pen = new Pen(ForeColor)) {
                g.FillRectangle(Brushes.Black, ClientRectangle);
                TextRenderer.DrawText(g, Text, Font, new Rectangle(3, 0, Width-20, Height), ForeColor,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                int x = Width-11, y = Height/2;
                g.DrawLines(pen, new[]{new Point(x-4,y-2),new Point(x,y+2),new Point(x+4,y-2)});
                g.DrawRectangle(pen, 0, 0, Width-1, Height-1);
                if (Focused) NightDisplay.Focus(g, new Rectangle(3,2,Width-21,Height-4), ForeColor);
            }
        }
    }

    // A disabled Win32 edit ignores ForeColor and draws with the system grey.
    internal sealed class NightEntry : TextBox
    {
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (Enabled || BackColor.ToArgb() != Color.Black.ToArgb() ||
                (m.Msg != 15 && m.Msg != 0x317 && m.Msg != 0x318)) return;
            using (var g = m.Msg == 15 || m.WParam == IntPtr.Zero ? Graphics.FromHwnd(Handle) : Graphics.FromHdc(m.WParam)) {
                g.FillRectangle(Brushes.Black, ClientRectangle);
                var area = Rectangle.Inflate(ClientRectangle, -1, 0);
                TextRenderer.DrawText(g, Text, Font, area, ForeColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            }
        }
    }

    internal sealed class NightButton : Button
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            if (BackColor.ToArgb() != Color.Black.ToArgb()) { base.OnPaint(e); return; }
            e.Graphics.Clear(Color.Black);
            using (var pen = new Pen(ForeColor)) {
                if (!Enabled) pen.DashStyle = System.Drawing.Drawing2D.DashStyle.Dot;
                e.Graphics.DrawRectangle(pen, 0, 0, Width-1, Height-1);
            }
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            if (Focused) NightDisplay.Focus(e.Graphics, Rectangle.Inflate(ClientRectangle,-3,-3), ForeColor);
        }
    }

    internal sealed class NightCheckBox : CheckBox
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            if (BackColor.ToArgb() != Color.Black.ToArgb()) { base.OnPaint(e); return; }
            e.Graphics.Clear(Color.Black);
            int side = Math.Min(14, Height-2), y = (Height-side)/2;
            using (var pen = new Pen(ForeColor)) {
                e.Graphics.DrawRectangle(pen, 1, y, side-1, side-1);
                if (Checked) e.Graphics.DrawLines(pen, new[]{new Point(3,y+side/2),new Point(6,y+side-4),new Point(side-1,y+3)});
            }
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(side+3,0,Width-side-3,Height), ForeColor, TextFormatFlags.VerticalCenter);
            if (Focused) NightDisplay.Focus(e.Graphics, ClientRectangle, ForeColor);
        }
    }

    internal sealed class BrightnessSlider : TrackBar
    {
        Color? ink;
        int displayedValue;
        public Color? Ink {
            get { return ink; }
            set {
                if (ink == value) return;
                if (ink.HasValue != value.HasValue)
                    SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                        ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, value.HasValue);
                ink = value;
                displayedValue = Value;
                Invalidate();
            }
        }
        const int TrackInset = 12;
        int TrackLength { get { return Math.Max(1, ClientSize.Width-2*TrackInset); } }

        void SetValueFromMouse(int x)
        {
            int offset = Math.Max(0, Math.Min(TrackLength, x-TrackInset));
            Value = Minimum + (int)Math.Round((Maximum-Minimum) * (double)offset / TrackLength);
        }

        protected override void OnValueChanged(EventArgs e)
        {
            displayedValue = Value;
            base.OnValueChanged(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (Ink.HasValue) {
                // The native trackbar erases with the system brush before WM_PAINT.
                // A separate erase can reach the screen while the mouse is captured.
                const int EraseBackground = 0x14, Print = 0x317, PrintClient = 0x318;
                if (m.Msg == EraseBackground && m.WParam != IntPtr.Zero) {
                    using (var g = Graphics.FromHdc(m.WParam))
                        g.FillRectangle(Brushes.Black, ClientRectangle);
                    m.Result = (IntPtr)1;
                    return;
                }
                if ((m.Msg == PrintClient || m.Msg == Print) && m.WParam != IntPtr.Zero) {
                    const int Client = 4, Erase = 8;
                    long flags = m.LParam.ToInt64();
                    using (var g = Graphics.FromHdc(m.WParam)) {
                        if (m.Msg == PrintClient || (flags & Client) != 0) PaintTrack(g);
                        else if ((flags & Erase) != 0) g.FillRectangle(Brushes.Black, ClientRectangle);
                    }
                    m.Result = IntPtr.Zero;
                    return;
                }
                // Use the painted track's coordinates throughout the drag.
                const int LeftDown = 0x201, MouseMove = 0x200, LeftUp = 0x202;
                if (m.Msg == LeftDown || (Capture && (m.Msg == MouseMove || m.Msg == LeftUp))) {
                    int pos = unchecked((int)m.LParam.ToInt64());
                    int x = (short)pos, y = (short)(pos >> 16);
                    if (m.Msg == LeftDown) {
                        Focus();
                        Capture = true;
                        OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, x, y, 0));
                    }
                    SetValueFromMouse(x);
                    if (m.Msg == LeftUp) {
                        Capture = false;
                        OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, x, y, 0));
                    }
                    m.Result = IntPtr.Zero;
                    return;
                }
            }
            base.WndProc(ref m);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Ink.HasValue) PaintTrack(e.Graphics);
            else base.OnPaint(e);
        }

        void PaintTrack(Graphics g)
        {
            using (var pen = new Pen(Ink.Value))
            using (var fill = new SolidBrush(Ink.Value)) {
                g.FillRectangle(Brushes.Black, ClientRectangle);
                int left = TrackInset, length = TrackLength, y = Height/2;
                // TrackBar.Value synchronizes the native position; reading it inside a
                // paint can consume a keyboard change before WinForms notifies the form.
                int x = left + (displayedValue-Minimum)*length/(Maximum-Minimum);
                g.DrawLine(pen, left,y,left+length,y);
                g.FillRectangle(fill, x-3,y-6,7,13);
                if (Focused) NightDisplay.Focus(g, ClientRectangle, Ink.Value);
            }
        }
    }

    internal sealed class NightNumber : NumericUpDown
    {
        sealed class Arrows : NativeWindow
        {
            internal Color Ink;
            readonly Control control;
            internal Arrows(Control control) { this.control=control; AssignHandle(control.Handle); }
            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg!=15 && m.Msg!=0x317 && m.Msg!=0x318) return;
                using (var g=m.Msg==15 || m.WParam==IntPtr.Zero ? Graphics.FromHwnd(Handle) : Graphics.FromHdc(m.WParam))
                using (var pen=new Pen(Ink)) {
                    g.FillRectangle(Brushes.Black,control.ClientRectangle);
                    int w=control.Width, h=control.Height;
                    g.DrawRectangle(pen,0,0,w-1,h-1);
                    g.DrawLine(pen,0,h/2,w,h/2);
                    g.DrawLines(pen,new[]{new Point(w/2-3,h/4+1),new Point(w/2,h/4-2),new Point(w/2+3,h/4+1)});
                    g.DrawLines(pen,new[]{new Point(w/2-3,3*h/4-1),new Point(w/2,3*h/4+2),new Point(w/2+3,3*h/4-1)});
                }
            }
        }
        Arrows arrows;
        internal void SetInk(Color? ink)
        {
            BorderStyle=ink.HasValue ? BorderStyle.FixedSingle : BorderStyle.Fixed3D;
            if (arrows!=null) { arrows.ReleaseHandle(); arrows=null; }
            if (ink.HasValue) foreach (Control child in Controls)
                if (!(child is TextBox)) { arrows=new Arrows(child) {Ink=ink.Value}; break; }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && arrows!=null) { arrows.ReleaseHandle(); arrows=null; }
            base.Dispose(disposing);
        }
    }

    internal sealed class WorkMeter : Control
    {
        public int Percent, Pulse;
        public bool Active;
        public WorkMeter() { DoubleBuffered = true; Dock = DockStyle.Fill; Height = 9; AccessibleRole = AccessibleRole.ProgressBar; }
        protected override void OnPaint(PaintEventArgs e)
        {
            bool night = BackColor.ToArgb() == Color.Black.ToArgb();
            e.Graphics.Clear(night ? Color.Black : SystemColors.ControlLight);
            if (Width < 4 || Height < 3) return;
            using (var pen = new Pen(night ? ForeColor : SystemColors.ControlDark))
            using (var brush = new SolidBrush(night ? ForeColor : SystemColors.Highlight)) {
                int w = Width-2;
                e.Graphics.DrawRectangle(pen, 0,0,Width-1,Height-1);
                if (Percent >= 0) e.Graphics.FillRectangle(brush, 1,1,w*Percent/100,Height-2);
                else if (Active) {
                    int block = Math.Max(2,w/5), span = Math.Max(1,w-block);
                    int x = span - Math.Abs((Pulse % 40) - 20) * span / 20;
                    e.Graphics.FillRectangle(brush, 1+x,1,block,Height-2);
                }
            }
        }
    }
}
