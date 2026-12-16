#:sdk Microsoft.NET.Sdk.Web
#:package Microsoft.Data.Sqlite@*

using System.Globalization;
using System.Data;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Data.Sqlite;

var noBrowser = args.Any(a => a.Equals("--no-browser", StringComparison.OrdinalIgnoreCase));
var positionalArgs = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();

var dbPath = positionalArgs.Length > 0 && !string.IsNullOrWhiteSpace(positionalArgs[0])
    ? positionalArgs[0]
    : "./casualties.db";

var connString = $"Data Source={dbPath};Mode=ReadOnly";

var builder = WebApplication.CreateBuilder(positionalArgs);
var app = builder.Build();

app.MapGet("/", (HttpContext ctx) =>
{
    var filters = ParseFilters(ctx.Request.Query);
    var ranks = LoadLookup(connString, "Ranks", "name");
    var conscriptions = LoadLookup(connString, "Conscriptions", "name");
    var regions = LoadLookup(connString, "Regions", "name");
    var (totalCount, rows) = QueryCasualties(connString, filters);
    var html = RenderPage(dbPath, ranks, conscriptions, regions, filters, totalCount, rows);
    return Results.Content(html, "text/html; charset=utf-8");
});

var port = FindFreePort("127.0.0.1", startPort: 5000, maxAttempts: 100);
var url = $"http://127.0.0.1:{port}";

Console.WriteLine($"Открыта БД: {dbPath}");
Console.WriteLine($"Веб-интерфейс доступен по адресу: {url} (Ctrl+C для остановки)");

if (!noBrowser)
{
    _ = Task.Run(async () =>
    {
        await WaitForPortAsync("127.0.0.1", port, TimeSpan.FromSeconds(10));
        OpenBrowser(url);
    });
}

app.Run(url);

static int FindFreePort(string host, int startPort, int maxAttempts)
{
    var address = IPAddress.Parse(host);
    for (var candidate = startPort; candidate < startPort + maxAttempts; candidate++)
    {
        try
        {
            using var listener = new TcpListener(address, candidate);
            listener.Start();
            listener.Stop();
            return candidate;
        }
        catch (SocketException)
        {
            // Порт уже занят — пробуем следующий
        }
    }

    throw new InvalidOperationException($"Не удалось найти свободный порт в диапазоне {startPort}..{startPort + maxAttempts - 1}");
}

static async Task WaitForPortAsync(string host, int port, TimeSpan timeout)
{
    var deadline = DateTime.UtcNow + timeout;
    while (DateTime.UtcNow < deadline)
    {
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host, port);
            return;
        }
        catch
        {
            await Task.Delay(150);
        }
    }
}

static void OpenBrowser(string url)
{
    try
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = url,
            UseShellExecute = true
        });
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Не удалось открыть браузер автоматически: {ex.Message}");
        Console.WriteLine($"Откройте вручную: {url}");
    }
}

static SqliteConnection OpenConn(string connString)
{
    var conn = new SqliteConnection(connString);
    conn.Open();
    conn.CreateFunction("LOWER", (string? s) => s?.ToLowerInvariant());

    var comparer = StringComparer.Create(new CultureInfo("uk-UA"), ignoreCase: true);
    conn.CreateCollation("ALPHA_CI", (a, b) => comparer.Compare(a, b));
    return conn;
}

static FilterParams ParseFilters(IQueryCollection q)
{
    string Str(string key) => q.TryGetValue(key, out var v) ? v.ToString().Trim() : "";

    static int? TryPosInt(string raw) =>
        int.TryParse(raw, out var n) && n > 0 ? n : null;

    static bool IsTrue(string raw) =>
        raw.Equals("1", StringComparison.OrdinalIgnoreCase) ||
        raw.Equals("true", StringComparison.OrdinalIgnoreCase);

    var page = TryPosInt(Str("page")) ?? 1;
    var pageSize = Math.Clamp(TryPosInt(Str("pageSize")) ?? 25, 10, 200);

    return new FilterParams(
        Query: Str("q"),
        RankId: TryPosInt(Str("rankId")),
        ConscriptionId: TryPosInt(Str("conscriptionId")),
        RegionDeathId: TryPosInt(Str("regionDeathId")),
        RegionLiveId: TryPosInt(Str("regionLiveId")),
        Sex: Str("sex"),
        WoundsOnly: IsTrue(Str("wounds")),
        DecreesOnly: IsTrue(Str("decrees")),
        DateFrom: Str("dateFrom"),
        DateTo: Str("dateTo"),
        BirthFrom: Str("birthFrom"),
        BirthTo: Str("birthTo"),
        Page: page,
        PageSize: pageSize
    );
}

static List<LookupItem> LoadLookup(string connString, string table, string nameCol)
{
    using var conn = OpenConn(connString);
    using var cmd = conn.CreateCommand();
    cmd.CommandText = $"SELECT id, {nameCol} FROM {table} ORDER BY {nameCol} COLLATE NOCASE";
    using var r = cmd.ExecuteReader();
    var list = new List<LookupItem>();
    while (r.Read())
    {
        list.Add(new LookupItem(r.GetInt32(0), r.GetString(1)));
    }
    return list;
}

static (string WhereSql, List<(string Name, object Value)> Params) BuildWhereClause(FilterParams f)
{
    var clauses = new List<string>();
    var parms = new List<(string Name, object Value)>();

    if (!string.IsNullOrWhiteSpace(f.Query))
    {
        clauses.Add("(LOWER(c.fullname) LIKE LOWER(@q) OR LOWER(COALESCE(c.alt_fullname, '')) LIKE LOWER(@q))");
        parms.Add(("@q", $"%{f.Query}%"));
    }

    if (f.RankId is int rankId)
    {
        clauses.Add("c.rank_id = @rankId");
        parms.Add(("@rankId", rankId));
    }

    if (f.ConscriptionId is int consId)
    {
        clauses.Add("c.conscription_id = @conscriptionId");
        parms.Add(("@conscriptionId", consId));
    }

    if (f.RegionDeathId is int regDeathId)
    {
        clauses.Add("c.region_of_death_id = @regionDeathId");
        parms.Add(("@regionDeathId", regDeathId));
    }

    if (f.RegionLiveId is int regLiveId)
    {
        clauses.Add("c.region_of_live_id = @regionLiveId");
        parms.Add(("@regionLiveId", regLiveId));
    }

    if (!string.IsNullOrWhiteSpace(f.Sex))
    {
        clauses.Add("c.sex = @sex");
        parms.Add(("@sex", f.Sex));
    }

    if (f.WoundsOnly)
        clauses.Add("COALESCE(c.is_died_from_wounds, 0) <> 0");

    if (f.DecreesOnly)
        clauses.Add("COALESCE(c.is_from_decrees, 0) <> 0");

    if (!string.IsNullOrWhiteSpace(f.DateFrom))
    {
        clauses.Add("COALESCE(c.death_at, c.date_of_death) >= @dateFrom");
        parms.Add(("@dateFrom", f.DateFrom));
    }

    if (!string.IsNullOrWhiteSpace(f.DateTo))
    {
        clauses.Add("COALESCE(c.death_at, c.date_of_death) <= @dateTo");
        parms.Add(("@dateTo", f.DateTo));
    }

    if (!string.IsNullOrWhiteSpace(f.BirthFrom))
    {
        clauses.Add("c.date_of_birth >= @birthFrom");
        parms.Add(("@birthFrom", f.BirthFrom));
    }

    if (!string.IsNullOrWhiteSpace(f.BirthTo))
    {
        clauses.Add("c.date_of_birth <= @birthTo");
        parms.Add(("@birthTo", f.BirthTo));
    }

    var whereSql = clauses.Count == 0 ? "" : " WHERE " + string.Join(" AND ", clauses);
    return (whereSql, parms);
}

static (int TotalCount, List<CasualtyRow> Rows) QueryCasualties(string connString, FilterParams f)
{
    using var conn = OpenConn(connString);
    var (whereSql, parms) = BuildWhereClause(f);

    int totalCount;
    using (var cmdCount = conn.CreateCommand())
    {
        cmdCount.CommandText = $"SELECT COUNT(*) FROM Casualties c{whereSql}";
        foreach (var (name, val) in parms)
            cmdCount.Parameters.AddWithValue(name, val);
        totalCount = Convert.ToInt32(cmdCount.ExecuteScalar());
    }

    var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)f.PageSize));
    var safePage = Math.Min(f.Page, totalPages);
    var offset = (safePage - 1) * f.PageSize;

    using var cmd = conn.CreateCommand();
    cmd.CommandText = $"""
        SELECT
            c.id,
            c.fullname,
            c.alt_fullname,
            r.name AS rank_name,
            cn.name AS conscription_name,
            c.age,
            c.sex,
            CAST(c.date_of_birth AS TEXT),
            CAST(c.date_of_death AS TEXT),
            CAST(c.death_at AS TEXT),
            rl.name AS region_live,
            rd.name AS region_death,
            rf.name AS region_funeral,
            c.is_died_from_wounds,
            c.is_from_decrees,
            GROUP_CONCAT(s.url, CHAR(10)) AS sources_concat
        FROM Casualties c
        LEFT JOIN Ranks r ON c.rank_id = r.id
        LEFT JOIN Conscriptions cn ON c.conscription_id = cn.id
        LEFT JOIN Regions rl ON c.region_of_live_id = rl.id
        LEFT JOIN Regions rd ON c.region_of_death_id = rd.id
        LEFT JOIN Regions rf ON c.region_of_funeral_id = rf.id
        LEFT JOIN CasualtiesSources cs ON cs.casualty_id = c.id
        LEFT JOIN Sources s ON cs.source_id = s.id
        {whereSql}
        GROUP BY c.id
        ORDER BY c.fullname COLLATE ALPHA_CI ASC, c.id DESC
        LIMIT @limit OFFSET @offset
        """;

    foreach (var (name, val) in parms)
        cmd.Parameters.AddWithValue(name, val);
    cmd.Parameters.AddWithValue("@limit", f.PageSize);
    cmd.Parameters.AddWithValue("@offset", offset);

    using var reader = cmd.ExecuteReader();
    var rows = new List<CasualtyRow>();
    while (reader.Read())
    {
        var srcRaw = reader.IsDBNull(15) ? null : reader.GetString(15);
        var sources = string.IsNullOrWhiteSpace(srcRaw)
            ? new List<string>()
            : srcRaw.Split('\n', StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();

        rows.Add(new CasualtyRow(
            Id: reader.GetInt32(0),
            Fullname: reader.GetString(1),
            AltFullname: reader.IsDBNull(2) ? null : reader.GetString(2),
            RankName: reader.IsDBNull(3) ? null : reader.GetString(3),
            ConscriptionName: reader.IsDBNull(4) ? null : reader.GetString(4),
            Age: reader.IsDBNull(5) ? null : reader.GetInt32(5),
            Sex: reader.IsDBNull(6) ? null : reader.GetString(6),
            DateOfBirth: reader.IsDBNull(7) ? null : reader.GetString(7),
            DateOfDeath: reader.IsDBNull(8) ? null : reader.GetString(8),
            DeathAt: reader.IsDBNull(9) ? null : reader.GetString(9),
            RegionLive: reader.IsDBNull(10) ? null : reader.GetString(10),
            RegionDeath: reader.IsDBNull(11) ? null : reader.GetString(11),
            RegionFuneral: reader.IsDBNull(12) ? null : reader.GetString(12),
            IsDiedFromWounds: ReadBool(reader, 13),
            IsFromDecrees: ReadBool(reader, 14),
            Sources: sources
        ));
    }

    return (totalCount, rows);
}

static bool ReadBool(SqliteDataReader r, int idx)
{
    if (r.IsDBNull(idx)) return false;
    return r.GetValue(idx) switch
    {
        bool b => b,
        long l => l != 0L,
        int i => i != 0,
        _ => false
    };
}

static string H(string? s) => WebUtility.HtmlEncode(s ?? "");

static string BuildPageUrl(FilterParams f, int targetPage)
{
    var parts = new List<string>();
    void Add(string k, string? v)
    {
        if (!string.IsNullOrWhiteSpace(v))
            parts.Add($"{k}={Uri.EscapeDataString(v)}");
    }

    Add("q", f.Query);
    if (f.RankId is int rId) Add("rankId", rId.ToString());
    if (f.ConscriptionId is int cId) Add("conscriptionId", cId.ToString());
    if (f.RegionDeathId is int rdId) Add("regionDeathId", rdId.ToString());
    if (f.RegionLiveId is int rlId) Add("regionLiveId", rlId.ToString());
    Add("sex", f.Sex);
    if (f.WoundsOnly) Add("wounds", "1");
    if (f.DecreesOnly) Add("decrees", "1");
    Add("dateFrom", f.DateFrom);
    Add("dateTo", f.DateTo);
    Add("birthFrom", f.BirthFrom);
    Add("birthTo", f.BirthTo);
    Add("pageSize", f.PageSize.ToString());
    Add("page", targetPage.ToString());

    return parts.Count == 0 ? "/" : "/?" + string.Join("&", parts);
}

static string RenderSelect(string name, string label, int? selectedId, List<LookupItem> items)
{
  var sb = new StringBuilder();
  sb.Append($"<label>{H(label)} <select name=\"{H(name)}\">");
  sb.Append("<option value=\"\">Все</option>");
  foreach (var it in items)
  {
    var sel = selectedId == it.Id ? " selected" : "";
    sb.Append($"<option value=\"{it.Id}\"{sel}>{H(it.Name)}</option>");
  }
  sb.Append("</select></label>");
  return sb.ToString();
}

static string ParseDate(string? value)
{
  if (string.IsNullOrWhiteSpace(value))
  {
    return string.Empty;
  }

  return DateTime.TryParse(value, out DateTime parsed)?parsed.ToLongDateString():string.Empty;
}

static string RenderPage(
    string dbPath,
    List<LookupItem> ranks,
    List<LookupItem> conscriptions,
    List<LookupItem> regions,
    FilterParams f,
    int totalCount,
    List<CasualtyRow> rows)
{
  var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)f.PageSize));
  var currentPage = Math.Min(f.Page, totalPages);

  var tbody = new StringBuilder();
  if (rows.Count == 0)
  {
    tbody.Append("<tr><td colspan=\"9\" style=\"text-align:center;padding:16px;\">Записей по текущим условиям не найдено.</td></tr>");
  }
  else
  {
    foreach (var r in rows)
    {
      var flagsList = new List<string>();
      if (r.IsDiedFromWounds) flagsList.Add("ранения");
      if (r.IsFromDecrees) flagsList.Add("указы");
      var flags = flagsList.Count == 0 ? "—" : string.Join(", ", flagsList);

      var ageSex = (r.Age, r.Sex) switch
      {
        (int a, { Length: > 0 } s) => $"{a} ({s})",
        (int a, _) => a.ToString(),
        (_, { Length: > 0 } s) => s,
        _ => "—"
      };

      var altHtml = !string.IsNullOrWhiteSpace(r.AltFullname)
          ? $"<br><small>альт.: {H(r.AltFullname)}</small>"
          : "";

      var srcHtml = r.Sources.Count == 0
          ? "—"
          : string.Join("&nbsp;", r.Sources.Select(u =>
            $"<a href=\"{H(u)}\" target=\"_blank\" rel=\"noopener noreferrer\">[{r.Sources.IndexOf(u) + 1}]</a>"));

      tbody.Append($"""
                <tr>
                    <td>{r.Id}</td>
                    <td><strong>{H(r.Fullname)}</strong>{altHtml}</td>
                    <td>{H(r.RankName ?? "—")}</td>
                    <td>{H(r.ConscriptionName ?? "—")}</td>
                    <td>{H(ageSex)}</td>
                    <td>{H(ParseDate(r.DateOfBirth))}</td>
                    <td>{H(ParseDate(r.DateOfDeath))}</td>
                    <td>{H(r.RegionLive)}</td>
                    <td>{H(r.RegionDeath)}</td>
                    <td>{H(flags)}</td>
                    <td>{srcHtml}</td>
                </tr>
                """);
    }
  }

  var pageSizes = new StringBuilder();
  foreach (var sz in new[] { 15, 25, 50, 100 })
  {
    var sel = f.PageSize == sz ? " selected" : "";
    pageSizes.Append($"<option value=\"{sz}\"{sel}>{sz}</option>");
  }

  var woundsChecked = f.WoundsOnly ? " checked" : "";
  var decreesChecked = f.DecreesOnly ? " checked" : "";
  var sexMSelected = f.Sex == "M" ? " selected" : "";
  var sexFSelected = f.Sex == "F" ? " selected" : "";

  var prevLink = currentPage > 1
      ? $"<a href=\"{H(BuildPageUrl(f, currentPage - 1))}\">← Назад</a>"
      : "";
  var nextLink = currentPage < totalPages
      ? $"<a href=\"{H(BuildPageUrl(f, currentPage + 1))}\">Вперёд →</a>"
      : "";

  return $$"""
        <!doctype html>
        <html lang="ru">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1">
          <title>Просмотр БД Casualties (C# Minimal API)</title>
          <style>
            body { font-family: system-ui, -apple-system, sans-serif; margin: 20px; color: #1f2937; }
            .filters { background: #f3f4f6; border-radius: 8px; margin-bottom: 16px; }
            .filters div { display: flex; flex-wrap: wrap; gap: 12px; align-items: end; padding: 4px; }
            .filters label { display: flex; flex-direction: column; font-size: 13px; gap: 4px; }
            input, select, button { padding: 6px 10px; border: 1px solid #cbd5e1; border-radius: 6px; background: #fff; }
            button { background: #2563eb; color: #fff; border: none; cursor: pointer; font-weight: 600; }
            a.reset { margin-left: 8px; font-size: 14px; }
            table { width: 100%; border-collapse: collapse; font-size: 14px; }
            td { border: 1px solid #e5e7eb; padding: 8px; text-align: left; vertical-align: middle; }
            th { text-align: center !important;vertical-align: middle;border: 1px solid #e5e7eb; }
            thead { position: sticky; top: 0;background-color: #e5e7eb; }
            .pager { display: flex; gap: 12px; align-items: center; margin-top: 16px; }
            .meta { margin-bottom: 12px; color: #4b5563; font-size: 14px; }
          </style>
        </head>
        <body>
          <h1>Поиск по базе данных потерь</h1>
          <div class="meta">БД: {{H(dbPath)}} | Найдено записей: {{totalCount}} | Страница {{currentPage}} из {{totalPages}}</div>
          <form method="get" action="/" class="filters">
            <div>
            <label>Поиск (ФИО / альт. ФИО)
              <input type="text" name="q" value="{{H(f.Query)}}" placeholder="Введите фрагмент...">
            </label>
            {{RenderSelect("rankId", "Звание", f.RankId, ranks)}}
            {{RenderSelect("conscriptionId", "Призыв", f.ConscriptionId, conscriptions)}}
            {{RenderSelect("regionDeathId", "Регион смерти", f.RegionDeathId, regions)}}
            {{RenderSelect("regionLiveId", "Регион проживания", f.RegionLiveId, regions)}}
            <label>Пол
              <select name="sex">
                <option value="">Все</option>
                <option value="M"{{sexMSelected}}>M</option>
                <option value="F"{{sexFSelected}}>F</option>
              </select>
            </label>
            </div>
            <div>
            <label>Дата рождения с
              <input type="date" name="birthFrom" value="{{H(f.BirthFrom)}}">
            </label>
            <label>Дата рождения по
              <input type="date" name="birthTo" value="{{H(f.BirthTo)}}">
            </label>
            <label>Дата смерти с
              <input type="date" name="dateFrom" value="{{H(f.DateFrom)}}">
            </label>
            <label>Дата смерти по
              <input type="date" name="dateTo" value="{{H(f.DateTo)}}">
            </label>
            <label style="flex-direction:row;align-items:center;gap:6px;">
              <input type="checkbox" name="wounds" value="1"{{woundsChecked}}> От ран
            </label>
            <label style="flex-direction:row;align-items:center;gap:6px;">
              <input type="checkbox" name="decrees" value="1"{{decreesChecked}}> Из указов
            </label>
            <label>На странице
              <select name="pageSize">{{pageSizes}}</select>
            </label>
            </div>
            <div>
              <button type="submit">Применить</button>
              <a href="/" class="reset">Сбросить</a>
            </div>
          </form>
          <table>
            <thead>
              <tr>
                <th rowspan="2">ID</th>
                <th rowspan="2">ФИО</th>
                <th rowspan="2">Звание</th>
                <th rowspan="2">Призыв</th>
                <th rowspan="2">Возраст / пол</th>
                <th colspan="2">Даты</th>
                <th colspan="2">Регионы</th>
                <th rowspan="2">Признаки</th>
                <th rowspan="2">Источники</th>
              </tr>
              <tr>
                <th>Рождения</th>
                <th>Смерти</th>
                <th>Проживания</th>
                <th>Гибели</th>
              </tr>
            </thead>
            <tbody>{{tbody}}</tbody>
          </table>
          <div class="pager">
            {{prevLink}}
            <span>Страница {{currentPage}} / {{totalPages}}</span>
            {{nextLink}}
          </div>
        </body>
        </html>
        """;
}

record LookupItem(int Id, string Name);

record FilterParams(
    string Query,
    int? RankId,
    int? ConscriptionId,
    int? RegionDeathId,
    int? RegionLiveId,
    string Sex,
    bool WoundsOnly,
    bool DecreesOnly,
    string DateFrom,
    string DateTo,
    string BirthFrom,
    string BirthTo,
    int Page,
    int PageSize
);

record CasualtyRow(
    int Id,
    string Fullname,
    string? AltFullname,
    string? RankName,
    string? ConscriptionName,
    int? Age,
    string? Sex,
    string? DateOfBirth,
    string? DateOfDeath,
    string? DeathAt,
    string? RegionLive,
    string? RegionDeath,
    string? RegionFuneral,
    bool IsDiedFromWounds,
    bool IsFromDecrees,
    List<string> Sources
);
