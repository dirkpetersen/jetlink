// Tests.exe <folder with JetlinkTray.exe and the fake jetlink-server.exe>
// The state logic, then the real processes. Ends with 1 if anything failed.
// Tests.exe <folder> real: only the app with the real server, no comma plugged in.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

static class Tests {
  static int passed, failed;
  static string fake, folder;
  static readonly List<string> balloons = new List<string>();

  [DllImport("user32.dll", SetLastError = true)] static extern bool PostThreadMessage(int thread, uint message, IntPtr w, IntPtr l);

  static int Main(string[] args) {
    fake = Path.Combine(Path.GetFullPath(args[0]), "jetlink-server.exe");
    folder = Path.Combine(Path.GetTempPath(), "jetlink tray tests " + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    Log.File = Path.Combine(folder, "tests.log");
    try {
      foreach (Action test in args.Length == 2 && args[1] == "real" ? new Action[] { RealServer } : new Action[] { Colours, StaleData, BadEvents, Delays, LogLimit, CopyPassword, Names, ServeCrashStop, ModelChanges, Freeze, Unplug, Deaf, WrongPassword, CannotStart, App }) {
        Console.WriteLine(test.Method.Name);
        test();
      }
    } catch (Exception e) {
      Check("no exception: " + e, false);
    }
    if (failed > 0) Console.WriteLine(File.ReadAllText(Log.File));
    Console.WriteLine(passed + " passed, " + failed + " failed");
    return failed == 0 ? 0 : 1;
  }

  static void Check(string what, bool ok) {
    if (ok) passed++; else failed++;
    Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + what);
  }

  // The state logic, with a clock of its own: now 100, unix time 5000.

  static Status Fed(params string[] events) {
    var status = new Status(0) { Open = true, LastContact = 100 };
    foreach (string e in events) status.Apply(e.Replace('\'', '"'), 100, 5000);
    return status;
  }
  const string Connected = "{'event':'link','state':'connected'}", Ready = "{'event':'engine','state':'ready','sha256':'aa11'}";
  static string Stats(string fps, string slow, string p99, int t = 5000) {
    return "{'event':'stats','t':" + t + ",'fps':" + fps + ",'slow':" + slow + ",'served_ms':{'mean':17.4,'p99':" + p99 + "}}";
  }
  static void Shows(string what, Light light, string text, Status status, double now = 100) {
    State state = status.Judge(now);
    Check(what + " -> " + state.Light + ", " + state.Line, state.Light == light && state.Line.Contains(text));
  }

  static void Colours() {
    Shows("process up, no answer yet", Light.Yellow, "Starting", new Status(90));
    Shows("no answer for a minute", Light.Red, "does not answer", new Status(30));
    Shows("stream open, nothing said", Light.Yellow, "unknown", Fed());
    Shows("waiting", Light.Yellow, "Waiting for the comma", Fed("{'event':'link','state':'waiting'}", Ready));
    Shows("no driver", Light.Red, "cannot be opened. Windows has no driver", Fed("{'event':'link','state':'waiting','detail':'could not open the gadget: Windows has no driver'}", Ready));
    Shows("nothing plugged in", Light.Yellow, "Waiting for the comma", Fed("{'event':'link','state':'waiting','detail':'waiting for a jetlink gadget at 1209:0001'}", Ready));
    Shows("unplugged", Light.Yellow, "Waiting for the comma", Fed("{'event':'link','state':'disconnected'}", Ready));
    Shows("waiting, no frames count", Light.Yellow, "Waiting", Fed("{'event':'link','state':'waiting'}", Ready, Stats("20", "0", "18")));
    Shows("preparing", Light.Yellow, "42%", Fed(Connected, "{'event':'engine','state':'building','sha256':'aa11','frac':0.42}"));
    Shows("loading, no progress given", Light.Yellow, "progress unknown", Fed(Connected, "{'event':'engine','state':'loading'}"));
    Shows("model failed", Light.Red, "out of memory", Fed(Connected, "{'event':'engine','state':'failed','detail':'out of memory'}"));
    Shows("server stopping", Light.Yellow, "Stopping", Fed(Connected, Ready, Stats("20", "0", "18"), "{'event':'server','state':'stopping'}"));
    Shows("connected, parked", Light.Yellow, "no frames", Fed(Connected, Ready));
    Shows("frames on time", Light.Green, "Big Model, 17.4 ms a frame, 19.9 fps",
      Fed(Connected, Ready, "{'event':'inventory','models':[{'sha256':'aa11','name':'Big Model'}]}", Stats("19.9", "0", "18.6")));
    Shows("no name given", Light.Green, "Model aa11", Fed(Connected, Ready, Stats("20", "0", "50")));
    Shows("over the budget", Light.Red, "Slow frames", Fed(Connected, Ready, Stats("20", "0", "50.1")));
    Shows("one slow frame", Light.Red, "Slow frames", Fed(Connected, Ready, Stats("20", "1", "18")));
    Shows("missing frames", Light.Yellow, "some frames missing", Fed(Connected, Ready, Stats("12", "0", "18")));
    Shows("no frame time", Light.Yellow, "unknown", Fed(Connected, Ready, Stats("20", "0", "null")));
    Shows("no slow count", Light.Yellow, "unknown", Fed(Connected, Ready, Stats("20", "null", "18")));
    Shows("no frame rate", Light.Yellow, "unknown fps", Fed(Connected, Ready, Stats("null", "0", "18")));
    Status refused = Fed(Connected, Ready, Stats("20", "0", "18"));
    refused.Refused = true;
    Shows("sign-in refused", Light.Red, "Status unknown", refused);
    Check("the tooltip fits", new State(Light.Red, string.Concat(Enumerable.Repeat("word ", 40))).Tooltip.Length <= 63);
    Check("one long word too", new State(Light.Red, new string('x', 200)).Tooltip.Length <= 63);
  }

  static void Names() {
    const string list = "{'event':'catalog','error':null,'models':[{'sha256':'aa22','name':'Other'},"
      + "{'sha256':'aa11','name':'Fairy Tale Model v1.1 (November 20, 2026)'},{'sha256':'aa11','name':'Its twin'}]}";
    const string inventory = "{'event':'inventory','loaded':'aa22','models':[{'sha256':'aa11','name':'Old name'}]}";
    Status status = Fed(Connected, Ready, inventory, list, Stats("19.9", "0", "18.6"));
    Shows("listed", Light.Green, "on time. Fairy Tale Model v1.1 (November 20, 2026), 17.4 ms a frame", status);
    Check("in the menu", status.Loaded(100) == "Fairy Tale Model v1.1 (November 20, 2026)" && status.Unlisted == null);
    string tooltip = status.Judge(100).Tooltip;
    Check("short in the tooltip: " + tooltip, tooltip == "Jetlink: Serving, frames on time. Fairy Tale Model v1.1...");
    tooltip = Fed("{'event':'link','state':'waiting'}", Ready, list).Judge(100).Tooltip;
    Check("and with no date: " + tooltip, tooltip == "Jetlink: Waiting for the comma. Fairy Tale Model v1.1");
    status.Apply("{\"event\":\"catalog\",\"error\":\"no network\",\"models\":[]}", 100, 5000);
    Shows("a failed list changes nothing", Light.Green, "Fairy Tale Model v1.1 (", status);
    Check("and is kept for the log", status.CatalogError == "no network");
    status.Apply("{\"event\":\"engine\",\"state\":\"ready\",\"sha256\":\"aa1122334455\"}", 100, 5000);
    Shows("not in the list", Light.Green, "on time. Model aa112233, ", status);
    Check("so ask for it", status.Loaded(100) == "Model aa112233" && status.Unlisted == "aa1122334455");
    status.Apply("{\"event\":\"engine\",\"state\":\"building\",\"sha256\":\"aa22\"}", 100, 5000);
    Check("one in preparation is not loaded", status.Loaded(100) == null && status.Unlisted == null);
    status = Fed(Connected, Ready, list);
    status.Open = false;
    Check("not known from a silent server", status.Loaded(102) != null && status.Loaded(104) == null);
  }

  static void StaleData() {
    Status status = Fed(Connected, Ready, Stats("20", "0", "18"));
    Shows("just now", Light.Green, "on time", status, 102.9);
    Shows("3 s later, stream still open", Light.Yellow, "no frames", status, 103.1);
    status.Open = false;
    Shows("stream lost 2 s ago", Light.Green, "on time", status, 102);
    Shows("stream lost 4 s ago", Light.Yellow, "Status unknown", status, 104);
    Shows("stream lost 11 s ago", Light.Red, "Status unknown", status, 111);
    Shows("history replayed", Light.Yellow, "no frames", Fed(Connected, Ready, Stats("20", "0", "18", 4940)));
    Shows("2 s old on arrival, now 1.5 s later", Light.Yellow, "no frames", Fed(Connected, Ready, Stats("20", "0", "18", 4998)), 101.5);
    Shows("no time in the report", Light.Yellow, "no frames", Fed(Connected, Ready, "{'event':'stats','fps':20,'slow':0,'served_ms':{'mean':17,'p99':18}}"));
  }

  static void BadEvents() {
    foreach (string bad in new[] { "[]", "7", "{'event':" }) {
      bool threw = false;
      try { Fed(bad); } catch (ArgumentException) { threw = true; } catch (InvalidOperationException) { threw = true; }
      Check("refuses " + bad, threw);
    }
    Shows("odd types", Light.Yellow, "unknown", Fed("{'event':'inventory','models':[3,null,{}]}", "{'event':'link','state':5}", "{'event':'new'}", "{}"));
  }

  static void Delays() {
    Check("1 2 4 8 16 32 60 60", string.Join(" ", Enumerable.Range(1, 8).Select(Supervisor.RestartDelay)) == "1 2 4 8 16 32 60 60");
    Check("no overflow", Supervisor.RestartDelay(5000) == 60);
  }

  static void LogLimit() {
    string normal = Log.File;
    long limit = Log.Limit;
    Log.File = Path.Combine(folder, "small.log");
    Log.Limit = 1000;
    for (int i = 0; i < 200; i++) Log.Write("line " + i);
    Check("two small files", new FileInfo(Log.File).Length < 1100 && new FileInfo(Path.Combine(folder, "small.old.log")).Length < 1100);
    Check("the last line is there", File.ReadAllText(Log.File).Contains("line 199"));
    Log.File = folder;
    Log.Write("cannot be written");
    Check("says it cannot write", Log.Problem != null);
    Log.File = normal;
    Log.Limit = limit;
    Log.Write("back");
    Check("and that it can again", Log.Problem == null);
  }

  /// The dialog with a clipboard of its own, on a thread like the app's.
  static void CopyPassword() {
    Exception error = null;
    var thread = new Thread(() => {
      try {
        DataObject got = null;
        bool locked = true;
        using (var dialog = new PasswordDialog("fake-secret", data => { if (locked) throw new ExternalException("locked"); got = data; })) {
          dialog.Show();
          Check("says nothing before", dialog.Said.Text == "");
          dialog.AcceptButton.PerformClick();
          Check("a locked clipboard is said", dialog.Said.Text.StartsWith("Could not copy") && dialog.Said.Text.Contains("by hand"));
          Check("and logged without the password", Count("not copied: locked") == 1 && Count("fake-secret") == 0);
          locked = false;
          dialog.AcceptButton.PerformClick();
          Check("copied, and said", got != null && got.GetText() == "fake-secret" && dialog.Said.Text == "Copied");
          Check("not for the clipboard's history or cloud", new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" }
            .All(name => got.GetDataPresent(name) && ((MemoryStream)got.GetData(name)).ToArray().SequenceEqual(new byte[4])));
          dialog.CancelButton.PerformClick();
          Check("Close closes it", dialog.IsDisposed);
        }
      } catch (Exception e) { error = e; }
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    thread.Join();
    Check("no exception " + error, error == null);
  }

  // The real processes, with the fake server.

  static int FreePort() {
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    int port = ((IPEndPoint)listener.LocalEndpoint).Port;
    listener.Stop();
    return port;
  }

  static Supervisor Run(string mode, string exe = null, int port = 0) {
    Environment.SetEnvironmentVariable("JETLINK_FAKE", mode);
    balloons.Clear();
    var supervisor = new Supervisor(exe ?? fake, folder, port == 0 ? FreePort() : port, balloons.Add);
    supervisor.Start();
    return supervisor;
  }

  static bool Until(Func<bool> done, double seconds, Supervisor supervisor = null) {
    double end = Clock.Now + seconds;
    while (Clock.Now < end) {
      if (supervisor != null) supervisor.Tick();
      if (done()) return true;
      Thread.Sleep(50);
    }
    return false;
  }

  static bool Becomes(Supervisor s, Light light, string text, double seconds) {
    if (Until(() => s.State().Light == light && s.State().Line.Contains(text), seconds, s)) return true;
    Console.WriteLine("  last state: " + s.State().Light + ", " + s.State().Line);
    return false;
  }

  static Process[] Fakes() { return Process.GetProcessesByName("jetlink-server"); }
  static int Count(string text, string file = null) {
    return File.ReadAllText(file ?? Log.File).Split(new[] { text }, StringSplitOptions.None).Length - 1;
  }

  static void ServeCrashStop() {
    Supervisor s = Run("serve");
    Check("yellow while starting", s.State().Light == Light.Yellow);
    Check("green, signed in, with the model's name", Becomes(s, Light.Green, "Fake Model, 17.4 ms", 20));
    Check("knows the comma is there", s.CommaConnected);
    Check("one server", Fakes().Length == 1);
    Check("no password in the log", Count(s.PagePassword()) == 0);

    Fakes()[0].Kill();
    Check("red after a crash", Becomes(s, Light.Red, "stopped by itself", 5));
    Check("one balloon", balloons.Count == 1);
    Check("still awake for the restart", s.CommaConnected);
    Check("green again", Becomes(s, Light.Green, "on time", 20));
    Fakes()[0].Kill();
    Check("waits longer the second time", Becomes(s, Light.Red, "Next try in 2 s", 5));
    Check("no second balloon", balloons.Count == 1);
    Check("green again", Becomes(s, Light.Green, "on time", 20));

    int before = Count("fake: clean stop");
    s.Stop();
    Check("yellow while stopping", s.State().Line == "Stopping");
    Check("grey when stopped", Becomes(s, Light.Grey, "Stopped", 9));
    Check("by Ctrl+C, not killed", Until(() => Count("fake: clean stop") == before + 1, 3) && Count("exit code 0") == 1 && Count("killing it") == 0);
    Check("stays stopped", !Until(() => Fakes().Length > 0, 3, s));
    s.Start();
    Check("starts again and hears Ctrl+C again", Becomes(s, Light.Green, "on time", 20));
    s.Stop();
    s.Start();
    Check("Start during a stop starts a new one", Until(() => Count("exit code 0") == 2, 9, s) && Becomes(s, Light.Green, "on time", 20) && balloons.Count == 1);
    for (int crash = 1; crash <= 6; crash++) {
      Check("connected before crash " + crash, Until(() => s.CommaConnected && Fakes().Length == 1, 45, s));
      Fakes()[0].Kill();
      Until(() => Fakes().Length == 0, 5);
      s.Tick();
    }
    Check("six crashes in a row no longer keep the computer awake", s.State().Line.Contains("Next try in 32 s") && !s.CommaConnected);
    s.StopAndWait();
    Check("no server left", Fakes().Length == 0);
  }

  static void ModelChanges() {
    int asked = Count("fake: asked for the list");
    Supervisor s = Run("models");
    Check("name, version and date", Becomes(s, Light.Green, "on time. Fake Model v1.1 (November 20, 2026), 17.4 ms", 20));
    Check("also by itself", s.Model() == "Fake Model v1.1 (November 20, 2026)");
    Check("follows a change", Becomes(s, Light.Green, "on time. Other Model v1.3 (December 17, 2026), ", 20) && s.Model() == "Other Model v1.3 (December 17, 2026)");
    Check("asked once for both", Count("fake: asked for the list") == asked + 1);
    Check("one that is not listed", Becomes(s, Light.Green, "on time. Model 22222222, ", 20));
    Check("asked once more, not again", !Until(() => Count("fake: asked for the list") > asked + 2, 5, s) && Count("fake: asked for the list") == asked + 2);
    s.StopAndWait();
    Check("no name when stopped", s.Model() == null);
    int errors = Count("list of models: no network");
    s = Run("serve");
    Check("no network for the list is logged", Until(() => Count("list of models: no network") == errors + 1, 20, s));
    Check("and stays green, with the server's own name", Becomes(s, Light.Green, "on time. Fake Model, ", 5));
    s.StopAndWait();
  }

  static void Freeze() {
    Supervisor s = Run("freeze");
    Check("green first", Becomes(s, Light.Green, "on time", 20));
    Check("yellow when the frames stop", Becomes(s, Light.Yellow, "no frames", 6));
    s.StopAndWait();
  }

  static void Unplug() {
    Supervisor s = Run("unplug");
    Check("green first", Becomes(s, Light.Green, "on time", 20));
    Check("yellow when the comma goes", Becomes(s, Light.Yellow, "Waiting for the comma", 10));
    Check("one balloon, and the computer may sleep", balloons.Count == 1 && balloons[0].Contains("lost") && !s.CommaConnected);
    s.StopAndWait();
  }

  static void Deaf() {
    Supervisor s = Run("deaf");
    Check("green first", Becomes(s, Light.Green, "on time", 20));
    s.StopAndWait();
    Check("killed when it does not stop", Count("killing it") == 1 && Fakes().Length == 0);
  }

  static void WrongPassword() {
    string secret = Path.Combine(folder, "web-password.bin");
    File.WriteAllBytes(secret, ProtectedData.Protect(Encoding.UTF8.GetBytes("wrong"), null, DataProtectionScope.CurrentUser));
    Supervisor s = Run("serve");
    Check("red, not green", Becomes(s, Light.Red, "refused the sign-in", 20));
    s.StopAndWait();
    File.WriteAllText(secret, "not encrypted");
    s = Run("serve");
    Check("an unreadable password file is made again", Becomes(s, Light.Green, "on time", 20));
    s.StopAndWait();
  }

  static void CannotStart() {
    Supervisor s = Run("serve", Path.Combine(folder, "jetlink-server.exe"));
    Check("no server program", Becomes(s, Light.Red, "not beside the app", 5));
    s.StopAndWait();
    var other = new TcpListener(IPAddress.Loopback, 0);
    other.Start();
    s = Run("serve", null, ((IPEndPoint)other.LocalEndpoint).Port);
    Check("port in use", Becomes(s, Light.Red, "Another program uses port", 5));
    other.Stop();
    Check("starts once the port is free", Becomes(s, Light.Green, "on time", 20));
    s.StopAndWait();
  }

  static void Quit(Process app) {
    const uint WmQuit = 0x12;
    ProcessThread main = app.Threads.Cast<ProcessThread>().OrderBy(t => t.StartTime).First();
    Check("asked to quit", PostThreadMessage(main.Id, WmQuit, IntPtr.Zero, IntPtr.Zero));
    Check("quits with 0", app.WaitForExit(15000) && app.ExitCode == 0);
  }

  static void RealServer() {
    Environment.SetEnvironmentVariable("LOCALAPPDATA", folder);
    string exe = Path.Combine(Path.GetDirectoryName(fake), "JetlinkTray.exe"), log = Path.Combine(folder, "Jetlink", "tray.log");
    using (Process app = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })) {
      Check("yellow, waiting for the comma", Until(() => File.Exists(log) && Count("state: Yellow, Waiting for the comma", log) == 1, 60));
      Thread.Sleep(5000);
      Check("the server says it waits, once", Count("waiting for a jetlink gadget at 1209:0001", log) == 1);
      Check("the server is up", Count("jetlink-server is serving", log) == 1 && Fakes().Length == 1);
      Check("the app signed in", Count("web page on port 5600, with sign-in", log) == 1 && Count("status: ", log) == 0);
      Check("never red", Count("state: Red", log) == 0);
      Quit(app);
    }
    Check("a clean stop, not a kill", Count("stopped the server", log) == 1 && Count("stopped the web page", log) == 1
      && Count("exit code 0", log) == 1 && Count("killing it", log) == 0 && Fakes().Length == 0);
    Console.WriteLine(File.ReadAllText(log));
  }

  /// JetlinkTray.exe itself, with its files in the test's folder.
  static void App() {
    Environment.SetEnvironmentVariable("JETLINK_FAKE", "serve");
    Environment.SetEnvironmentVariable("LOCALAPPDATA", folder);
    string exe = Path.Combine(Path.GetDirectoryName(fake), "JetlinkTray.exe"), log = Path.Combine(folder, "Jetlink", "tray.log");
    Func<int, bool> green = n => Until(() => File.Exists(log) && Count("state: Green", log) >= n, 30);

    using (Process app = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })) {
      Check("the app gets green", green(1));
      Check("and logs the model", Until(() => Count("loaded: Fake Model", log) == 1, 5));
      Check("and keeps the computer awake", Count("keeping the computer awake", log) == 1);
      using (Process second = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })) {
        Check("a second app only says so", Until(() => { second.Refresh(); return second.MainWindowTitle == "Jetlink"; }, 15) && Fakes().Length == 1);
        second.Kill();
      }
      app.Kill();
      Check("a killed app leaves no server", Until(() => Fakes().Length == 0, 5));
    }
    using (Process app = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })) {
      Check("green after that", green(2));
      Quit(app);
      Check("after a clean stop", Count("fake: clean stop", log) == 1 && Count("tray ended", log) == 1 && Fakes().Length == 0);
      if (failed > 0) Console.WriteLine(File.ReadAllText(log));
    }
  }
}
