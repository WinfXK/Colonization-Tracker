using System.Text;
using ColonizationTracker.Simulator;

namespace ColonizationTracker.Simulator;

/// <summary>
/// ED Journal 日志模拟器：向日志目录写入符合 ED 格式的伪造 Journal 文件，
/// 用于在无游戏环境下端到端调试 Colonization Tracker。
///
/// 用法:
///   ColonizationTracker.Simulator [--scenario full|catchup|loop] [--dir &lt;路径&gt;] [--speed &lt;毫秒&gt;]
/// 默认输出目录为应用默认日志路径（%USERPROFILE%\Saved Games\Frontier Developments\Elite Dangerous）。
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }
        var scenario = "full";
        var speedMs = 800;
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Saved Games", "Frontier Developments", "Elite Dangerous");
        var quiet = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--scenario" when i + 1 < args.Length: scenario = args[++i]; break;
                case "--speed" when i + 1 < args.Length: int.TryParse(args[++i], out speedMs); break;
                case "--dir" when i + 1 < args.Length: dir = args[++i]; break;
                case "--quiet": quiet = true; break;
                case "--help" or "-h":
                    PrintUsage();
                    return 0;
            }
        }

        if (scenario is not ("full" or "catchup" or "loop"))
        {
            Console.Error.WriteLine($"未知场景: {scenario}");
            PrintUsage();
            return 1;
        }

        Directory.CreateDirectory(dir);

        // 生成一份建站需求清单模板 CSV（与《模拟材料清单.txt》同格式，Tab 分隔）
        var templatePath = Path.Combine(dir, "需求清单模板.csv");
        File.WriteAllText(templatePath, BuildDemandTemplate(), Encoding.UTF8);
        if (!quiet)
            Console.WriteLine($"需求清单模板: {templatePath}（应用中：工程 → 站点 → 导入清单）");

        // 默认场景参数（Kereb 工程 / Kereb Prospect 站）
        const string system = "Kereb";
        const string station = "Kereb Prospect";

        IReadOnlyList<Step> steps = scenario switch
        {
            "catchup" => Scenarios.CatchUp(system, station),
            "loop" => Scenarios.LoopNoise(system, station),
            _ => Scenarios.Full(system, station),
        };

        if (!quiet)
        {
            Console.WriteLine($"== Colonization Tracker 日志模拟器 ==");
            Console.WriteLine($"场景: {scenario}   输出目录: {dir}");
            Console.WriteLine($"步数: {steps.Count}   写入间隔: {speedMs}ms");
            if (scenario == "full")
            {
                Console.WriteLine();
                Console.WriteLine("配合验证的工程数据（请在应用中创建工程「Kereb」→ 站点「Kereb Prospect / Kereb」）：");
                Console.WriteLine("  Steel 500 | Titanium 200 | Aluminium 300 | Water 100 | CMM Composite 500");
                Console.WriteLine("预期结果:");
                Console.WriteLine("  库存池: Steel 450, Titanium 200, Aluminium 220, Water 100");
                Console.WriteLine("  已提交: Steel 250/500, CMM Composite 50/500, Aluminium 80/300");
                Console.WriteLine("  非目标站卖出 steel 100 → 忽略并警告; gold 买入 → 过滤忽略");
                Console.WriteLine();
            }
            Console.WriteLine("开始写入…");
        }

        WriteSteps(dir, steps, speedMs, scenario);

        if (!quiet)
            Console.WriteLine("完成。日志文件已写入: " + dir);
        return 0;
    }

    private static void WriteSteps(string dir, IReadOnlyList<Step> steps, int speedMs, string scenario)
    {
        var seq = 1;
        var stream = OpenNextFile(dir, ref seq);
        try
        {
            var lineNo = 0;
            foreach (var step in steps)
            {
                lineNo++;
                WriteLine(stream, step.Json);
                Console.WriteLine($"  [{lineNo:00}] {Brief(step.Json)}");

                if (step.Rotate)
                {
                    // 模拟游戏午夜轮转：关闭当前文件，创建新序号文件
                    stream.Dispose();
                    stream = OpenNextFile(dir, ref seq);
                    if (!scenario.Equals("catchup", StringComparison.Ordinal)) Thread.Sleep(300);
                }
                else
                {
                    Thread.Sleep(Math.Max(20, speedMs));
                }
            }
        }
        finally
        {
            stream.Dispose();
        }
    }

    private static FileStream OpenNextFile(string dir, ref int seq)
    {
        var stamp = DateTime.UtcNow.ToString("yyMMddHHmmss");
        var name = Path.Combine(dir, $"Journal.{stamp}.{seq:00}.log");
        return new FileStream(name, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
    }

    private static void WriteLine(FileStream stream, string line)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    private static string Brief(string json)
    {
        var ev = json[(json.IndexOf("\"event\"", StringComparison.Ordinal) + 9)..];
        var end = ev.IndexOf('"');
        var name = ev[..end];
        return name switch
        {
            "Docked" => $"{name} {json[json.IndexOf("StationName\"", StringComparison.Ordinal)..].Split('"')[2]} / {json[json.IndexOf("StarSystem\"", StringComparison.Ordinal)..].Split('"')[2]}",
            "FSDJump" => $"{name} → {json[json.IndexOf("StarSystem\"", StringComparison.Ordinal)..].Split('"')[2]}",
            "MarketBuy" or "MarketSell" => $"{name} {json[json.IndexOf("Type_Localised\"", StringComparison.Ordinal)..].Split('"')[2]} ×{json[json.IndexOf("\"Count\"", StringComparison.Ordinal)..].Split(',')[0].Split(':')[1].Trim()}",
            _ => name,
        };
    }

    /// <summary>典型的殖民地建设需求（19 种材料，与用户提供的《模拟材料清单》一致）。</summary>
    private static string BuildDemandTemplate()
    {
        var sb = new StringBuilder();
        sb.AppendLine("商品\t需要");
        var materials = new (string Name, long Count)[]
        {
            ("Steel", 19436),
            ("CMM Composite", 14241),
            ("Aluminium", 12555),
            ("Titanium", 11660),
            ("Liquid oxygen", 4976),
            ("Water", 2209),
            ("Ceramic Composites", 1327),
            ("Polymers", 1166),
            ("Insulating Membrane", 824),
            ("Copper", 764),
            ("Superconductors", 342),
            ("Food Cartridges", 242),
            ("Semiconductors", 221),
            ("Computer Components", 205),
            ("Fruit and Vegetables", 145),
            ("Water Purifiers", 105),
            ("Power Generators", 65),
            ("Medical Diagnostic Equipment", 25),
            ("Non-Lethal Weapons", 25),
        };
        foreach (var (name, count) in materials)
            sb.AppendLine($"{name}\t{count:N0}");
        return sb.ToString();
    }

    private static void PrintUsage()
    {
        Console.WriteLine("用法: ColonizationTracker.Simulator [--scenario full|catchup|loop] [--dir <路径>] [--speed <毫秒>] [--quiet]");
    }
}
