// VELOX-EMU desktop shell for the original Renvo CLI.
// SPDX-License-Identifier: MIT OR Apache-2.0
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VeloxEmu
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--self-test")
            {
                try { SelfTest.Run(args[1]); return 0; }
                catch (Exception e) { File.WriteAllText(args[1], e.ToString()); return 1; }
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainWindow());
            return 0;
        }
    }

    sealed class Result
    {
        public string Target, Reason, Architecture, Json, Directory, Log;
        public ulong Pc, Instructions, Ticks;
        public object Exit;
        public List<Register> Registers = new List<Register>();
        public Vcd Trace;
    }

    sealed class Register
    {
        public string Name;
        public ulong Value;
        public int Bits;
        public string Hex { get { return "0x" + Value.ToString("X" + Math.Max(1, (Bits + 3) / 4)); } }
    }

    static class Runner
    {
        public static readonly string Home = AppDomain.CurrentDomain.BaseDirectory;
        public static readonly string Exe = Path.Combine(Home, "remu.exe");
        public static string Version { get { string p=Path.Combine(Home,"VERSION"); return File.Exists(p)?File.ReadAllText(p).Trim():"development"; } }
        public static string OutputRoot
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "VELOX-EMU", "Runs"); }
        }

        // Windows CreateProcess argument quoting: preserve quotes and trailing backslashes.
        public static string Quote(string s)
        {
            StringBuilder b = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in s)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') { b.Append('\\', slashes * 2 + 1); b.Append(c); }
                else { b.Append('\\', slashes); b.Append(c); }
                slashes = 0;
            }
            b.Append('\\', slashes * 2);
            return b.Append('"').ToString();
        }

        public static string[] BuildArgs(string image, ulong limit, ulong deadline, string stimuli, string dir)
        {
            var a = new List<string>();
            string ext = Path.GetExtension(image).ToLowerInvariant();
            if (ext == ".elf") { a.AddRange(new[] { "run", "--target", "ch32v003", "--elf", image }); }
            else if (ext == ".bin" || ext == ".hex")
            {
                a.AddRange(new[] { "firmware", "boot", "--target", "ch32v003", "--image", image,
                    "--format", ext == ".bin" ? "raw-bin" : "intel-hex" });
            }
            else throw new ArgumentException("Выберите BIN, HEX или ELF.");
            a.AddRange(new[] { "--max-instructions", limit.ToString(CultureInfo.InvariantCulture) });
            if (deadline > 0) a.AddRange(new[] { "--deadline", deadline.ToString(CultureInfo.InvariantCulture) });
            foreach (string entry in stimuli.Split(new[] { ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string s = entry.Trim();
                if (s.Length == 0) continue;
                if (!Regex.IsMatch(s, @"^[A-Za-z0-9_.]+=[01zZxX]@[0-9]+$"))
                    throw new ArgumentException("Неверный стимул: " + s + ". Формат: PC1=1@10");
                a.AddRange(new[] { "--pin", s });
            }
            a.AddRange(new[] { "--result", Path.Combine(dir, "result.json"), "--vcd", Path.Combine(dir, "trace.vcd") });
            return a.ToArray();
        }

        public static Result Execute(string image, ulong limit, ulong deadline, string stimuli, string root, CancellationToken token)
        {
            if (!File.Exists(Exe)) throw new FileNotFoundException("remu.exe должен находиться рядом с VELOX-EMU.exe", Exe);
            image = Path.GetFullPath(image);
            if (!File.Exists(image)) throw new FileNotFoundException("Файл прошивки не найден", image);
            string dir = Path.Combine(root, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            string arguments = string.Join(" ", BuildArgs(image, limit, deadline, stimuli, dir).Select(Quote));
            Directory.CreateDirectory(dir);
            string header = Quote(Exe) + " " + arguments + Environment.NewLine;
            File.WriteAllText(Path.Combine(dir, "command.txt"), header, Encoding.UTF8);
            var pinfo = new ProcessStartInfo(Exe, arguments);
            pinfo.WorkingDirectory = Home;
            pinfo.UseShellExecute = false;
            pinfo.CreateNoWindow = true;
            pinfo.RedirectStandardOutput = true;
            pinfo.RedirectStandardError = true;
            string log;
            int code;
            using (var p = new Process())
            {
                p.StartInfo = pinfo;
                token.ThrowIfCancellationRequested();
                p.Start();
                Task<string> stdout = p.StandardOutput.ReadToEndAsync();
                Task<string> stderr = p.StandardError.ReadToEndAsync();
                bool cancelled = false;
                while (!p.WaitForExit(100))
                {
                    if (token.IsCancellationRequested)
                    {
                        cancelled = true;
                        try { p.Kill(); } catch (InvalidOperationException) { }
                        p.WaitForExit();
                        break;
                    }
                }
                Task.WaitAll(stdout, stderr);
                code = p.ExitCode;
                log = header + Environment.NewLine + stdout.Result + Environment.NewLine + stderr.Result
                    + Environment.NewLine + "CLI exit code: " + code;
                File.WriteAllText(Path.Combine(dir, "process.log"), log, Encoding.UTF8);
                if (cancelled) throw new OperationCanceledException("Эмуляция остановлена. Файлы: " + dir);
            }
            if (code != 0) throw new InvalidOperationException("Ошибка remu (код " + code + ")" + Environment.NewLine + log + Environment.NewLine + "Файлы: " + dir);
            var result = ReadResult(Path.Combine(dir, "result.json"));
            result.Directory = dir;
            result.Log = log;
            try
            {
                result.Trace = Vcd.Read(Path.Combine(dir, "trace.vcd"));
                if (!result.Trace.Truncated) result.Trace.End = Math.Max(result.Trace.End, result.Ticks);
            }
            catch (Exception e) { result.Log += Environment.NewLine + "VCD: " + e.Message; }
            return result;
        }

        public static Result ReadResult(string path)
        {
            var r = new Result();
            if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("JSON превышает 16 MiB.");
            r.Json = File.ReadAllText(path);
            var serializer = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
            var data = (Dictionary<string, object>)serializer.DeserializeObject(r.Json);
            var cpu = (Dictionary<string, object>)data["cpu"];
            var stats = (Dictionary<string, object>)data["stats"];
            r.Target = Convert.ToString(data["target"]);
            r.Reason = Convert.ToString(data["reason"]);
            r.Architecture = Convert.ToString(cpu["architecture"]);
            r.Pc = Convert.ToUInt64(cpu["pc"]);
            r.Instructions = Convert.ToUInt64(stats["instructions"]);
            r.Ticks = Convert.ToUInt64(stats["time"]);
            data.TryGetValue("exit_code", out r.Exit);
            foreach (object entry in (object[])cpu["registers"])
            {
                var x = (Dictionary<string, object>)entry;
                r.Registers.Add(new Register { Name = Convert.ToString(x["name"]), Bits = Convert.ToInt32(x["bits"]), Value = Convert.ToUInt64(x["value"]) });
            }
            return r;
        }
    }

    sealed class Change
    {
        public ulong Tick;
        public string Value;
        public Change(ulong tick, string value) { Tick = tick; Value = value; }
    }

    sealed class Signal
    {
        public string Name, Id;
        public int Width;
        public List<Change> Changes = new List<Change>();
        public override string ToString() { return Name + " [" + Width + "]"; }
    }

    // Parser for the line-oriented VCD writer used by remu (not a generic VCD editor).
    sealed class Vcd
    {
        public List<Signal> Signals = new List<Signal>();
        public ulong End;
        public bool Truncated;
        static IEnumerable<string> SharedLines(string file)
        {
            // Windows requires the reader to share write access with the live writer.
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                string line;
                while ((line = reader.ReadLine()) != null) yield return line;
            }
        }

        public static Vcd Read(string file)
        {
            var trace = new Vcd();
            var scopes = new List<string>();
            var ids = new Dictionary<string, Signal>();
            ulong tick = 0;
            int count = 0;
            foreach (string line in SharedLines(file))
            {
                string s = line.Trim();
                if (s.Length == 0) continue;
                if (s[0] == '$')
                {
                    string[] a = s.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                    if (a[0] == "$scope" && a.Length >= 3) scopes.Add(a[2]);
                    else if (a[0] == "$upscope" && scopes.Count > 0) scopes.RemoveAt(scopes.Count - 1);
                    else if (a[0] == "$var" && a.Length >= 5)
                    {
                        var signal = new Signal { Name = string.Join(".", scopes.ToArray()) + "." + a[4], Id = a[3], Width = int.Parse(a[2], CultureInfo.InvariantCulture) };
                        ids.Add(signal.Id, signal);
                        trace.Signals.Add(signal);
                    }
                    continue;
                }
                if (s[0] == '#')
                {
                    tick = ulong.Parse(s.Substring(1), CultureInfo.InvariantCulture);
                    trace.End = tick;
                    continue;
                }
                string id, value;
                if (s[0] == 'b' || s[0] == 'B')
                {
                    string[] a = s.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                    if (a.Length != 2) continue;
                    value = a[0].Substring(1); id = a[1];
                }
                else if ("01xXzZ".IndexOf(s[0]) >= 0)
                { value = s.Substring(0, 1).ToLowerInvariant(); id = s.Substring(1); }
                else continue;
                Signal sig;
                if (ids.TryGetValue(id, out sig))
                {
                    if (count >= 250000) { trace.Truncated = true; break; }
                    sig.Changes.Add(new Change(tick, value));
                    count++;
                }
            }
            return trace;
        }
    }

    sealed class Waveform : Control
    {
        public Vcd Trace;
        public List<Signal> Selected = new List<Signal>();
        public ulong From, To = 1;
        public Waveform()
        {
            DoubleBuffered = true;
            BackColor = Color.FromArgb(19, 30, 44);
            ForeColor = Color.White;
            Dock = DockStyle.Fill;
            Font = new Font("Consolas", 9F);
            ResizeRedraw = true;
        }

        static int UpperBound(List<Change> changes, ulong t)
        {
            int left = 0, right = changes.Count;
            while (left < right) { int m = left + (right - left) / 2; if (changes[m].Tick <= t) left = m + 1; else right = m; }
            return left;
        }

        float X(ulong t, float left, float width)
        { return left + (float)((double)(t - From) / Math.Max(1.0, (double)(To - From))) * width; }

        static float Y(string value, int top)
        { return value == "1" ? top + 9 : value == "0" ? top + 34 : top + 21; }

        static string ShortName(string name)
        {
            Match m = Regex.Match(name, @".gpio([acd]).pin(d+)$");
            return m.Success ? "P" + m.Groups[1].Value.ToUpperInvariant() + m.Groups[2].Value : name.Replace("remu.board.ch32v003.", "");
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            using (var label = new SolidBrush(Color.FromArgb(215, 229, 241)))
            using (var sub = new SolidBrush(Color.FromArgb(133, 159, 182)))
            using (var green = new Pen(Color.FromArgb(106, 239, 177), 2))
            using (var unknown = new Pen(Color.FromArgb(255, 177, 91), 2) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
            using (var highZ = new Pen(Color.FromArgb(159, 178, 196), 2) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot })
            using (var grid = new Pen(Color.FromArgb(48, 65, 83)))
            {
                if (Trace == null || Selected.Count == 0)
                {
                    g.DrawString("Выберите сигналы после запуска.", Font, sub, 12, 16); return;
                }
                if (To <= From) { g.DrawString("Укажите конечный тик больше начального.", Font, sub, 12, 16); return; }
                float left = Math.Min(195f, Width * 0.4f), width = Math.Max(10, Width - left - 20);
                for (int i = 0; i <= 5; i++)
                {
                    float x = left + width * i / 5;
                    ulong t = From + (ulong)((double)(To - From) * i / 5);
                    using (var sf = new StringFormat { Alignment = i == 5 ? StringAlignment.Far : StringAlignment.Near })
                    {
                        g.DrawString(t.ToString(), Font, sub, x, 8, sf);
                    }
                    g.DrawLine(grid, x, 29, x, Math.Min(Height, 29 + Selected.Count * 48));
                }
                for (int row = 0; row < Selected.Count; row++)
                {
                    Signal s = Selected[row]; int y = 30 + row * 48;
                    if (y >= Height) break;
                    using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                        g.DrawString(ShortName(s.Name), Font, label, new RectangleF(6, y + 12, left - 9, 24), sf);
                    g.DrawLine(grid, 0, y + 46, Width, y + 46);
                    int a = UpperBound(s.Changes, From), b = UpperBound(s.Changes, To);
                    if (b - a > 10000)
                    {
                        g.DrawString("Много переходов; уменьшите интервал.", Font, sub, left, y + 12); continue;
                    }
                    string last = a == 0 ? "x" : s.Changes[a - 1].Value;
                    ulong prev = From;
                    for (int i = a; i <= b; i++)
                    {
                        ulong next = i == b ? To : s.Changes[i].Tick;
                        float x1 = X(prev, left, width), x2 = X(next, left, width);
                        if (s.Width == 1)
                        {
                            Pen pen = last == "0" || last == "1" ? green : last == "z" ? highZ : unknown;
                            g.DrawLine(pen, x1, Y(last, y), x2, Y(last, y));
                            if (i < b) g.DrawLine(green, x2, Y(last, y), x2, Y(s.Changes[i].Value, y));
                        }
                        else
                        {
                            g.DrawLine(green, x1, y + 9, x2, y + 9);
                            g.DrawLine(green, x1, y + 34, x2, y + 34);
                            if (i < b) g.DrawLine(green, x2, y + 9, x2, y + 34);
                            if (x2 - x1 > 30)
                            {
                                var rect = new RectangleF(x1 + 2, y + 12, x2 - x1 - 3, 20);
                                using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                                    g.DrawString(last, Font, label, rect, sf);
                            }
                        }
                        if (i < b) { prev = next; last = s.Changes[i].Value; }
                    }
                }
            }
        }
    }

    sealed class MainWindow : Form
    {
        readonly TextBox image = new TextBox(), stimuli = new TextBox();
        readonly NumericUpDown limit = new NumericUpDown(), deadline = new NumericUpDown(), from = new NumericUpDown(), to = new NumericUpDown();
        readonly Button run = new Button(), cancel = new Button(), folder = new Button();
        readonly Button browse = new Button(), demo = new Button();
        readonly Label status = new Label(), summary = new Label(), traceInfo = new Label();
        readonly DataGridView registers = new DataGridView();
        readonly RichTextBox json = new RichTextBox(), log = new RichTextBox();
        readonly CheckedListBox signals = new CheckedListBox();
        readonly Waveform waveform = new Waveform();
        readonly TabControl tabs = new TabControl();
        CancellationTokenSource cancellation;
        Result last;

        public MainWindow()
        {
            Text = "VELOX-EMU " + Runner.Version + "  |  CH32V003";
            Width = 1130; Height = 800; MinimumSize = new Size(850, 650);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 10F);
            BackColor = Color.FromArgb(242, 245, 248);
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 5 };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 120));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(root);
            var title = new Label { Text = "VELOX-EMU   /   CH32V003", Font = new Font("Segoe UI", 19F, FontStyle.Bold), Dock = DockStyle.Fill, ForeColor = Color.FromArgb(25, 52, 83) };
            root.Controls.Add(title, 0, 0);
            var settings = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 3, BackColor = Color.White, Padding = new Padding(8) };
            settings.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            settings.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 134));
            settings.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 134));
            for (int i = 0; i < 3; i++) settings.RowStyles.Add(new RowStyle(SizeType.Percent, 33.333F));
            root.Controls.Add(settings, 0, 1);
            image.Dock = DockStyle.Fill;
            settings.Controls.Add(Label("Прошивка"), 0, 0);
            settings.Controls.Add(image, 1, 0);
            ButtonStyle(browse, "Открыть…", false); settings.Controls.Add(browse, 2, 0);
            ButtonStyle(demo, "Демо BIN", false); settings.Controls.Add(demo, 3, 0);
            browse.Click += delegate
            {
                using (var dlg = new OpenFileDialog { Filter = "Прошивки (*.bin;*.hex;*.elf)|*.bin;*.hex;*.elf|Все файлы (*.*)|*.*", CheckFileExists = true })
                    if (dlg.ShowDialog(this) == DialogResult.OK) image.Text = dlg.FileName;
            };
            demo.Click += delegate
            {
                image.Text = Path.Combine(Runner.Home, "ch32v003-smoke.bin");
                limit.Value = 1000; deadline.Value = 0; stimuli.Clear();
            };
            settings.Controls.Add(Label("Лимит инструкций"), 0, 1);
            var options = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            SetupNumber(limit, 1, 100000000, 1000000, 130);
            SetupNumber(deadline, 0, 1000000000000M, 0, 150);
            options.Controls.Add(limit); options.Controls.Add(new Label { Text = "Дедлайн (тики, 0 = нет)", AutoSize = true, Margin = new Padding(12, 7, 3, 0) }); options.Controls.Add(deadline);
            settings.Controls.Add(options, 1, 1); settings.SetColumnSpan(options, 3);
            settings.Controls.Add(Label("Внешние сигналы"), 0, 2);
            stimuli.Dock = DockStyle.Fill;
            settings.Controls.Add(stimuli, 1, 2); settings.SetColumnSpan(stimuli, 2);
            settings.Controls.Add(new Label { Text = "PC1=1@10;…", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.DimGray }, 3, 2);

            var commands = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            ButtonStyle(run, "▶ Запустить", true); run.Width = 145;
            ButtonStyle(cancel, "Остановить", false); cancel.Width = 120; cancel.Enabled = false;
            ButtonStyle(folder, "Папка результатов", false); folder.Width = 175; folder.Enabled = false;
            status.Text = "Готов"; status.AutoSize = true; status.Margin = new Padding(12, 10, 0, 0);
            var debugger = new Button();
            ButtonStyle(debugger, "Живая отладка…", true); debugger.Width = 155;
            foreach (var button in new[] { run, cancel, folder, debugger }) { button.Dock = DockStyle.None; button.Height = 34; }
            commands.AutoScroll = true;
            commands.Controls.AddRange(new Control[] { run, cancel, folder, debugger, status });
            debugger.Click += delegate { using (var live = new LiveWindow(image.Text.Trim())) live.ShowDialog(this); };
            root.Controls.Add(commands, 0, 2);
            run.Click += async delegate { await Execute(); };
            cancel.Click += delegate { if (cancellation != null) cancellation.Cancel(); };
            folder.Click += delegate
            {
                if (last == null) return;
                try { Process.Start(new ProcessStartInfo("explorer.exe", Runner.Quote(last.Directory)) { UseShellExecute = false }); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message); }
            };
            summary.Text = "CH32V003 • QingKe V2 / RV32EC • функциональная эмуляция\nВыберите BIN / HEX (старт с Flash) или ELF (прямой запуск).";
            summary.Padding = new Padding(10, 6, 8, 4); summary.Dock = DockStyle.Fill; summary.BackColor = Color.White;
            root.Controls.Add(summary, 0, 3);

            tabs.Dock = DockStyle.Fill; root.Controls.Add(tabs, 0, 4);
            var regsTab = new TabPage("Регистры");
            var traceTab = new TabPage("Осциллограмма");
            var jsonTab = new TabPage("JSON");
            var logTab = new TabPage("Журнал");
            tabs.TabPages.AddRange(new[] { regsTab, traceTab, jsonTab, logTab });
            registers.Dock = DockStyle.Fill; registers.ReadOnly = true; registers.AllowUserToAddRows = false;
            registers.AllowUserToDeleteRows = false; registers.RowHeadersVisible = false; registers.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            registers.BackgroundColor = Color.White; registers.BorderStyle = BorderStyle.None;
            registers.Font = new Font("Consolas", 10F);
            registers.Columns.Add("reg", "Регистр"); registers.Columns.Add("hex", "HEX"); registers.Columns.Add("decimal", "DEC"); registers.Columns.Add("bits", "Бит");
            regsTab.Controls.Add(registers);

            var traceLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            traceLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42)); traceLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            traceTab.Controls.Add(traceLayout);
            var traceToolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            traceToolbar.Controls.Add(new Label { Text = "Тики от", AutoSize = true, Margin = new Padding(8, 9, 2, 0) });
            SetupNumber(from, 0, 1000000000000M, 0, 110); traceToolbar.Controls.Add(from);
            traceToolbar.Controls.Add(new Label { Text = "до", AutoSize = true, Margin = new Padding(5, 9, 2, 0) });
            SetupNumber(to, 0, 1000000000000M, 1, 110); traceToolbar.Controls.Add(to);
            var all = new Button { Text = "Весь интервал", AutoSize = true, Height = 28 };
            traceToolbar.Controls.Add(all); traceInfo.AutoSize = true; traceInfo.Margin = new Padding(8, 9, 0, 0); traceToolbar.Controls.Add(traceInfo);
            traceLayout.Controls.Add(traceToolbar, 0, 0);
            var split = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(800, 300), SplitterDistance = 260, Panel1MinSize = 150, Panel2MinSize = 250 };
            traceLayout.Controls.Add(split, 0, 1);
            signals.Dock = DockStyle.Fill; signals.CheckOnClick = true; signals.HorizontalScrollbar = true; split.Panel1.Controls.Add(signals);
            split.Panel2.Controls.Add(waveform);
            from.ValueChanged += delegate { UpdateWave(); }; to.ValueChanged += delegate { UpdateWave(); };
            all.Click += delegate { if (last != null && last.Trace != null) ResetRange(last.Trace); };
            signals.ItemCheck += delegate(object sender, ItemCheckEventArgs e)
            {
                if (e.NewValue == CheckState.Checked && e.CurrentValue != CheckState.Checked && signals.CheckedItems.Count >= 6)
                    e.NewValue = CheckState.Unchecked;
                if (IsHandleCreated) BeginInvoke((MethodInvoker)UpdateWave);
            };

            SetupText(json); SetupText(log); jsonTab.Controls.Add(json); logTab.Controls.Add(log);
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (cancellation != null)
                {
                    cancellation.Cancel();
                    e.Cancel = true;
                    status.Text = "Остановка… Закройте окно после завершения.";
                }
            };
        }

        static Label Label(string text) { return new Label { Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }; }
        static void ButtonStyle(Button button, string text, bool primary)
        {
            button.Text = text; button.Height = 30; button.Dock = DockStyle.Fill; button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderColor = Color.FromArgb(184, 201, 216);
            button.BackColor = primary ? Color.FromArgb(29, 91, 148) : Color.White;
            button.ForeColor = primary ? Color.White : Color.FromArgb(25, 52, 83);
        }
        static void SetupNumber(NumericUpDown n, decimal min, decimal max, decimal value, int width)
        { n.Minimum = min; n.Maximum = max; n.Value = value; n.Width = width; n.ThousandsSeparator = true; }
        static void SetupText(RichTextBox b)
        { b.Dock = DockStyle.Fill; b.ReadOnly = true; b.WordWrap = false; b.BackColor = Color.White; b.Font = new Font("Consolas", 10F); }

        async Task Execute()
        {
            string path = image.Text.Trim(), input = stimuli.Text;
            ulong max = (ulong)limit.Value, until = (ulong)deadline.Value;
            cancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            run.Enabled = browse.Enabled = demo.Enabled = image.Enabled = limit.Enabled = deadline.Enabled = stimuli.Enabled = folder.Enabled = false;
            cancel.Enabled = true; status.Text = "Выполнение…";
            last = null; registers.Rows.Clear(); json.Clear(); log.Clear(); signals.Items.Clear(); waveform.Trace = null; UpdateWave(); traceInfo.Text = "";
            summary.Text = "Исполняется машинный код CH32V003…";
            try
            {
                var result = await Task.Run(() => Runner.Execute(path, max, until, input, Runner.OutputRoot, token));
                Display(result);
                status.Text = "Завершено: " + result.Reason;
            }
            catch (OperationCanceledException e) { status.Text = "Остановлено"; summary.Text = e.Message; log.Text = e.Message; }
            catch (Exception e) { status.Text = "Ошибка"; summary.Text = e.Message.Split('\n')[0]; log.Text = e.ToString(); tabs.SelectedIndex = 3; }
            finally
            {
                cancellation.Dispose(); cancellation = null;
                run.Enabled = browse.Enabled = demo.Enabled = image.Enabled = limit.Enabled = deadline.Enabled = stimuli.Enabled = true;
                cancel.Enabled = false; folder.Enabled = last != null;
            }
        }

        internal void Display(Result r)
        {
            last = r;
            summary.Text = string.Format("{0}   |   {1}   |   PC 0x{2:X8}   |   {3}   |   код: {4}\nИнструкции: {5:N0}   |   виртуальные тики: {6:N0}   |   Результат: {7}", r.Target, r.Architecture, r.Pc, r.Reason, r.Exit ?? "—", r.Instructions, r.Ticks, Path.GetFileName(r.Directory));
            registers.Rows.Clear();
            registers.Rows.Add("PC", "0x" + r.Pc.ToString("X8"), r.Pc, 32);
            foreach (Register register in r.Registers) registers.Rows.Add(register.Name, register.Hex, register.Value, register.Bits);
            json.Text = r.Json; log.Text = r.Log; tabs.SelectedIndex = 0;
            waveform.Trace = r.Trace; signals.Items.Clear();
            if (r.Trace != null)
            {
                var ordered = r.Trace.Signals.OrderByDescending(s => s.Changes.Count > 1).ThenByDescending(s => s.Name.IndexOf(".gpio.", StringComparison.OrdinalIgnoreCase) >= 0).ThenBy(s => s.Name).ToList();
                for (int i = 0; i < ordered.Count; i++) signals.Items.Add(ordered[i], i < 4);
                traceInfo.Text = r.Trace.Truncated ? "Первые 250 000 записей" : r.Trace.Signals.Count + " сигналов · до 6 на экране";
                ResetRange(r.Trace);
            }
            UpdateWave();
        }

        void ResetRange(Vcd trace)
        {
            decimal max = Math.Max(1M, (decimal)trace.End);
            from.Value = 0; from.Maximum = max; to.Maximum = max; to.Value = max;
            UpdateWave();
        }

        void UpdateWave()
        {
            waveform.From = (ulong)from.Value; waveform.To = (ulong)to.Value;
            waveform.Selected = signals.CheckedItems.Cast<Signal>().Take(6).ToList();
            waveform.Invalidate();
        }
    }

    static class SelfTest
    {
        static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

        static ulong RegisterValue(LiveSession session, string name)
        {
            foreach (var entry in (object[])session.Cpu["registers"])
            {
                var r=(Dictionary<string,object>)entry;
                if (LiveSession.Str(r,"name")==name) return LiveSession.U64(r,"value");
            }
            throw new Exception("register missing: "+name);
        }
        static string IHex(byte[] firmware)
        {
            var sb=new StringBuilder();
            for(int i=0;i<firmware.Length;i+=16)
            {
                int len=Math.Min(16,firmware.Length-i);
                var rec=new List<byte>{(byte)len,(byte)(i>>8),(byte)i,0};
                rec.AddRange(firmware.Skip(i).Take(len));
                rec.Add(unchecked((byte)(-rec.Sum(x=>(int)x))));
                sb.Append(":").AppendLine(BitConverter.ToString(rec.ToArray()).Replace("-",""));
            }
            sb.AppendLine(":00000001FF");return sb.ToString();
        }
        static byte[] Elf(byte[] firmware)
        {
            using(var stream=new MemoryStream())
            using(var w=new BinaryWriter(stream))
            {
                w.Write(new byte[]{0x7f,69,76,70,1,1,1,0,0,0,0,0,0,0,0,0});
                w.Write((ushort)2);w.Write((ushort)243);w.Write(1u);
                w.Write(0u);w.Write(52u);w.Write(0u);w.Write(8u);
                w.Write((ushort)52);w.Write((ushort)32);w.Write((ushort)1);w.Write((ushort)40);w.Write((ushort)0);w.Write((ushort)0);
                w.Write(1u);w.Write(0x100u);w.Write(0u);w.Write(0u);
                w.Write((uint)firmware.Length);w.Write((uint)firmware.Length);w.Write(5u);w.Write(0x100u);
                stream.SetLength(0x100);stream.Position=0x100;w.Write(firmware);return stream.ToArray();
            }
        }
        static void Live(string bin, string root)
        {
            byte[] firmware=File.ReadAllBytes(bin);
            using(var live=new LiveSession(bin,root))
            {
                Check(live.PC==0 && live.Reason=="Ready","live initial state");
                Check(live.Memory(0,firmware.Length).SequenceEqual(firmware),"live flash exact bytes");
                live.Send(LiveSession.Request("write","address",0x20000000u,"hex","11223344"));
                Check(live.Memory(0x20000000,4).SequenceEqual(new byte[]{0x11,0x22,0x33,0x44}),"SRAM write/read");
                live.Send(LiveSession.Request("pin","pin",7,"value","1"));
                var pins=(Dictionary<string,object>)live.State["pins"];
                Check(LiveSession.Str(pins,"PC4")=="1","physical pin 7 -> PC4");
                live.Send(LiveSession.Request("pin","pin",8,"value","1"));
                pins=(Dictionary<string,object>)live.State["pins"];
                Check(LiveSession.Str(pins,"PD1")=="1"&&LiveSession.Str(pins,"PD4")=="1"&&LiveSession.Str(pins,"PD5")=="1","shared pin 8 drive");
                live.Send(LiveSession.Request("pin","pin",8,"value","z"));
                live.Send(LiveSession.Request("break","address",8,"enabled",true));
                live.Send(LiveSession.Request("step"));
                Check(live.PC==4 && LiveSession.U64(live.State,"instructions")==1,"step PC");
                live.Send(LiveSession.Request("run","count",100));
                Check(live.PC==8 && live.Reason=="Breakpoint","breakpoint hit");
                live.Send(LiveSession.Request("step"));
                Check(live.PC==12,"step over current breakpoint");
                live.Send(LiveSession.Request("run","count",100));
                Check(live.PC==52 && live.Reason=="Halted" && LiveSession.U64(live.State,"instructions")==13,"persistent run result");
                Check(live.Memory(0x20000000,4).SequenceEqual(new byte[]{0x11,0x22,0x33,0x44}),"SRAM persists across steps");
                pins=(Dictionary<string,object>)live.State["pins"];
                Check(LiveSession.Str(pins,"PC1")=="1","PC1 output after firmware");
                var words=(object[])live.Send(LiveSession.Request("words","addresses",new uint[]{0x4001100c}));
                Check((LiveSession.U64((Dictionary<string,object>)words[0],"value")&2)==2,"word MMIO output register");
                var v=Vcd.Read(live.TracePath);
                Check(v.Signals.Any(x=>x.Name.EndsWith(".gpioc.pin1")&&x.Changes.Any(y=>y.Value=="1")),"continuous live VCD");
            }
            string adc=Path.Combine(root,"adc.bin");
            File.WriteAllBytes(adc,LiveSession.Unhex("b722014093820240370340001303130023a4620083a3c2046ff09fff"));
            using(var live=new LiveSession(adc,root))
            {
                live.Send(LiveSession.Request("adc","channel",0,"value",731));
                live.Send(LiveSession.Request("run","count",6));
                Check(RegisterValue(live,"x7")==731,"ADC guest read uses host sample");
                live.Send(LiveSession.Request("adc","channel",0,"value",123));
                live.Send(LiveSession.Request("run","count",3));
                Check(RegisterValue(live,"x7")==123,"ADC changed between runs without reset");
            }
            string hex=Path.Combine(root,"demo.hex"), elf=Path.Combine(root,"demo.elf");
            File.WriteAllText(hex,IHex(firmware),Encoding.ASCII);File.WriteAllBytes(elf,Elf(firmware));
            foreach(string f in new[]{hex,elf})
                using(var live=new LiveSession(f,root)){live.Send(LiveSession.Request("run","count",100));Check(live.Reason=="Halted"&&live.PC==52,"real live HEX/ELF boot: "+f);}
            Check(RvDecode.Decode(firmware,0,0)=="lui x5, 0x40021","RV32 disassembler");
            Check(RvDecode.Decode(new byte[]{1,0},0,0)=="c.nop","RVC disassembler");
        }

        static void Pwm(string root)
        {
            foreach(int duty in new[]{25,50,75})
            {
                string image=Path.Combine(Runner.Home,"ch32v003-pwm"+duty+".bin");
                using(var live=new LiveSession(image,root))
                {
                    live.Send(LiveSession.Request("run","count",1000));
                    var all=(Dictionary<string,object>)live.State["gpio_stats"];
                    var m=GpioMeasurement.Read((Dictionary<string,object>)all["PC1"]);
                    Check(m.Period==100 && m.Pulse==(ulong)duty,"PWM exact period/duty "+duty);
                    Check(m.Edges>=18 && m.High+m.Low+m.Z+m.X==LiveSession.U64(live.State,"ticks"),"GPIO accounting "+duty);
                }
            }
            var motor=new MotorModel();
            motor.AdvanceDuty(4800000,1);
            Check(Math.Abs(motor.Speed-(1-Math.Exp(-1)))<1e-9,"motor rise");
            motor.AdvanceDuty(4800000,0);
            Check(Math.Abs(motor.Speed-(1-Math.Exp(-1))*Math.Exp(-1))<1e-9,"motor fall");
            motor.Reset();Check(motor.Speed==0,"motor reset");
        }

        static void Robot(string root)
        {
            Check(LabCanvas.AnalogChannel(1)==1&&LabCanvas.AnalogChannel(3)==0&&LabCanvas.AnalogChannel(7)==2&&LabCanvas.AnalogChannel(8)==5&&LabCanvas.AnalogChannel(5)==-1,"SOP8 analog mapping");
            var world=new RobotWorld();
            Check(Math.Abs(world.Distance-760)<1e-8&&Math.Abs(world.Temperature-18.8)<1e-8,"robot initial sensors");
            world.Advance(1,0,0);Check(world.X==200&&world.Y==500,"stationary robot");
            world.Advance(1,0.5,0.5);Check(Math.Abs(world.X-300)<1e-8&&Math.Abs(world.Y-500)<1e-8&&Math.Abs(world.Heading)<1e-8,"straight movement");
            world.Advance(5,1,1);Check(world.Contact&&Math.Abs(world.X-960)<1e-8&&world.Distance<1e-8,"wall collision");
            world.Reset();world.Advance(1,0.25,0.75);double angle=world.Heading;
            Check(angle>0&&world.Y>500,"differential turn right");
            world.Reset();world.Advance(1,0.75,0.25);Check(Math.Abs(world.Heading+angle)<1e-8&&world.Y<500,"differential turn left");
            world.Configure(true);
            Check(Math.Abs(world.Distance-210)<1e-8,"obstacle range");
            world.Advance(2,1,1);
            Check(world.Contact&&world.X<=410.000001&&world.X>=405&&world.Trail.Count>1,"obstacle collision and trail");
            double stopped=world.X;world.Advance(1,1,1);Check(Math.Abs(world.X-stopped)<1e-8,"obstacle prevents penetration");
            world.Configure(true);world.Advance(2,1,1);Check(Math.Abs(world.X-stopped)<1e-8,"repeatable obstacle experiment");
            world.Configure(false);Check(world.Trail.Count==1&&Math.Abs(world.Distance-760)<1e-8,"reset empty world");
            foreach(bool swap in new[]{false,true}){
                world.Reset();
                string image=Path.Combine(Runner.Home,swap?"ch32v003-robot-swap.bin":"ch32v003-robot-demo.bin");
                using(var live=new LiveSession(image,root)){
                    live.Send(LiveSession.Request("adc","channel",0,"value",world.TemperatureCode));
                    live.Send(LiveSession.Request("adc","channel",1,"value",world.DistanceCode));
                    live.Send(LiveSession.Request("run","count",1016));
                    var stats=(Dictionary<string,object>)live.State["gpio_stats"];
                    var l=GpioMeasurement.Read((Dictionary<string,object>)stats["PC1"]);
                    var r=GpioMeasurement.Read((Dictionary<string,object>)stats["PC4"]);
                    Check(l.Period==100&&r.Period==100&&l.Pulse==(ulong)(swap?75:25)&&r.Pulse==(ulong)(swap?25:75),"dual PWM from guest");
                    Check(RegisterValue(live,"x10")==(ulong)world.TemperatureCode&&RegisterValue(live,"x11")==(ulong)world.DistanceCode,"two independent ADC samples from guest");
                    live.Send(LiveSession.Request("run","count",1000));
                    stats=(Dictionary<string,object>)live.State["gpio_stats"];
                    double dl,dr;
                    Check(RobotWorld.Duty(l,GpioMeasurement.Read((Dictionary<string,object>)stats["PC1"]),out dl)&&Math.Abs(dl-(swap?0.75:0.25))<1e-8,"left duty delta");
                    Check(RobotWorld.Duty(r,GpioMeasurement.Read((Dictionary<string,object>)stats["PC4"]),out dr)&&Math.Abs(dr-(swap?0.25:0.75))<1e-8,"right duty delta");
                    world.Advance(1,dl,dr);
                    Check(swap?world.Heading<0:world.Heading>0,"guest PWM drives world orientation");
                    live.Send(LiveSession.Request("adc","channel",0,"value",world.TemperatureCode));
                    live.Send(LiveSession.Request("adc","channel",1,"value",world.DistanceCode));
                    live.Send(LiveSession.Request("run","count",1000));
                    Check(RegisterValue(live,"x10")==(ulong)world.TemperatureCode&&RegisterValue(live,"x11")==(ulong)world.DistanceCode,"world sensors return to guest without reset");
                }
            }
        }

        public static void Run(string report)
        {
            string root = Path.Combine(Path.GetTempPath(), "VELOX test " + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string demo = Path.Combine(Runner.Home, "ch32v003-smoke.bin");
                string bin = Path.Combine(root, "demo image.bin");
                File.Copy(demo, bin);
                var args = Runner.BuildArgs(bin, 1000, 0, "PC1=1@10;PC1=0@20", root);
                Check(args[0] == "firmware" && args.Contains("raw-bin") && args.Count(x => x == "--pin") == 2, "BIN/stimulus arguments");
                Check(Runner.BuildArgs("a.hex", 1, 2, "", root).Contains("intel-hex"), "HEX arguments");
                Check(Runner.BuildArgs("a.elf", 1, 0, "", root)[0] == "run", "ELF arguments");
                Check(Runner.Quote("a b") == "\"a b\"" && Runner.Quote("a\\") == "\"a\\\\\"", "Windows quoting");
                var result = Runner.Execute(bin, 1000, 0, "", root, CancellationToken.None);
                Check(result.Target == "ch32v003" && result.Reason == "Halted" && result.Exit != null && Convert.ToInt32(result.Exit) == 0, "CH32V003 CLI run failed");
                Check(result.Instructions == 13 && result.Pc == 52, "Smoke CPU state unexpected");
                Check(result.Registers.Any(r => r.Name == "x5" && r.Hex == "0xFFFFFFF0"), "Register rendering");
                Check(result.Trace != null && result.Trace.Signals.Any(s => s.Name.Contains(".gpio.")), "Missing GPIO VCD");
                Check(result.Trace.Signals.Any(s => s.Changes.Count > 1), "No parsed signal transitions");
                string testVcd = Path.Combine(root, "test.vcd");
                File.WriteAllText(testVcd, "$scope module remu $end\n$var wire 1 ! pin $end\n$var wire 4 \" bus $end\n$upscope $end\n$enddefinitions $end\n#0\n0!\nb0010 \"\n#12\n1!\nb1010 \"\n#15\nz!\n");
                var trace = Vcd.Read(testVcd);
                Check(trace.End == 15 && trace.Signals[0].Changes[2].Value == "z" && trace.Signals[1].Changes[1].Value == "1010", "VCD parser");
                Live(bin,root);
                Pwm(root);
                Robot(root);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var debug = new LiveWindow(bin)) { debug.PerformLayout(); }
                using (var worldView = new RobotView { Size = new Size(700, 600) })
                using (var worldBmp = new Bitmap(700,600)) { worldView.DrawToBitmap(worldBmp,new Rectangle(0,0,700,600)); }
                using (var chip = new ChipDiagram { Size = new Size(800, 300) })
                using (var chipBmp = new Bitmap(800, 300)) { chip.DrawToBitmap(chipBmp, new Rectangle(0,0,800,300)); }
                using (var form = new MainWindow())
                {
                    form.Display(result);
                    form.PerformLayout();
                    // Exercise the bound waveform's actual drawing code without opening a window.
                    using (var wave = new Waveform { Size = new Size(800, 300), Trace = trace, Selected = trace.Signals, From = 0, To = 15 })
                    using (var bmp = new Bitmap(800, 300)) { wave.DrawToBitmap(bmp, new Rectangle(0, 0, 800, 300)); }
                }
                File.WriteAllText(report, "PASS: batch execution, persistent step/continue/breakpoint, Flash/SRAM access, SRAM persistence, GPIO package inputs and output, MMIO word read, real guest ADC sample, actual BIN/HEX/ELF execution, continuous VCD, RV32/C decoding, dual PWM + independent ADC + robot movement and sensor feedback, WinForms construction and drawing.");
            }
            finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        }
    }
}
