using LibreHardwareMonitor.Hardware;
using System.Diagnostics;
using System.Runtime.InteropServices;
record Reading(string Id, string Device, string Type, string Name, double Value)
{
    public string Unit => Type switch { "Temperature" => "°C", "Power" => "W", "Voltage" => "V", "Current" => "A", "Clock" => "MHz", "Fan" => "RPM", "Load" or "Control" or "Level" or "Humidity" => "%", "Data" => "GB", "SmallData" => "MB", "Throughput" => "B/s", "Flow" => "L/h", "Energy" => "mWh", "Frequency" => "Hz", "TimeSpan" => "s", "Noise" => "dBA", "Conductivity" => "µS/cm", _ => "" };
}
record Frame(Sample Now, Reading[] Sensors, string[] Devices, string[] Processes, double RamUsed, string Notes);
class Hardware : IDisposable
{
    readonly Computer computer = new();
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly List<string> notes = [];
    Dictionary<int, double> previous = [];
    double last;
    [StructLayout(LayoutKind.Sequential)]
    struct Memory
    {
        public uint Length, Load; public ulong Total, Available, Page, FreePage, Virtual, FreeVirtual, Extended;
    }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Memory m);
    public void Open()
    {
        computer.Open();
        void Enable(string group, Action set)
        {
            try
            {
                set();
            }
            catch (Exception e) { notes.Add(group + " unavailable (" + e.GetType().Name + ")"); }
        }
        Enable("CPU", () => computer.IsCpuEnabled = true);
        Enable("Graphics", () => computer.IsGpuEnabled = true);
        Enable("Storage", () => computer.IsStorageEnabled = true);
        Enable("Memory", () => computer.IsMemoryEnabled = true);
        Enable("Battery", () => computer.IsBatteryEnabled = true);
        Enable("Board", () => computer.IsMotherboardEnabled = true);
        Enable("Network", () => computer.IsNetworkEnabled = true);
        Enable("Controller", () => computer.IsControllerEnabled = true);
        Enable("Power", () => computer.IsPowerMonitorEnabled = true);
        Enable("PSU", () => computer.IsPsuEnabled = true);
    }
    string[] Top(double time)
    {
        var next = new Dictionary<int, double>();
        var rows = new List<(string name, double cpu)>();
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                try
                {
                    if (p.Id == 0)
                        continue;
                    double cpu = p.TotalProcessorTime.TotalSeconds;
                    if (previous.TryGetValue(p.Id, out var old) && cpu > old && time > last)
                    {
                        double usage = 100 * (cpu - old) / (time - last) / Environment.ProcessorCount;
                        if (usage <= 101)
                            rows.Add((p.ProcessName, usage));
                    }
                    next[p.Id] = cpu;
                }
                catch { }
            }
        previous = next;
        last = time;
        return rows.OrderByDescending(r => r.cpu).Take(5).Select(r => $"{r.name}  {r.cpu:0.0}%").ToArray();
    }
    readonly string?[] selected = new string?[3];
    public Frame Read()
    {
        List<Reading> all = [];
        var errors = notes.ToList();
        var devices = new List<(string id, string name, string kind, List<Reading> rows)>();
        void Visit(IHardware h, List<Reading> list)
        {
            try
            {
                h.Update();
                foreach (var s in h.Sensors)
                {
                    var r = new Reading(s.Identifier.ToString(), h.Name, s.SensorType.ToString(), s.Name, s.Value ?? float.NaN);
                    list.Add(r);
                    all.Add(r);
                }
            }
            catch (Exception e) { errors.Add(h.Name + " " + e.GetType().Name); }
            foreach (var sub in h.SubHardware)
                Visit(sub, list);
        }
        foreach (var h in computer.Hardware.ToArray())
        {
            List<Reading> rows = [];
            Visit(h, rows);
            devices.Add((h.Identifier.ToString(), h.Name, h.HardwareType.ToString(), rows));
        }
        static double Pick(List<Reading> r, string type, params string[] aliases)
        {
            foreach (var a in aliases)
                foreach (var v in r)
                    if (v.Type == type && double.IsFinite(v.Value) && v.Name.Equals(a, StringComparison.OrdinalIgnoreCase) && (type != "Temperature" || v.Value is > 0 and < 150))
                        return v.Value;
            return double.NaN;
        }
        double[] temp = new double[3], load = new double[4], power = new double[3];
        string[] names = new string[3];
        double hot = double.NaN;
        for (int k = 0; k < 3; k++)
        {
            string[] aliases = k switch
            {
                0 => ["Core (Tctl/Tdie)", "CPU Package", "CPU Die (average)", "CPU Core", "Core Max", "Package", "Tctl/Tdie", "CPU"],
                1 => ["GPU Core", "GPU Temperature", "Core Temperature", "GPU"],
                _ => ["Composite Temperature", "Drive Temperature", "Temperature", "Assembly", "Temperature 1"]
            };
            double GetTemp(List<Reading> rows)
            {
                double t = Pick(rows, "Temperature", aliases);
                if (double.IsFinite(t) || k != 0)
                    return t;
                return rows.Where(v => v.Type == "Temperature" && v.Name.Contains("Core", StringComparison.OrdinalIgnoreCase) && v.Value is > 0 and < 150).Select(v => v.Value).DefaultIfEmpty(double.NaN).Max();
            }
            var chosen = devices.Where(d => k == 0 ? d.kind == "Cpu" : k == 1 ? d.kind.StartsWith("Gpu") : d.kind == "Storage")
              .OrderByDescending(d => double.IsFinite(GetTemp(d.rows))).ThenByDescending(d => d.id == selected[k])
              .ThenByDescending(d => d.kind == "GpuNvidia" || d.name.Contains("NVMe", StringComparison.OrdinalIgnoreCase) || d.name.Contains("SSD", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
            var rows = chosen.rows ?? [];
            selected[k] = chosen.id;
            names[k] = chosen.name ?? "Unavailable";
            temp[k] = GetTemp(rows);
            load[k] = k switch
            {
                0 => Pick(rows, "Load", "CPU Total", "Total CPU"),
                1 => Pick(rows, "Load", "GPU Core", "GPU Core Load", "GPU Load", "D3D 3D"),
                _ => Pick(rows, "Load", "Total Activity", "Drive Activity")
            };
            power[k] = k switch
            {
                0 => Pick(rows, "Power", "Package", "CPU Package", "CPU Package Power"),
                1 => Pick(rows, "Power", "GPU Package", "GPU Power", "Board Power", "GPU Board Power", "GPU Core"),
                _ => 0
            };
            if (k == 1)
                hot = Pick(rows, "Temperature", "GPU Hot Spot", "GPU Hotspot", "Hotspot Temperature");
        }
        Memory m = new()
        {
            Length = (uint)Marshal.SizeOf<Memory>()
        };
        double used = double.NaN;
        load[3] = double.NaN;
        if (GlobalMemoryStatusEx(ref m) && m.Total > 0)
        {
            used = (m.Total - m.Available) / 1073741824d;
            load[3] = 100d * (m.Total - m.Available) / m.Total;
        }
        if (!double.IsFinite(temp[0]))
            errors.Insert(0, "CPU temperature unavailable. Some CPUs require the PawnIO driver.");
        double time = clock.Elapsed.TotalSeconds;
        return new(new(time, temp, load, power, hot), all.OrderBy(r => r.Id).ToArray(), names, Top(time), used, string.Join("   ", errors.Distinct()));
    }
    public void Dispose()
    {
        try
        {
            computer.Close();
        }
        catch { }
    }
}
