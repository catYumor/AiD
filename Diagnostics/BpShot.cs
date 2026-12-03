using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EsportsDirector.Core;
using EsportsDirector.Output;

namespace EsportsDirector.Diagnostics;

/// <summary>
/// **BpPanel 单独出图**（1.0.34 的验收钩子）：<c>AiD.exe --bp-shot [目录]</c>。
///
/// <para>用默认数据目录里的**真实角色 / 地图图**填一份演示赛程，数值与实拍逐行对齐
/// （第 2 局下半场 · GAME 2 SECOND HALF、**总小分 5:7**、**当前 BO 小分 2:2**、
/// **左 W0 D0 / 右 W1 D0**、求生 4 人 + 监管 1 人、全局禁用第 1 局已用 / 第 2、3 局锁），
/// 只渲染 BpPanel 一层成 1920×1080 的带 alpha PNG。
/// 供人工比对参考截图（不写任何用户工程 / 规则 / 池子文件）。</para>
/// </summary>
internal static class BpShot
{
    public static int Run(string[] args)
    {
        string directory = ArgValue(args, "--bp-shot") ?? Path.Combine(AppPaths.ArtifactsDirectory, "bp-shot");
        Directory.CreateDirectory(directory);

        try
        {
            // --picks-order：验证"分配前按选择顺序 / 确认后按上场位置顺序"的两帧对比（演示工程把
            // 4 个角色归属按 B,A,D,C 分配，与选择顺序 A,B,C,D 不同）。
            // --picks-partial（1.0.48）：只让第 1、2 格换角色（B,A,C,D），验证"只有变化的槽淡"。
            bool picksOrder = args.Any(a => a.Equals("--picks-order", StringComparison.OrdinalIgnoreCase));
            bool picksPartial = args.Any(a => a.Equals("--picks-partial", StringComparison.OrdinalIgnoreCase));
            // 1.0.52：pick 首次出现渐显（空 → 渐显 40% → 完成）+ ban 立即出现的取证图。
            bool picksAppear = args.Any(a => a.Equals("--picks-appear", StringComparison.OrdinalIgnoreCase));
            string? survivorTheme = ArgValue(args, "--theme-sur");
            string? hunterTheme = ArgValue(args, "--theme-hun");
            DirectorProject project = BuildProject(picksAppear ? 3 : picksOrder ? 1 : picksPartial ? 2 : 0,
                survivorTheme, hunterTheme);

            // 1.0.63：地图 BP 归属取证 —— --map-pick-team home|away 把选图步骤改掉（只改内存演示数据），
            // 渲染出的地图卡 / 打印的归属都按这个队伍走（ban 图 = 对方）。
            if (ArgValue(args, "--map-pick-team") is { } mapPickTeam) ApplyMapPickTeam(project, mapPickTeam);

            using var snapshot = new OverlaySnapshot(project);
            snapshot.FlushPendingChanges();
            // 1.0.34：BanPick 阶段只应有 3 层可见（BpPanel / MapPanel / BpOverview）——
            // 顺便把另外两层的位图与「只叠这 3 层」的合成图一起落盘，验收图直接用它。
            OverlayLayerKind[] banPickKinds =
                [OverlayLayerKind.BpPanel, OverlayLayerKind.MapPanel, OverlayLayerKind.BpOverview];
            foreach (var layer in project.Overlay.Layers)
                layer.Visible = picksAppear
                    ? layer.Kind == OverlayLayerKind.BpPanel
                    : banPickKinds.Contains(layer.Kind);

            var renderer = new OverlayRenderer(project.Overlay, snapshot);
            OverlayRenderFrame frame = renderer.Render();

            if (picksAppear)
            {
                frame = SavePickAppearShots(project, snapshot, renderer, frame, directory);
            }
            else if (picksOrder || picksPartial)
            {
                string prefix = picksPartial ? "picks-partial" : "picks";
                MatchHalfRecord orderHalf = project.Schedule.GetOrCreate(2, MatchHalf.Lower);
                SaveFrame(frame, Path.Combine(directory, prefix + "-before-confirm.png"));
                string beforeOrder = string.Join(", ", snapshot.Current.SurvivorPickSlots.Select(slot => slot.CharacterName));
                string beforeIds = string.Join(", ", snapshot.Current.SurvivorPickSlots.Select(slot => slot.PlayerId));
                Console.WriteLine($"  顺序取证（确认前，选择顺序）：{beforeOrder}");
                Console.WriteLine($"  ID 取证（确认前，上场顺序；4 格都应显示）：{beforeIds}");

                orderHalf.ConfirmSurvivorAssignment();
                snapshot.FlushPendingChanges();
                OverlayRenderFrame fadeFrame = renderer.Render();
                OverlayAssignmentFade fade = renderer.AssignmentFade;
                SaveFrame(fadeFrame, Path.Combine(directory, prefix + "-fade-start.png"));
                Console.WriteLine($"  变化槽：{string.Join(",", fade.ChangedSlotIndices)}（{fade.ChangedSlotCount}/{renderer.Snapshot.Current.SurvivorPickSlots.Count}）" +
                                  $" · 实际淡化 {fade.FadeSlotCount} 格");
                for (int i = 0; i < 8 && fade.IsActive; i++)
                {
                    renderer.AdvanceTransition(OverlayAssignmentFade.FrameMilliseconds);
                    fadeFrame = renderer.Render();
                }

                SaveFrame(fadeFrame, Path.Combine(directory, prefix + "-fade-mid.png"));
                if (picksPartial)
                {
                    OverlayDrawItem? midItem = fadeFrame.Items
                        .FirstOrDefault(draw => draw.Kind == OverlayLayerKind.BpPanel);
                    if (midItem != null)
                    {
                        Console.WriteLine("  变化矩形（画布坐标）：" + string.Join(" / ",
                            midItem.ChangedRects.Select(rect =>
                                $"({rect.X:0.#},{rect.Y:0.#}) {rect.Width:0.#}×{rect.Height:0.#}")));
                        byte[] annotated = ComposeFrame(fadeFrame, out SceneCompositor annotCompositor);
                        foreach (Rect rect in midItem.ChangedRects)
                            OutlineRect(annotated, annotCompositor.Width, annotCompositor.Height,
                                annotCompositor.Stride, rect, 0, 0, 255, 6);
                        SavePng(annotated, annotCompositor.Width, annotCompositor.Height,
                            annotCompositor.Stride, Path.Combine(directory, prefix + "-mid-annotated.png"));
                    }
                }

                while (fade.IsActive)
                {
                    renderer.AdvanceTransition(OverlayAssignmentFade.FrameMilliseconds);
                    renderer.Render();
                }

                frame = renderer.Render();
                SaveFrame(frame, Path.Combine(directory, prefix + "-after-confirm.png"));
                string afterOrder = string.Join(", ", snapshot.Current.SurvivorPickSlots.Select(slot => slot.CharacterName));
                string afterIds = string.Join(", ", snapshot.Current.SurvivorPickSlots.Select(slot => slot.PlayerId));
                Console.WriteLine($"  顺序取证（确认后，上场位置）：{afterOrder}");
                Console.WriteLine($"  ID 取证（确认后，应与确认前一致）：{afterIds} · 一致={beforeIds == afterIds} · " +
                                  $"过渡 {fade.TriggerCount} 次 / {fade.LastFrames} 帧 / {fade.ElapsedMilliseconds:0.#}ms · " +
                                  $"变化槽=[{string.Join(",", fade.ChangedSlotIndices)}]");
            }

            OverlayDrawItem? item = frame.Items.FirstOrDefault(draw => draw.Kind == OverlayLayerKind.BpPanel);
            if (item == null)
            {
                Console.WriteLine("--bp-shot：BpPanel 没有渲染出来");
                return 2;
            }

            string png = Path.Combine(directory, "bp-panel.png");
            SavePng(item.Bitmap.Pixels, item.Bitmap.Width, item.Bitmap.Height, item.Bitmap.Stride, png);
            var pickCrop = new Rect(0, 790, OverlayBpLayout.DesignWidth, 270);
            SaveCropScaled(frame, pickCrop, 2, Path.Combine(directory, "bp-picks-2x.png"));

            foreach (OverlayPickBackdropRun backdrop in renderer.RenderedPickBackdrops(
                         OverlayLayer.DefaultId(OverlayLayerKind.BpPanel)))
            {
                Console.WriteLine($"  背景：{backdrop.Camp}#{backdrop.SlotIndex} bp.png 源 " +
                    $"{backdrop.SourceRect.X},{backdrop.SourceRect.Y} {backdrop.SourceRect.Width}×{backdrop.SourceRect.Height} · " +
                    $"渐变 {backdrop.TeamThemeColor} " +
                    $"#{backdrop.TopColor.A:X2}{backdrop.TopColor.R:X2}{backdrop.TopColor.G:X2}{backdrop.TopColor.B:X2} → " +
                    $"#{backdrop.BottomColor.A:X2}{backdrop.BottomColor.R:X2}{backdrop.BottomColor.G:X2}{backdrop.BottomColor.B:X2} · " +
                    $"顺序 {backdrop.BackgroundIndex}<{backdrop.GradientIndex}<{backdrop.PortraitIndex}<{backdrop.OutlineIndex}");
            }

            foreach (var kind in banPickKinds)
            {
                OverlayDrawItem? layerItem = frame.Items.FirstOrDefault(draw => draw.Kind == kind);
                if (layerItem == null)
                {
                    Console.WriteLine($"  {kind}.png：没有渲染出来（跳过）");
                    continue;
                }

                SavePng(layerItem.Bitmap.Pixels, layerItem.Bitmap.Width, layerItem.Bitmap.Height,
                    layerItem.Bitmap.Stride, Path.Combine(directory, kind + ".png"));
            }

            // 1.0.61：MapPanel 单独 2× 出图（验收：9 卡一行 / ban 灰阶+中央锁 / 选中卡渐变）。
            OverlayLayer mapShotLayer = project.Overlay.For(OverlayLayerKind.MapPanel)!;
            SourceTransform mapShotTransform = mapShotLayer.Transform.Normalized();
            OverlayDrawItem? mapShotItem = frame.Items
                .FirstOrDefault(draw => draw.Kind == OverlayLayerKind.MapPanel);
            if (mapShotItem != null)
            {
                var mapCompositor = new SceneCompositor();
                byte[] mapCanvas = new byte[mapCompositor.RequiredBytes];
                mapCompositor.Compose(Array.Empty<SceneItem>(), new[] { mapShotItem }, mapCanvas, includeOverlay: true);
                SaveCropScaled(mapCanvas, mapCompositor.Width, mapCompositor.Height, mapCompositor.Stride,
                    new Rect(mapShotTransform.X, mapShotTransform.Y, mapShotTransform.W, mapShotTransform.H), 2,
                    Path.Combine(directory, "MapPanel-2x.png"));
                Console.WriteLine($"  MapPanel-2x.png：图层 {mapShotTransform} · 卡片 " +
                                  $"{renderer.RenderedMapCards(mapShotLayer.Id).Count} 张");
                foreach (var card in renderer.RenderedMapCards(mapShotLayer.Id))
                {
                    Console.WriteLine($"    #{card.Index} {card.MapName} · {card.State} · 图={card.HasImage} " +
                        $"灰阶={card.Grayscale} · 锁={(card.HasLock ? card.LockRect.ToString() : "无")} · " +
                        $"渐变 {card.GradientTopAlpha:0.###}→{card.GradientBottomAlpha:0.###}" +
                        $"（{card.GradientStart}→{card.GradientEnd}）· 归属「{card.TeamName} / {card.CampLabel} / {card.TeamColor}」");
                }

                Console.WriteLine($"  MapPanel 归属（1.0.63）：选图 {snapshot.Current.MapPickOwner}" +
                    $"（卡面「{snapshot.Current.MapPickCardLabel}」）· ban {snapshot.Current.MapBanOwner}" +
                    $"（卡面「{snapshot.Current.MapBanCardLabel}」）");
            }

            var compositor = new SceneCompositor();
            byte[] composite = new byte[compositor.RequiredBytes];
            compositor.Compose(Array.Empty<SceneItem>(), frame.Items, composite, includeOverlay: true);
            string compositePng = Path.Combine(directory, "banpick-3-layers.png");
            SavePng(composite, compositor.Width, compositor.Height, compositor.Stride, compositePng);

            Console.WriteLine($"--bp-shot：{png}（{item.Bitmap.Width}×{item.Bitmap.Height}，带 alpha）");
            Console.WriteLine($"  BanPick 阶段 {frame.Phase.Label()} · 可见 {frame.VisibleCount} 层：{string.Join(" / ", frame.VisibleItems.Select(draw => draw.Kind))}");
            Console.WriteLine($"  合成图 {Path.GetFileName(compositePng)}（{compositor.Width}×{compositor.Height}，带 alpha）");
            Console.WriteLine($"  字体：{OverlayFonts.FamilyName} · 来源 {OverlayFonts.Source} · " +
                              $"文件存在={File.Exists(OverlayFonts.PrimaryFontPath)} · " +
                              $"解出={OverlayFonts.EnsurePrimaryFontFile()}");
            Console.WriteLine($"  阶段文字：{BpPanelPhaseText(snapshot.Current)}");
            OverlayBpScore bpScore = snapshot.Current.BpScore;
            Console.WriteLine($"  底栏数字（队伍1={project.PreMatch.Team1.DisplayName} / 队伍2={project.PreMatch.Team2.DisplayName}）：" +
                              $"总小分 {bpScore.TotalMinorHome}:{bpScore.TotalMinorAway} · " +
                              $"当前 BO {bpScore.CurrentBoMinorHome}:{bpScore.CurrentBoMinorAway} · " +
                              $"W {bpScore.HomeWins}:{bpScore.AwayWins} · 平 {bpScore.Draws} · " +
                              $"战果 {bpScore.RecordTextFor(0)} / {bpScore.RecordTextFor(1)}");
            Console.WriteLine("  文字：" + string.Join(" / ", renderer.RenderedTexts(OverlayLayer.DefaultId(OverlayLayerKind.BpPanel))));
            Console.WriteLine("  字号：" + string.Join(" / ",
                renderer.RenderedTextRuns(OverlayLayer.DefaultId(OverlayLayerKind.BpPanel))
                    .Select(run => $"{run.Text}@{run.FontSize:0.#}")));

            OverlayLayer bpLayer = project.Overlay.For(OverlayLayerKind.BpPanel)!;
            OverlaySnapshotData current = snapshot.Current;
            OverlayBpLayout.OverlayTeamNameFonts teamNames = OverlayBpLayout.ResolveTeamNameFonts(
                current.Team1.DisplayName, current.Team2.DisplayName, bpLayer.TeamNameFontSize);
            Console.WriteLine($"  队名统一宽度（{(teamNames.Fixed ? "固定" : "自动")}）：target={teamNames.TargetWidth:0.#}px · " +
                $"{current.Team1.DisplayName}@{teamNames.LeftFontSize:0.#} 实测 {teamNames.LeftWidth:0.#}×" +
                $"{teamNames.LeftHorizontalScale:0.###}={teamNames.LeftRenderedWidth:0.#}px · " +
                $"{current.Team2.DisplayName}@{teamNames.RightFontSize:0.#} 实测 {teamNames.RightWidth:0.#}×" +
                $"{teamNames.RightHorizontalScale:0.###}={teamNames.RightRenderedWidth:0.#}px");

            // 1.0.43：元素解耦的现场数字（截图旁证）。
            BpElement mapElement = bpLayer.GetBpElement(BpElementKind.MapName);
            BpElement totalLeftElement = bpLayer.GetBpElement(BpElementKind.TotalScoreLeft);
            BpElement totalRightElement = bpLayer.GetBpElement(BpElementKind.TotalScoreRight);
            BpElement phaseElement = bpLayer.GetBpElement(BpElementKind.PhaseText);
            Console.WriteLine($"  BpPanel 元素：{bpLayer.BpElements.Count} 个（可独立 Rect / 字号 / 显隐）· " +
                $"地图名 {mapElement.Rect.X:0.#},{mapElement.Rect.Y:0.#} {mapElement.Rect.Width:0.#}×{mapElement.Rect.Height:0.#} @ {mapElement.FontSize:0.#} · " +
                $"左分 {totalLeftElement.Rect.X:0.#}–{totalLeftElement.Rect.X + totalLeftElement.Rect.Width:0.#} · " +
                $"右分 {totalRightElement.Rect.X:0.#}–{totalRightElement.Rect.X + totalRightElement.Rect.Width:0.#} · " +
                $"阶段 @ {phaseElement.FontSize:0.#} · GAME 标签 @ {OverlayBpLayout.GameLabelFont:0.#}（框高 {OverlayBpLayout.GlobalBanLabelHeight:0.#}）");

            foreach (var run in renderer.RenderedImageRuns(OverlayLayer.DefaultId(OverlayLayerKind.BpPanel))
                         .Where(run => run.Name is "FifthPersonaSurvivorPick" or "FifthPersonaHunterPick"))
            {
                // 1.0.43：pick 立绘固定取源图**上 3/4**（宽度不变、高 ceil(源高×0.75)）→ Uniform 居中；ban 位不受影响。
                bool topThreeQuarters = run.CropRect.X == 0 && run.CropRect.Y == 0
                                        && run.CropRect.Width == run.SourceWidth
                                        && Math.Abs(run.CropRect.Height - Math.Ceiling(run.SourceHeight * 0.75)) <= 1;
                double left = run.ImageRect.X - run.SlotRect.X;
                double right = run.SlotRect.Right - run.ImageRect.Right;
                double top = run.ImageRect.Y - run.SlotRect.Y;
                double bottom = run.SlotRect.Bottom - run.ImageRect.Bottom;
                Console.WriteLine($"  pick：{run.Name} 槽 {run.SlotRect.X:0.#},{run.SlotRect.Y:0.#} " +
                    $"{run.SlotRect.Width:0.#}×{run.SlotRect.Height:0.#} · 图 {run.ImageRect.X:0.#}," +
                    $"{run.ImageRect.Y:0.#} {run.ImageRect.Width:0.#}×{run.ImageRect.Height:0.#} · " +
                    $"{run.Stretch} · 裁 {run.CropRect.Width}×{run.CropRect.Height} / 源 {run.SourceWidth}×{run.SourceHeight}" +
                    $"（上 3/4={topThreeQuarters}）· 边距 左{left:0.#}/右{right:0.#}/上{top:0.#}/下{bottom:0.#}");
            }

            Console.WriteLine("  pick 取样（RGB）：求生#1 顶 " + PixelText(item.Bitmap, 93, 850) +
                " 底 " + PixelText(item.Bitmap, 93, 1000) +
                " · 监管 " + PixelText(item.Bitmap, 1535, 880));
            Console.WriteLine("  ban 取样（RGB，R=G=B 即灰阶）：全局禁用#1 " + PixelText(item.Bitmap, 51, 283) +
                " · 左#2 " + PixelText(item.Bitmap, 128, 776) +
                " · 左#3 " + PixelText(item.Bitmap, 206, 776) +
                " · 右#1 " + PixelText(item.Bitmap, 1792, 776) +
                " · 右#2 " + PixelText(item.Bitmap, 1870, 776));
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"--bp-shot 失败：{ex.GetType().Name}：{ex.Message}");
            Console.WriteLine(ex.StackTrace);
            return 1;
        }
    }

    /// <summary>
    /// 1.0.65：把**赛前信息**的「地图选图方」改成指定队伍（`home` / `away` / 含 1 / 2 的写法），
    /// 再同步每个 BO 的选图步骤 —— 与界面里那两个互斥按钮走的是同一条路（模型 + ApplyMapPickTeam）。
    /// **只改内存演示数据**。ban 图队伍由"选图对方"派生，所以这一处改动同时决定地图卡与按钮的归属。
    /// </summary>
    private static void ApplyMapPickTeam(DirectorProject project, string text)
    {
        MatchActor actor = text.Contains('2')
                           || text.Contains("away", StringComparison.OrdinalIgnoreCase)
            ? MatchActor.Away
            : MatchActor.Home;

        // 1.0.65：归属的唯一来源是赛前信息（规则里的步骤只是它的投影）。
        project.PreMatch.MapPickTeamIndex = actor == MatchActor.Away ? 1 : 0;
        int changed = project.Rules.ApplyMapPickTeam(actor);

        Console.WriteLine($"--map-pick-team {text}：赛前信息选图方 → {project.PreMatch.MapPickTeamText}" +
                          $"（同步 {changed} 个 BO 的选图步骤，ban 图 = {actor.Opponent().OwnerLabel()}，只改内存演示数据）");
    }

    private static string BpPanelPhaseText(OverlaySnapshotData data) => $"GAME {data.CurrentGame} " +
        (data.CurrentIsTiebreak ? "OVERTIME" : data.CurrentHalf == MatchHalf.Upper ? "FIRST HALF" : "SECOND HALF");

    /// <summary>
    /// 演示工程：尽量贴近参考截图（第 2 局下半场 · 求生蓝 / 监管红 · 小分 5:7 · BO 2:2）。
    /// <paramref name="pickMode"/>：0 = 身份（选择顺序 = 位置顺序）；1 = 4 格全换（B,A,D,C）；
    /// 2 = 只换第 1、2 格（B,A,C,D，1.0.48 逐槽淡化取证用）。
    /// </summary>
    private static DirectorProject BuildProject(int pickMode = 0, string? survivorTheme = null,
        string? hunterTheme = null)
    {
        var project = new DirectorProject();
        project.LoadGameData();      // 只读默认数据目录里的 rules.json / pools.json（拿真实角色与地图图）

        project.PreMatch.BestOf = 3;
        project.PreMatch.Team1.Name = "GLORY";
        project.PreMatch.Team1.ThemeColor = survivorTheme ?? "#E8C25A";
        project.PreMatch.Team2.Name = "ACT";
        project.PreMatch.Team2.ThemeColor = hunterTheme ?? "#E8E8E8";
        for (int i = 0; i < 4; i++)
        {
            project.PreMatch.Team1.Survivors[i].Name = new[] { "GR_citie", "GR_Bye", "GR_Czai", "GR_heart" }[i];
            project.PreMatch.Team2.Survivors[i].Name = new[] { "ACT_1", "ACT_2", "ACT_3", "ACT_4" }[i];
        }

        project.PreMatch.Team1.Hunters[0].Name = "GR_yu";
        project.PreMatch.Team2.Hunters[0].Name = "ACT_zz9";

        string[] survivors = PickPoolNames(project, GamePoolKind.Survivor, 8);
        string[] hunters = PickPoolNames(project, GamePoolKind.Hunter, 4);
        string[] maps = PickPoolNames(project, GamePoolKind.Map, 99);
        // 参考截图那张图是「月亮河公园」；池子里没有就退回第一张有图的地图。
        string mapName = maps.FirstOrDefault(name => name.Contains("月亮河", StringComparison.Ordinal))
                         ?? maps.FirstOrDefault() ?? string.Empty;
        string mapBan = maps.FirstOrDefault(name => name.Contains("湖景", StringComparison.Ordinal))
                        ?? maps.FirstOrDefault(name => !string.Equals(name, mapName, StringComparison.Ordinal))
                        ?? string.Empty;

        // 第 1 局（打完）：GLORY 3 : ACT 5 → ACT 赢下这一局（行 6 右边 W1）。
        // 上半场 GLORY 求生 1 逃出（1:3）+ 下半场 GLORY 监管 2 逃出（2:2）= 3:5。
        MatchHalfRecord bo1Upper = project.Schedule.GetOrCreate(1, MatchHalf.Upper);
        bo1Upper.Home.Camp = PlayerCamp.Sur;      // GLORY 求生
        bo1Upper.Away.Camp = PlayerCamp.Hun;
        if (mapBan.Length > 0) bo1Upper.SetMapBan(0, mapBan);
        bo1Upper.MapName = mapName;
        bo1Upper.SurvivorEscapes = 1;             // GLORY 1 : ACT 3

        MatchHalfRecord bo1Lower = project.Schedule.GetOrCreate(1, MatchHalf.Lower);
        bo1Lower.Home.Camp = PlayerCamp.Hun;      // 下半场换边：GLORY 监管
        bo1Lower.Away.Camp = PlayerCamp.Sur;
        bo1Lower.MapName = mapName;
        bo1Lower.SurvivorEscapes = 2;             // ACT 求生 2 : GLORY 监管 2 → GLORY 2 : ACT 2

        // 第 2 局上半场打完：GLORY 2 : ACT 2 → 总小分 5:7（与实拍一致）。
        MatchHalfRecord bo2Upper = project.Schedule.GetOrCreate(2, MatchHalf.Upper);
        bo2Upper.Home.Camp = PlayerCamp.Sur;
        bo2Upper.Away.Camp = PlayerCamp.Hun;
        bo2Upper.MapName = mapName;
        if (mapBan.Length > 0) bo2Upper.SetMapBan(0, mapBan);
        bo2Upper.SurvivorEscapes = 2;             // GLORY 2 : ACT 2

        // 第 2 局下半场 = 当前半场（实拍里的 GAME 2 SECOND HALF）。
        // **小分先不填**：行 5「当前 BO 小分」= 已打完的上半场 2:2，行 2「总小分」= 5:7。
        MatchHalfRecord current = project.Schedule.GetOrCreate(2, MatchHalf.Lower);
        current.Home.Camp = PlayerCamp.Sur;       // GLORY 求生
        current.Away.Camp = PlayerCamp.Hun;       // ACT 监管
        current.MapName = mapName;
        if (mapBan.Length > 0) current.SetMapBan(0, mapBan);

        // 本半场 ban / pick（求生 4 名 + 监管 1 名），阵容与角色分配都给上。
        for (int i = 0; i < Math.Min(4, survivors.Length); i++)
            current.Home.AddPick(survivors[i], PlayerCamp.Sur);
        if (hunters.Length > 0) current.Away.AddPick(hunters[0], PlayerCamp.Hun);
        for (int i = 0; i < 2 && survivors.Length > 5; i++)
            current.Away.AddBan(survivors[5 + i], PlayerCamp.Sur);
        for (int i = 0; i < 2 && hunters.Length > 1; i++)
            current.Home.AddBan(hunters[1 + (i % Math.Max(1, hunters.Length - 1))], PlayerCamp.Hun);

        string[] fieldIds = { "GR_citie", "GR_Bye", "GR_Czai", "GR_heart" };
        for (int i = 0; i < 4; i++) current.TrySetOnFieldSurvivor(i, fieldIds[i], out _);
        current.OnFieldHunterId = "ACT_zz9";
        // --picks-order 时归属顺序 = B,A,D,C（与选择顺序 A,B,C,D 不同），用来拍顺序切换的两帧对比。
        // --picks-partial 时 = B,A,C,D：只有第 1、2 格换角色，第 3、4 格保持不动。
        int[] assignmentOrder = pickMode switch
        {
            1 => new[] { 1, 0, 3, 2 },
            2 => new[] { 1, 0, 2, 3 },
            _ => new[] { 0, 1, 2, 3 },
        };
        for (int i = 0; i < 4; i++)
        {
            int assignmentIndex = Math.Min(assignmentOrder[i], survivors.Length - 1);
            current.SetAssignment(fieldIds[i], PlayerCamp.Sur, survivors[assignmentIndex]);
        }
        current.SetAssignment("ACT_zz9", PlayerCamp.Hun, hunters.Length > 0 ? hunters[0] : string.Empty);

        // 全局禁用：第 1 局求生 4 条 + 监管 2 条（第 2/3 局还没开始 → 画锁）。
        // **不再调 RebuildGlobalBans**：那会按赛程重新生成条目（局号/槽号按规则算），把这个演示数据冲掉。
        for (int slot = 0; slot < 4 && slot < survivors.Length; slot++)
            project.Schedule.GlobalBans.Insert(0, PlayerCamp.Sur, 1, slot, survivors[slot]);
        for (int slot = 0; slot < 2 && slot < hunters.Length; slot++)
            project.Schedule.GlobalBans.Insert(1, PlayerCamp.Hun, 1, slot, hunters[slot]);
        for (int slot = 0; slot < 4 && slot < survivors.Length; slot++)
            project.Schedule.GlobalBans.Insert(1, PlayerCamp.Sur, 1, slot, survivors[slot]);
        for (int slot = 0; slot < 2 && slot < hunters.Length; slot++)
            project.Schedule.GlobalBans.Insert(0, PlayerCamp.Hun, 1, slot, hunters[slot]);

        // 1.0.52：pick 首次出现渐显的底图 —— 先清掉本半场 pick / 归属 / ban，让底图是"空"。
        if (pickMode == 3)
        {
            current.Home.Picks.Clear();
            current.Away.Picks.Clear();
            current.Home.Bans.Clear();
            current.Away.Bans.Clear();
            current.ClearAssignments();
            current.OnFieldHunterId = string.Empty;
        }

        return project;
    }

    /// <summary>
    /// 1.0.52 取证：pick 空 → 渐显 40% → 完成（整帧 + pick 区 2×），再给 ban 位加一个角色，
    /// 存"加之前 / 加之后"（整帧 + ban 区 4×）证明 ban 是**立即出现**、没有渐显。
    /// </summary>
    private static OverlayRenderFrame SavePickAppearShots(DirectorProject project, OverlaySnapshot snapshot,
        OverlayRenderer renderer, OverlayRenderFrame emptyFrame, string directory)
    {
        string[] survivors = PickPoolNames(project, GamePoolKind.Survivor, 8);
        MatchHalfRecord current = project.Schedule.GetOrCreate(2, MatchHalf.Lower);
        if (survivors.Length == 0)
        {
            Console.WriteLine("--picks-appear：池子里没有带图的求生角色，跳过");
            return emptyFrame;
        }

        Rect pickCrop = new(0, 800, OverlayBpLayout.DesignWidth, 280);
        int rendersBefore = renderer.RenderCount;
        SaveFrame(emptyFrame, Path.Combine(directory, "picks-empty.png"));
        SaveCropScaled(emptyFrame, pickCrop, 2, Path.Combine(directory, "picks-empty-picks-2x.png"));

        current.Home.AddPick(survivors[0], PlayerCamp.Sur);
        snapshot.FlushPendingChanges();
        OverlayRenderFrame startFrame = renderer.Render();
        OverlayAssignmentFade fade = renderer.AssignmentFade;
        Console.WriteLine($"  picks-appear：空 → {survivors[0]} · Reveal={fade.Reveal} " +
                          $"变化槽=[{string.Join(",", fade.ChangedSlotIndices)}] " +
                          $"变化矩形={string.Join(" / ", ChangedRects(startFrame))} · 触发 {fade.TriggerCount} 次");

        // 40% 进度：Advance 单步上限 100ms，拆成 100 + 12。
        renderer.AdvanceTransition(100);
        renderer.Render();
        renderer.AdvanceTransition(12);
        OverlayRenderFrame midFrame = renderer.Render();
        Console.WriteLine($"  picks-appear：渐显中点 Progress={fade.Progress:0.000}（新位图只在变化槽内叠加以此 alpha）");
        SaveFrame(midFrame, Path.Combine(directory, "picks-fade-40.png"));
        SaveCropScaled(midFrame, pickCrop, 2, Path.Combine(directory, "picks-fade-40-picks-2x.png"));

        int frames = 0;
        while (fade.IsActive && frames < 60)
        {
            renderer.AdvanceTransition(OverlayAssignmentFade.FrameMilliseconds);
            renderer.Render();
            frames++;
        }

        OverlayRenderFrame doneFrame = renderer.Render();
        SaveFrame(doneFrame, Path.Combine(directory, "picks-done.png"));
        SaveCropScaled(doneFrame, pickCrop, 2, Path.Combine(directory, "picks-done-picks-2x.png"));
        Console.WriteLine($"  picks-appear：完成（再推进 {frames} 帧）· 总时长 {fade.ElapsedMilliseconds:0.#}ms · " +
                          $"过渡期间 RenderCount {rendersBefore} → {renderer.RenderCount}");

        // ban 立即出现：BO2 求生 ban 有 4 格，第 1 格从空变有。
        byte[] beforeCanvas = ComposeFrame(doneFrame, out SceneCompositor compositor);
        Rect banCrop = new(0, 700, 360, 140);
        SavePng(beforeCanvas, compositor.Width, compositor.Height, compositor.Stride,
            Path.Combine(directory, "ban-before.png"));
        SaveCropScaled(beforeCanvas, compositor.Width, compositor.Height, compositor.Stride, banCrop, 4,
            Path.Combine(directory, "ban-before-4x.png"));

        int triggersBeforeBan = fade.TriggerCount;
        string banName = survivors.Length > 1 ? survivors[1] : survivors[0];
        current.Home.AddBan(banName, PlayerCamp.Sur);
        snapshot.FlushPendingChanges();
        OverlayRenderFrame banFrame = renderer.Render();
        byte[] afterCanvas = ComposeFrame(banFrame, out compositor);
        SavePng(afterCanvas, compositor.Width, compositor.Height, compositor.Stride,
            Path.Combine(directory, "ban-after.png"));
        SaveCropScaled(afterCanvas, compositor.Width, compositor.Height, compositor.Stride, banCrop, 4,
            Path.Combine(directory, "ban-after-4x.png"));
        Console.WriteLine($"  ban-appear：空 → {banName} · Fade.IsActive={fade.IsActive} " +
                          $"IsAnimating={renderer.IsAnimating} · 触发 {fade.TriggerCount}（ban 前 {triggersBeforeBan}）" +
                          " · ban 图首帧就是最终像素");
        return banFrame;
    }

    /// <summary>一帧里 BpPanel 的变化矩形（控制台取证用）。</summary>
    private static IEnumerable<string> ChangedRects(OverlayRenderFrame frame)
        => frame.Items.Where(item => item.Kind == OverlayLayerKind.BpPanel)
            .SelectMany(item => item.ChangedRects)
            .Select(rect => $"({rect.X:0.#},{rect.Y:0.#}) {rect.Width:0.#}×{rect.Height:0.#}");

    /// <summary>把一帧 overlay 合成后，按矩形裁剪并整数倍放大（最近邻）存 PNG。</summary>
    private static void SaveCropScaled(OverlayRenderFrame frame, Rect crop, int scale, string path)
    {
        byte[] canvas = ComposeFrame(frame, out SceneCompositor compositor);
        SaveCropScaled(canvas, compositor.Width, compositor.Height, compositor.Stride, crop, scale, path);
    }

    /// <summary>把 BGRA 画布按矩形裁剪并整数倍放大（最近邻）存 PNG。</summary>
    private static void SaveCropScaled(byte[] bgra, int width, int height, int stride, Rect crop, int scale,
        string path)
    {
        int x0 = Math.Clamp((int)Math.Round(crop.X), 0, width);
        int y0 = Math.Clamp((int)Math.Round(crop.Y), 0, height);
        int x1 = Math.Clamp((int)Math.Round(crop.X + crop.Width), x0, width);
        int y1 = Math.Clamp((int)Math.Round(crop.Y + crop.Height), y0, height);
        int cropWidth = x1 - x0;
        int cropHeight = y1 - y0;
        if (cropWidth <= 0 || cropHeight <= 0) return;

        scale = Math.Max(1, scale);
        int scaledWidth = cropWidth * scale;
        int scaledHeight = cropHeight * scale;
        var scaled = new byte[scaledWidth * scaledHeight * 4];
        for (int y = 0; y < scaledHeight; y++)
        {
            int sourceRow = (y0 + y / scale) * stride;
            int destinationRow = y * scaledWidth * 4;
            for (int x = 0; x < scaledWidth; x++)
            {
                int s = sourceRow + (x0 + x / scale) * 4;
                int d = destinationRow + x * 4;
                scaled[d] = bgra[s];
                scaled[d + 1] = bgra[s + 1];
                scaled[d + 2] = bgra[s + 2];
                scaled[d + 3] = bgra[s + 3];
            }
        }

        SavePng(scaled, scaledWidth, scaledHeight, scaledWidth * 4, path);
    }

    private static string[] PickPoolNames(DirectorProject project, GamePoolKind kind, int count)
    {
        var names = new List<string>();
        foreach (var item in project.Pools.For(kind).Items)
        {
            if (string.IsNullOrWhiteSpace(item.Name)) continue;
            string? path = item.ResolvedImagePath;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
            names.Add(item.Name.Trim());
            if (names.Count >= count) break;
        }

        return names.ToArray();
    }

    private static string? ArgValue(string[] args, string name)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
            string rest = args[i].Length > name.Length ? args[i][name.Length..].TrimStart('=', ':') : string.Empty;
            if (rest.Length > 0) return rest;
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) return args[i + 1];
        }

        return null;
    }

    private static string PixelText(OverlayBitmap bitmap, int x, int y)
    {
        int offset = y * bitmap.Stride + x * 4;
        byte b = bitmap.Pixels[offset], g = bitmap.Pixels[offset + 1], r = bitmap.Pixels[offset + 2];
        bool gray = Math.Abs(r - g) <= 1 && Math.Abs(g - b) <= 1;
        return $"({r},{g},{b}){(gray ? "[灰]" : string.Empty)}";
    }

    /// <summary>把一帧 overlay（含所有可见层，按 alpha 合成到透明画布）存成 PNG。</summary>
    private static void SaveFrame(OverlayRenderFrame frame, string path)
    {
        byte[] canvas = ComposeFrame(frame, out SceneCompositor compositor);
        SavePng(canvas, compositor.Width, compositor.Height, compositor.Stride, path);
    }

    /// <summary>把一帧 overlay 合成到透明画布并返回像素（1.0.48 标注图用）。</summary>
    private static byte[] ComposeFrame(OverlayRenderFrame frame, out SceneCompositor compositor)
    {
        compositor = new SceneCompositor();
        byte[] canvas = new byte[compositor.RequiredBytes];
        compositor.Compose(Array.Empty<SceneItem>(), frame.Items, canvas, includeOverlay: true);
        return canvas;
    }

    /// <summary>在 BGRA 画布上画一个矩形边框（1.0.48 截图标注：变化槽红框）。</summary>
    private static void OutlineRect(byte[] bgra, int width, int height, int stride, Rect rect,
        byte b, byte g, byte r, int thickness)
    {
        int x0 = Math.Clamp((int)Math.Round(rect.X), 0, width);
        int y0 = Math.Clamp((int)Math.Round(rect.Y), 0, height);
        int x1 = Math.Clamp((int)Math.Round(rect.X + rect.Width), 0, width);
        int y1 = Math.Clamp((int)Math.Round(rect.Y + rect.Height), 0, height);
        if (x1 <= x0 || y1 <= y0) return;

        void Set(int x, int y)
        {
            if (x < 0 || x >= width || y < 0 || y >= height) return;
            int offset = y * stride + x * 4;
            bgra[offset] = b;
            bgra[offset + 1] = g;
            bgra[offset + 2] = r;
            bgra[offset + 3] = 0xFF;
        }

        for (int t = 0; t < Math.Max(1, thickness); t++)
        {
            for (int x = x0; x < x1; x++)
            {
                Set(x, y0 + t);
                Set(x, y1 - 1 - t);
            }

            for (int y = y0; y < y1; y++)
            {
                Set(x0 + t, y);
                Set(x1 - 1 - t, y);
            }
        }
    }

    private static void SavePng(byte[] bgra, int width, int height, int stride, string path)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, bgra, stride);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
        Console.WriteLine($"  {Path.GetFileName(path)} · {width}×{height} · {new FileInfo(path).Length / 1024} KB");
    }
}
