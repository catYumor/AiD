using System.IO;
using System.Text.Json;

namespace EsportsDirector.Core;

/// <summary>导入一支队伍的结果：填好的队伍 + 逐条可读提示。**失败不抛异常**，原因写进 <see cref="Issues"/>。</summary>
public sealed class TeamImportResult
{
    /// <summary>导入出来的队伍；null = 没读到可用的队伍数据。</summary>
    public PreMatchTeam? Team { get; set; }

    /// <summary>可读的提示 / 警告（例如"队徽文件不存在，已跳过"）。</summary>
    public List<string> Issues { get; } = new();

    /// <summary>文件里是否明确写了主题色（没写就不要覆盖界面上已经选好的颜色）。</summary>
    public bool HasThemeColor { get; set; }

    /// <summary>文件里是否带了一张能用的队徽（已复制进数据目录的 images\ 下）。</summary>
    public bool HasImage { get; set; }

    /// <summary>是否成功读到了队伍。</summary>
    public bool Success => Team != null;

    public string Describe() => Issues.Count == 0 ? "没有问题" : string.Join("；", Issues);
}

/// <summary>
/// **队伍信息导入**（1.0.0 评论 #4 / 用户确认）：**一个文件 = 一支队伍**，支持 <c>.xlsx</c> 与 <c>.json</c>。
///
/// <para>覆盖四样东西：**队名 / 求生者与监管者 ID 名单 / 主题色 / 队徽**。
/// 队徽会被复制进 <see cref="AppPaths.ImageDirectory"/>，模型里存的是**相对数据目录的路径**
/// （<c>images\team1-logo.png</c>，见 <see cref="PreMatchTeamImage"/>）。</para>
///
/// <para><b>Excel 的单队格式</b>（工作表名随意，推荐「队伍信息」）：</para>
/// <code>
///  A          B
///  队伍名称   示例战队
///  主题色     #3D8BB5
///  队徽       logo.png        ← 可选；相对路径按「xlsx 所在目录」解析，绝对路径直接用
///  类型       ID1      ID2      ID3      ID4
///  求生者     S1       S2       S3       S4
///  监管者     H1
/// </code>
/// 前三行是"键 / 值"（顺序随意、缺失也行）；「类型」那一行是名单表头，下面的行按类型归入求生者 / 监管者，
/// 右侧每一格是一个选手 ID。**也兼容老的「赛前信息模板」多队格式**（那种文件只取第 1 支队伍，并给出提示）。
///
/// <para><b>JSON</b> 直接用 <see cref="PreMatchTeamJson"/> 的 neo-bpsys 兼容格式（<c>TeamName</c>/<c>Name</c>、
/// <c>SurMemberList</c>/<c>HunMemberList</c>、<c>ThemeColor</c>、<c>ImageUri</c>）。</para>
/// </summary>
public static class PreMatchTeamFile
{
    /// <summary>支持的扩展名（界面文件对话框与自检共用）。</summary>
    public static readonly string[] SupportedExtensions = [".xlsx", ".json"];

    private const int MaxSurvivorIds = 16;
    private const int MaxHunterIds = 8;

    private static readonly string[] NameKeys = ["队伍名称", "队名", "战队名称", "战队名", "战队", "名称"];
    private static readonly string[] ColorKeys = ["主题色", "主题颜色", "队伍颜色", "颜色", "themecolor"];
    private static readonly string[] ImageKeys = ["队徽", "队标", "队徽路径", "logo", "imageuri", "image"];

    /// <summary>按扩展名分派；任何失败都返回 <see cref="TeamImportResult.Issues"/>，不抛异常。</summary>
    public static TeamImportResult Import(string path, int teamIndex = 0)
    {
        var result = new TeamImportResult();

        try
        {
            if (string.IsNullOrWhiteSpace(path)) result.Issues.Add("没有给出文件路径");
            else if (!File.Exists(path)) result.Issues.Add($"找不到文件：{path}");
            else
            {
                string extension = Path.GetExtension(path).ToLowerInvariant();
                switch (extension)
                {
                    case ".json":
                        ImportJson(path, result, Math.Clamp(teamIndex, 0, 1));
                        break;
                    case ".xlsx":
                    case ".xlsm":
                        ImportExcel(path, result, Math.Clamp(teamIndex, 0, 1));
                        break;
                    default:
                        result.Issues.Add($"不支持的格式「{extension}」：只支持 .xlsx 与 .json（一个文件 = 一支队伍）");
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            result.Team = null;
            result.Issues.Add("读取队伍信息失败：" + ex.Message);
        }

        return result;
    }

    // ================================================================ JSON

    private static void ImportJson(string path, TeamImportResult result, int teamIndex)
    {
        string json = File.ReadAllText(path);
        var team = PreMatchTeamJson.Deserialize(json, teamIndex);
        if (team == null)
        {
            result.Issues.Add("JSON 解析失败：不是一个可识别的队伍文件（需要 TeamName / Name 与成员列表）");
            return;
        }

        if (string.IsNullOrWhiteSpace(team.Name)) team.Name = Path.GetFileNameWithoutExtension(path);

        bool hasTheme = false;
        bool hasImage = false;
        string? imageText = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                hasTheme = TryGetProperty(document.RootElement, "ThemeColor", out var theme)
                           && theme.ValueKind == JsonValueKind.String
                           && !string.IsNullOrWhiteSpace(theme.GetString());

                if (TryGetProperty(document.RootElement, "ImageUri", out var image)
                    && image.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(image.GetString()))
                {
                    imageText = image.GetString();
                    hasImage = true;
                }
            }
        }
        catch (JsonException)
        {
            // Deserialize 已经成功过，这里失败只可能是极少见的重复键之类：不影响队伍字段
        }

        if (hasTheme && !PreMatchColor.TryParse(team.ThemeColor, out _))
        {
            result.Issues.Add($"主题色「{team.ThemeColor}」不是合法的 #RRGGBB，已改用默认色");
            hasTheme = false;
            team.ThemeColor = PreMatchTeam.DefaultThemeColors[team.Index];
        }

        if (hasImage)
        {
            if (PreMatchTeamImage.TryStore(imageText, team.Index, out var stored, out var error))
            {
                team.ImageUri = stored;
                result.HasImage = true;
            }
            else
            {
                result.Issues.Add(error ?? "队徽导入失败");
                team.ImageUri = null;
            }
        }

        result.HasThemeColor = hasTheme;
        result.Team = team;
    }

    /// <summary>大小写不敏感地取 JSON 属性（本程序写 ThemeColor / ImageUri，neo-bpsys 也可能写 camelCase）。</summary>
    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.TryGetProperty(name, out value)) return true;

        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            value = property.Value;
            return true;
        }

        value = default;
        return false;
    }

    // ================================================================ Excel

    private static void ImportExcel(string path, TeamImportResult result, int teamIndex)
    {
        using var workbook = new ClosedXML.Excel.XLWorkbook(path);
        var sheet = workbook.Worksheets.FirstOrDefault(w => w.Name == "队伍信息")
                    ?? workbook.Worksheets.FirstOrDefault();

        if (sheet == null)
        {
            result.Issues.Add("这个工作簿里没有任何工作表");
            return;
        }

        var used = sheet.RangeUsed();
        if (used == null)
        {
            result.Issues.Add("工作表是空的");
            return;
        }

        int firstRow = used.FirstRow().RowNumber();
        int lastRow = used.LastRow().RowNumber();
        int firstColumn = used.FirstColumn().ColumnNumber();
        int lastColumn = used.LastColumn().ColumnNumber();

        string name = string.Empty;
        string? colorText = null;
        string? imageText = null;

        // 找名单表头：同一行里既有「类型 / 阵营」，又有 ID1 / ID2 … 这样的列名
        int headerRow = -1;
        int campColumn = -1;
        for (int r = firstRow; r <= lastRow && headerRow < 0; r++)
        {
            int rowCamp = -1;
            bool hasIdColumn = false;
            for (int c = firstColumn; c <= lastColumn; c++)
            {
                string text = Normalize(sheet.Cell(r, c).GetString());
                if (rowCamp < 0 && IsCampHeader(text)) rowCamp = c;
                if (IsIdHeader(text)) hasIdColumn = true;
            }

            if (rowCamp > 0 && hasIdColumn)
            {
                headerRow = r;
                campColumn = rowCamp;
            }
        }

        // 老「赛前信息模板」是"队伍 + 类型"两列的多队格式；单队新格式的名单表头只有「类型」。
        // 一旦在名单表头里看到「队伍 / 队名」这一列，就走老的解析器，只取第 1 支队伍。
        if (headerRow > 0)
        {
            for (int c = firstColumn; c <= lastColumn; c++)
            {
                string text = Normalize(sheet.Cell(headerRow, c).GetString());
                if (text is not ("队伍" or "战队" or "队名" or "队伍名称")) continue;

                if (!TryImportLegacy(path, teamIndex, result))
                    result.Issues.Add("看起来是老的多队模板格式，但没能读出第 1 支队伍");
                return;
            }
        }

        // 键 / 值行：在表头之前（以及表头之后也扫一遍，顺序随意）
        for (int r = firstRow; r <= lastRow; r++)
        {
            for (int c = firstColumn; c <= lastColumn; c++)
            {
                string key = Normalize(sheet.Cell(r, c).GetString());
                if (key.Length == 0) continue;

                string value = NextValueText(sheet, r, c, lastColumn);
                if (value.Length == 0) continue;

                if (name.Length == 0 && NameKeys.Contains(key, StringComparer.Ordinal)) name = value;
                else if (colorText == null && ColorKeys.Contains(key, StringComparer.OrdinalIgnoreCase)) colorText = value;
                else if (imageText == null && ImageKeys.Contains(key, StringComparer.OrdinalIgnoreCase)) imageText = value;
            }
        }

        var survivors = new List<string>();
        var hunters = new List<string>();

        if (headerRow > 0)
        {
            for (int r = headerRow + 1; r <= lastRow; r++)
            {
                string campText = Normalize(sheet.Cell(r, campColumn).GetString());
                bool? isHunter = CampOf(campText);
                if (isHunter == null) continue;   // 空行 / 其它说明行

                var target = isHunter.Value ? hunters : survivors;
                int limit = isHunter.Value ? MaxHunterIds : MaxSurvivorIds;

                for (int c = campColumn + 1; c <= lastColumn; c++)
                {
                    string id = sheet.Cell(r, c).GetString().Trim();
                    if (id.Length == 0) continue;

                    if (target.Count >= limit)
                    {
                        result.Issues.Add($"{(isHunter.Value ? "监管者" : "求生者")} ID 超过 {limit} 个，多出的已忽略");
                        break;
                    }

                    if (target.Contains(id, StringComparer.OrdinalIgnoreCase))
                    {
                        result.Issues.Add($"ID「{id}」出现了两次，已忽略后一个");
                        continue;
                    }

                    target.Add(id);
                }
            }
        }

        // 一份单队文件却没有类型 / ID 表头：退回老的「赛前信息模板」解析（取第 1 支队伍）
        if (survivors.Count == 0 && hunters.Count == 0)
        {
            if (TryImportLegacy(path, teamIndex, result)) return;

            result.Issues.Add(headerRow > 0
                ? "找到了名单表头，但类型列下面没有任何求生者 / 监管者 ID"
                : "没找到名单表头：需要一行同时包含「类型」与 ID1 / ID2 … 两样东西");
            return;
        }

        var team = new PreMatchTeam(teamIndex) { Name = name };
        if (team.Name.Length == 0) team.Name = Path.GetFileNameWithoutExtension(path);

        if (!string.IsNullOrWhiteSpace(colorText))
        {
            if (PreMatchColor.TryParse(colorText, out _))
            {
                team.ThemeColor = colorText;
                result.HasThemeColor = true;
            }
            else
            {
                result.Issues.Add($"主题色「{colorText}」不是合法的 #RRGGBB，已改用默认色");
            }
        }

        if (!string.IsNullOrWhiteSpace(imageText))
        {
            string resolved = ResolveRelativeToFile(imageText, path);
            if (PreMatchTeamImage.TryStore(resolved, team.Index, out var stored, out var error))
            {
                team.ImageUri = stored;
                result.HasImage = true;
            }
            else
            {
                result.Issues.Add(error ?? "队徽导入失败");
            }
        }

        team.Survivors.Clear();
        foreach (var id in survivors) team.Survivors.Add(new PreMatchPlayer { Name = id, Camp = PlayerCamp.Sur });

        team.Hunters.Clear();
        foreach (var id in hunters) team.Hunters.Add(new PreMatchPlayer { Name = id, Camp = PlayerCamp.Hun });

        result.Team = team;
    }

    /// <summary>
    /// 老「赛前信息模板」的多队格式：复用 <see cref="PreMatchExcel.Import"/>，只取第 1 支队伍。
    /// 成功返回 true 并填好 <see cref="TeamImportResult.Team"/>；失败把可读原因并进 <paramref name="result"/>。
    /// </summary>
    private static bool TryImportLegacy(string path, int teamIndex, TeamImportResult result)
    {
        var legacy = PreMatchExcel.Import(path);
        if (!legacy.Success || legacy.Info == null)
        {
            result.Issues.AddRange(legacy.Issues);
            return false;
        }

        var team = legacy.Info.Team1;
        team.Index = teamIndex;
        team.ImageUri = null;                       // 老模板没有队徽
        result.Issues.Add("按老的「赛前信息模板」多队格式读取：只取第 1 支队伍");
        result.Issues.AddRange(legacy.Issues);
        result.Team = team;
        return true;
    }

    /// <summary>键右边第一个非空格子（中间允许空一格做排版）。</summary>
    private static string NextValueText(ClosedXML.Excel.IXLWorksheet sheet, int row, int keyColumn, int lastColumn)
    {
        for (int c = keyColumn + 1; c <= lastColumn; c++)
        {
            string text = sheet.Cell(row, c).GetString().Trim();
            if (text.Length > 0) return text;
        }

        return string.Empty;
    }

    /// <summary>相对路径先按「被导入文件所在目录」解析，再按数据目录解析。</summary>
    private static string ResolveRelativeToFile(string path, string sourceFile)
    {
        if (Path.IsPathRooted(path)) return path;

        try
        {
            string beside = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(sourceFile)) ?? ".", path));
            if (File.Exists(beside)) return beside;
        }
        catch
        {
            // 落到下面按数据目录解析（也不抛）
        }

        return path;
    }

    private static bool IsCampHeader(string text)
        => text is "类型" or "阵营" or "位置" or "类型/阵营" or "类型（阵营）" or "camp";

    private static bool IsIdHeader(string text)
        => text.StartsWith("ID", StringComparison.OrdinalIgnoreCase) && text.Length <= 4;

    private static bool? CampOf(string text)
    {
        if (text.Length == 0) return null;
        if (text.Contains("监管", StringComparison.Ordinal) || text.Contains("屠", StringComparison.Ordinal)
            || text.Equals("Hun", StringComparison.OrdinalIgnoreCase)) return true;
        if (text.Contains("求生", StringComparison.Ordinal) || text.Contains("逃", StringComparison.Ordinal)
            || text.Equals("Sur", StringComparison.OrdinalIgnoreCase)) return false;
        return null;
    }

    private static string Normalize(string raw)
        => raw.Trim().Replace(" ", string.Empty).Replace("\u3000", string.Empty);
}

/// <summary>
/// 队徽的落盘与解析规则（1.0.0）：**图片复制进 <c>&lt;数据目录&gt;\images\</c>，模型里存相对路径**
/// （<c>images\team1-logo.png</c>），这样整个数据目录跟账号走、搬机器不会失效。
///
/// <para>相对路径的基准是 <see cref="AppPaths.DataDirectory"/>（与 rules.json 同一个数据目录），
/// 不是程序目录 —— 单文件发布时程序目录不可信（见 AppPaths 的注释）。
/// 读的时候两种写法都接受：相对路径（新）与绝对路径（老工程 / 用户直接粘进来的路径）。</para>
/// </summary>
public static class PreMatchTeamImage
{
    /// <summary>相对数据目录的文件夹名。</summary>
    public const string FolderName = "images";

    /// <summary>
    /// 队徽的"数据目录"根：产品里恒为 <see cref="AppPaths.DataDirectory"/>；
    /// 自检会临时改成 artifacts 下的目录（自检进程常是 Low 完整性，写不了用户的 %APPDATA%，
    /// 而且**绝不该**在自检里动用户的真实图片目录）。**只给自检用，产品代码不要设置它。**
    /// </summary>
    internal static string? ImageRootOverrideForTests { get; set; }

    /// <summary>队徽实际存放的根目录（产品 = 数据目录；自检 = 临时目录）。</summary>
    private static string Root => ImageRootOverrideForTests ?? AppPaths.DataDirectory;

    /// <summary>队徽副本的目录（<c>&lt;Root&gt;\images</c>）。</summary>
    public static string ImageDirectory => Path.Combine(Root, FolderName);

    /// <summary>把相对路径还原成可读文件的绝对路径；空 / 非法路径返回 null（不抛异常）。</summary>
    public static string? Resolve(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return null;

        try
        {
            return Path.IsPathRooted(stored)
                ? stored
                : Path.GetFullPath(Path.Combine(Root, stored));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>队徽文件是不是缺失（空路径 / 文件不存在 / 非法路径都算缺失）。</summary>
    public static bool IsMissing(string? stored)
    {
        string? resolved = Resolve(stored);
        try
        {
            return resolved == null || !File.Exists(resolved);
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// 把 <paramref name="source"/> 指向的图片复制进 <c>images\</c>，文件名固定为
    /// <c>team{index+1}-logo{扩展名}</c>（同一支队重新导入就覆盖，不堆垃圾文件）。
    /// 成功时 <paramref name="stored"/> = **相对数据目录的路径**（<c>images\team1-logo.png</c>）。
    /// 失败返回 false + 可读原因，**不抛异常**。
    /// </summary>
    public static bool TryStore(string? source, int teamIndex, out string? stored, out string? error)
    {
        stored = null;
        error = null;

        try
        {
            string? resolved = Resolve(source);
            if (resolved == null) { error = "队徽路径是空的"; return false; }
            if (!File.Exists(resolved)) { error = $"队徽文件不存在：{source}"; return false; }

            string extension = Path.GetExtension(resolved);
            if (string.IsNullOrWhiteSpace(extension)) extension = ".png";

            string directory = ImageDirectory;
            Directory.CreateDirectory(directory);
            string fileName = $"team{Math.Clamp(teamIndex, 0, 1) + 1}-logo{extension.ToLowerInvariant()}";
            string target = Path.Combine(directory, fileName);

            if (!string.Equals(Path.GetFullPath(resolved), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                File.Copy(resolved, target, overwrite: true);

            stored = Path.Combine(FolderName, fileName);
            return true;
        }
        catch (Exception ex)
        {
            error = "复制队徽失败：" + ex.Message;
            return false;
        }
    }
}
