using System.IO;
using ClosedXML.Excel;

namespace EsportsDirector.Core;

/// <summary>Excel 导入的结果：填好的赛前信息 + 逐条可读提示（**不抛异常**，失败原因写进 <see cref="Issues"/>）。</summary>
public sealed class PreMatchImportResult
{
    /// <summary>导入出来的赛前信息；null = 没读到可用的队伍数据（原因见 <see cref="Issues"/>）。</summary>
    public PreMatchInfo? Info { get; set; }

    /// <summary>可读的提示/警告（例如"第 3 行的求生者 ID 超过 4 个，已忽略"）。</summary>
    public List<string> Issues { get; } = new();

    /// <summary>是否成功读到了队伍数据。</summary>
    public bool Success => Info != null;

    public string Describe() => Issues.Count == 0 ? "没有问题" : string.Join("；", Issues);
}

/// <summary>
/// 「赛前信息」的 Excel 模板：生成（<see cref="BuildWorkbook"/> / <see cref="ExportTemplate"/>）
/// 与导入（<see cref="Import"/>）。
///
/// <para>**模板刻意不含任何上场信息**（用户明确要求）：模板里只有队名与选手 ID，
/// 上场与否只能在程序界面里勾 —— 这样不会出现"表格里的勾和界面里的勾不一致"。</para>
///
/// 模板结构（Sheet「赛前信息」，第 1 行标题、第 2 行表头、第 3/4 行示例、第 5 行起填写）：
/// <code>
///  A          B        C        D        E        F        G
///  赛前信息（Identity V 导播）· 填队名与各列 ID，上场情况请在程序里勾选
///  队伍       类型     ID1      ID2      ID3      ID4      ID5
///  示例战队   求生者   示例ID1  示例ID2  示例ID3  示例ID4
///  示例战队   监管者   示例ID5
///            求生者
///            监管者
///            ...
/// </code>
/// 另一张 Sheet「填写说明」写清楚规则与两条硬性人数要求。
/// </summary>
public static class PreMatchExcel
{
    /// <summary>模板默认文件名（导出到程序所在目录时用）。</summary>
    public const string DefaultFileName = "赛前信息模板.xlsx";

    private const string SheetName = "赛前信息";
    private const string HelpSheetName = "填写说明";

    /// <summary>模板里给出的 ID 列数（求生者 4 + 监管者 1 = 5，再留几列余量给队内替补）。</summary>
    public const int TemplateIdColumns = 8;

    /// <summary>导入时每支队伍最多接受的求生者 / 监管者 ID 行数（超过就提示并忽略）。</summary>
    private const int MaxSurvivorIds = 12;
    private const int MaxHunterIds = 6;

    private static readonly string[] ExampleSurvivorIds = ["示例ID1", "示例ID2", "示例ID3", "示例ID4"];
    private static readonly string[] ExampleHunterIds = ["示例ID5"];

    /// <summary>模板的默认导出位置（程序所在目录）。</summary>
    public static string DefaultTemplatePath => Path.Combine(AppPaths.BaseDirectory, DefaultFileName);

    // ================================================================ 生成

    /// <summary>生成一份模板工作簿（内存里，不落盘）。导出与自检共用这一份。</summary>
    public static XLWorkbook BuildWorkbook()
    {
        var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(SheetName);

        sheet.Cell(1, 1).Value = "赛前信息（Identity V 电竞导播）· 只需填「队伍」与各列 ID；首发在赛程信息的「当前上场」里选择，本表不含首发";
        var title = sheet.Range(1, 1, 1, TemplateIdColumns + 2);
        title.Merge();
        title.Style.Font.Bold = true;
        title.Style.Font.FontSize = 12;
        title.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        title.Style.Fill.BackgroundColor = XLColor.FromArgb(0x2B, 0x2B, 0x2B);
        title.Style.Font.FontColor = XLColor.FromArgb(0xDC, 0xDC, 0xDC);
        sheet.Row(1).Height = 24;

        // 表头：A=队伍 B=类型 C..=ID1..IDn
        sheet.Cell(2, 1).Value = "队伍";
        sheet.Cell(2, 2).Value = "类型";
        for (int i = 0; i < TemplateIdColumns; i++) sheet.Cell(2, i + 3).Value = $"ID{i + 1}";

        var header = sheet.Range(2, 1, 2, TemplateIdColumns + 2);
        header.Style.Font.Bold = true;
        header.Style.Fill.BackgroundColor = XLColor.FromArgb(0x3D, 0x8B, 0xB5);
        header.Style.Font.FontColor = XLColor.White;
        header.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

        // 示例行：同一队名跨两行（求生者一行、监管者一行），让"分组规则"一眼可见
        int row = 3;
        sheet.Cell(row, 1).Value = "示例战队";
        sheet.Cell(row, 2).Value = "求生者";
        for (int i = 0; i < ExampleSurvivorIds.Length; i++) sheet.Cell(row, i + 3).Value = ExampleSurvivorIds[i];
        row++;

        sheet.Cell(row, 1).Value = "示例战队";
        sheet.Cell(row, 2).Value = "监管者";
        for (int i = 0; i < ExampleHunterIds.Length; i++) sheet.Cell(row, i + 3).Value = ExampleHunterIds[i];
        row++;

        sheet.Range(3, 1, 4, TemplateIdColumns + 2).Style.Font.FontColor = XLColor.FromArgb(0x8C, 0x8C, 0x8C);
        sheet.Range(3, 1, 4, TemplateIdColumns + 2).Style.Font.Italic = true;

        // 空白填写行：两支队伍 ×（求生者 4 行 + 监管者 1 行）
        for (int team = 0; team < 2; team++)
        {
            for (int i = 0; i < PreMatchTeam.RequiredSurvivorsOnField; i++) sheet.Cell(row++, 2).Value = "求生者";
            for (int i = 0; i < PreMatchTeam.RequiredHuntersOnField; i++) sheet.Cell(row++, 2).Value = "监管者";
        }

        sheet.Column(1).Width = 18;
        sheet.Column(2).Width = 10;
        for (int i = 0; i < TemplateIdColumns; i++) sheet.Column(i + 3).Width = 14;
        sheet.SheetView.FreezeRows(2);

        BuildHelpSheet(workbook);
        return workbook;
    }

    private static void BuildHelpSheet(XLWorkbook workbook)
    {
        var sheet = workbook.Worksheets.Add(HelpSheetName);
        sheet.Column(1).Width = 100;

        string[] lines =
        [
            "填写说明（赛前信息模板）",
            "",
            "1) 只需要填两样东西：「队伍」（队名）与每一列的选手 ID。",
            "2) 一支队伍占多行：「类型」写「求生者」的行是求生者，写「监管者」的行是监管者。",
            "   同一个队名连续出现即视为同一支队伍（程序按队名的变化切分队伍）。",
            "3) 本程序固定 2 支队伍。出现第 3 支队伍的行会被忽略，并在状态栏给出提示。",
            "4) 每支队伍最多读 12 个求生者 ID、6 个监管者 ID；多余的会被忽略并提示。",
            "5) 一个 ID 占一个单元格，不需要换行或标点。队名只需在每支队伍的第一行写一次（后一行留空也会归到上一支队）。",
            "",
            "本表不含首发信息（刻意如此）：",
            "  · 每支队伍至少 4 名求生者、1 名监管者，名单里每一行都要填 ID；",
            "  · 首发（4 名求生者 + 1 名监管者）在赛程信息的「当前上场」里选择。",
            "",
            "程序在导入 / 保存 / 校验时还会检查：",
            "  · 两个队名不能为空、也不能重复；",
            "  · 两支队伍的主题色不能完全相同（近似色不算重复）；",
            "  · 选手 ID 在同一阵营内不能重复；同队的求生者与监管者之间允许同名（留空视为没填）。",
            "",
            "导入：赛前信息里每支队伍名称行右边的「↑」按钮（.xlsx / .json，一个文件 = 一支队伍）。",
            "导出模板：同一处的「导出模板」按钮（写到程序所在目录）。",
        ];

        for (int i = 0; i < lines.Length; i++)
        {
            sheet.Cell(i + 1, 1).Value = lines[i];
            if (i == 0) sheet.Cell(i + 1, 1).Style.Font.Bold = true;
        }
    }

    /// <summary>把模板写到指定路径（默认 = 程序所在目录下的 <see cref="DefaultFileName"/>）。</summary>
    public static string ExportTemplate(string? path = null)
    {
        string target = path ?? DefaultTemplatePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);

        using var workbook = BuildWorkbook();
        workbook.SaveAs(target);
        return target;
    }

    // ================================================================ 单队模板（1.0.0 第二段 B2）

    /// <summary>单队模板的工作表名（<see cref="PreMatchTeamFile.Import"/> 优先找它）。</summary>
    public const string TeamSheetName = "队伍信息";

    /// <summary>单队模板的默认文件名后缀。</summary>
    public const string TeamTemplateSuffix = "-队伍信息模板.xlsx";

    /// <summary>
    /// **单队模板**（评论 #4 / B2）：结构与 <see cref="PreMatchTeamFile.Import"/> 读的单队 xlsx
    /// **一一对应**，所以"导出 → 再导入"必须往返一致：
    /// <code>
    ///  A          B              C     D     E     F
    ///  队伍名称   示例战队
    ///  主题色     #3D8BB5
    ///  队徽       C:\...\logo.png
    ///  类型       ID1    ID2   ID3   ID4
    ///  求生者     S1     S2    S3    S4
    ///  监管者     H1
    /// </code>
    /// 前三行是键 / 值（顺序随意、缺失也行，导入就是这么认的）；「类型」那一行是名单表头，
    /// 下面每一行按类型归入求生者 / 监管者，右边一格一个 ID。
    /// </summary>
    public static XLWorkbook BuildTeamWorkbook(PreMatchTeam team)
    {
        var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(TeamSheetName);

        int idColumns = Math.Max(PreMatchTeam.RequiredSurvivorsOnField,
            Math.Max(team.Survivors.Count, team.Hunters.Count));

        sheet.Cell(1, 1).Value = "队伍名称";
        sheet.Cell(1, 2).Value = team.DisplayName;

        sheet.Cell(2, 1).Value = "主题色";
        sheet.Cell(2, 2).Value = team.ThemeColor;

        sheet.Cell(3, 1).Value = "队徽";
        string? logo = PreMatchTeamImage.Resolve(team.ImageUri);
        if (logo != null && File.Exists(logo)) sheet.Cell(3, 2).Value = logo;

        sheet.Cell(4, 1).Value = "类型";
        for (int i = 0; i < idColumns; i++) sheet.Cell(4, i + 2).Value = $"ID{i + 1}";

        var header = sheet.Range(4, 1, 4, idColumns + 1);
        header.Style.Font.Bold = true;
        header.Style.Fill.BackgroundColor = XLColor.FromArgb(0x3D, 0x8B, 0xB5);
        header.Style.Font.FontColor = XLColor.White;

        int row = 5;
        for (int i = 0; i < team.Survivors.Count; i++)
        {
            if (i == 0) sheet.Cell(row, 1).Value = "求生者";
            sheet.Cell(row, i + 2).Value = team.Survivors[i].Name;
            if ((i + 1) % idColumns == 0 && i + 1 < team.Survivors.Count) row++;
        }

        row++;
        for (int i = 0; i < team.Hunters.Count; i++)
        {
            if (i == 0) sheet.Cell(row, 1).Value = "监管者";
            sheet.Cell(row, i + 2).Value = team.Hunters[i].Name;
            if ((i + 1) % idColumns == 0 && i + 1 < team.Hunters.Count) row++;
        }

        // 键 / 值那三行的键列加粗，让人一眼看出要填什么
        sheet.Range(1, 1, 3, 1).Style.Font.Bold = true;

        sheet.Column(1).Width = 12;
        for (int i = 0; i < idColumns; i++) sheet.Column(i + 2).Width = 14;

        return workbook;
    }

    /// <summary>单队模板默认落点（程序所在目录，文件名带队名）。</summary>
    public static string DefaultTeamTemplatePath(PreMatchTeam team)
        => Path.Combine(AppPaths.BaseDirectory, SanitizeFileName(team.DisplayName + TeamTemplateSuffix));

    /// <summary>把单队模板写到指定路径（默认 = <see cref="DefaultTeamTemplatePath"/>）。返回落点。</summary>
    public static string ExportTeamTemplate(PreMatchTeam team, string? path = null)
    {
        string target = path ?? DefaultTeamTemplatePath(team);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);

        using var workbook = BuildTeamWorkbook(team);
        workbook.SaveAs(target);
        return target;
    }

    /// <summary>文件名里不能出现的字符换成下划线（队名里可能有 / : 之类）。</summary>
    private static string SanitizeFileName(string name)
    {
        string safe = name.Trim();
        if (safe.Length == 0) safe = "队伍";
        foreach (char bad in Path.GetInvalidFileNameChars()) safe = safe.Replace(bad, '_');
        return safe;
    }

    // ================================================================ 导入

    /// <summary>
    /// 读入一个 .xlsx 并填出 <see cref="PreMatchInfo"/>。
    /// **任何失败都不抛异常**（文件不存在 / 不是 xlsx / 表头认不出来），全部写进 <see cref="PreMatchImportResult.Issues"/>。
    /// </summary>
    public static PreMatchImportResult Import(string path)
    {
        var result = new PreMatchImportResult();

        try
        {
            ImportCore(path, result);
        }
        catch (Exception ex)
        {
            result.Info = null;
            result.Issues.Add("读取 Excel 失败：" + ex.Message);
        }

        return result;
    }

    private static void ImportCore(string path, PreMatchImportResult result)
    {
        if (!File.Exists(path))
        {
            result.Issues.Add($"找不到文件：{path}");
            return;
        }

        using var workbook = new XLWorkbook(path);
        var sheet = workbook.Worksheets.FirstOrDefault(w => w.Name == SheetName) ?? workbook.Worksheets.FirstOrDefault();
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

        // 找表头行：同一行里同时有「队伍」类列与「类型」列
        int headerRow = -1;
        int nameColumn = -1;
        int campColumn = -1;
        for (int r = firstRow; r <= lastRow && headerRow < 0; r++)
        {
            int rowName = -1;
            int rowCamp = -1;
            for (int c = firstColumn; c <= lastColumn; c++)
            {
                string text = HeaderText(sheet.Cell(r, c).GetString());
                if (rowName < 0 && IsNameHeader(text)) rowName = c;
                if (rowCamp < 0 && IsCampHeader(text)) rowCamp = c;
            }

            if (rowName > 0 && rowCamp > 0)
            {
                headerRow = r;
                nameColumn = rowName;
                campColumn = rowCamp;
            }
        }

        if (headerRow < 0)
        {
            result.Issues.Add("没找到表头（需要同一行里同时有「队伍」和「类型」两列）");
            return;
        }

        var collected = new List<ImportedTeam>();
        for (int r = headerRow + 1; r <= lastRow; r++)
        {
            string teamName = sheet.Cell(r, nameColumn).GetString().Trim();
            if (teamName.Length > 0)
            {
                var existing = collected.FirstOrDefault(t => string.Equals(t.Name, teamName, StringComparison.Ordinal));
                if (existing != null)
                {
                    // 队名又出现了（可能是用户回头补了一行）——归到原来那支队里
                    collected.Remove(existing);
                    collected.Add(existing);
                }
                else if (collected.Count >= 2)
                {
                    result.Issues.Add($"第 {r} 行出现了第 {collected.Count + 1} 支队伍「{teamName}」，本程序固定 2 支队伍，已忽略");
                    continue;
                }
                else
                {
                    collected.Add(new ImportedTeam(teamName));
                }
            }
            else if (collected.Count == 0)
            {
                continue;   // 表头下面的空行
            }

            string campText = sheet.Cell(r, campColumn).GetString().Trim();
            bool isHunter = IsHunter(campText);
            var current = collected[^1];

            for (int c = campColumn + 1; c <= lastColumn; c++)
            {
                string id = sheet.Cell(r, c).GetString().Trim();
                if (id.Length == 0) continue;

                var ids = isHunter ? current.HunterIds : current.SurvivorIds;
                int limit = isHunter ? MaxHunterIds : MaxSurvivorIds;
                if (ids.Count >= limit)
                {
                    result.Issues.Add($"「{current.Name}」的{(isHunter ? "监管者" : "求生者")} ID 超过 {limit} 个，多出的已忽略");
                    break;
                }

                if (ids.Contains(id, StringComparer.OrdinalIgnoreCase))
                {
                    result.Issues.Add($"「{current.Name}」的 ID「{id}」在表里出现了两次，已忽略后一个");
                    continue;
                }

                ids.Add(id);
            }
        }

        if (collected.Count == 0)
        {
            result.Issues.Add("没有读到任何队伍（队名列是空的？）");
            return;
        }

        // 填进固定的两支队伍：ID 全部默认**未上场**（模板本来就不含上场信息）
        var info = new PreMatchInfo();
        for (int i = 0; i < 2; i++)
        {
            var team = info.Teams[i];
            if (i >= collected.Count)
            {
                team.ResetRoster();
                continue;
            }

            var source = collected[i];
            team.Name = source.Name;
            team.ThemeColor = PreMatchTeam.DefaultThemeColors[i];

            team.Survivors.Clear();
            foreach (var id in source.SurvivorIds) team.Survivors.Add(new PreMatchPlayer { Name = id, Camp = PlayerCamp.Sur });
            while (team.Survivors.Count < PreMatchTeam.RequiredSurvivorsOnField)
                team.Survivors.Add(new PreMatchPlayer { Camp = PlayerCamp.Sur });

            team.Hunters.Clear();
            foreach (var id in source.HunterIds) team.Hunters.Add(new PreMatchPlayer { Name = id, Camp = PlayerCamp.Hun });
            while (team.Hunters.Count < PreMatchTeam.RequiredHuntersOnField)
                team.Hunters.Add(new PreMatchPlayer { Camp = PlayerCamp.Hun });
        }

        if (collected.Count < 2) result.Issues.Add("只读到 1 支队伍，另一支留空");
        result.Info = info;
    }

    private static bool IsNameHeader(string text) => text is "队伍" or "队名" or "战队" or "战队名" or "队伍名称";

    private static bool IsCampHeader(string text) => text is "类型" or "阵营" or "类型/阵营" or "类型（阵营）" or "位置";

    private static bool IsHunter(string text)
        => text.Contains("监管", StringComparison.Ordinal)
           || text.Contains("屠", StringComparison.Ordinal)
           || text.Equals("Hun", StringComparison.OrdinalIgnoreCase);

    private static string HeaderText(string raw)
        => raw.Trim().Replace(" ", string.Empty).Replace("\u3000", string.Empty);

    private sealed class ImportedTeam(string name)
    {
        public string Name { get; } = name;
        public List<string> SurvivorIds { get; } = new();
        public List<string> HunterIds { get; } = new();
    }
}
