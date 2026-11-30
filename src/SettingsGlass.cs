using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LumaBar
{
    // GDI child controls cannot consistently preserve alpha on a DWM frame.
    // Keep the acrylic on a nonactivating HWND directly behind the keyed controls.
    internal sealed class SettingsGlass : Form
    {
        private readonly Form content;
        private Size clippedSize;

        [StructLayout(LayoutKind.Sequential)]
        private struct Accent { internal int State, Flags, Tint, Animation; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Attribute { internal int Id; internal IntPtr Data; internal int Size; }

        [DllImport("user32.dll")]
        private static extern bool SetWindowCompositionAttribute(IntPtr hwnd, ref Attribute data);
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);

        private SettingsGlass(Form content)
        {
            this.content = content;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black;
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000 | 0x00000080 | 0x00200000; return cp; }
        }

        internal static SettingsGlass Attach(Form content)
        {
            if (SystemInformation.HighContrast || Convert.ToInt32(Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "EnableTransparency", 1)) == 0) return null;
            var plate = new SettingsGlass(content);
            try
            {
                var accent = new Accent { State = 4, Tint = Ui.Dark ? unchecked((int)0x90271f1b) : unchecked((int)0x59faf8f4) };
                int size = Marshal.SizeOf(typeof(Accent));
                IntPtr memory = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(accent, memory, false);
                    var attr = new Attribute { Id = 19, Data = memory, Size = size };
                    if (!SetWindowCompositionAttribute(plate.Handle, ref attr)) { plate.Dispose(); return null; }
                }
                finally { Marshal.FreeHGlobal(memory); }
            }
            catch (EntryPointNotFoundException) { plate.Dispose(); return null; }

            plate.Bounds = content.Bounds;
            if (content.Owner == null) plate.Show(); else plate.Show(content.Owner);
            content.TransparencyKey = Ui.Canvas;
            plate.Sync();
            content.LocationChanged += plate.SyncEvent;
            content.SizeChanged += plate.SyncEvent;
            content.Activated += plate.SyncEvent;
            content.VisibleChanged += delegate { if (!content.Visible) plate.Hide(); else { plate.Show(); plate.Sync(); } };
            content.Disposed += delegate { plate.Dispose(); };
            return plate;
        }

        internal void MatchStack()
        {
            TopMost = content.TopMost;
            Sync();
        }

        private void SyncEvent(object sender, EventArgs args) { Sync(); }
        private void Sync()
        {
            if (IsDisposed || !content.IsHandleCreated) return;
            Rectangle b = content.Bounds;
            if (clippedSize != b.Size)
            {
                clippedSize = b.Size;
                using (var graphics = content.CreateGraphics())
                using (var shape = Ui.Round(new RectangleF(0, 0, b.Width, b.Height), 22 * graphics.DpiX / 96f))
                {
                    content.Region = new Region(shape);
                    Region = new Region(shape);
                }
            }
            SetWindowPos(Handle, content.Handle, b.X, b.Y, b.Width, b.Height, 0x10 | 0x0200);
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) { }

        internal static void Drag(Form window)
        {
            ReleaseCapture();
            SendMessage(window.Handle, 0xA1, new IntPtr(2), IntPtr.Zero);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; }
            if (m.Msg == 0x201 && content != null && content.Enabled)
            {
                Point pointer = Cursor.Position;
                content.Activate();
                Control target = content;
                Control child;
                while ((child = target.GetChildAtPoint(target.PointToClient(pointer),
                    GetChildAtPointSkip.Invisible | GetChildAtPointSkip.Disabled)) != null) target = child;
                // The color key also punches holes in the empty pixels of a control's hit area.
                if (target is ButtonBase || target is TrackBar || target is ComboBox || target is LinkLabel || target is TextBoxBase)
                {
                    Point local = target.PointToClient(pointer);
                    SendMessage(target.Handle, m.Msg, m.WParam, new IntPtr((local.Y << 16) | (local.X & 0xffff)));
                    return;
                }
                if (pointer.Y < content.Top + 54 * content.DeviceDpi / 96) Drag(content);
                return;
            }
            base.WndProc(ref m);
        }
    }
}
