// VELOX-EMU 0.3 persistent debug window.
// SPDX-License-Identifier: MIT OR Apache-2.0
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VeloxEmu
{
    sealed class LiveSession : IDisposable
    {
        readonly Process process;
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
        readonly StringBuilder errors = new StringBuilder();
        public readonly string DirectoryPath, TracePath;
        public Dictionary<string, object> State { get; private set; }
        public static Dictionary<string, object> Request(string op, params object[] pairs)
        {
            var d = new Dictionary<string, object> { { "op", op } };
            for (int i = 0; i < pairs.Length; i += 2) d.Add((string)pairs[i], pairs[i + 1]);
            return d;
        }
        public LiveSession(string image, string root)
        {
            image = Path.GetFullPath(image);
            if (!File.Exists(image)) throw new FileNotFoundException("Прошивка не найдена", image);
            DirectoryPath = Path.Combine(root, "live-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Directory.CreateDirectory(DirectoryPath);
            TracePath = Path.Combine(DirectoryPath, "live.vcd");
            var start = new ProcessStartInfo(Runner.Exe, "velox-session --image " + Runner.Quote(image) + " --vcd " + Runner.Quote(TracePath));
            start.WorkingDirectory = Runner.Home; start.UseShellExecute = false; start.CreateNoWindow = true;
            start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
            start.StandardOutputEncoding = Encoding.UTF8; start.StandardErrorEncoding = Encoding.UTF8;
            process = new Process { StartInfo = start };
            process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) {
                if (e.Data != null) lock (errors) { if (errors.Length < 16000) errors.AppendLine(e.Data); }
            };
            try
            {
                process.Start();
                process.BeginErrorReadLine();
                ReadResponse();
                if (U64(State, "protocol") != 1) throw new InvalidDataException("Нужен remu.exe из пакета VELOX-EMU 0.3.");
            }
            catch { Dispose(); throw; }
        }
        Dictionary<string, object> ReadResponse()
        {
            var pending = process.StandardOutput.ReadLineAsync();
            if (!pending.Wait(30000)) throw new TimeoutException("Ядро не ответило за 30 секунд.");
            if (string.IsNullOrEmpty(pending.Result))
            {
                lock (errors) throw new IOException("Ядро завершилось. " + errors.ToString());
            }
            var response = (Dictionary<string, object>)json.DeserializeObject(pending.Result);
            object state;
            if (response.TryGetValue("state", out state)) State = (Dictionary<string, object>)state;
            if (!Convert.ToBoolean(response["ok"])) throw new InvalidOperationException(Convert.ToString(response["error"]));
            return response;
        }
        public object Send(Dictionary<string, object> request)
        {
            process.StandardInput.WriteLine(json.Serialize(request));
            process.StandardInput.Flush();
            var response = ReadResponse();
            object data;
            response.TryGetValue("data", out data);
            return data;
        }
        public byte[] Memory(ulong address, int length)
        {
            return Unhex((string)Send(Request("read", "address", address, "length", length)));
        }
        public static byte[] Unhex(string hex)
        {
            if (hex.Length % 2 != 0) throw new FormatException("HEX должен содержать целое число байтов.");
            byte[] b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = byte.Parse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return b;
        }
        public static ulong U64(Dictionary<string, object> d, string name) { return Convert.ToUInt64(d[name], CultureInfo.InvariantCulture); }
        public static string Str(Dictionary<string, object> d, string name) { return Convert.ToString(d[name], CultureInfo.InvariantCulture); }
        public Dictionary<string, object> Cpu { get { return (Dictionary<string, object>)State["cpu"]; } }
        public ulong PC { get { return U64(Cpu, "pc"); } }
        public string Reason { get { return Str(State, "reason"); } }
        public bool Terminal { get { return State["exit_code"] != null || Reason == "Halted" || Reason.StartsWith("Fault", StringComparison.Ordinal); } }
        public void Dispose()
        {
            try
            {
                if (!process.HasExited)
                {
                    try { process.StandardInput.WriteLine("{\"op\":\"quit\"}"); process.StandardInput.Flush(); } catch (IOException) { }
                    if (!process.WaitForExit(1500)) { process.Kill(); process.WaitForExit(); }
                }
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            finally { process.Dispose(); }
        }
    }

    // Small disassembler for common RV32E/C opcodes. Unknown/reserved encodings remain explicit raw data.
    static class RvDecode
    {
        static string R(uint n) { return "x" + n; }
        static int S(uint n, int bits) { return ((int)(n << (32 - bits))) >> (32 - bits); }
        static string Target(ulong pc, int offset) { return "0x" + unchecked((uint)((long)pc + offset)).ToString("X8"); }
        public static int Size(byte[] b, int i) { return i + 1 < b.Length && (b[i] & 3) == 3 ? 4 : 2; }
        public static string Decode(byte[] b, int i, ulong pc)
        {
            if (i + 1 >= b.Length) return ".byte";
            uint h = (uint)(b[i] | b[i + 1] << 8);
            if ((h & 3) != 3) return Compressed(h, pc);
            if (i + 3 >= b.Length) return ".word (обрыв)";
            uint w = h | ((uint)b[i + 2] << 16) | ((uint)b[i + 3] << 24);
            uint op = w & 127, rd = (w >> 7) & 31, f = (w >> 12) & 7, rs1 = (w >> 15) & 31, rs2 = (w >> 20) & 31, f7 = w >> 25;
            int imm = S(w >> 20, 12); string d = R(rd), a = R(rs1), c = R(rs2), comma = ", ";
            if (op == 0x37 || op == 0x17) return (op == 0x37 ? "lui " : "auipc ") + d + ", 0x" + (w >> 12).ToString("X");
            if (op == 0x6f)
            {
                int j = S(((w >> 31) << 20) | (((w >> 12) & 255) << 12) | (((w >> 20) & 1) << 11) | (((w >> 21) & 1023) << 1), 21);
                return "jal " + d + comma + Target(pc, j);
            }
            if (op == 0x67 && f == 0) return "jalr " + d + comma + imm + "(" + a + ")";
            if (op == 0x63)
            {
                string[] ops = { "beq", "bne", "", "", "blt", "bge", "bltu", "bgeu" };
                int branch = S(((w >> 31) << 12) | (((w >> 7) & 1) << 11) | (((w >> 25) & 63) << 5) | (((w >> 8) & 15) << 1), 13);
                if (ops[f] != "") return ops[f] + " " + a + comma + c + comma + Target(pc, branch);
            }
            if (op == 3)
            {
                string[] ops = { "lb", "lh", "lw", "", "lbu", "lhu", "", "" };
                if (ops[f] != "") return ops[f] + " " + d + comma + imm + "(" + a + ")";
            }
            if (op == 0x23 && f < 3)
            {
                string[] ops = { "sb", "sh", "sw" };
                return ops[f] + " " + c + comma + S(((w >> 25) << 5) | rd, 12) + "(" + a + ")";
            }
            if (op == 0x13)
            {
                string[] ops = { "addi", "slli", "slti", "sltiu", "xori", "srli", "ori", "andi" };
                if (f == 1 && f7 != 0 || f == 5 && f7 != 0 && f7 != 0x20) return ".word 0x" + w.ToString("X8");
                return (f == 5 && f7 == 0x20 ? "srai" : ops[f]) + " " + d + comma + a + comma + ((f == 1 || f == 5) ? (int)rs2 : imm);
            }
            if (op == 0x33 && (f7 == 0 || (f7 == 0x20 && (f == 0 || f == 5))))
            {
                string[] ops = { "add", "sll", "slt", "sltu", "xor", "srl", "or", "and" };
                return (f7 == 0x20 ? (f == 0 ? "sub" : "sra") : ops[f]) + " " + d + comma + a + comma + c;
            }
            if (op == 0x0f) return f == 1 ? "fence.i" : "fence";
            if (op == 0x73)
            {
                if (w == 0x73) return "ecall";
                if (w == 0x00100073) return "ebreak";
                if (w == 0x30200073) return "mret";
                if (w == 0x10500073) return "wfi";
                string[] ops = { "", "csrrw", "csrrs", "csrrc", "", "csrrwi", "csrrsi", "csrrci" };
                if (ops[f] != "") return ops[f] + " " + d + ", 0x" + (w >> 20).ToString("X3") + comma + (f >= 5 ? rs1.ToString() : a);
            }
            return ".word 0x" + w.ToString("X8");
        }
        static string Compressed(uint h, ulong pc)
        {
            uint q = h & 3, f = (h >> 13) & 7, rd = (h >> 7) & 31, rs = (h >> 2) & 31, rp = 8 + ((h >> 7) & 7), dp = 8 + ((h >> 2) & 7);
            int ci = S(((h >> 12) & 1) << 5 | ((h >> 2) & 31), 6);
            if (q == 0)
            {
                uint offset = ((h >> 10) & 7) << 3 | ((h >> 6) & 1) << 2 | ((h >> 5) & 1) << 6;
                if (f == 2) return "c.lw " + R(dp) + ", " + offset + "(" + R(rp) + ")";
                if (f == 6) return "c.sw " + R(dp) + ", " + offset + "(" + R(rp) + ")";
                uint sp = ((h >> 7) & 15) << 6 | ((h >> 11) & 3) << 4 | ((h >> 5) & 1) << 3 | ((h >> 6) & 1) << 2;
                if (f == 0 && sp != 0) return "c.addi4spn " + R(dp) + ", " + sp;
            }
            if (q == 1)
            {
                if (h == 1) return "c.nop";
                if (f == 0) return "c.addi " + R(rd) + ", " + ci;
                if (f == 2) return "c.li " + R(rd) + ", " + ci;
                if (f == 3)
                {
                    if (rd == 2) return "c.addi16sp " + S(((h >> 12) & 1) << 9 | ((h >> 6) & 1) << 4 | ((h >> 5) & 1) << 6 | ((h >> 3) & 3) << 7 | ((h >> 2) & 1) << 5, 10);
                    return "c.lui " + R(rd) + ", " + ci;
                }
                if (f == 1 || f == 5)
                {
                    int j = S(((h >> 12) & 1) << 11 | ((h >> 11) & 1) << 4 | ((h >> 9) & 3) << 8 | ((h >> 8) & 1) << 10 | ((h >> 7) & 1) << 6 | ((h >> 6) & 1) << 7 | ((h >> 3) & 7) << 1 | ((h >> 2) & 1) << 5, 12);
                    return (f == 1 ? "c.jal " : "c.j ") + Target(pc, j);
                }
                if (f == 6 || f == 7)
                {
                    int j = S(((h >> 12) & 1) << 8 | ((h >> 10) & 3) << 3 | ((h >> 5) & 3) << 6 | ((h >> 3) & 3) << 1 | ((h >> 2) & 1) << 5, 9);
                    return (f == 6 ? "c.beqz " : "c.bnez ") + R(rp) + ", " + Target(pc, j);
                }
                if (f == 4)
                {
                    uint sub = (h >> 10) & 3;
                    if (sub < 3) return new[] { "c.srli ", "c.srai ", "c.andi " }[sub] + R(rp) + ", " + (sub == 2 ? ci : (int)((h >> 2) & 31));
                    if ((h & 0x1000) == 0) return new[] { "c.sub ", "c.xor ", "c.or ", "c.and " }[(h >> 5) & 3] + R(rp) + ", " + R(dp);
                }
            }
            if (q == 2)
            {
                if (f == 0) return "c.slli " + R(rd) + ", " + ((h >> 2) & 31);
                if (f == 2) return "c.lwsp " + R(rd) + ", " + (((h >> 12) & 1) << 5 | ((h >> 4) & 7) << 2 | ((h >> 2) & 3) << 6) + "(x2)";
                if (f == 6) return "c.swsp " + R(rs) + ", " + (((h >> 9) & 15) << 2 | ((h >> 7) & 3) << 6) + "(x2)";
                if (f == 4)
                {
                    if (h == 0x9002) return "c.ebreak";
                    if (rs == 0) return ((h & 0x1000) != 0 ? "c.jalr " : "c.jr ") + R(rd);
                    return ((h & 0x1000) != 0 ? "c.add " : "c.mv ") + R(rd) + ", " + R(rs);
                }
            }
            return ".hword 0x" + h.ToString("X4");
        }
    }

    sealed class PeripheralGroup
    {
        public string Name;
        public ulong Base;
        public string[] Registers;
        public int[] Offsets;
        public PeripheralGroup(string name, ulong address, string[] registers, int[] offsets)
        { Name = name; Base = address; Registers = registers; Offsets = offsets; }
        public override string ToString() { return Name; }
    }

    sealed class ChipDiagram : Control
    {
        public static readonly int[] Pins = { 1, 3, 5, 6, 7, 8 };
        public static readonly string[][] Pads = {
            new[] {"PA1","PD6"}, new[] {"PA2"}, new[] {"PC1"},
            new[] {"PC2"}, new[] {"PC4"}, new[] {"PD1","PD4","PD5"}
        };
        public Dictionary<string, object> Levels;
        public readonly Dictionary<int, string> Driven = new Dictionary<int, string>();
        public ChipDiagram() { DoubleBuffered = true; ResizeRedraw = true; BackColor = Color.FromArgb(18, 29, 43); Dock = DockStyle.Fill; }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            float w = Width, h = Height, bodyW = Math.Min(w * .40f, 210), bodyH = Math.Min(h * .79f, 290);
            if (bodyW < 30 || bodyH < 70) return;
            float left = (w - bodyW) / 2, top = (h - bodyH) / 2, right = left + bodyW;
            using (var body = new SolidBrush(Color.FromArgb(47, 62, 78)))
            using (var text = new SolidBrush(Color.FromArgb(220, 234, 246)))
            using (var edge = new Pen(Color.FromArgb(114, 139, 163), 2))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (var chipfont = new Font("Segoe UI", w<400?10:13, FontStyle.Bold))
            using (var pinFont = new Font("Consolas", 9))
            {
                g.FillRectangle(body, left, top, bodyW, bodyH); g.DrawRectangle(edge, left, top, bodyW, bodyH);
                g.FillEllipse(text, left + 10, top + 10, 8, 8);
                g.DrawString("CH32V003\nJ4M6\nSOP-8", chipfont, text, new RectangleF(left, top, bodyW, bodyH), sf);
                for (int id = 1; id <= 8; id++)
                {
                    bool isLeft = id <= 4; int row = isLeft ? id - 1 : 8 - id;
                    float y = top + (row + .5f) * bodyH / 4;
                    int ix = Array.IndexOf(Pins, id);
                    string name = id == 2 ? "VSS" : id == 4 ? "VDD" : string.Join("/", Pads[ix]);
                    string value = id == 2 || id == 4 ? "питание (условно)" : "—";
                    Color color = Color.FromArgb(188, 202, 214);
                    if (ix >= 0 && Levels != null)
                    {
                        var vals = Pads[ix].Select(p => Levels.ContainsKey(p) ? Convert.ToString(Levels[p]) : "?").ToArray();
                        value = string.Join("/", vals.Select(x => x.ToUpperInvariant()));
                        if (vals.All(x => x == "1")) color = Color.FromArgb(107, 231, 157);
                        else if (vals.All(x => x == "0")) color = Color.FromArgb(96, 175, 255);
                        else color = Color.FromArgb(247, 183, 89);
                    }
                    using (var pinPen = new Pen(color, 6))
                    using (var levelBrush = new SolidBrush(color))
                    using (var fmt = new StringFormat { Alignment = isLeft ? StringAlignment.Far : StringAlignment.Near, LineAlignment = StringAlignment.Center })
                    {
                        float x = isLeft ? left : right;
                        g.DrawLine(pinPen, x, y, x + (isLeft ? -22 : 22), y);
                        string drive = Driven.ContainsKey(id) ? " · вход " + Driven[id].ToUpperInvariant() : "";
                        var rect = isLeft ? new RectangleF(3, y - 24, left - 30, 48) : new RectangleF(right + 30, y - 24, w - right - 34, 48);
                        g.DrawString(id + " " + name + "\n" + value + drive, pinFont, levelBrush, rect, fmt);
                    }
                }
            }
        }
    }

    // Functional modules: signal paths, not electrical circuit simulation.
    // Versioned functional topology. No analogue circuit or power simulation.
    sealed class LabPart
    {
        public string Kind {get;set;}
        public int X {get;set;}
        public int Y {get;set;}
        public int Pin {get;set;}
        public int Value {get;set;}
    }
    // Functional models are independent of WinForms and use simulated ticks.
    interface ILabModel
    {
        void Reset();
        void Advance(ulong ticks,string level);
        string Status {get;}
    }
    sealed class MotorModel : ILabModel
    {
        // Normalized speed; ideal unidirectional motor and driver.
        // Nominal time constant is expressed in emulator ticks, not wall time.
        public double Speed {get;private set;}
        public void Reset(){Speed=0;}
        public void Advance(ulong ticks,string level)
        {
            double target=level=="1"?1.0:0.0;
            AdvanceDuty(ticks,target);
        }
        public void AdvanceDuty(ulong ticks,double target)
        {
            Speed=target+(Speed-target)*Math.Exp(-(double)ticks/4800000.0);
        }
        public string Status {get{return "Скорость: "+(Speed*100).ToString("F1")+"%";}}
    }
    sealed class GpioMeasurement
    {
        public ulong High,Low,Z,X,Edges;
        public ulong? Period,Pulse;
        public static GpioMeasurement Read(Dictionary<string,object> d)
        {
            return new GpioMeasurement{High=LiveSession.U64(d,"high_ticks"),Low=LiveSession.U64(d,"low_ticks"),Z=LiveSession.U64(d,"z_ticks"),X=LiveSession.U64(d,"x_ticks"),Edges=LiveSession.U64(d,"edges"),Period=d["period_ticks"]==null?(ulong?)null:Convert.ToUInt64(d["period_ticks"]),Pulse=d["pulse_ticks"]==null?(ulong?)null:Convert.ToUInt64(d["pulse_ticks"])};
        }
    }
    sealed class SampledSignalModel : ILabModel
    {
        GpioMeasurement measurement;
        public void Reset(){measurement=null;}
        public void Advance(ulong ticks,string level){}
        public void Set(GpioMeasurement value){measurement=value;}
        public string Status {get{
            if(measurement==null)return "Нет данных ядра";
            var m=measurement;ulong known=m.High+m.Low;
            string duty=m.Period.HasValue&&m.Period.Value>0&&m.Pulse.HasValue?(100.0*m.Pulse.Value/m.Period.Value).ToString("F1")+"%":"—";
            return "PWM: "+duty+"  T: "+(m.Period.HasValue?m.Period.Value.ToString():"—")+" такт.\nHIGH: "+(known==0?"—":(100.0*m.High/known).ToString("F1")+"%")+"; фронты: "+m.Edges+"\nZ/X: "+(m.Z+m.X);
        }}
    }
    sealed class LabDocument
    {
        public int Version {get;set;}
        public int ChipX {get;set;}
        public int ChipY {get;set;}
        public List<LabPart> Parts {get;set;}
    }
    sealed class LabCanvas : Panel
    {
        readonly Panel chip;
        readonly List<LabPart> parts=new List<LabPart>();
        readonly Dictionary<LabPart,Panel> views=new Dictionary<LabPart,Panel>();
        readonly Dictionary<LabPart,Label> indicators=new Dictionary<LabPart,Label>();
        readonly Dictionary<LabPart,ILabModel> models=new Dictionary<LabPart,ILabModel>();
        readonly Dictionary<LabPart,GpioMeasurement> previousMeasurements=new Dictionary<LabPart,GpioMeasurement>();
        ulong lastTicks;
        bool observed;
        readonly List<Control> topologyControls=new List<Control>(), inputControls=new List<Control>();
        Dictionary<string,object> levels;
        Dictionary<int,string> drives=new Dictionary<int,string>();
        bool ready,active;
        public Func<Dictionary<string,object>,Task> Input;
        public LabCanvas()
        {
            Dock=DockStyle.Fill;AutoScroll=true;AutoScrollMinSize=new Size(1000,600);
            DoubleBuffered=true;BackColor=Color.FromArgb(24,36,48);
            chip=Module("CH32V003J4M6",new Point(350,45),300,300);
            var drawing=new ChipDiagram{Dock=DockStyle.Fill};chip.Controls.Add(drawing);drawing.BringToFront();
            chip.Controls[chip.Controls.Count-1].BringToFront();
            chip.Tag=drawing;
            Add("temperature",30,45,3,240);
            Add("pot",30,270,0,512);
            Add("led",740,45,5,0);
            Add("button",740,260,6,0);
            UpdateState(false,null,new Dictionary<int,string>(),false);
        }
        static bool Source(LabPart p){return p.Kind=="button"||Analog(p); }
        static bool Analog(LabPart p){return p.Kind=="temperature"||p.Kind=="pot"||p.Kind=="distance";}
        internal static int AnalogChannel(int pin){return pin==1?1:pin==3?0:pin==7?2:pin==8?5:-1;}
        static int[] Allowed(LabPart p){return Analog(p)?new[]{0,1,3,7,8}:p.Kind=="motor"||p.Kind=="meter"?new[]{0,3,5,6,7}:new[]{0,1,3,5,6,7,8};}
        static string PinName(int pin)
        {
            if(pin==0)return "Не подключён";
            int i=Array.IndexOf(ChipDiagram.Pins,pin);
            return i<0?"?":pin+" "+string.Join("/",ChipDiagram.Pads[i]);
        }
        bool CanConnect(LabPart p,int pin){return Allowed(p).Contains(pin)&&(pin==0||!Source(p)||!parts.Any(q=>q!=p&&Source(q)&&q.Pin==pin));}
        public void AddPart(string kind)
        {
            if(active||parts.Count>=24)return;
            Add(kind,50+(parts.Count%4)*220,390+(parts.Count/4)*160,0,kind=="temperature"?240:kind=="pot"?512:kind=="distance"?500:0);
            UpdateState(ready,levels,drives,active);
        }
        void Add(string kind,int x,int y,int pin,int value)
        {
            var p=new LabPart{Kind=kind,X=x,Y=y,Pin=pin,Value=value};
            parts.Add(p);
            string title=kind=="temperature"?"Термодатчик":kind=="pot"?"Потенциометр":kind=="led"?"Светодиод":kind=="motor"?"DC двигатель":kind=="meter"?"PWM / GPIO":kind=="distance"?"Датчик расстояния":"Кнопка";
            var panel=Module(title,new Point(x+AutoScrollPosition.X,y+AutoScrollPosition.Y),205,155);
            views[p]=panel;
            var select=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=180};
            foreach(int n in Allowed(p))select.Items.Add(PinName(n));
            select.SelectedIndex=Array.IndexOf(Allowed(p),pin);
            Place(panel,select,10,35);topologyControls.Add(select);
            bool updating=false;
            select.SelectedIndexChanged+=delegate{
                if(updating)return;
                int n=Allowed(p)[select.SelectedIndex];
                if(active||!CanConnect(p,n)){
                    updating=true;select.SelectedIndex=Array.IndexOf(Allowed(p),p.Pin);updating=false;
                    if(!active)MessageBox.Show("На этом выводе уже есть источник сигнала.","Соединение");return;
                }
                p.Pin=n;Invalidate();
            };
            var remove=new Button{Text="Удалить",AutoSize=true};Place(panel,remove,115,118);topologyControls.Add(remove);
            remove.Click+=delegate{
                if(active)return;
                parts.Remove(p);views.Remove(p);indicators.Remove(p);models.Remove(p);previousMeasurements.Remove(p);
                topologyControls.RemoveAll(c=>c.Parent==panel);inputControls.RemoveAll(c=>c.Parent==panel);
                Controls.Remove(panel);panel.Dispose();Invalidate();
            };
            var label=new Label{AutoSize=true};Place(panel,label,10,65);indicators[p]=label;
            if(kind=="motor"||kind=="meter"){models[p]=kind=="motor"?(ILabModel)new MotorModel():new SampledSignalModel();}
            else if(kind=="led"){label.Font=new Font("Segoe UI",12,FontStyle.Bold);}
            else if(Analog(p))
            {
                var number=new NumericUpDown{Minimum=0,Maximum=kind=="temperature"?50:kind=="distance"?1000:1023,DecimalPlaces=kind=="temperature"?1:0,Increment=kind=="temperature"?0.5M:1M,Value=kind=="temperature"?value/10M:value,Width=90};
                Place(panel,number,10,88);
                number.ValueChanged+=delegate{p.Value=kind=="temperature"?(int)(number.Value*10): (int)number.Value;};
                var apply=new Button{Text="Подать ADC",AutoSize=true};Place(panel,apply,105,86);inputControls.Add(apply);
                apply.Click+=async delegate{if(AnalogChannel(p.Pin)>=0)await Send(LiveSession.Request("adc","channel",AnalogChannel(p.Pin),"value",AnalogSample(kind,p.Value)));};
            }
            else
            {
                var toggle=new Button{Text="0 / 1",AutoSize=true};var release=new Button{Text="Z",AutoSize=true};
                Place(panel,toggle,10,88);Place(panel,release,100,88);inputControls.Add(toggle);inputControls.Add(release);
                toggle.Click+=async delegate{if(p.Pin!=0)await Send(LiveSession.Request("pin","pin",p.Pin,"value",Drive(p.Pin)=="1"?"0":"1"));};
                release.Click+=async delegate{if(p.Pin!=0)await Send(LiveSession.Request("pin","pin",p.Pin,"value","z"));};
            }
        }
        internal static int AnalogSample(string kind,int value)
        {
            if(kind=="temperature")return (int)Math.Round(value*1023M/500M);
            if(kind=="distance")return (int)Math.Round(value*1023M/1000M);
            return value;
        }
        async Task Send(Dictionary<string,object> r){if(ready&&Input!=null)await Input(r);}
        static void Place(Panel p,Control c,int x,int y){c.Location=new Point(x,y);p.Controls.Add(c);}
        Panel Module(string title,Point pos,int width,int height)
        {
            var p=new Panel{Size=new Size(width,height),Location=pos,BackColor=Color.FromArgb(238,242,246),BorderStyle=BorderStyle.FixedSingle};
            var header=new Label{Text=title,Dock=DockStyle.Top,Height=30,BackColor=Color.FromArgb(63,86,108),ForeColor=Color.White,TextAlign=ContentAlignment.MiddleCenter,Cursor=Cursors.SizeAll};
            p.Controls.Add(header);Controls.Add(p);Point start=Point.Empty;
            header.MouseDown+=delegate(object sender,MouseEventArgs e){if(e.Button==MouseButtons.Left){start=e.Location;header.Capture=true;}};
            header.MouseMove+=delegate(object sender,MouseEventArgs e){if(header.Capture&&e.Button==MouseButtons.Left){p.Location=new Point(Math.Max(AutoScrollPosition.X,Math.Min(4000+AutoScrollPosition.X,p.Left+e.X-start.X)),Math.Max(AutoScrollPosition.Y,Math.Min(4000+AutoScrollPosition.Y,p.Top+e.Y-start.Y)));Invalidate();}};
            header.MouseUp+=delegate{header.Capture=false;};return p;
        }
        string Drive(int pin){string d;return levels!=null&&drives.TryGetValue(pin,out d)?d:"z";}
        string Level(int pin)
        {
            int i=Array.IndexOf(ChipDiagram.Pins,pin);
            if(i<0||levels==null)return "z";
            var vals=ChipDiagram.Pads[i].Select(p=>levels.ContainsKey(p)?Convert.ToString(levels[p]).ToLowerInvariant():"z").Distinct().ToArray();
            if(vals.Contains("x")||(vals.Contains("0")&&vals.Contains("1")))return "x";
            return vals.Contains("1")?"1":vals.Contains("0")?"0":"z";
        }
        public bool HasModels {get{return models.Any(kv=>kv.Key.Pin!=0);}}
        public void ResetModels(){foreach(var model in models.Values)model.Reset();previousMeasurements.Clear();lastTicks=0;observed=false;}
        public void Observe(ulong ticks,Dictionary<string,object> pins,Dictionary<string,object> statistics)
        {
            if(!observed||ticks<lastTicks){ResetModels();observed=true;}
            foreach(var kv in models)
            {
                int ix=Array.IndexOf(ChipDiagram.Pins,kv.Key.Pin);
                if(ix<0||ChipDiagram.Pads[ix].Length!=1||statistics==null)continue;
                object raw;
                if(!statistics.TryGetValue(ChipDiagram.Pads[ix][0],out raw))continue;
                var current=GpioMeasurement.Read((Dictionary<string,object>)raw);
                var meter=kv.Value as SampledSignalModel;
                if(meter!=null)meter.Set(current);
                var motor=kv.Value as MotorModel;
                GpioMeasurement old;
                if(motor!=null&&previousMeasurements.TryGetValue(kv.Key,out old)&&current.High>=old.High&&current.Low>=old.Low&&current.Z>=old.Z&&current.X>=old.X)
                {
                    ulong high=current.High-old.High;
                    ulong total=high+current.Low-old.Low+current.Z-old.Z+current.X-old.X;
                    if(total>0)motor.AdvanceDuty(total,(double)high/total);
                }
                previousMeasurements[kv.Key]=current;
            }
            lastTicks=ticks;levels=pins;
        }
        static Color WireColor(string v){return v=="1"?Color.LimeGreen:v=="0"?Color.DeepSkyBlue:v=="x"?Color.OrangeRed:Color.Gray;}
        public void UpdateState(bool enabled,Dictionary<string,object> pins,Dictionary<int,string> external,bool sessionActive)
        {
            ready=enabled;active=sessionActive;drives=external;if(!sessionActive)levels=null;
            var drawing=(ChipDiagram)chip.Tag;drawing.Levels=pins;drawing.Driven.Clear();foreach(var kv in external)drawing.Driven[kv.Key]=kv.Value;drawing.Invalidate();
            foreach(var c in topologyControls)c.Enabled=!active;
            foreach(var c in inputControls){var p=parts.FirstOrDefault(q=>views[q]==c.Parent);c.Enabled=ready&&p!=null&&p.Pin!=0;}
            foreach(var p in parts)
            {
                var label=indicators[p];string v=Level(p.Pin);
                label.Text=p.Pin==0?"Нет соединения":models.ContainsKey(p)?models[p].Status:p.Kind=="led"?"● LED: "+v.ToUpperInvariant():p.Kind=="button"?"Драйвер: "+Drive(p.Pin).ToUpperInvariant():(p.Kind=="distance"?"Расстояние, мм / ADC":"ADC")+AnalogChannel(p.Pin);
                label.ForeColor=p.Kind=="led"&&v=="1"?Color.Green:v=="x"?Color.Red:Color.DimGray;
            }
            Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);if(chip==null)return;
            foreach(var p in parts)
            {
                if(p.Pin==0)continue;
                var m=views[p];bool left=p.Pin<=4;
                int row=left?p.Pin-1:8-p.Pin;
                var a=new Point(left?chip.Left:chip.Right,chip.Top+30+(int)((row+.5)* (chip.Height-30)/4));
                var b=new Point(m.Left<chip.Left?m.Right:m.Left,m.Top+65);
                using(var pen=new Pen(Analog(p)?Color.Goldenrod:WireColor(Level(p.Pin)),3))
                {int x=(a.X+b.X)/2;e.Graphics.DrawLines(pen,new[]{a,new Point(x,a.Y),new Point(x,b.Y),b});}
            }
        }
        public void SaveLayout(string path)
        {
            foreach(var p in parts){p.X=views[p].Left-AutoScrollPosition.X;p.Y=views[p].Top-AutoScrollPosition.Y;}
            var doc=new LabDocument{Version=2,ChipX=chip.Left-AutoScrollPosition.X,ChipY=chip.Top-AutoScrollPosition.Y,Parts=parts};
            File.WriteAllText(path,new JavaScriptSerializer().Serialize(doc),Encoding.UTF8);
        }
        public void LoadLayout(string path)
        {
            if(active)throw new InvalidOperationException("Сначала закройте сессию.");
            if(new FileInfo(path).Length>1000000)throw new InvalidDataException("Файл слишком большой.");
            var d=new JavaScriptSerializer().Deserialize<LabDocument>(File.ReadAllText(path));
            if(d==null||d.Version!=2||d.Parts==null||d.Parts.Count>24||!Valid(d.ChipX)||!Valid(d.ChipY))throw new InvalidDataException("Нужен стенд формата 2.");
            foreach(var p in d.Parts)
                if(p==null||!new[]{"temperature","pot","led","button","motor","meter","distance"}.Contains(p.Kind)||!Valid(p.X)||!Valid(p.Y)||!Allowed(p).Contains(p.Pin)||p.Value<0||p.Value>(p.Kind=="temperature"?500:p.Kind=="pot"?1023:p.Kind=="distance"?1000:0))
                    throw new InvalidDataException("Некорректный компонент.");
            if(d.Parts.Where(p=>Source(p)&&p.Pin!=0).GroupBy(p=>p.Pin).Any(g=>g.Count()>1))throw new InvalidDataException("Конфликт источников.");
            foreach(var panel in views.Values){Controls.Remove(panel);panel.Dispose();}
            parts.Clear();views.Clear();indicators.Clear();models.Clear();ResetModels();topologyControls.Clear();inputControls.Clear();
            AutoScrollPosition=Point.Empty;chip.Location=new Point(d.ChipX,d.ChipY);
            foreach(var p in d.Parts)Add(p.Kind,p.X,p.Y,p.Pin,p.Value);
            UpdateState(false,null,drives,false);
        }
        static bool Valid(int n){return n>=0&&n<=4000;}
    }

    // Geometric world, not an electrical or mechanical plant model.
    sealed class RobotWorld
    {
        public const double Side=1000, Radius=40, Track=80, MaxSpeed=200;
        public double X {get;private set;}
        public double Y {get;private set;}
        public double Heading {get;private set;}
        public double Left {get;private set;}
        public double Right {get;private set;}
        public double Seconds {get;private set;}
        public bool Contact {get;private set;}
        public readonly List<RectangleF> Obstacles=new List<RectangleF>();
        public readonly List<PointF> Trail=new List<PointF>();
        public void Configure(bool obstacles){Obstacles.Clear();if(obstacles){Obstacles.Add(new RectangleF(450,350,100,300));Obstacles.Add(new RectangleF(700,100,100,160));}Reset();}
        bool Blocked(double x,double y){foreach(var r in Obstacles){double dx=x-Math.Max(r.Left,Math.Min(r.Right,x)),dy=y-Math.Max(r.Top,Math.Min(r.Bottom,y));if(dx*dx+dy*dy<Radius*Radius)return true;}return false;}
        static double RayBox(double x,double y,double dx,double dy,RectangleF r){double lo=0,hi=double.PositiveInfinity; if(!Slab(x,dx,r.Left,r.Right,ref lo,ref hi)||!Slab(y,dy,r.Top,r.Bottom,ref lo,ref hi))return double.PositiveInfinity;return lo;}
        static bool Slab(double p,double v,double a,double b,ref double lo,ref double hi){if(Math.Abs(v)<1e-9)return p>=a&&p<=b;double u=(a-p)/v,w=(b-p)/v;lo=Math.Max(lo,Math.Min(u,w));hi=Math.Min(hi,Math.Max(u,w));return hi>=lo;}
        public RobotWorld(){Reset();}
        public void Reset(){X=200;Y=500;Heading=0;Left=Right=Seconds=0;Contact=false;Trail.Clear();Trail.Add(new PointF((float)X,(float)Y));}
        public static double TemperatureAt(double x,double y)
        {return 16+14*x/Side+2*Math.Sin(2*Math.PI*y/Side);}
        public double Temperature {get{return TemperatureAt(X,Y);}}
        public double Distance
        {
            get{
                double dx=Math.Cos(Heading),dy=Math.Sin(Heading);
                double a=dx>1e-9?(Side-X)/dx:dx< -1e-9?-X/dx:double.PositiveInfinity;
                double b=dy>1e-9?(Side-Y)/dy:dy< -1e-9?-Y/dy:double.PositiveInfinity;
                double nearest=Math.Min(a,b);foreach(var r in Obstacles)nearest=Math.Min(nearest,RayBox(X,Y,dx,dy,r));return Math.Max(0,Math.Min(1000,nearest-Radius));
            }
        }
        public int TemperatureCode {get{return (int)Math.Round(Temperature*1023/50);}}
        public int DistanceCode {get{return (int)Math.Round(Distance*1023/1000);}}
        internal static bool Duty(GpioMeasurement old,GpioMeasurement now,out double duty)
        {
            duty=0;
            if(old==null||now==null||now.High<old.High||now.Low<old.Low||now.Z<old.Z||now.X<old.X)return false;
            ulong high=now.High-old.High;
            ulong total=high+(now.Low-old.Low)+(now.Z-old.Z)+(now.X-old.X);
            if(total==0)return false;
            duty=(double)high/total;return true;
        }
        public void Advance(double seconds,double left,double right)
        {
            if(seconds<=0||double.IsNaN(seconds)||double.IsInfinity(seconds))return;
            Left=Math.Max(0,Math.Min(1,left));Right=Math.Max(0,Math.Min(1,right));
            double v=MaxSpeed*(Left+Right)/2, w=MaxSpeed*(Right-Left)/Track;
            Contact=false;
            int steps=(int)Math.Max(1,Math.Ceiling(seconds/0.02));
            double dt=seconds/steps;
            for(int i=0;i<steps;i++){
                double turn=w*dt, next=Heading+turn;
                double dx=Math.Abs(w)<1e-9?v*dt*Math.Cos(Heading):v/w*(Math.Sin(next)-Math.Sin(Heading));
                double dy=Math.Abs(w)<1e-9?v*dt*Math.Sin(Heading):v/w*(Math.Cos(Heading)-Math.Cos(next));
                double nx=X+dx,ny=Y+dy;
                if(nx<Radius||nx>Side-Radius||ny<Radius||ny>Side-Radius)Contact=true;
                nx=Math.Max(Radius,Math.Min(Side-Radius,nx));ny=Math.Max(Radius,Math.Min(Side-Radius,ny));
                if(Blocked(nx,ny))Contact=true;else{X=nx;Y=ny;}
                Heading=Math.Atan2(Math.Sin(next),Math.Cos(next));
            }
            Seconds+=seconds;
            var point=new PointF((float)X,(float)Y);var last=Trail[Trail.Count-1];if(Math.Abs(point.X-last.X)+Math.Abs(point.Y-last.Y)>=2){if(Trail.Count>=4096)Trail.RemoveAt(0);Trail.Add(point);}
        }
    }
    sealed class RobotView : Control
    {
        public readonly RobotWorld World=new RobotWorld();
        public RobotView(){Dock=DockStyle.Fill;DoubleBuffered=true;BackColor=Color.FromArgb(22,33,45);}
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);var g=e.Graphics;
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            float size=Math.Min(Width-36,Height-80);
            if(size<40)return;
            float ox=(Width-size)/2,oy=15,k=size/1000;
            for(int y=0;y<25;y++)for(int x=0;x<25;x++){
                double t=RobotWorld.TemperatureAt(x*40+20,y*40+20);
                Color c=t>=23&&t<=25?Color.FromArgb(65,156,101):t<23?Color.FromArgb(44,90+(int)(t*2),180):Color.FromArgb(190,95-(int)((t-25)*5),55);
                using(var b=new SolidBrush(c))g.FillRectangle(b,ox+x*size/25,oy+y*size/25,size/25+1,size/25+1);
            }
            using(var border=new Pen(Color.White,2))g.DrawRectangle(border,ox,oy,size,size);
            using(var obstacle=new SolidBrush(Color.FromArgb(35,40,48)))foreach(var b in World.Obstacles)g.FillRectangle(obstacle,ox+b.X*k,oy+b.Y*k,b.Width*k,b.Height*k);
            if(World.Trail.Count>1)using(var trail=new Pen(Color.FromArgb(190,255,255,255),1))g.DrawLines(trail,World.Trail.Select(p=>new PointF(ox+p.X*k,oy+p.Y*k)).ToArray());
            float px=ox+(float)World.X*k,py=oy+(float)World.Y*k,r=(float)RobotWorld.Radius*k;
            using(var beam=new Pen(Color.WhiteSmoke,1)){beam.DashStyle=System.Drawing.Drawing2D.DashStyle.Dash;g.DrawLine(beam,px,py,px+(float)((World.Distance+RobotWorld.Radius)*Math.Cos(World.Heading))*k,py+(float)((World.Distance+RobotWorld.Radius)*Math.Sin(World.Heading))*k);}
            using(var b=new SolidBrush(World.Contact?Color.OrangeRed:Color.WhiteSmoke))g.FillEllipse(b,px-r,py-r,r*2,r*2);
            using(var pen=new Pen(Color.Black,3))g.DrawLine(pen,px,py,px+r*(float)Math.Cos(World.Heading),py+r*(float)Math.Sin(World.Heading));
            using(var b=new SolidBrush(Color.WhiteSmoke)){
                g.DrawString(string.Format("X {0:F1} мм  Y {1:F1} мм  угол {2:F1}°  |  {3:F1} °C  |  дальность {4:F0} мм",World.X,World.Y,World.Heading*180/Math.PI,World.Temperature,World.Distance),Font,b,12,oy+size+8);
                g.DrawString(string.Format("PC1 {0:P0}  PC4 {1:P0}  |  модельное время {2:F3} с  |  {3}",World.Left,World.Right,World.Seconds,World.Contact?"Контакт":"Свободно"),Font,b,12,oy+size+30);
            }
        }
    }

    sealed class LiveWindow : Form
    {
        readonly TextBox path = new TextBox(), bpAddress = new TextBox(), memoryAddress = new TextBox(), writeHex = new TextBox();
        readonly NumericUpDown budget = new NumericUpDown(), memLength = new NumericUpDown(), adcValue = new NumericUpDown(), traceFrom = new NumericUpDown(), traceTo = new NumericUpDown();
        readonly ComboBox pin = new ComboBox(), logic = new ComboBox(), adcChannel = new ComboBox(), periph = new ComboBox();
        readonly Label status = new Label(), note = new Label();
        readonly Button load, step, play, pause, closeSession, addBp, removeBp, readMemory, writeMemory, readPeriph, drivePin, setAdc, refreshTrace, output;
        readonly DataGridView regs = Grid("Регистр", "HEX", "DEC"), code = Grid("Адрес", "Код", "Инструкция", "BP"), mmio = Grid("Регистр", "Адрес", "Значение");
        readonly RichTextBox memory = new RichTextBox(), uart = new RichTextBox();
        readonly ChipDiagram diagram = new ChipDiagram();
        readonly LabCanvas canvas = new LabCanvas();
        readonly RobotView robotView=new RobotView();
        readonly CheckBox robotEnabled=new CheckBox{Text="Подключить полигон к прошивке",AutoSize=true};
        readonly CheckBox robotObstacles=new CheckBox{Text="Препятствия",AutoSize=true};
        StreamWriter robotLog;
        readonly NumericUpDown robotRate=new NumericUpDown{Minimum=1000,Maximum=48000000,Value=100000,Increment=100000,Width=110,ThousandsSeparator=true};
        GpioMeasurement robotLeft,robotRight;
        ulong robotTicks;
        int sentTemp=-1,sentDistance=-1;
        readonly Waveform waveform = new Waveform();
        readonly CheckedListBox signals = new CheckedListBox();
        readonly Queue<Dictionary<string, object>> inputs = new Queue<Dictionary<string, object>>();
        readonly Dictionary<string, ulong> prior = new Dictionary<string, ulong>();
        readonly TabControl tabs = new TabControl();
        LiveSession session;
        bool busy, running, pauseRequested;
        public LiveWindow(string initial)
        {
            Text = "VELOX-EMU " + Runner.Version + " | Живая отладка CH32V003J4M6";
            Width = 1230; Height = 825; MinimumSize = new Size(900, 690); StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Segoe UI", 10F); BackColor = Color.FromArgb(242, 245, 248);
            var root = new TableLayoutPanel { Dock=DockStyle.Fill, Padding=new Padding(10), ColumnCount=1, RowCount=4 };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48)); root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(root);
            var first = new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=3 };
            first.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 95)); first.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100)); first.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,110));
            first.Controls.Add(L("Прошивка"),0,0); path.Text=initial; path.Dock=DockStyle.Fill; first.Controls.Add(path,1,0);
            var browse = B("Открыть…", 100); first.Controls.Add(browse,2,0); root.Controls.Add(first,0,0);
            browse.Click += delegate { using(var d=new OpenFileDialog{Filter="Прошивка|*.bin;*.hex;*.elf",CheckFileExists=true}) if(d.ShowDialog(this)==DialogResult.OK) path.Text=d.FileName; };
            var bar=Flow(); root.Controls.Add(bar,0,1);
            load=B("Загрузить / сброс",155); step=B("Шаг",75); play=B("Продолжить",120); pause=B("Пауза",80); closeSession=B("Закрыть сессию",140);
            budget.Minimum=1; budget.Maximum=10000000; budget.Value=100000; budget.Width=110; budget.ThousandsSeparator=true;
            output=B("Файлы",80); bar.Controls.AddRange(new Control[]{load,step,play,pause,closeSession,L("Лимит:"),budget,output});
            status.Dock=DockStyle.Fill; status.BackColor=Color.White; status.Padding=new Padding(8); status.Text="Загрузите прошивку. ПК не изменяется до начала исполнения.";
            root.Controls.Add(status,0,2);
            tabs.Dock=DockStyle.Fill; root.Controls.Add(tabs,0,3);
            TabPage cpuTab=new TabPage("CPU / Код"), memoryTab=new TabPage("Память"), peripheralTab=new TabPage("Периферия"), chipTab=new TabPage("SOP-8 / ADC"), waveTab=new TabPage("Live VCD"), uartTab=new TabPage("UART");
            tabs.TabPages.AddRange(new[]{cpuTab,memoryTab,peripheralTab,chipTab,waveTab,uartTab});
            var cpuLayout=Layout(2); cpuTab.Controls.Add(cpuLayout);
            var bpBar=Flow(); cpuLayout.Controls.Add(bpBar,0,0);
            bpAddress.Width=125; bpAddress.Text="0x00000000"; addBp=B("+ Точка",90); removeBp=B("− Точка",90);
            bpBar.Controls.AddRange(new Control[]{L("Адрес BP:"),bpAddress,addBp,removeBp,L("Двойной щелчок на инструкции переключает BP")});
            var cpuSplit=new SplitContainer{Dock=DockStyle.Fill, Size=new Size(1000,500), SplitterDistance=360,Panel1MinSize=220,Panel2MinSize=350};
            cpuLayout.Controls.Add(cpuSplit,0,1); cpuSplit.Panel1.Controls.Add(regs); cpuSplit.Panel2.Controls.Add(code);
            code.Columns[2].FillWeight=230; code.Columns[3].FillWeight=35;
            code.CellDoubleClick += async delegate(object sender,DataGridViewCellEventArgs e) {
                if(e.RowIndex<0 || session==null || busy) return;
                string address=Convert.ToString(code.Rows[e.RowIndex].Cells[0].Value);
                try { ulong a=Address(address); bool set=!Breaks().Contains(a); await Action(LiveSession.Request("break","address",a,"enabled",set),true); } catch(Exception ex) { Error(ex); }
            };

            var memLayout=Layout(3); memoryTab.Controls.Add(memLayout);
            var memBar=Flow(); memLayout.Controls.Add(memBar,0,0);
            memoryAddress.Text="0x20000000"; memoryAddress.Width=130; memLength.Minimum=1; memLength.Maximum=16384; memLength.Value=256; memLength.Width=85;
            var flash=B("Flash",70); var ram=B("SRAM",70); readMemory=B("Читать",80);
            memBar.Controls.AddRange(new Control[]{flash,ram,L("Адрес:"),memoryAddress,L("Байт:"),memLength,readMemory});
            flash.Click+=delegate{memoryAddress.Text="0x00000000";memLength.Value=16384;}; ram.Click+=delegate{memoryAddress.Text="0x20000000";memLength.Value=2048;};
            var writeBar=Flow(); memLayout.Controls.Add(writeBar,0,1); writeHex.Width=260; writeMemory=B("Записать SRAM",140);
            writeBar.Controls.AddRange(new Control[]{L("HEX по адресу выше:"),writeHex,writeMemory,L("Например: 01 AA 55 FF")});
            SetupText(memory); memLayout.Controls.Add(memory,0,2);

            var pLayout=Layout(2); peripheralTab.Controls.Add(pLayout);
            var pBar=Flow(); pLayout.Controls.Add(pBar,0,0);
            periph.DropDownStyle=ComboBoxStyle.DropDownList; periph.Width=145; periph.Items.AddRange(Peripherals()); periph.SelectedIndex=0;
            readPeriph=B("Считать регистры",155);
            pBar.Controls.AddRange(new Control[]{periph,readPeriph,L("Явное чтение MMIO: отдельные регистры могут иметь побочные эффекты.")});
            pLayout.Controls.Add(mmio,0,1);

            var chipLayout=Layout(3); chipTab.Controls.Add(chipLayout);
            var pinbar=Flow(); chipLayout.Controls.Add(pinbar,0,0); pin.DropDownStyle=ComboBoxStyle.DropDownList; pin.Width=165;
            for(int i=0;i<ChipDiagram.Pins.Length;i++) pin.Items.Add(ChipDiagram.Pins[i]+" — "+string.Join("/",ChipDiagram.Pads[i]));
            pin.SelectedIndex=2; logic.DropDownStyle=ComboBoxStyle.DropDownList; logic.Items.AddRange(new object[]{"0","1","Z","X"}); logic.Width=65; logic.SelectedIndex=1;
            drivePin=B("Подать уровень",140);
            pinbar.Controls.AddRange(new Control[]{L("Физический вывод:"),pin,L("Внешний драйвер:"),logic,drivePin,L("Z = отключить; X = неизвестно")});
            var adcbar=Flow(); chipLayout.Controls.Add(adcbar,0,1); adcChannel.DropDownStyle=ComboBoxStyle.DropDownList; adcChannel.Width=150;
            adcChannel.Items.AddRange(new object[]{"0 PA2 / pin 3","1 PA1 / pin 1","2 PC4 / pin 7","5 PD5 / pin 8","6 PD6 / pin 1","7 PD4 / pin 8"});
            adcChannel.SelectedIndex=0; adcValue.Minimum=0;adcValue.Maximum=1023;adcValue.Value=512;adcValue.Width=80;
            setAdc=B("Задать ADC",120); adcbar.Controls.AddRange(new Control[]{L("Канал ADC:"),adcChannel,L("Код 0–1023:"),adcValue,setAdc,L("Ввод кода, не электрическое напряжение")});
            chipLayout.Controls.Add(diagram,0,2);
            var wLayout=Layout(2); waveTab.Controls.Add(wLayout); var wBar=Flow(); wLayout.Controls.Add(wBar,0,0);
            refreshTrace=B("Обновить VCD",140);
            traceFrom.Maximum=traceTo.Maximum=1000000000000M; traceTo.Value=1; traceFrom.Width=100; traceTo.Width=100;
            var entire=B("Весь интервал",120);
            wBar.Controls.AddRange(new Control[]{refreshTrace,L("Тики от"),traceFrom,L("до"),traceTo,entire,note});
            note.AutoSize=true;
            traceFrom.ValueChanged+=delegate{UpdateWave();};traceTo.ValueChanged+=delegate{UpdateWave();};
            entire.Click+=delegate{if(waveform.Trace!=null){traceFrom.Value=0;traceTo.Value=traceTo.Maximum;UpdateWave();}};
            var wSplit=new SplitContainer{Dock=DockStyle.Fill,Size=new Size(1000,450),SplitterDistance=310,Panel1MinSize=180,Panel2MinSize=300};
            wLayout.Controls.Add(wSplit,0,1); signals.Dock=DockStyle.Fill;signals.CheckOnClick=true;signals.HorizontalScrollbar=true;wSplit.Panel1.Controls.Add(signals);wSplit.Panel2.Controls.Add(waveform);
            signals.ItemCheck+=delegate(object sender,ItemCheckEventArgs e){if(e.NewValue==CheckState.Checked&&e.CurrentValue!=CheckState.Checked&&signals.CheckedItems.Count>=6)e.NewValue=CheckState.Unchecked;if(IsHandleCreated)BeginInvoke((MethodInvoker)UpdateWave);};
            SetupText(uart);uartTab.Controls.Add(uart);
            var labTab=new TabPage("Лаборатория");
            tabs.TabPages.Add(labTab);
            
            labTab.Controls.Add(canvas);
            var toolbar=Flow();toolbar.Dock=DockStyle.Top;toolbar.Height=43;labTab.Controls.Add(toolbar);toolbar.BringToFront();
            var save=B("Сохранить",110);var open=B("Открыть стенд",140);
            var palette=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=130};palette.Items.AddRange(new object[]{"Термодатчик","Потенциометр","Светодиод","Кнопка","DC двигатель","PWM / GPIO","Датчик расстояния"});palette.SelectedIndex=2;
            var addPart=B("Добавить",95);
            toolbar.Controls.AddRange(new Control[]{save,open,palette,addPart,L("Монтаж: закройте сессию.")});
            addPart.Click+=delegate{canvas.AddPart(new[]{"temperature","pot","led","button","motor","meter","distance"}[palette.SelectedIndex]);};
            canvas.Input=async delegate(Dictionary<string,object> request){await QueueInput(request);};
            save.Click+=delegate{try{using(var d=new SaveFileDialog{Filter="Стенд JSON|*.json",DefaultExt="json"})if(d.ShowDialog(this)==DialogResult.OK)canvas.SaveLayout(d.FileName);}catch(Exception ex){Error(ex);}};
            open.Click+=delegate{try{using(var d=new OpenFileDialog{Filter="Стенд JSON|*.json"})if(d.ShowDialog(this)==DialogResult.OK)canvas.LoadLayout(d.FileName);}catch(Exception ex){Error(ex);}};
            var robotTab=new TabPage("ThermoBot / полигон");
            tabs.TabPages.Add(robotTab);
            var robotLayout=Layout(3);robotTab.Controls.Add(robotLayout);
            var robotBar=Flow();robotLayout.Controls.Add(robotBar,0,0);
            robotBar.Controls.AddRange(new Control[]{robotEnabled,robotObstacles,L("Тиков / модельную секунду:"),robotRate,L("100 000 — ускоренный тест")});
            robotLayout.Controls.Add(L("PC1 / pin 5: левый; PC4 / pin 7: правый; ADC0 / pin 3: температура; ADC1 / pin 1: расстояние"),0,1);
            robotLayout.Controls.Add(robotView,0,2);
            var labTimer=new System.Windows.Forms.Timer{Interval=100};
            labTimer.Tick+=delegate{canvas.UpdateState(session!=null&&(!busy||running),session==null?null:diagram.Levels,diagram.Driven,session!=null);open.Enabled=addPart.Enabled=session==null;};
            labTimer.Start();FormClosed+=delegate{labTimer.Stop();labTimer.Dispose();};

            load.Click+=async delegate{await LoadFirmware();};
            step.Click+=async delegate{await Action(LiveSession.Request("step"),true);};
            play.Click+=async delegate{await Continue();};
            pause.Click+=delegate{pauseRequested=true;};
            closeSession.Click+=delegate{EndSession();};
            addBp.Click+=async delegate{try{await Action(LiveSession.Request("break","address",Address(bpAddress.Text),"enabled",true),true);}catch(Exception ex){Error(ex);}};
            removeBp.Click+=async delegate{try{await Action(LiveSession.Request("break","address",Address(bpAddress.Text),"enabled",false),true);}catch(Exception ex){Error(ex);}};
            readMemory.Click+=async delegate{await ReadMemory();};
            writeMemory.Click+=async delegate{await WriteMemory();};
            readPeriph.Click+=async delegate{await ReadPeripheral();};
            drivePin.Click+=async delegate{int p=ChipDiagram.Pins[pin.SelectedIndex];string v=logic.Text.ToLowerInvariant();await QueueInput(LiveSession.Request("pin","pin",p,"value",v));};
            setAdc.Click+=async delegate{int c=int.Parse(adcChannel.Text.Substring(0,1));await QueueInput(LiveSession.Request("adc","channel",c,"value",(int)adcValue.Value));};
            refreshTrace.Click+=delegate{try{Trace();}catch(Exception ex){Error(ex);}};
            output.Click+=delegate{if(session!=null) Process.Start(new ProcessStartInfo("explorer.exe",Runner.Quote(session.DirectoryPath)){UseShellExecute=false});};
            FormClosing+=delegate(object sender,FormClosingEventArgs e){if(busy){pauseRequested=true;e.Cancel=true;status.Text="Ожидаю завершения текущего запроса; затем закройте окно.";}else EndSession();};
            ControlsState();
        }

        static DataGridView Grid(params string[] names)
        {
            var g=new DataGridView{Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,BackgroundColor=Color.White,BorderStyle=BorderStyle.None,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,Font=new Font("Consolas",10F),SelectionMode=DataGridViewSelectionMode.FullRowSelect,MultiSelect=false};
            for(int i=0;i<names.Length;i++)g.Columns.Add("c"+i,names[i]);return g;
        }
        static Button B(string text,int width){return new Button{Text=text,Width=width,Height=30,FlatStyle=FlatStyle.Standard,Margin=new Padding(3,3,3,3)};}
        static Label L(string text){return new Label{Text=text,AutoSize=true,Margin=new Padding(5,8,5,0)};}
        static FlowLayoutPanel Flow(){return new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false,AutoScroll=true};}
        static TableLayoutPanel Layout(int rows){var l=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=rows,ColumnCount=1};for(int i=0;i<rows-1;i++)l.RowStyles.Add(new RowStyle(SizeType.Absolute,43));l.RowStyles.Add(new RowStyle(SizeType.Percent,100));return l;}
        static void SetupText(RichTextBox t){t.Dock=DockStyle.Fill;t.ReadOnly=true;t.WordWrap=false;t.Font=new Font("Consolas",10);t.BackColor=Color.White;}
        internal static ulong Address(string text){text=text.Trim();if(text.StartsWith("0x",StringComparison.OrdinalIgnoreCase))text=text.Substring(2);return ulong.Parse(text,NumberStyles.HexNumber,CultureInfo.InvariantCulture);}
        void ControlsState()
        {
            bool ready=session!=null, idle=ready&&!busy, active=idle&&!session.Terminal;
            robotEnabled.Enabled=robotRate.Enabled=robotObstacles.Enabled=!ready&&!busy;
            load.Enabled=!busy;path.Enabled=!busy;step.Enabled=play.Enabled=active;pause.Enabled=running;
            closeSession.Enabled=idle;addBp.Enabled=removeBp.Enabled=readMemory.Enabled=writeMemory.Enabled=readPeriph.Enabled=idle;
            drivePin.Enabled=setAdc.Enabled=idle||running;refreshTrace.Enabled=idle;output.Enabled=ready;
        }
        void Error(Exception e){status.Text="Ошибка: "+e.Message;}
        void EndSession(){if(robotLog!=null){robotLog.Dispose();robotLog=null;}if(session!=null){session.Dispose();session=null;}canvas.ResetModels();robotView.World.Reset();robotLeft=robotRight=null;robotTicks=0;sentTemp=sentDistance=-1;robotView.Invalidate();prior.Clear();inputs.Clear();ControlsState();status.Text="Сессия закрыта. VCD сохранён в папке эксперимента.";}
        async Task LoadFirmware()
        {
            if(busy)return;string image=path.Text.Trim();EndSession();busy=true;ControlsState();status.Text="Загрузка…";
            try
            {
                session=await Task.Run(()=>new LiveSession(image,Runner.OutputRoot));
                diagram.Driven.Clear();diagram.Levels=null;prior.Clear();regs.Rows.Clear();code.Rows.Clear();memory.Clear();mmio.Rows.Clear();
                robotView.World.Configure(robotObstacles.Checked);
                if(robotEnabled.Checked){robotLog=new StreamWriter(Path.Combine(session.DirectoryPath,"robot.csv"),false,Encoding.UTF8);robotLog.AutoFlush=true;robotLog.WriteLine("ticks,seconds,x_mm,y_mm,heading_rad,left_duty,right_duty,temp_c,distance_mm,contact");}
                ShowState();await RobotInputs();await Disassembly();Trace();
            }
            catch(Exception ex){Error(ex);}
            finally{busy=false;ControlsState();}
        }
        async Task Action(Dictionary<string,object> request,bool disassemble)
        {
            if(session==null||busy)return;busy=true;ControlsState();
            try{await Task.Run(()=>session.Send(request));RecordInput(request);ShowState();await RobotInputs();if(disassemble)await Disassembly();}
            catch(Exception ex){Error(ex);}
            finally{busy=false;ControlsState();}
        }
        void RecordInput(Dictionary<string,object> r)
        { if((string)r["op"]=="pin"){diagram.Driven[Convert.ToInt32(r["pin"])]=(string)r["value"];diagram.Invalidate();} }
        async Task QueueInput(Dictionary<string,object> r)
        {if(robotEnabled.Checked&&RobotReserved(r)){status.Text="Выводы полигона зарезервированы; отключите его перед загрузкой.";return;}if(running){if(inputs.Count<128)inputs.Enqueue(r);else status.Text="Очередь входов заполнена.";}else await Action(r,false);}
        async Task Continue()
        {
            if(session==null||busy||session.Terminal)return;busy=true;running=true;pauseRequested=false;ControlsState();
            ulong remaining=(ulong)budget.Value;
            try
            {
                while(remaining>0&&!pauseRequested&&!session.Terminal)
                {
                    while(inputs.Count>0){var r=inputs.Dequeue();await Task.Run(()=>session.Send(r));RecordInput(r);ObserveLab(session.State);}
                    ulong before=LiveSession.U64(session.State,"instructions"), chunk=Math.Min(remaining,1000UL);
                    await Task.Run(()=>session.Send(LiveSession.Request("run","count",chunk)));
                    ulong executed=LiveSession.U64(session.State,"instructions")-before;
                    remaining-=Math.Min(remaining,executed);
                    ShowState();await RobotInputs();
                    if(session.Reason!="InstructionLimit"||executed==0)break;
                    await Task.Delay(12);
                }
                while(inputs.Count>0){var r=inputs.Dequeue();await Task.Run(()=>session.Send(r));RecordInput(r);ObserveLab(session.State);}
                ShowState();await Disassembly();
                if(pauseRequested)status.Text+="  |  Пауза";
                else if(remaining==0)status.Text+="  |  Лимит достигнут";
            }
            catch(Exception ex){Error(ex);inputs.Clear();}
            finally{running=false;busy=false;ControlsState();}
        }
        HashSet<ulong> Breaks(){return new HashSet<ulong>(((object[])session.State["breakpoints"]).Select(x=>Convert.ToUInt64(x)));}
        void ObserveLab(Dictionary<string,object> s)
        {
            object stats;s.TryGetValue("gpio_stats",out stats);
            canvas.Observe(LiveSession.U64(s,"ticks"),(Dictionary<string,object>)s["pins"],stats as Dictionary<string,object>);
            if(!robotEnabled.Checked||stats==null)return;
            var all=(Dictionary<string,object>)stats;
            object l,r;if(!all.TryGetValue("PC1",out l)||!all.TryGetValue("PC4",out r))return;
            var left=GpioMeasurement.Read((Dictionary<string,object>)l);
            var right=GpioMeasurement.Read((Dictionary<string,object>)r);
            ulong now=LiveSession.U64(s,"ticks");
            double dl,dr;
            if(now>robotTicks&&RobotWorld.Duty(robotLeft,left,out dl)&&RobotWorld.Duty(robotRight,right,out dr))
                {robotView.World.Advance((double)(now-robotTicks)/(double)robotRate.Value,dl,dr);var w=robotView.World;if(robotLog!=null)robotLog.WriteLine(string.Format(CultureInfo.InvariantCulture,"{0},{1:R},{2:R},{3:R},{4:R},{5:R},{6:R},{7:R},{8:R},{9}",now,w.Seconds,w.X,w.Y,w.Heading,w.Left,w.Right,w.Temperature,w.Distance,w.Contact?1:0));}
            robotLeft=left;robotRight=right;robotTicks=now;robotView.Invalidate();
        }
        static bool RobotReserved(Dictionary<string,object> r)
        {
            string op=(string)r["op"];
            if(op=="adc"){int c=Convert.ToInt32(r["channel"]);return c==0||c==1||c==2||c==6;}
            if(op=="pin"){int p=Convert.ToInt32(r["pin"]);return p==1||p==3||p==5||p==7;}
            return false;
        }
        async Task RobotInputs()
        {
            if(!robotEnabled.Checked||session==null||session.Terminal)return;
            int t=robotView.World.TemperatureCode,d=robotView.World.DistanceCode;
            if(t!=sentTemp){await Task.Run(()=>session.Send(LiveSession.Request("adc","channel",0,"value",t)));sentTemp=t;}
            if(d!=sentDistance){await Task.Run(()=>session.Send(LiveSession.Request("adc","channel",1,"value",d)));sentDistance=d;}
        }
        void ShowState()
        {
            var s=session.State;var cpu=session.Cpu;
            status.Text=string.Format("PC 0x{0:X8}  |  {1}  |  инструкций {2:N0}  |  тиков {3:N0}  |  выход {4}",session.PC,session.Reason,LiveSession.U64(s,"instructions"),LiveSession.U64(s,"ticks"),s["exit_code"]??"—");
            var values=new List<Register>{new Register{Name="PC",Value=session.PC,Bits=32}};
            foreach(var o in (object[])cpu["registers"]){var r=(Dictionary<string,object>)o;values.Add(new Register{Name=LiveSession.Str(r,"name"),Value=LiveSession.U64(r,"value"),Bits=Convert.ToInt32(r["bits"])});}
            bool rebuild=regs.Rows.Count!=values.Count;if(rebuild)regs.Rows.Clear();
            for(int i=0;i<values.Count;i++)
            {
                var r=values[i];if(rebuild)regs.Rows.Add(r.Name,r.Hex,r.Value);
                else{regs.Rows[i].Cells[0].Value=r.Name;regs.Rows[i].Cells[1].Value=r.Hex;regs.Rows[i].Cells[2].Value=r.Value;}
                ulong previous;regs.Rows[i].DefaultCellStyle.BackColor=prior.TryGetValue(r.Name,out previous)&&previous!=r.Value?Color.FromArgb(255,234,167):Color.White;prior[r.Name]=r.Value;
            }
            diagram.Levels=(Dictionary<string,object>)s["pins"];ObserveLab(s);diagram.Invalidate();
            byte[] bytes=LiveSession.Unhex(LiveSession.Str(s,"uart_hex"));uart.Text="UART: "+s["uart_total"]+" байт (последние 4096)\n\n"+Encoding.UTF8.GetString(bytes)+"\n\nHEX: "+BitConverter.ToString(bytes).Replace("-"," ");
        }
        async Task Disassembly()
        {
            ulong address=session.PC, end= address<0x4000?0x4000UL: address>=0x08000000&&address<0x08004000?0x08004000UL: address>=0x20000000&&address<0x20000800?0x20000800UL:address;
            code.Rows.Clear();if(end<=address)return;
            byte[] b=await Task.Run(()=>session.Memory(address,(int)Math.Min(64UL,end-address)));
            var bp=Breaks();int rows=0;
            for(int i=0;i+1<b.Length&&rows<20;rows++)
            {
                int size=RvDecode.Size(b,i);if(i+size>b.Length)break;
                int idx=code.Rows.Add("0x"+(address+(ulong)i).ToString("X8"),BitConverter.ToString(b,i,size).Replace("-"," "),RvDecode.Decode(b,i,address+(ulong)i),bp.Contains(address+(ulong)i)?"●":"");
                if(i==0)code.Rows[idx].DefaultCellStyle.BackColor=Color.FromArgb(205,232,254);i+=size;
            }
        }
        async Task ReadMemory()
        {
            if(session==null||busy)return;busy=true;ControlsState();
            try
            {
                ulong a=Address(memoryAddress.Text);int n=(int)memLength.Value;byte[] b=await Task.Run(()=>session.Memory(a,n));var sb=new StringBuilder();
                for(int i=0;i<b.Length;i+=16)
                {
                    int m=Math.Min(16,b.Length-i);string hex=BitConverter.ToString(b,i,m).Replace("-"," ").PadRight(47);
                    string ascii=new string(b.Skip(i).Take(m).Select(x=>x>=32&&x<127?(char)x:'.').ToArray());
                    sb.AppendFormat("{0:X8}  {1}  |{2}|\n",a+(ulong)i,hex,ascii);
                }
                memory.Text=sb.ToString();
            }
            catch(Exception ex){Error(ex);}
            finally{busy=false;ControlsState();}
        }
        async Task WriteMemory()
        {
            try{ulong a=Address(memoryAddress.Text);string hex=string.Concat(writeHex.Text.Where(c=>!char.IsWhiteSpace(c)));LiveSession.Unhex(hex);await Action(LiveSession.Request("write","address",a,"hex",hex),false);await ReadMemory();}
            catch(Exception ex){Error(ex);}
        }
        async Task ReadPeripheral()
        {
            if(session==null||busy)return;busy=true;ControlsState();
            try
            {
                var group=(PeripheralGroup)periph.SelectedItem;var addr=group.Offsets.Select(o=>group.Base+(ulong)o).ToArray();
                var data=(object[])await Task.Run(()=>session.Send(LiveSession.Request("words","addresses",addr)));mmio.Rows.Clear();
                for(int i=0;i<data.Length;i++)
                {
                    var row=(Dictionary<string,object>)data[i];object value;
                    mmio.Rows.Add(group.Registers[i],"0x"+addr[i].ToString("X8"),row.TryGetValue("value",out value)?"0x"+Convert.ToUInt64(value).ToString("X8"):"Недоступно");
                }
            }
            catch(Exception ex){Error(ex);}
            finally{busy=false;ControlsState();}
        }
        void Trace()
        {
            if(session==null)return;var t=Vcd.Read(session.TracePath);if(!t.Truncated)t.End=Math.Max(t.End,LiveSession.U64(session.State,"ticks"));
            var previously=new HashSet<string>(signals.CheckedItems.Cast<Signal>().Select(x=>x.Name));
            waveform.Trace=t;signals.Items.Clear();
            var ordered=t.Signals.Where(s=>s.Name.Contains(".gpioa.")||s.Name.Contains(".gpioc.")||s.Name.Contains(".gpiod.")).OrderByDescending(s=>s.Changes.Count>1).ThenBy(s=>s.Name).ToList();
            for(int i=0;i<ordered.Count;i++)signals.Items.Add(ordered[i],previously.Count>0?previously.Contains(ordered[i].Name):i<4);
            note.Text=t.Truncated?"Первые 250 000 записей":t.End+" тиков · Z/X — отдельно";
            traceFrom.Value=0;traceFrom.Maximum=traceTo.Maximum=Math.Max(1M,(decimal)t.End);traceTo.Value=traceTo.Maximum;
            UpdateWave();
        }
        void UpdateWave()
        {if(waveform.Trace==null)return;waveform.From=(ulong)traceFrom.Value;waveform.To=(ulong)traceTo.Value;waveform.Selected=signals.CheckedItems.Cast<Signal>().Take(6).ToList();waveform.Invalidate();}
        static PeripheralGroup[] Peripherals()
        {
            var groups=new List<PeripheralGroup>();
            foreach(var g in new[]{new {n="GPIOA",a=0x40010800UL},new {n="GPIOC",a=0x40011000UL},new {n="GPIOD",a=0x40011400UL}})
                groups.Add(new PeripheralGroup(g.n,g.a,new[]{"CFGLR","CFGHR","INDR","OUTDR","LCKR"},new[]{0,4,8,12,24}));
            groups.Add(new PeripheralGroup("RCC",0x40021000,new[]{"CTLR","CFGR0","INTR","APB2PRSTR","APB1PRSTR","AHBPCENR","APB2PCENR","APB1PCENR","RSTSCKR"},new[]{0,4,8,12,16,20,24,28,36}));
            groups.Add(new PeripheralGroup("ADC",0x40012400,new[]{"STATR","CTLR1","CTLR2","SAMPTR2","RSQR1","RSQR2","RSQR3"},new[]{0,4,8,16,44,48,52}));
            groups.Add(new PeripheralGroup("SPI1",0x40013000,new[]{"CTLR1","CTLR2","STATR"},new[]{0,4,8}));
            groups.Add(new PeripheralGroup("I2C1",0x40005400,new[]{"CTLR1","CTLR2","OADDR1","OADDR2","STAR1","STAR2","CKCFGR"},new[]{0,4,8,12,20,24,28}));
            groups.Add(new PeripheralGroup("USART1",0x40013800,new[]{"STATR","BRR","CTLR1","CTLR2","CTLR3","GPR"},new[]{0,8,12,16,20,24}));
            foreach(var g in new[]{new {n="TIM1",a=0x40012c00UL},new {n="TIM2",a=0x40000000UL}})
                groups.Add(new PeripheralGroup(g.n,g.a,new[]{"CTLR1","CTLR2","SMCFGR","DMAINTENR","INTFR","CHCTLR1","CHCTLR2","CCER","CNT","PSC","ATRLR","CH1CVR","CH2CVR","CH3CVR","CH4CVR"},new[]{0,4,8,12,16,24,28,32,36,40,44,52,56,60,64}));
            return groups.ToArray();
        }
    }
}
