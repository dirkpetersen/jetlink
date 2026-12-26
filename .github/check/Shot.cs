using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
static class Shot {
  [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
  static void Wait(int ms) { for (int i = 0; i < ms / 20; i++) { Application.DoEvents(); Thread.Sleep(20); } }
  static void Save(Form f, string name) {
    using (var b = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(b, new Rectangle(0, 0, f.Width, f.Height)); b.Save(name + ".png"); }
  }
  [STAThread] static void Main(string[] a) {
    Log.File = Path.GetFullPath("shot.log");
    Native.SetProcessDPIAware();
    Application.EnableVisualStyles();
    bool locked = true;
    var d = new PasswordDialog("fake-Secret-1234", data => { if (locked) throw new ExternalException("locked"); PasswordDialog.SetClipboard(data); });
    d.Show(); Wait(500);
    Console.WriteLine("in front: " + (GetForegroundWindow() == d.Handle) + ", topmost after: " + d.TopMost + ", size " + d.Size);
    Save(d, a[0] + "-open");
    d.AcceptButton.PerformClick(); Wait(200); Save(d, a[0] + "-locked");
    locked = false;
    d.AcceptButton.PerformClick(); Wait(200); Save(d, a[0] + "-copied");
    Console.WriteLine("said: " + d.Said.Text);
    d.CancelButton.PerformClick(); Wait(100);
    Console.WriteLine("closed: " + d.IsDisposed);
  }
}
