// The Windows tray app: starts jetlink-server.exe from its own folder, starts
// it again after a crash, and shows what it is doing. C# 5 on .NET Framework
// 4.8, so the compiler that comes with Windows builds it (build.cmd).
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Jetlink")]
[assembly: TargetFramework(".NETFramework,Version=v4.8")]

enum Light { Grey, Yellow, Green, Red }

/// What the icon and the menu show. Text stays the same while numbers change.
sealed class State {
  public readonly Light Light;
  public readonly string Text, Detail;
  public State(Light light, string text, string detail = "") { Light = light; Text = text; Detail = detail; }
  public string Line { get { return Detail == "" ? Text : Text + ". " + Detail; } }
  /// NotifyIcon throws on more than 63 characters: no model's date, and cut between two words.
  public string Tooltip {
    get {
      string s = "Jetlink: " + Regex.Replace(Line, @" \([A-Za-z]+ \d{1,2}, \d{4}\)", "");
      return s.Length <= 63 ? s : s.Substring(0, s.LastIndexOf(' ', 60)).TrimEnd(',') + "...";
    }
  }
}

/// What the server's event stream (docs/control-protocol.md) has said since
/// the server started. The reader's thread writes it and the UI thread reads
/// it, both under its lock.
sealed class Status {
  /// Seconds after which a frame report, sent once a second, is too old.
  public const double Fresh = 3;
  /// The status page's own frame budget.
  const double BudgetMs = 50;

  public readonly double Started;
  public bool Open, Refused;
  public double LastContact = double.NegativeInfinity;
  public string Link, LinkDetail, CatalogError;
  string server, engine, engineDetail, sha;
  double frac = double.NaN, fps, mean, p99, slow, statsAt = double.NegativeInfinity;
  /// Names by the whole sha256: the server's own records, and the model index.
  readonly Dictionary<string, string> names = new Dictionary<string, string>(), listed = new Dictionary<string, string>();

  public Status(double started) { Started = started; }

  /// One event. `unixNow` is compared with the event's own time, because a
  /// new stream begins with up to two minutes of old frame reports.
  public void Apply(string json, double now, double unixNow) {
    var e = new JavaScriptSerializer { MaxJsonLength = 1 << 26 }.DeserializeObject(json) as Dictionary<string, object>;
    if (e == null) throw new ArgumentException("not a JSON object");
    switch (Str(e, "event")) {
      case "server": server = Str(e, "state"); break;
      case "link": Link = Str(e, "state"); LinkDetail = Str(e, "detail"); break;
      case "engine":
        engine = Str(e, "state");
        engineDetail = Str(e, "detail");
        sha = Str(e, "sha256");
        frac = Num(e, "frac");
        break;
      case "inventory": Names(e, names); break;
      case "catalog":
        Names(e, listed);
        CatalogError = Str(e, "error");
        break;
      case "stats":
        // NaN compares false, so a report with no time is dropped too.
        double age = unixNow - Num(e, "t");
        if (!(Math.Abs(age) <= Fresh)) break;
        statsAt = now - Math.Max(age, 0);
        fps = Num(e, "fps");
        slow = Num(e, "slow");
        var served = Get(e, "served_ms") as Dictionary<string, object>;
        mean = Num(served, "mean");
        p99 = Num(served, "p99");
        break;
    }
  }

  static void Names(Dictionary<string, object> e, Dictionary<string, string> into) {
    // Backwards, so that of two rows with one sha256 the first wins, as in the server.
    foreach (object item in (Get(e, "models") as object[] ?? new object[0]).Reverse()) {
      var model = item as Dictionary<string, object>;
      string id = Str(model, "sha256"), name = Str(model, "name");
      if (id != null && !string.IsNullOrEmpty(name)) into[id] = name;
    }
  }

  /// The name of the model that is loaded; null with none, or when the server does not say.
  public string Loaded(double now) {
    return engine == "ready" && sha != null && (Open || now - LastContact <= Fresh) ? Model : null;
  }
  /// The loaded model's sha256 while the model index has not named it.
  public string Unlisted { get { return engine == "ready" && sha != null && !listed.ContainsKey(sha) ? sha : null; } }

  public State Judge(double now) {
    if (Refused) return new State(Light.Red, "Status unknown, the server refused the sign-in", "See the log");
    double silent = now - LastContact;
    if (!Open && silent > Fresh) {
      if (double.IsInfinity(silent) && now - Started < 60) return new State(Light.Yellow, "Starting");
      return new State(silent < 10 ? Light.Yellow : Light.Red, "Status unknown, the server does not answer");
    }
    if (server == "stopping") return new State(Light.Yellow, "Stopping");
    if (engine == "failed") return new State(Light.Red, "Model failed", engineDetail ?? "");
    if (engine == "building" || engine == "loading") {
      string percent = double.IsNaN(frac) ? "progress unknown" : Math.Round(frac * 100) + "%";
      return new State(Light.Yellow, engine == "building" ? "Preparing model" : "Loading model", Model + ", " + percent);
    }
    if (Link == null) return new State(Light.Yellow, "Comma connection unknown");
    // Server.swift's words, with what to do: no driver, or another program has it.
    if (Link == "waiting" && LinkDetail != null && LinkDetail.StartsWith("could not open the gadget: "))
      return new State(Light.Red, "The comma cannot be opened", LinkDetail.Substring(27));
    if (Link != "connected") return new State(Light.Yellow, "Waiting for the comma", Model);
    if (now - statsAt > Fresh) return new State(Light.Yellow, "Comma connected, no frames now", Model);
    string detail = Model + ", " + Show(mean, " ms a frame") + ", " + Show(fps, " fps");
    if (slow > 0 || p99 > BudgetMs) return new State(Light.Red, "Slow frames", detail);
    // The comma sends 20 a second; under 18 some are missing or it just began.
    if (fps < 18) return new State(Light.Yellow, "Comma connected, some frames missing", detail);
    // Green only for numbers that are there and good: NaN fails here.
    if (slow == 0 && p99 <= BudgetMs && fps >= 18) return new State(Light.Green, "Serving, frames on time", detail);
    return new State(Light.Yellow, "Comma connected, frame times unknown", detail);
  }

  string Model {
    get {
      string name;
      if (engine == "none") return "No model in use";
      if (sha == null) return "Model unknown";
      return listed.TryGetValue(sha, out name) || names.TryGetValue(sha, out name) ? name : "Model " + sha.Substring(0, Math.Min(8, sha.Length));
    }
  }

  static string Show(double value, string unit) {
    return (double.IsNaN(value) ? "unknown" : value.ToString("0.0", CultureInfo.InvariantCulture)) + unit;
  }
  static object Get(Dictionary<string, object> o, string key) {
    object value;
    return o != null && o.TryGetValue(key, out value) ? value : null;
  }
  static string Str(Dictionary<string, object> o, string key) { return Get(o, key) as string; }
  static double Num(Dictionary<string, object> o, string key) {
    object v = Get(o, key);
    return v is int || v is long || v is decimal || v is double ? Convert.ToDouble(v, CultureInfo.InvariantCulture) : double.NaN;
  }
}

/// Follows one server process's event stream on 127.0.0.1 on its own thread,
/// signing in with the page's password as a browser does.
sealed class StatusReader {
  public readonly Status Status;
  readonly string site, password;
  volatile bool ended;
  readonly HashSet<string> asked = new HashSet<string>();
  string cookie, lastProblem, catalogProblem;

  public StatusReader(int port, string password) {
    site = "http://127.0.0.1:" + port;
    this.password = password;
    Status = new Status(Clock.Now);
    new Thread(Run) { IsBackground = true, Name = "status" }.Start();
  }

  public void End() { ended = true; }

  void Run() {
    while (!ended) {
      string problem = "the stream ended";
      try { Follow(); } catch (Exception e) { problem = e.Message; }
      lock (Status) Status.Open = false;
      if (ended) return;
      if (problem != lastProblem) Log.Write("status: " + problem);
      lastProblem = problem;
      if (Status.Refused) return;
      Thread.Sleep(1000);
    }
  }

  void Follow() {
    using (WebResponse response = Events())
    using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8)) {
      if (cookie == null) Log.Write("status: the server asked for no sign-in, so it could not use web-auth.json and its page is read-only. " +
        "To repair this: Stop, delete web-password.bin beside this log, Start.");
      lastProblem = null;
      string line;
      while ((line = reader.ReadLine()) != null && !ended) {
        lock (Status) {
          Status.Open = true;
          Status.LastContact = Clock.Now;
          if (!line.StartsWith("data: ")) continue;
          try {
            Status.Apply(line.Substring(6), Clock.Now, (DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds);
            // On a thread of its own, so a slow answer never holds up the frame reports.
            if (Status.Unlisted != null && asked.Add(Status.Unlisted)) ThreadPool.QueueUserWorkItem(_ => AskCatalog());
            if (Status.CatalogError != null && Status.CatalogError != catalogProblem) Log.Write("status: the server could not get the list of models: " + Status.CatalogError);
            catalogProblem = Status.CatalogError;
          } catch (Exception e) {
            if (!(e is ArgumentException || e is InvalidOperationException)) throw;
            Log.Write("status: skipped an event that cannot be read: " + e.Message);
          }
        }
      }
    }
  }

  WebResponse Events() {
    try {
      return Request("/events").GetResponse();
    } catch (WebException e) {
      if (Code(e) != 401) throw;
    }
    SignIn();
    return Request("/events").GetResponse();
  }

  /// The list with the models' names comes as an event. The server fetches it
  /// only when it has none or one over an hour old.
  void AskCatalog() {
    try {
      using (Post("/api/command", new { cmd = "catalog" }).GetResponse()) { }
    } catch (Exception e) {
      if (!ended) Log.Write("status: the server did not take the request for the list of models: " + e.Message);
    }
  }

  void SignIn() {
    HttpWebRequest request = Post("/api/login", new { password = password });
    try {
      using (WebResponse response = request.GetResponse()) cookie = (response.Headers["Set-Cookie"] ?? "").Split(';')[0];
    } catch (WebException e) {
      if (Code(e) != 401) throw;
      // Not tried again: wrong tries would hold up the browser's sign-in too.
      lock (Status) Status.Refused = true;
      throw new InvalidOperationException("the page's password was changed. For a new one: Stop, delete web-password.bin beside this log, Start.");
    }
  }

  HttpWebRequest Post(string path, object fields) {
    HttpWebRequest request = Request(path);
    request.Method = "POST";
    request.ContentType = "application/json";
    request.Headers["X-Jetlink"] = "1";
    byte[] body = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(fields));
    using (Stream stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
    return request;
  }

  HttpWebRequest Request(string path) {
    var request = (HttpWebRequest)WebRequest.Create(site + path);
    request.Proxy = null;
    request.KeepAlive = false;
    request.AllowAutoRedirect = false;
    request.ServicePoint.Expect100Continue = false;
    request.Timeout = 5000;
    // The server sends a keepalive after 15 quiet seconds.
    request.ReadWriteTimeout = 20000;
    if (cookie != null) request.Headers["Cookie"] = cookie;
    return request;
  }

  static int Code(WebException e) {
    using (var response = e.Response as HttpWebResponse) return response == null ? 0 : (int)response.StatusCode;
  }
}

/// Runs the server. Every call comes from one thread; Tick does the waiting.
sealed class Supervisor {
  public const string ServerName = "jetlink-server.exe";
  const double StopSeconds = 10;

  readonly string exe, folder;
  readonly int port;
  readonly Action<string> warn;
  readonly IntPtr job;
  Process process;
  StatusReader reader;
  bool wanted, stopping, wasConnected;
  double startedAt, stopBy, restartAt;
  int failures;
  string failure;

  /// `folder` holds the password files; `warn` shows a balloon.
  public Supervisor(string exe, string folder, int port, Action<string> warn) {
    this.exe = exe;
    this.folder = folder;
    this.port = port;
    this.warn = warn;
    job = Native.KillOnCloseJob();
  }

  public bool Wanted { get { return wanted; } }
  /// The last the server said; kept over a crash until it says otherwise, but
  /// not for a server that crashed six times in a row, about a minute.
  public bool CommaConnected { get { return wanted && wasConnected && failures < 6; } }

  /// 1, 2, 4 ... 60 seconds.
  public static double RestartDelay(int failures) { return Math.Min(60, Math.Pow(2, failures - 1)); }

  public void Start() {
    wanted = true;
    failures = 0;
    failure = null;
    restartAt = Clock.Now;
  }

  public void Stop() {
    wanted = wasConnected = false;
    if (process == null || stopping) return;
    stopping = true;
    stopBy = Clock.Now + StopSeconds;
    reader.End();
    Log.Write("stopping the server");
    if (!process.HasExited && !Native.CtrlC(process.Id)) {
      Log.Write("could not send Ctrl+C to the server: " + new Win32Exception().Message);
      stopBy = Clock.Now;
    }
  }

  /// For the app's end: returns when the server is gone.
  public void StopAndWait() {
    Stop();
    while (process != null) {
      Tick();
      Thread.Sleep(20);
    }
  }

  public void Tick() {
    if (process != null && process.HasExited) Exited();
    if (process != null && stopping && Clock.Now > stopBy) {
      Log.Write("the server did not stop in time, killing it");
      stopBy = double.PositiveInfinity;
      try { process.Kill(); } catch (InvalidOperationException) { Log.Write("it had just stopped"); }
    }
    if (process == null && wanted && Clock.Now >= restartAt) Launch();
    if (process == null || stopping) return;
    string link;
    lock (reader.Status) link = reader.Status.Link;
    if (link == null) return;
    if (wasConnected && link != "connected") {
      Log.Write("the link to the comma was lost");
      warn("The link to the comma was lost.");
    }
    wasConnected = link == "connected";
  }

  public State State() {
    if (stopping) return new State(Light.Yellow, "Stopping");
    if (process != null) lock (reader.Status) return reader.Status.Judge(Clock.Now);
    if (!wanted) return new State(Light.Grey, "Stopped");
    if (failure == null) return new State(Light.Yellow, "Starting");
    return new State(Light.Red, failure, "Next try in " + Math.Ceiling(Math.Max(0, restartAt - Clock.Now)) + " s");
  }

  /// The loaded model's name, or null.
  public string Model() {
    if (process == null || stopping) return null;
    lock (reader.Status) return reader.Status.Loaded(Clock.Now);
  }

  void Exited() {
    int code = process.ExitCode;
    Log.Write("the server ended with exit code " + code);
    reader.End();
    process.Dispose();
    process = null;
    if (stopping) { stopping = false; return; }
    if (Clock.Now - startedAt >= 60) failures = 0;
    Failed("The server stopped by itself, exit code " + code);
  }

  void Failed(string why) {
    failure = why;
    failures++;
    restartAt = Clock.Now + RestartDelay(failures);
    Log.Write(why + ". Next try in " + RestartDelay(failures) + " s");
    if (failures == 1) warn(why + ". Jetlink tries again.");
  }

  void Launch() {
    try {
      // Else the sign-in below would hand the password to that program.
      if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(l => l.Port == port))
        throw new InvalidOperationException("Another program uses port " + port);
      string password = PagePassword();
      Process p = Spawn("serve --usb --status-port " + port + " --web-auth \"" + AuthFile + "\"");
      p.OutputDataReceived += (s, e) => { if (e.Data != null) Log.Write("server: " + e.Data); };
      p.BeginOutputReadLine();
      process = p;
      startedAt = Clock.Now;
      reader = new StatusReader(port, password);
      Log.Write("started the server, process " + p.Id);
    } catch (Exception e) {
      Log.Write("start failed: " + e);
      Failed("The server cannot start: " + e.Message);
    }
  }

  Process Spawn(string arguments) {
    if (!File.Exists(exe)) throw new FileNotFoundException(ServerName + " is not beside the app");
    Native.HearCtrlC();
    Process p = Process.Start(new ProcessStartInfo(exe, arguments) {
      UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe),
      RedirectStandardOutput = true, RedirectStandardError = true,
      StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
    });
    // shortcut: a server is outside the job for the moment between these two calls, start it suspended if that ever matters
    if (!Native.AssignProcessToJobObject(job, p.Handle)) {
      var error = new Win32Exception();
      if (!p.HasExited) {
        p.Kill();
        throw error;
      }
    }
    p.ErrorDataReceived += (s, e) => { if (e.Data != null) Log.Write("server: " + e.Data); };
    p.BeginErrorReadLine();
    return p;
  }

  string AuthFile { get { return Path.Combine(folder, "web-auth.json"); } }

  /// The web page's password. The server makes it once, with its own command,
  /// and keeps only a hash; this app keeps it encrypted for this Windows user.
  public string PagePassword() {
    string secret = Path.Combine(folder, "web-password.bin");
    if (File.Exists(secret) && File.Exists(AuthFile)) {
      try {
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(secret), null, DataProtectionScope.CurrentUser));
      } catch (CryptographicException e) {
        Log.Write("web-password.bin cannot be read, making a new password: " + e.Message);
      }
    }
    File.Delete(secret);
    using (Process p = Spawn("web-password --generate --file \"" + AuthFile + "\"")) {
      var output = p.StandardOutput.ReadToEndAsync();
      if (!output.Wait(30000) || !p.WaitForExit(5000)) {
        p.Kill();
        throw new TimeoutException("making the page's password took too long");
      }
      string password = output.Result.Trim();
      if (p.ExitCode != 0 || password == "") throw new InvalidOperationException("the server could not make the page's password, exit code " + p.ExitCode);
      File.WriteAllBytes(secret, ProtectedData.Protect(Encoding.UTF8.GetBytes(password), null, DataProtectionScope.CurrentUser));
      Log.Write("made a new password for the status page");
      return password;
    }
  }
}

static class Clock {
  static readonly Stopwatch watch = Stopwatch.StartNew();
  /// Seconds that never jump.
  public static double Now { get { return watch.Elapsed.TotalSeconds; } }
}

/// tray.log, and tray.old.log once it is full.
static class Log {
  public static long Limit = 5 << 20;
  public static string File;
  /// Why the last line could not be written; the menu shows it.
  public static volatile string Problem;
  static readonly object gate = new object();

  public static void Write(string text) {
    lock (gate) {
      try {
        var info = new FileInfo(File);
        if (info.Exists && info.Length > Limit) {
          string old = Path.ChangeExtension(File, ".old.log");
          System.IO.File.Delete(old);
          info.MoveTo(old);
        }
        System.IO.File.AppendAllText(File, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff ", CultureInfo.InvariantCulture) + text + Environment.NewLine);
        Problem = null;
      } catch (Exception e) {
        if (!(e is IOException || e is UnauthorizedAccessException)) throw;
        Problem = e.Message;
      }
    }
  }
}

/// The status page's password, to copy with a button or to select by hand.
sealed class PasswordDialog : Form {
  public readonly Label Said;

  public PasswordDialog(string password, Action<DataObject> setClipboard) {
    Text = "Jetlink status page password";
    // Windows gives this font at the screen's scale, and every size here comes from it.
    AutoScaleMode = AutoScaleMode.None;
    Font = SystemFonts.MessageBoxFont;
    int em = Font.Height;
    FormBorderStyle = FormBorderStyle.FixedDialog;
    MaximizeBox = MinimizeBox = ShowIcon = false;
    StartPosition = FormStartPosition.CenterScreen;
    AutoSize = true;
    AutoSizeMode = AutoSizeMode.GrowAndShrink;
    // The app has no window to be in front with, so start above all others.
    TopMost = true;
    Shown += (s, e) => { Activate(); TopMost = false; };

    var box = new TextBox { Text = password, ReadOnly = true, AccessibleName = "Password", Width = Math.Max(20 * em, TextRenderer.MeasureText(password, Font).Width + em) };
    Said = new Label { AutoSize = true, MinimumSize = new Size(0, 3 * em), MaximumSize = new Size(box.Width, 0) };
    var copy = new Button { Text = "Copy password", AutoSize = true, Padding = new Padding(em / 2, 0, em / 2, 0) };
    var close = new Button { Text = "Close", AutoSize = true, Padding = copy.Padding };
    copy.Click += (s, e) => Said.Text = Copy(password, setClipboard);
    close.Click += (s, e) => Close();
    AcceptButton = copy;
    CancelButton = close;

    var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right };
    buttons.Controls.AddRange(new Control[] { copy, close });
    var rows = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Padding = new Padding(em / 2) };
    rows.Controls.AddRange(new Control[] { box, Said, buttons });
    Controls.Add(rows);
  }

  /// Returns what to tell the user.
  public static string Copy(string password, Action<DataObject> setClipboard) {
    var data = new DataObject();
    data.SetText(password);
    // Windows' names to keep it out of the clipboard's history and cloud: a DWORD 0 each.
    foreach (string name in new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
      data.SetData(name, new MemoryStream(new byte[4]));
    try {
      setClipboard(data);
      return "Copied";
    } catch (ExternalException e) {
      Log.Write("the password was not copied: " + e.Message);
      return "Could not copy, another program may be using the clipboard. Try again, or select the password and copy it by hand.";
    }
  }

  /// Stays after the app ends. Tries for half a second while another program has the clipboard.
  public static void SetClipboard(DataObject data) { Clipboard.SetDataObject(data, true, 5, 100); }
}

sealed class TrayApp : ApplicationContext {
  const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", OwnKey = @"Software\JetlinkTray";
  const int Port = 5600;

  readonly Supervisor supervisor;
  readonly NotifyIcon icon = new NotifyIcon();
  readonly Dictionary<Light, Icon> icons = new Dictionary<Light, Icon>();
  readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 500 };
  readonly ToolStripMenuItem line = new ToolStripMenuItem { Enabled = false }, modelLine = new ToolStripMenuItem { Enabled = false, Visible = false };
  readonly ToolStripMenuItem startStop, autostart, keepAwake;
  bool awake, warnedBattery;
  string shown, shownModel, tickProblem;
  PasswordDialog dialog;

  [STAThread]
  static int Main() {
    bool first;
    using (var one = new Mutex(true, @"Local\JetlinkTray", out first)) {
      if (!first) {
        MessageBox.Show("Jetlink is already running. Its icon is in the taskbar's corner.", "Jetlink");
        return 1;
      }
      try {
        Native.SetProcessDPIAware();
        Application.EnableVisualStyles();
        string folder = Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA"), "Jetlink");
        Directory.CreateDirectory(folder);
        Log.File = Path.Combine(folder, "tray.log");
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (s, e) => {
          Log.Write("error: " + e.Exception);
          MessageBox.Show(e.Exception.Message, "Jetlink", MessageBoxButtons.OK, MessageBoxIcon.Error);
        };
        Log.Write("Jetlink tray started");
        using (var app = new TrayApp(folder)) {
          try { Application.Run(app); } finally { app.End(); }
        }
        Log.Write("Jetlink tray ended");
        return 0;
      } catch (Exception e) {
        if (Log.File != null) Log.Write("fatal: " + e);
        MessageBox.Show(e.Message, "Jetlink", MessageBoxButtons.OK, MessageBoxIcon.Error);
        return 1;
      }
    }
  }

  TrayApp(string folder) {
    supervisor = new Supervisor(Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), Supervisor.ServerName), folder, Port, Balloon);
    foreach (Light light in Enum.GetValues(typeof(Light))) icons[light] = Draw(light);

    startStop = new ToolStripMenuItem("Stop", null, (s, e) => { if (supervisor.Wanted) supervisor.Stop(); else supervisor.Start(); });
    autostart = new ToolStripMenuItem("Start with Windows", null, (s, e) => SetAutostart(!autostart.Checked)) { Checked = Autostart };
    keepAwake = new ToolStripMenuItem("Keep awake while a comma is connected", null, (s, e) => {
      Registry.SetValue(@"HKEY_CURRENT_USER\" + OwnKey, "KeepAwake", keepAwake.Checked ? 0 : 1);
      keepAwake.Checked = !keepAwake.Checked;
    }) { Checked = !0.Equals(Registry.GetValue(@"HKEY_CURRENT_USER\" + OwnKey, "KeepAwake", 1)) };
    icon.ContextMenuStrip = new ContextMenuStrip();
    icon.ContextMenuStrip.Items.AddRange(new ToolStripItem[] {
      line, modelLine, new ToolStripSeparator(), startStop,
      new ToolStripMenuItem("Open status page", null, (s, e) => Shell("http://127.0.0.1:" + Port + "/")),
      new ToolStripMenuItem("Show status page password", null, (s, e) => ShowPassword()),
      new ToolStripMenuItem("Open log", null, (s, e) => Shell(Log.File)),
      new ToolStripSeparator(), autostart, keepAwake, new ToolStripSeparator(),
      new ToolStripMenuItem("Quit", null, (s, e) => ExitThread()),
    });

    SystemEvents.SessionEnded += SessionEnded;
    supervisor.Start();
    timer.Tick += (s, e) => Tick();
    Tick();
    icon.Visible = true;
    WarnLid();
    timer.Start();
  }

  void ShowPassword() {
    string password = supervisor.PagePassword();
    // Never two, and never an old one: the password can change.
    if (dialog != null) dialog.Close();
    dialog = new PasswordDialog(password, PasswordDialog.SetClipboard);
    dialog.Show();
  }

  void SessionEnded(object sender, SessionEndedEventArgs e) { ExitThread(); }

  void End() {
    timer.Stop();
    SystemEvents.SessionEnded -= SessionEnded;
    icon.Visible = false;
    supervisor.StopAndWait();
    icon.Dispose();
  }

  void Tick() {
    State state;
    string model = null;
    try {
      supervisor.Tick();
      state = supervisor.State();
      model = supervisor.Model();
      KeepAwake(keepAwake.Checked && supervisor.CommaConnected);
      if (!warnedBattery && SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline) {
        warnedBattery = true;
        Log.Write("on battery");
        Balloon("This computer runs on battery. Connect its charger before you drive.");
      }
      tickProblem = null;
    } catch (Exception e) {
      if (tickProblem != e.Message) Log.Write("error: " + e);
      tickProblem = e.Message;
      state = new State(Light.Red, "Jetlink error", e.Message);
    }
    if (shown != state.Text) Log.Write("state: " + state.Light + ", " + state.Line);
    shown = state.Text;
    if (model != null && model != shownModel) Log.Write("loaded: " + model);
    shownModel = model ?? shownModel;
    modelLine.Visible = model != null;
    modelLine.Text = ("Loaded: " + model).Replace("&", "&&");
    icon.Icon = icons[state.Light];
    icon.Text = state.Tooltip;
    line.Text = (state.Line + (Log.Problem == null ? "" : ". The log cannot be written: " + Log.Problem)).Replace("&", "&&");
    startStop.Text = supervisor.Wanted ? "Stop" : "Start";
  }

  void Balloon(string text) { icon.ShowBalloonTip(10000, "Jetlink", text, ToolTipIcon.Warning); }

  static void Shell(string target) { using (Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })) { } }

  static string OwnCommand { get { return "\"" + Application.ExecutablePath + "\""; } }
  static bool Autostart {
    get { using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey)) return key != null && OwnCommand.Equals(key.GetValue("JetlinkTray")); }
  }
  void SetAutostart(bool on) {
    using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey)) {
      if (on) key.SetValue("JetlinkTray", OwnCommand); else key.DeleteValue("JetlinkTray", false);
    }
    autostart.Checked = on;
  }

  /// Windows keeps the request for this thread, so it is only sent on a change.
  void KeepAwake(bool on) {
    if (on == awake) return;
    const uint Continuous = 0x80000000, SystemRequired = 1;
    if (Native.SetThreadExecutionState(Continuous | (on ? SystemRequired : 0)) == 0) throw new InvalidOperationException("Windows refused the keep-awake request");
    awake = on;
    Log.Write(on ? "keeping the computer awake" : "the computer may sleep");
  }

  void WarnLid() {
    int? action = Native.LidAction();
    Log.Write("lid: " + (action == null ? "none, or its setting cannot be read" : action == 0 ? "closing does nothing" : "closing stops the server"));
    if (action > 0) Balloon("Closing the lid stops this computer, and the big model with it. Leave the lid open, or set the lid to do nothing in Windows.");
  }

  static Icon Draw(Light light) {
    Color color = light == Light.Green ? Color.LimeGreen : light == Light.Yellow ? Color.Gold : light == Light.Red ? Color.Red : Color.Gray;
    Size size = SystemInformation.SmallIconSize;
    using (var bitmap = new Bitmap(size.Width, size.Height))
    using (Graphics g = Graphics.FromImage(bitmap))
    using (var brush = new SolidBrush(color)) {
      g.SmoothingMode = SmoothingMode.AntiAlias;
      g.FillEllipse(brush, 1, 1, size.Width - 3, size.Height - 3);
      g.DrawEllipse(Pens.Black, 1, 1, size.Width - 3, size.Height - 3);
      return Icon.FromHandle(bitmap.GetHicon());
    }
  }
}

static class Native {
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("kernel32.dll")] public static extern uint SetThreadExecutionState(uint flags);
  [DllImport("kernel32.dll", SetLastError = true)] public static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateJobObject(IntPtr security, string name);
  [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr job, int kind, ref ExtendedLimits limits, int size);
  [DllImport("kernel32.dll", SetLastError = true)] static extern bool AttachConsole(int process);
  [DllImport("kernel32.dll")] static extern bool FreeConsole();
  [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
  [DllImport("kernel32.dll", SetLastError = true)] static extern bool GenerateConsoleCtrlEvent(uint kind, uint group);
  [DllImport("powrprof.dll")] static extern bool GetPwrCapabilities([Out] byte[] capabilities);
  [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
  [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, IntPtr scheme, ref Guid group, ref Guid setting, out uint value);
  [DllImport("powrprof.dll")] static extern uint PowerReadDCValueIndex(IntPtr root, IntPtr scheme, ref Guid group, ref Guid setting, out uint value);
  [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr memory);

  /// JOBOBJECT_EXTENDED_LIMIT_INFORMATION.
  [StructLayout(LayoutKind.Sequential)]
  struct ExtendedLimits {
    public long ProcessTime, JobTime;
    public uint Flags;
    public UIntPtr MinimumSet, MaximumSet;
    public uint ActiveProcesses;
    public UIntPtr Affinity;
    public uint Priority, Scheduling;
    public ulong Reads, Writes, Others, ReadBytes, WriteBytes, OtherBytes;
    public UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob;
  }

  /// A job whose processes Windows ends when this process ends, however it
  /// ends: the handle is never closed here.
  public static IntPtr KillOnCloseJob() {
    IntPtr job = CreateJobObject(IntPtr.Zero, null);
    var limits = new ExtendedLimits { Flags = 0x2000 };
    if (job == IntPtr.Zero || !SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(limits))) throw new Win32Exception();
    return job;
  }

  /// Ctrl+C in the server's own hidden console: Windows has no SIGTERM. This
  /// process joins that console for the moment, so it ignores the event itself.
  public static bool CtrlC(int process) {
    FreeConsole();
    if (!AttachConsole(process)) return false;
    bool sent = SetConsoleCtrlHandler(IntPtr.Zero, true) && GenerateConsoleCtrlEvent(0, 0);
    int error = Marshal.GetLastWin32Error();
    FreeConsole();
    if (!sent) Log.Write("Ctrl+C: " + new Win32Exception(error).Message);
    return sent;
  }

  /// Undoes the ignoring, which a new process would inherit.
  public static void HearCtrlC() {
    if (!SetConsoleCtrlHandler(IntPtr.Zero, false)) throw new Win32Exception();
  }

  /// What closing the lid does on the power source in use, 0 for nothing;
  /// null with no lid or when Windows does not say.
  public static int? LidAction() {
    var capabilities = new byte[76];
    if (!GetPwrCapabilities(capabilities) || capabilities[2] == 0) return null;
    var buttons = new Guid("4f971e89-eebd-4455-a8de-9e59040e7347");
    var lid = new Guid("5ca83367-6e45-459f-a27b-476b1d01c936");
    IntPtr scheme;
    uint value;
    if (PowerGetActiveScheme(IntPtr.Zero, out scheme) != 0) return null;
    uint error = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline
      ? PowerReadDCValueIndex(IntPtr.Zero, scheme, ref buttons, ref lid, out value)
      : PowerReadACValueIndex(IntPtr.Zero, scheme, ref buttons, ref lid, out value);
    LocalFree(scheme);
    return error == 0 ? (int?)value : null;
  }
}
