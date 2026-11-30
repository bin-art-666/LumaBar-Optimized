using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LumaBar
{
    internal static class Ui
    {
        internal static readonly bool Dark = ReadDark();
        private static readonly bool HighContrast = SystemInformation.HighContrast;
        internal static readonly Color Canvas = HighContrast ? SystemColors.Window : Dark ? Color.FromArgb(32,33,36) : Color.FromArgb(242,243,245);
        internal static readonly Color Surface = HighContrast ? SystemColors.Window : Dark ? Color.FromArgb(43,45,48) : Color.FromArgb(250,250,252);
        internal static readonly Color Text = HighContrast ? SystemColors.WindowText : Dark ? Color.FromArgb(244,244,245) : Color.FromArgb(32,33,38);
        internal static readonly Color Muted = HighContrast ? SystemColors.WindowText : Dark ? Color.FromArgb(172,176,184) : Color.FromArgb(83,87,96);
        internal static readonly Color Border = HighContrast ? SystemColors.WindowText : Dark ? Color.FromArgb(64,66,71) : Color.FromArgb(218,220,225);
        internal static readonly Color Accent = HighContrast ? SystemColors.Highlight : Dark ? Color.FromArgb(50,212,235) : Color.FromArgb(0,113,132);
        internal static readonly Color AccentText = HighContrast ? SystemColors.HighlightText : Dark ? Color.FromArgb(13,31,35) : Color.White;
        internal static readonly Color AccentSoft = HighContrast ? SystemColors.Highlight : Dark ? Color.FromArgb(32,60,68) : Color.FromArgb(221,240,244);
        internal static readonly Color Hover = HighContrast ? SystemColors.Highlight : Dark ? Color.FromArgb(55,57,61) : Color.FromArgb(231,233,237);
        internal static readonly Color ErrorText = HighContrast ? SystemColors.WindowText : Dark ? Color.FromArgb(255,180,171) : Color.FromArgb(156,37,40);
        internal static readonly Font BodyFont = new Font("Microsoft YaHei UI", 10);
        internal static readonly Icon AppIcon = LoadIcon();
        internal static readonly Image BrandImage = LoadBrand();
        private static Image LoadBrand()
        { using (System.IO.Stream stream = typeof(Ui).Assembly.GetManifestResourceStream("LumaBar.png")) using (Image image = Image.FromStream(stream)) return new Bitmap(image); }
        private static bool ReadDark()
        {
            string mode = Environment.GetEnvironmentVariable("LUMABAR_UI_THEME");
            if (mode == "dark" || mode == "light") return mode == "dark";
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                return key != null && Convert.ToInt32(key.GetValue("AppsUseLightTheme", 1)) == 0;
        }
        private static Icon LoadIcon()
        { using (System.IO.Stream stream = typeof(Ui).Assembly.GetManifestResourceStream("LumaBar.ico")) using (Icon value = new Icon(stream,32,32)) return (Icon)value.Clone(); }
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        internal static int Chrome(Form window)
        {
            int dark = Dark ? 1 : 0, corner = 2, background = ColorTranslator.ToWin32(Canvas), text = ColorTranslator.ToWin32(Text), border = ColorTranslator.ToWin32(Border);
            int result = DwmSetWindowAttribute(window.Handle, 20, ref dark, 4); result |= DwmSetWindowAttribute(window.Handle, 33, ref corner, 4);
            result |= DwmSetWindowAttribute(window.Handle, 35, ref background, 4); result |= DwmSetWindowAttribute(window.Handle, 36, ref text, 4);
            result |= DwmSetWindowAttribute(window.Handle, 34, ref border, 4); return result;
        }
        internal static void Window(Form window)
        {
            window.Icon = AppIcon; window.Font = BodyFont; window.BackColor = Canvas; window.ForeColor = Text;
            window.HandleCreated += delegate { Chrome(window); };
            if (window.IsHandleCreated) Chrome(window);
        }
        internal static GraphicsPath Round(RectangleF rect, float radius)
        {
            float d = Math.Max(1, Math.Min(radius * 2, Math.Min(rect.Width, rect.Height)));
            GraphicsPath p = new GraphicsPath(); p.AddArc(rect.X,rect.Y,d,d,180,90); p.AddArc(rect.Right-d,rect.Y,d,d,270,90);
            p.AddArc(rect.Right-d,rect.Bottom-d,d,d,0,90); p.AddArc(rect.X,rect.Bottom-d,d,d,90,90); p.CloseFigure(); return p;
        }
        internal static void OrderTabStops(Control parent)
        {
            System.Collections.Generic.List<Control> ordered = new System.Collections.Generic.List<Control>();
            foreach (Control child in parent.Controls) ordered.Add(child);
            ordered.Sort(delegate(Control a, Control b) { int row = a.Top.CompareTo(b.Top); return row != 0 ? row : a.Left.CompareTo(b.Left); });
            for (int i = 0; i < ordered.Count; i++)
            {
                Control child = ordered[i]; child.TabIndex = i;
            }
        }
        internal static void Apply(Control root)
        {
            foreach (Control child in root.Controls)
            {
                TabPage page = child as TabPage;
                if (page != null) { page.UseVisualStyleBackColor = false; page.BackColor = Canvas; page.ForeColor = Text; }
                AppearanceEditor editor = child as AppearanceEditor;
                if (editor != null) { editor.BackColor = Canvas; editor.ForeColor = Text; }
                Label label = child as Label;
                if (label != null)
                {
                    if (label.Font.FontFamily.Name != BodyFont.FontFamily.Name) label.Font = new Font(BodyFont.FontFamily,label.Font.Size,label.Font.Style);
                    Color old = label.ForeColor;
                    label.ForeColor = old == Color.DimGray || old == Color.FromArgb(157,174,197) ? Muted : old == Color.FromArgb(132,206,195) ? Accent : Text;
                }
                LinkLabel link = child as LinkLabel;
                if (link != null) { link.LinkColor = link.ActiveLinkColor = link.VisitedLinkColor = Accent; link.LinkBehavior = LinkBehavior.HoverUnderline; }
                Button button = child as Button;
                if (button != null && !Object.Equals(button.Tag,"Tint")) { button.BackColor = Surface; button.ForeColor = Text; button.FlatStyle = FlatStyle.Flat; button.FlatAppearance.BorderColor = Border; }
                CheckBox check = child as CheckBox;
                if (check != null) { check.ForeColor = Text; check.BackColor = Color.Transparent; }
                ComboBox combo = child as ComboBox;
                if (combo != null)
                {
                    combo.FlatStyle = FlatStyle.Flat; combo.BackColor = Surface; combo.ForeColor = Text;
                    combo.DrawMode = DrawMode.OwnerDrawFixed;
                    combo.ItemHeight = Math.Max(combo.Font.Height + 6, 24 * combo.DeviceDpi / 96);
                    if (!Object.Equals(combo.Tag,"UiCombo")) combo.DrawItem += delegate(object sender, DrawItemEventArgs e) {
                        ComboBox box = (ComboBox)sender; bool selected = (e.State & DrawItemState.Selected) != 0;
                        using (Brush brush = new SolidBrush(selected ? AccentSoft : Surface)) e.Graphics.FillRectangle(brush,e.Bounds);
                        string caption = e.Index >= 0 && e.Index < box.Items.Count ? box.GetItemText(box.Items[e.Index]) : box.Text;
                        TextRenderer.DrawText(e.Graphics,caption,box.Font,new Rectangle(e.Bounds.X+6,e.Bounds.Y,e.Bounds.Width-12,e.Bounds.Height),box.Enabled ? SelectionText(selected) : Muted,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
                    };
                    combo.Tag = "UiCombo";
                }
                TextBox input = child as TextBox;
                if (input != null) { input.BackColor = Surface; input.ForeColor = Text; input.BorderStyle = BorderStyle.FixedSingle; }
                DataGridView grid = child as DataGridView;
                if (grid != null)
                {
                    grid.EnableHeadersVisualStyles = false; grid.BackgroundColor = Canvas; grid.BorderStyle = BorderStyle.None;
                    grid.GridColor = Border; grid.RowHeadersVisible = false; grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
                    grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
                    grid.ColumnHeadersDefaultCellStyle.BackColor = Canvas; grid.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
                    grid.ColumnHeadersDefaultCellStyle.Font = BodyFont; grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(8);
                    grid.DefaultCellStyle.BackColor = Surface; grid.DefaultCellStyle.ForeColor = Text;
                    grid.DefaultCellStyle.SelectionBackColor = AccentSoft; grid.DefaultCellStyle.SelectionForeColor = SelectionText(true);
                    grid.DefaultCellStyle.Padding = new Padding(8,6,8,6); grid.RowTemplate.Height = 36;
                    grid.AlternatingRowsDefaultCellStyle.BackColor = Surface;
                    foreach (DataGridViewColumn column in grid.Columns) { DataGridViewComboBoxColumn choice = column as DataGridViewComboBoxColumn; if (choice != null) choice.FlatStyle = FlatStyle.Flat; }
                }
                Apply(child);
            }
        }
        internal static ContextMenuStrip Menu()
        {
            ContextMenuStrip menu = new ContextMenuStrip { Font = BodyFont, Renderer = new UiMenuRenderer(), BackColor = Surface, ForeColor = Text, ShowImageMargin = false };
            menu.Opening += delegate { StyleMenu(menu); };
            menu.SizeChanged += delegate { ShapeMenu(menu); };
            return menu;
        }
        internal static Color SelectionText(bool selected) { return selected && HighContrast ? SystemColors.HighlightText : Text; }
        internal static void PaintRuleChoice(object sender, DataGridViewCellPaintingEventArgs e)
        {
            DataGridView grid = (DataGridView)sender;
            if (HighContrast || e.RowIndex < 0 || e.ColumnIndex < 0 || !(grid.Columns[e.ColumnIndex] is DataGridViewComboBoxColumn)) return;

            // Keep the native combo cell and its mouse target, but match the closed chevron to the row.
            float scale = Math.Max(1, e.CellStyle.Font.Height / 15f);
            Rectangle cell = e.CellBounds;
            int width = Math.Min(cell.Width - 2, (int)Math.Ceiling(23 * scale));
            if (width < 2 || cell.Height < 3) return;
            bool selected = (e.State & DataGridViewElementStates.Selected) != 0;
            e.Paint(e.ClipBounds, e.PaintParts & ~DataGridViewPaintParts.Focus);
            using (Brush brush = new SolidBrush(selected ? e.CellStyle.SelectionBackColor : e.CellStyle.BackColor))
                e.Graphics.FillRectangle(brush, cell.Right - width - 1, cell.Top + 1, width, cell.Height - 2);
            float x = cell.Right - width / 2f - 1, y = cell.Top + cell.Height / 2f;
            SmoothingMode previous = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen pen = new Pen(Muted, 1.4f * scale))
                e.Graphics.DrawLines(pen, new[] { new PointF(x-4*scale,y-2*scale), new PointF(x,y+2*scale), new PointF(x+4*scale,y-2*scale) });
            e.Graphics.SmoothingMode = previous;
            e.Paint(e.ClipBounds, e.PaintParts & DataGridViewPaintParts.Focus);
            e.Handled = true;
        }
        private static void ShapeMenu(ToolStrip menu)
        {
            if (menu.Width < 2 || menu.Height < 2) return;
            using (GraphicsPath path = Round(new RectangleF(0, 0, menu.Width, menu.Height), 12 * UiMenuRenderer.Scale(menu)))
            {
                Region previous = menu.Region;
                menu.Region = new Region(path);
                if (previous != null) previous.Dispose();
            }
        }
        private static void StyleMenu(ToolStripDropDownMenu menu)
        {
            menu.SuspendLayout();
            float scale = UiMenuRenderer.Scale(menu);
            int pad = (int)Math.Ceiling(6 * scale);
            menu.Padding = new Padding(pad);
            int width = (int)Math.Ceiling(188 * scale);
            foreach (ToolStripItem item in menu.Items)
                width = Math.Max(width, TextRenderer.MeasureText(item.Text, menu.Font).Width + (int)Math.Ceiling(64 * scale));
            menu.MinimumSize = new Size(width + pad * 2, 0);
            bool checks = false;
            foreach (ToolStripItem item in menu.Items)
            {
                item.ForeColor = Text;
                ToolStripMenuItem branch = item as ToolStripMenuItem;
                item.AutoSize = false;
                item.Size = new Size(width, (int)Math.Ceiling((branch == null ? 7 : 32) * scale));
                item.Margin = Padding.Empty;
                if (branch == null) continue;
                branch.Padding = Padding.Empty;
                checks |= branch.Checked || branch.CheckOnClick;
                ToolStripDropDownMenu submenu = branch.HasDropDownItems ? branch.DropDown as ToolStripDropDownMenu : null;
                if (submenu != null && !Object.Equals(branch.Tag, "Styled"))
                {
                    branch.Tag = "Styled";
                    submenu.Font = BodyFont; submenu.Renderer = new UiMenuRenderer();
                    submenu.BackColor = Surface; submenu.ForeColor = Text; submenu.ShowImageMargin = false;
                    submenu.Opening += delegate { StyleMenu(submenu); };
                    submenu.SizeChanged += delegate { ShapeMenu(submenu); };
                }
            }
            menu.ShowCheckMargin = checks;
            menu.ResumeLayout(true);
            ShapeMenu(menu);
        }
        internal static void DialogChrome(Form window, Button dismiss)
        {
            var close = new ModernButton { Shape = SettingsButtonShape.Close, AccessibleName = "关闭窗口",
                Anchor = AnchorStyles.Top | AnchorStyles.Right, Size = new Size(30, 30),
                Location = new Point(window.ClientSize.Width - 42, 9) };
            close.Click += delegate { dismiss.PerformClick(); };
            window.Controls.Add(close);
            close.BringToFront();
            foreach (Control child in window.Controls)
                if ((child is Label || child is PictureBox) && child.Top < 24)
                    child.MouseDown += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Left) SettingsGlass.Drag(window); };
            window.Shown += delegate { SettingsGlass.Attach(window); };
        }

        internal static void Message(IWin32Window owner, string message, string title)
        {
            using (NoticeDialog dialog = new NoticeDialog(message, title, owner != null)) dialog.ShowDialog(owner);
        }
    }
    internal sealed class NoticeDialog : Form
    {
        internal NoticeDialog(string message, string title, bool owned)
        {
            SuspendLayout();
            Text = title;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = owned ? FormStartPosition.CenterParent : FormStartPosition.CenterScreen;
            MaximizeBox = MinimizeBox = false;
            Ui.Window(this);
            bool longMessage = (message ?? "").Length > 650;
            ClientSize = longMessage ? new Size(590, 396) : new Size(472, 213);

            Controls.Add(new PictureBox { Image = Ui.BrandImage, Location = new Point(20, 14), Size = new Size(32, 32), SizeMode = PictureBoxSizeMode.Zoom });
            Controls.Add(new Label { Text = title, Location = new Point(64, 12), Size = new Size(338, 36), AutoEllipsis = true,
                Font = new Font(Ui.BodyFont.FontFamily, 12, FontStyle.Regular), TextAlign = ContentAlignment.MiddleLeft });

            Panel content = new Panel { Location = new Point(20, 59), Size = new Size(ClientSize.Width - 40, ClientSize.Height - 122) };
            string paragraphs = (message ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", Environment.NewLine);
            TextBox body = new TextBox { Name = "NoticeBody", AccessibleName = "提示正文", Text = paragraphs, Multiline = true, ReadOnly = true,
                Dock = DockStyle.Fill };
            content.Controls.Add(body);
            Controls.Add(content);

            ModernButton ok = new ModernButton { Shape = SettingsButtonShape.Capsule, Text = "确定", Primary = true, Location = new Point(ClientSize.Width - 112, ClientSize.Height - 46), Size = new Size(92, 32), DialogResult = DialogResult.OK };
            Controls.Add(ok);
            AcceptButton = ok; CancelButton = ok;
            Ui.Apply(this);
            body.BorderStyle = BorderStyle.None;
            body.BackColor = Ui.Canvas;
            Shown += delegate {
                int lines = body.GetLineFromCharIndex(body.TextLength) + 1;
                if (lines * body.Font.Height > body.ClientSize.Height - 2) body.ScrollBars = ScrollBars.Vertical;
            };
            Ui.OrderTabStops(this);
            ActiveControl = ok;
            Ui.DialogChrome(this, ok);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ResumeLayout(true);
        }
    }
    internal enum SettingsButtonShape { Default, Capsule, Back, Pin, Minimize, Close }

    internal sealed class ModernButton : Button
    {
        internal bool Primary, Selected, Navigation;
        internal SettingsButtonShape Shape;
        private bool spaceDown;
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space) { spaceDown = true; Invalidate(); }
        }
        protected override void OnKeyUp(KeyEventArgs e) { spaceDown = false; Invalidate(); base.OnKeyUp(e); }
        protected override void OnLostFocus(EventArgs e) { spaceDown = false; Invalidate(); base.OnLostFocus(e); }
        private bool hover, down;
        internal ModernButton() { FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; UseVisualStyleBackColor = false; Cursor = Cursors.Hand; SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true); }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? Ui.Canvas : Parent.BackColor);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = Math.Max(DeviceDpi / 96f, Height / (Navigation ? 36f : 34f));
            if (Shape != SettingsButtonShape.Default)
            {
                PaintSettingsButton(e.Graphics, Math.Max(DeviceDpi / 96f, Height / (Shape == SettingsButtonShape.Capsule ? 32f : 30f)));
                return;
            }
            bool highlighted = Selected || hover || down;
            Color fill = Primary && Enabled ? Ui.Accent : Selected ? Ui.AccentSoft : highlighted ? Ui.Hover : BackColor;
            Color text = Primary && Enabled ? Ui.AccentText : highlighted ? Ui.SelectionText(true) : ForeColor;
            using (GraphicsPath path = Ui.Round(new RectangleF(.5f,.5f,Width-1,Height-1),8*scale))
            using (Brush brush = new SolidBrush(fill)) using (Pen pen = new Pen(Focused ? Ui.Accent : Ui.Border))
            {
                if (!Navigation || highlighted) e.Graphics.FillPath(brush,path);
                if (!Navigation || (Focused && ShowFocusCues)) e.Graphics.DrawPath(pen,path);
            }
            Rectangle caption = ClientRectangle;
            if (Navigation)
            {
                caption.X += (int)(16 * scale); caption.Width -= (int)(20 * scale);
                if (Selected)
                    using (GraphicsPath rail = Ui.Round(new RectangleF(3*scale, Height/2f-8*scale, 3*scale, 16*scale), 1.5f*scale))
                    using (Brush brush = new SolidBrush(Ui.SelectionText(true) == Ui.Text ? Ui.Accent : Ui.AccentText)) e.Graphics.FillPath(brush, rail);
            }
            TextRenderer.DrawText(e.Graphics,Text,Font,caption,Enabled ? text : Ui.Muted,(Navigation ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter)|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle,-4,-4), Enabled ? text : Ui.Muted, fill);
        }
        private void PaintSettingsButton(Graphics g, float dpi)
        {
            bool close = Shape == SettingsButtonShape.Close;
            bool icon = Shape != SettingsButtonShape.Capsule;
            bool pressed = spaceDown || (down && ClientRectangle.Contains(PointToClient(Cursor.Position)));
            Color fill = icon ? (Selected ? Ui.AccentSoft : Ui.Canvas) : Primary ? Ui.Accent : Ui.Surface;
            Color ink = Primary ? Ui.AccentText : Ui.Text;
            float radius = Math.Min(Height / 2f, (close ? 16 : 18) * dpi);
            if (!Enabled) { fill = Ui.Surface; ink = Ui.Muted; }
            else if (SystemInformation.HighContrast && (hover || pressed))
            { fill = SystemColors.Highlight; ink = SystemColors.HighlightText; }
            else if (hover || pressed)
            {
                Color overlay = close ? Color.FromArgb(232,69,80) : ink;
                fill = Blend(fill, overlay, pressed ? 0.21 : 0.11);
                if (close) ink = Ui.Dark ? Color.LightPink : Color.FromArgb(196,43,53);
            }
            var bounds = new RectangleF(dpi / 2, dpi / 2, Width - dpi, Height - dpi);
            using (GraphicsPath path = Ui.Round(bounds, radius))
            using (Brush brush = new SolidBrush(fill))
            using (Pen border = new Pen(icon ? (SystemInformation.HighContrast ? Ui.Text : Color.WhiteSmoke) : Primary ? fill : Ui.Border, dpi))
            {
                g.FillPath(brush, path);
                g.DrawPath(border, path);
            }
            if (icon)
            {
                float centerX = Width / 2f, centerY = Height / 2f;
                float half = 16.5f * 7f / 20f * dpi;
                using (var stroke = new Pen(ink, 1.5f * dpi))
                {
                    stroke.StartCap = stroke.EndCap = LineCap.Round;
                    if (Shape == SettingsButtonShape.Minimize)
                        g.DrawLine(stroke, centerX-half, centerY, centerX+half, centerY);
                    else if (Shape == SettingsButtonShape.Back || Shape == SettingsButtonShape.Pin)
                    {
                        var points = Shape == SettingsButtonShape.Back
                            ? new PointF[] { new PointF(9,4), new PointF(3,10), new PointF(9,16), new PointF(3,10), new PointF(17,10) }
                            : new PointF[] { new PointF(12,2), new PointF(18,8), new PointF(14,10), new PointF(12,14), new PointF(9,11), new PointF(4,16), new PointF(9,11), new PointF(6,8), new PointF(10,6), new PointF(12,2) };
                        for (int i = 0; i < points.Length; i++)
                            points[i] = new PointF(centerX + (points[i].X - 10) * dpi, centerY + (points[i].Y - 10) * dpi);
                        stroke.LineJoin = LineJoin.Round;
                        g.DrawLines(stroke, points);
                    }
                    else
                    {
                        g.DrawLine(stroke, centerX-half, centerY-half, centerX+half, centerY+half);
                        g.DrawLine(stroke, centerX+half, centerY-half, centerX-half, centerY+half);
                    }
                }
            }
            else TextRenderer.DrawText(g, Text, Font, ClientRectangle, ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (Focused && ShowFocusCues)
            {
                bounds.Inflate(-3 * dpi, -3 * dpi);
                using (GraphicsPath focus = Ui.Round(bounds, radius - 3 * dpi))
                using (var pen = new Pen(ink, 1.5f * dpi)) g.DrawPath(pen, focus);
            }
        }

        private static Color Blend(Color from, Color to, double amount)
        {
            return Color.FromArgb((int)Math.Round(from.R + (to.R - from.R) * amount),
                (int)Math.Round(from.G + (to.G - from.G) * amount),
                (int)Math.Round(from.B + (to.B - from.B) * amount));
        }

    }
    internal sealed class ModernComboBox : ComboBox
    {
        internal bool Pill;
        [StructLayout(LayoutKind.Sequential)]
        private struct PaintInfo
        {
            internal IntPtr Dc;
            internal int Erase;
            internal Native.Rect Rect;
            internal int Restore, Update;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst=32)] internal byte[] Reserved;
        }
        [DllImport("gdi32.dll")] private static extern int SaveDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool RestoreDC(IntPtr dc,int saved);
        [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr window, out PaintInfo info);
        [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr window, ref PaintInfo info);
        protected override void WndProc(ref Message message)
        {
            if (Width > 10 && Height > 10 && message.Msg == 0x000F)
            {
                PaintInfo info; IntPtr dc = BeginPaint(Handle,out info);
                try { using (Graphics graphics = Graphics.FromHdc(dc)) PaintBox(graphics); }
                finally { EndPaint(Handle,ref info); }
                message.Result = IntPtr.Zero; return;
            }
            if ((message.Msg == 0x0318 || message.Msg == 0x0317) && message.WParam != IntPtr.Zero)
            { int saved=SaveDC(message.WParam); try { using (Graphics graphics = Graphics.FromHdc(message.WParam)) PaintBox(graphics); } finally { RestoreDC(message.WParam,saved); } message.Result=IntPtr.Zero; return; }
            if (message.Msg == 0x0085) { message.Result=IntPtr.Zero; return; }
            base.WndProc(ref message);
        }
        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (Pill && Width > 1 && Height > 1)
                using (var shape = Ui.Round(new RectangleF(0, 0, Width, Height), Height / 2f)) Region = new Region(shape);
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
        private void PaintBox(Graphics graphics)
        {
            float scale=Math.Max(1,Font.Height/15f);
            graphics.SmoothingMode=SmoothingMode.AntiAlias;
            graphics.SetClip(new Rectangle(0,0,Width,Height),CombineMode.Intersect);
            using(Brush background=new SolidBrush(Parent == null ? Ui.Surface : Parent.BackColor)) graphics.FillRectangle(background,0,0,Width,Height);
            using(GraphicsPath path=Ui.Round(new RectangleF(.5f,.5f,Width-1,Height-1),Pill ? Height/2f : 6*scale))using(Brush brush=new SolidBrush(Enabled?Ui.Surface:Ui.Canvas))using(Pen pen=new Pen(Focused?Ui.Accent:Ui.Border))
            {graphics.FillPath(brush,path);graphics.DrawPath(pen,path);}
            int pad=(int)(10*scale), arrow=(int)(30*scale);
            string text=SelectedIndex>=0?GetItemText(SelectedItem):Text;
            TextRenderer.DrawText(graphics,text,Font,new Rectangle(pad,0,Math.Max(1,Width-pad-arrow),Height),Enabled?Ui.Text:Ui.Muted,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
            if(Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(graphics,Rectangle.Inflate(ClientRectangle,-4,-4),Ui.Text,Ui.Surface);
            float x=Width-16*scale,y=Height/2f;
            using(Pen pen=new Pen(Ui.Muted,1.4f*scale))graphics.DrawLines(pen,new PointF[]{new PointF(x-4*scale,y-2*scale),new PointF(x,y+2*scale),new PointF(x+4*scale,y-2*scale)});
        }
    }
    internal sealed class ModernCheckBox : CheckBox
    {
        internal ModernCheckBox() { SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint,true); }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? Ui.Surface : Parent.BackColor); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = Math.Max(1,Font.Height/15f), size = 16*scale, y = (Height-size)/2;
            using (GraphicsPath path = Ui.Round(new RectangleF(.5f,y,size,size),4*scale)) using (Brush brush = new SolidBrush(Checked ? Ui.Accent : Ui.Surface)) using (Pen pen = new Pen(Enabled ? Ui.Border : Ui.Muted,scale)) { e.Graphics.FillPath(brush,path); e.Graphics.DrawPath(pen,path); }
            if (Checked) using (Pen pen = new Pen(Ui.AccentText,2*scale)) { pen.StartCap = pen.EndCap = LineCap.Round; e.Graphics.DrawLines(pen,new PointF[] { new PointF(4*scale,y+8*scale),new PointF(7*scale,y+11*scale),new PointF(12*scale,y+5*scale) }); }
            TextRenderer.DrawText(e.Graphics,Text,Font,new Rectangle((int)(24*scale),0,Width-(int)(24*scale),Height),Enabled ? Ui.Text : Ui.Muted,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics,ClientRectangle,Ui.Accent,Parent.BackColor);
        }
    }
    internal sealed class SettingsSwitch : CheckBox
    {
        internal SettingsSwitch()
        {
            Size = new Size(50, 30);
            Anchor = AnchorStyles.Right;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? Ui.Canvas : Parent.BackColor);
            float unit = Math.Min(Width / 50f, Height / 30f);
            var track = new RectangleF(4 * unit, 5 * unit, 42 * unit, 20 * unit);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath shape = Ui.Round(track, track.Height / 2))
            using (Brush fill = new SolidBrush(Checked ? Ui.Accent : Ui.Surface))
            using (Pen outline = new Pen(Checked ? Ui.Accent : Ui.Muted, unit))
            using (Brush thumb = new SolidBrush(Checked ? Ui.AccentText : Ui.Muted))
            {
                e.Graphics.FillPath(fill, shape);
                e.Graphics.DrawPath(outline, shape);
                e.Graphics.FillEllipse(thumb, (Checked ? 29 : 7) * unit, 8 * unit, 14 * unit, 14 * unit);
            }
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle, Ui.Accent, Ui.Canvas);
        }
    }
    internal sealed class ModernSlider : TrackBar
    {
        internal bool HaloStyle;
        internal ModernSlider() { AutoSize = false; TickStyle = TickStyle.None; SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint,true); ValueChanged += delegate { Invalidate(); }; }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? Ui.Surface : Parent.BackColor); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale=Math.Max(1,Font.Height/15f), left=10*scale, width=Math.Max(1,Width-20*scale), y=Height/2f;
            float value=left+width*(Value-Minimum)/Math.Max(1f,Maximum-Minimum);
            using(Pen track=new Pen(HaloStyle ? Ui.Muted : Ui.Border,4*scale))using(Pen fill=new Pen(Enabled?Ui.Accent:Ui.Muted,4*scale)){track.StartCap=track.EndCap=fill.StartCap=fill.EndCap=LineCap.Round;e.Graphics.DrawLine(track,left,y,left+width,y);e.Graphics.DrawLine(fill,left,y,value,y);}
            if (HaloStyle)
            {
                using (var rim = new SolidBrush(Ui.Surface)) e.Graphics.FillEllipse(rim,value-10*scale,y-10*scale,20*scale,20*scale);
                using (var center = new SolidBrush(Enabled ? Ui.Accent : Ui.Muted)) e.Graphics.FillEllipse(center,value-5*scale,y-5*scale,10*scale,10*scale);
            }
            else using(Brush brush=new SolidBrush(Ui.Surface))using(Pen edge=new Pen(Enabled?Ui.Accent:Ui.Muted,3*scale)){e.Graphics.FillEllipse(brush,value-7*scale,y-7*scale,14*scale,14*scale);e.Graphics.DrawEllipse(edge,value-7*scale,y-7*scale,14*scale,14*scale);}
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics,Rectangle.Inflate(ClientRectangle,-2,-2),Ui.Accent,Parent == null ? Ui.Surface : Parent.BackColor);
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            long next = Value;
            switch(e.KeyCode)
            {
                case Keys.Left: case Keys.Down: next -= SmallChange; break;
                case Keys.Right: case Keys.Up: next += SmallChange; break;
                case Keys.PageDown: next -= LargeChange; break;
                case Keys.PageUp: next += LargeChange; break;
                case Keys.Home: next = Minimum; break;
                case Keys.End: next = Maximum; break;
                default: base.OnKeyDown(e); return;
            }
            Value = (int)Math.Max(Minimum,Math.Min(Maximum,next)); e.Handled = true; e.SuppressKeyPress = true;
            base.OnKeyDown(e);
        }
        private void ChangeAt(int x) { float pad=10*Math.Max(1,Font.Height/15f); Value=Math.Max(Minimum,Math.Min(Maximum,(int)Math.Round(Minimum+(Maximum-Minimum)*(x-pad)/Math.Max(1,Width-2*pad)))); }
        protected override void OnMouseDown(MouseEventArgs e) { if(Enabled&&e.Button==MouseButtons.Left){Focus();Capture=true;ChangeAt(e.X);}base.OnMouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e) { if(Capture&&Enabled)ChangeAt(e.X);base.OnMouseMove(e); }
        protected override void OnMouseUp(MouseEventArgs e) { Capture=false;base.OnMouseUp(e); }
    }
    internal sealed class ModernMeter : ProgressBar
    {
        internal ModernMeter() { SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint,true); }
        protected override void WndProc(ref Message m) { base.WndProc(ref m); if(m.Msg==0x0402)Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent.BackColor);e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
            using(GraphicsPath path=Ui.Round(new RectangleF(0,0,Width,Height),Height/2f))using(Brush brush=new SolidBrush(Ui.Border))e.Graphics.FillPath(brush,path);
            float width=Width*Value/(float)Math.Max(1,Maximum);
            if(width>1)using(GraphicsPath path=Ui.Round(new RectangleF(0,0,width,Height),Height/2f))using(Brush brush=new SolidBrush(Ui.Accent))e.Graphics.FillPath(brush,path);
        }
    }
    internal sealed class SettingsPages : TabControl
    {
        internal SettingsPages() { Appearance=TabAppearance.FlatButtons;SizeMode=TabSizeMode.Fixed;ItemSize=new Size(1,1);Padding=Point.Empty; }
        public override Rectangle DisplayRectangle { get { return new Rectangle(0,0,Width,Height); } }
    }
    internal sealed class UiCard : Panel
    {
        internal UiCard()
        {
            BackColor = Ui.Surface;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? Ui.Canvas : Parent.BackColor);
            if (Width < 2 || Height < 2) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = Ui.Round(new RectangleF(.5f,.5f,Width-1,Height-1),12*DeviceDpi/96f))
            using (Brush brush = new SolidBrush(BackColor)) using (Pen pen = new Pen(Ui.Border))
            { e.Graphics.FillPath(brush, path); e.Graphics.DrawPath(pen, path); }
        }
    }
    internal sealed class UiMenuRenderer : ToolStripProfessionalRenderer
    {
        private static readonly Font symbols = new Font("Segoe MDL2 Assets", 10);
        internal static float Scale(ToolStrip menu)
        {
            using (Graphics g = menu.CreateGraphics()) return g.DpiX / 96f;
        }
        private static string Symbol(string name)
        {
            switch (name)
            {
                case "TrayOpen": return "\uE737";
                case "TraySettings": return "\uE713";
                case "TrayPause": return "\uE769";
                case "TraySync": return "\uE895";
                case "TrayRetry": return "\uE72C";
                case "TrayRules": return "\uE71D";
                case "TrayPace": return "\uE916";
                case "TrayFile": return "\uE8A5";
                case "TrayUpdate": return "\uE896";
                case "TrayExit": return "\uE8BB";
                default: return null;
            }
        }
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) { e.Graphics.Clear(Ui.Surface); }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            float scale = e.Graphics.DpiX / 96f;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Ui.Round(new RectangleF(.5f,.5f,e.ToolStrip.Width-1,e.ToolStrip.Height-1),12*scale))
            using (var pen = new Pen(Ui.Border)) e.Graphics.DrawPath(pen,path);
        }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!(e.Item.Selected || e.Item.Pressed) || !e.Item.Enabled) return;
            float scale = e.Graphics.DpiX / 96f;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Ui.Round(new RectangleF(3*scale,scale,e.Item.Width-6*scale,e.Item.Height-2*scale),8*scale))
            using (var brush = new SolidBrush(Ui.AccentSoft)) e.Graphics.FillPath(brush,path);
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            float scale = e.Graphics.DpiX / 96f;
            bool selected = e.Item.Selected || e.Item.Pressed;
            Color ink = e.Item.Enabled ? Ui.SelectionText(selected) : Ui.Muted;
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            string glyph = Symbol(e.Item.Name);
            Rectangle icon = new Rectangle((int)(9*scale),0,(int)(22*scale),e.Item.Height);
            if (glyph != null)
                TextRenderer.DrawText(e.Graphics,glyph,symbols,icon,selected ? Ui.SelectionText(true) : Ui.Accent,
                    flags | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            var choice = e.Item as ToolStripMenuItem;
            if (choice != null && choice.Checked)
            {
                float x = icon.Left + icon.Width/2f, y = icon.Height/2f;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(SystemInformation.HighContrast ? ink : Ui.Accent,1.7f*scale))
                {
                    pen.StartCap = pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    e.Graphics.DrawLines(pen,new[] { new PointF(x-5*scale,y),new PointF(x-1.5f*scale,y+3*scale),new PointF(x+5*scale,y-4*scale) });
                }
            }
            var menu = (ToolStripDropDownMenu)e.ToolStrip;
            int left = (int)((glyph != null || menu.ShowCheckMargin ? 38 : 12)*scale);
            var rect = new Rectangle(left,0,Math.Max(1,e.Item.Width-left-(int)(24*scale)),e.Item.Height);
            TextRenderer.DrawText(e.Graphics,e.Text,e.TextFont,rect,ink,flags | TextFormatFlags.EndEllipsis);
        }
        // The check shares the command icon column drawn above.
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            float inset = 12 * e.Graphics.DpiX / 96f;
            using (var pen = new Pen(Ui.Border)) e.Graphics.DrawLine(pen,inset,e.Item.Height/2,e.Item.Width-inset,e.Item.Height/2);
        }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            float scale = e.Graphics.DpiX / 96f;
            float x = e.Item.Width - 14*scale, y = e.Item.Height/2f;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(Ui.SelectionText(e.Item.Selected),1.4f*scale))
            {
                pen.LineJoin = LineJoin.Round;
                e.Graphics.DrawLines(pen,new[] { new PointF(x-2*scale,y-3*scale),new PointF(x+scale,y),new PointF(x-2*scale,y+3*scale) });
            }
        }
    }
}
