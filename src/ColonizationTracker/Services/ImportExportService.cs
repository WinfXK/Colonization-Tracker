using System.IO;
using System.Text;
using System.Text.Json;
using ColonizationTracker.Data;
using ColonizationTracker.Journal;
using ColonizationTracker.Models;

namespace ColonizationTracker.Services;

/// <summary>CSV 需求清单解析导入 + 工程树 JSON 导出/导入。</summary>
public static class ImportExportService
{
    /// <summary>CSV 中的一行需求（站名为空时表示应用于调用方指定站点）。</summary>
    public sealed record CsvDemandRow(string? StationName, string? SystemName,
        string Commodity, string DisplayName, long Required);

    // ---------- CSV 解析 ----------

    /// <summary>
    /// 解析需求清单 CSV：支持 Tab/逗号分隔、表头（中文/英文关键字）、
    /// 千分位逗号、UTF-8 与 GB18030 编码回退。列：StationName,SystemName,Commodity,Required
    /// （站点列可省略，省略时行内 StationName 为 null）。
    /// </summary>
    public static List<CsvDemandRow> ParseDemandCsv(string path) =>
        ParseDemandCsvText(ReadTextWithFallback(path));

    /// <summary>粘贴文本导入：与文件导入同一套解析（Tab/逗号、表头关键字、编码仅限
    /// 输入文本本身）。文件导入内部也走此重载。</summary>
    public static List<CsvDemandRow> ParseDemandCsvText(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Trim('﻿', ' ', '\t'))
            .Where(l => l.Length > 0)
            .ToList();
        if (lines.Count == 0) return [];

        var rows = new List<CsvDemandRow>();
        var (delim, hasHeader, map) = DetectFormat(lines);

        foreach (var raw in hasHeader ? lines.Skip(1) : lines)
        {
            var cols = Split(raw, delim);
            if (cols.Length == 0) continue;

            string? station = null, system = null, commodity = null, required = null, display = null;
            foreach (var (colIdx, fieldName) in map)
            {
                if (colIdx >= cols.Length) continue;
                var v = cols[colIdx].Trim();
                switch (fieldName)
                {
                    case "station": station = v; break;
                    case "system": system = v; break;
                    case "commodity": commodity = v; display = v; break;
                    case "required": required = v; break;
                }
            }

            if (string.IsNullOrEmpty(commodity)) continue;
            var key = JournalParser.NormalizeKey(commodity!);
            if (key.Length == 0) continue;

            if (!TryParseCount(required, out var count)) continue;

            rows.Add(new CsvDemandRow(
                string.IsNullOrEmpty(station) ? null : station,
                string.IsNullOrEmpty(system) ? null : system,
                key,
                display ?? key,
                count));
        }
        return rows;
    }

    /// <summary>解析数量：允许千分位逗号/空格（如 "19,436"）。</summary>
    public static bool TryParseCount(string? text, out long count)
    {
        count = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var cleaned = new string(text.Where(c => !char.IsWhiteSpace(c) && c != ',').ToArray());
        return long.TryParse(cleaned, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out count) && count >= 0;
    }

    private static (char Delim, bool HasHeader, List<(int Col, string Field)> Map) DetectFormat(List<string> lines)
    {
        var first = lines[0];
        var tabCount = first.Count(c => c == '\t');
        var commaCount = first.Count(c => c == ',');
        var delim = tabCount > commaCount ? '\t' : ',';

        var headerCols = Split(first, delim);
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["station"] = "station", ["stationname"] = "station", ["站点"] = "station", ["站名"] = "station",
            ["system"] = "system", ["systemname"] = "system", ["星系"] = "system",
            ["commodity"] = "commodity", ["商品"] = "commodity", ["货物"] = "commodity", ["材料"] = "commodity",
            ["required"] = "required", ["need"] = "required", ["需要"] = "required", ["需求量"] = "required",
        };

        var map = new List<(int, string)>();
        var hasHeader = false;
        for (int i = 0; i < headerCols.Length; i++)
        {
            var c = headerCols[i].Trim();
            if (known.TryGetValue(c, out var field))
            {
                map.Add((i, field));
                hasHeader = true;
            }
            else if (long.TryParse(new string(c.Where(ch => !char.IsWhiteSpace(ch) && ch != ',').ToArray()),
                         out _) || i > 0)
            {
                // 第一行含数字且无法识别为表头 → 视为数据行
                if (!hasHeader && i == 0) break;
            }
        }

        if (!hasHeader)
        {
            // 无表头：按列数推断 4 列=站名,星系,商品,数量；3 列=站名,商品,数量；2 列=商品,数量
            var colCount = Split(first, delim).Length;
            map = colCount switch
            {
                4 => [(0, "station"), (1, "system"), (2, "commodity"), (3, "required")],
                3 => [(0, "station"), (1, "commodity"), (2, "required")],
                _ => [(0, "commodity"), (1, "required")],
            };
        }
        return (delim, hasHeader, map);
    }

    private static string[] Split(string line, char delim) => line.Split(delim);

    /// <summary>读取文本：UTF-8 严格解码，失败回退 GB18030（无 BOM 的中文 CSV）。</summary>
    public static string ReadTextWithFallback(string path)
    {
        var bytes = File.ReadAllBytes(path);
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding("GB18030").GetString(bytes);
        }
    }

    // ---------- CSV 导入落库 ----------

    /// <summary>
    /// 导入需求到工程：targetStationId 非空 → 全部应用于该站点；
    /// 否则按 StationName+SystemName 匹配已有站点，找不到则新建。
    /// 返回 (新建站点 ID 列表, 需求条数)，新建站点可用于 UI 自动勾选。
    /// </summary>
    public static (List<long> NewStationIds, int Demands) ImportDemands(DatabaseService db, long projectId,
        long? targetStationId, IEnumerable<CsvDemandRow> rows)
    {
        var repo = new ProjectRepository(db);
        var existing = repo.GetStations(projectId);
        var list = rows.ToList();

        var newStationIds = new List<long>();
        var demandCount = 0;
        foreach (var row in list)
        {
            long stationId;
            if (targetStationId is not null)
            {
                stationId = targetStationId.Value;
            }
            else
            {
                var name = row.StationName!;
                var system = row.SystemName ?? "";
                var hit = existing.FirstOrDefault(s =>
                    string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(s.SystemName, system, StringComparison.OrdinalIgnoreCase));
                if (hit is null)
                {
                    stationId = repo.AddStation(projectId, name, system);
                    existing.Add(new Station { Id = stationId, ProjectId = projectId, Name = name, SystemName = system });
                    newStationIds.Add(stationId);
                }
                else
                {
                    stationId = hit.Id;
                }
            }

            repo.UpsertDemand(stationId, row.Commodity, row.DisplayName, row.Required);
            demandCount++;
        }
        return (newStationIds, demandCount);
    }

    // ---------- JSON 导出/导入 ----------

    private sealed record JsonDemand(string Commodity, string DisplayName, long Required, long Submitted);
    private sealed record JsonStation(string Name, string System, string? Alias, string? Description,
        List<JsonDemand> Demands);
    private sealed record JsonProject(string Name, string? Deadline, List<JsonStation> Stations);
    private sealed record JsonDocument(int Version, List<JsonProject> Projects);

    /// <summary>导出全量工程树（不含库存池与界面状态）。</summary>
    public static string ExportJson(DatabaseService db)
    {
        var repo = new ProjectRepository(db);
        var projects = repo.GetProjects().Select(p =>
        {
            var stations = repo.GetStations(p.Id).Select(s =>
                new JsonStation(s.Name, s.SystemName, s.Alias, s.Description,
                    repo.GetDemands(s.Id).Select(d =>
                        new JsonDemand(d.Commodity, d.DisplayName, d.Required, d.Submitted)).ToList()))
                .ToList();
            return new JsonProject(p.Name, p.Deadline, stations);
        }).ToList();

        return JsonSerializer.Serialize(new JsonDocument(1, projects),
            new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>导入工程树：工程按名匹配（不存在则新建），站点按名+星系匹配，
    /// 需求 UPSERT 且进度取 max（重导入保留已提交进度）。返回统计。</summary>
    public static (int Projects, int Stations, int Demands) ImportJson(DatabaseService db, string json)
    {
        var doc = JsonSerializer.Deserialize<JsonDocument>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new FormatException("JSON 格式无效");
        if (doc.Version != 1) throw new FormatException($"不支持的导出版本: {doc.Version}");

        var repo = new ProjectRepository(db);
        int pCount = 0, sCount = 0, dCount = 0;

        foreach (var jp in doc.Projects ?? [])
        {
            var project = repo.GetProjects().FirstOrDefault(x =>
                string.Equals(x.Name, jp.Name, StringComparison.OrdinalIgnoreCase));
            if (project is null)
            {
                project = new Project { Id = repo.CreateProject(jp.Name, jp.Deadline), Name = jp.Name };
                pCount++;
            }
            else if (jp.Deadline is not null)
            {
                project.Deadline = jp.Deadline;
                repo.UpdateProject(project);
            }

            var stations = repo.GetStations(project.Id);
            foreach (var js in jp.Stations ?? [])
            {
                var station = stations.FirstOrDefault(x =>
                    string.Equals(x.Name, js.Name, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(x.SystemName, js.System, StringComparison.OrdinalIgnoreCase));
                if (station is null)
                {
                    station = new Station
                    {
                        Id = repo.AddStation(project.Id, js.Name, js.System, js.Alias, js.Description),
                    };
                    sCount++;
                }
                else if (js.Alias != station.Alias || js.Description != station.Description)
                {
                    station.Alias = js.Alias;
                    station.Description = js.Description;
                    repo.UpdateStation(station);
                }

                foreach (var jd in js.Demands ?? [])
                {
                    // 需求 UPSERT，进度取最大值
                    var key = JournalParser.NormalizeKey(jd.Commodity);
                    repo.UpsertDemand(station.Id, key, jd.DisplayName, jd.Required);
                    var existing = repo.GetDemands(station.Id).First(d => d.Commodity == key);
                    if (jd.Submitted > existing.Submitted)
                        repo.SetDemandSubmitted(existing.Id, jd.Submitted);
                    dCount++;
                }
            }
        }
        return (pCount, sCount, dCount);
    }
}
