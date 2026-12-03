namespace EsportsDirector.UI.Flow;

/// <summary>2.3.3：右栏流程状态的单一来源。状态只表达“导播要处理什么”，不再混入赛程卡。</summary>
public enum FlowStepKind
{
    PreMatch,
    MapBp,
    RoleBp,
    Selection,
    Transition,
    TransitionVideo,
    Gameplay,
    PostGame,
    BoScore,
}

/// <summary>
/// 一个流程状态对应的流 / 控件 / 中央录入包。
/// 这里只描述“状态是什么”，不直接引用 MainWindow，方便独立测试与以后复用。
/// </summary>
public sealed record FlowStepDefinition(
    FlowStepKind Kind,
    string Title,
    string StreamRole,
    string? Control,
    string DataPackage);

/// <summary>右栏组件向外层暴露的动作；主窗口只订阅这些事件，不反向依赖右栏内部。</summary>
public interface IFlowControlCommands
{
    void RequestPlayerInfo();
    void RequestReshootScores();
    void RequestEmergencyStop();
    void RequestStreamSelection();
    void RequestPrevious();
    void RequestNext();
    void RequestJump();
    void RequestWait();
}

/// <summary>9 个状态的标准表；主窗口 / 测试都从这里取，不再各自硬编码。</summary>
public static class FlowStepCatalog
{
    public static readonly FlowStepDefinition[] All =
    [
        new(FlowStepKind.PreMatch, "赛前准备", "开场视频", "开场倒计时", "BO1 本场首发；BO2+ 人员轮换"),
        new(FlowStepKind.MapBp, "地图BP", "背景流", "地图BP面板", "地图 ban/pick"),
        new(FlowStepKind.RoleBp, "角色BP", "背景流", "角色BP面板", "本局BP设置 → 角色 ban/pick → 求生角色分配"),
        new(FlowStepKind.Selection, "展示选点", "游戏画面", "选点/比分控件", "求生天赋 + 监管天赋"),
        new(FlowStepKind.Transition, "转场", "无视频流", "转场页", "无录入"),
        new(FlowStepKind.TransitionVideo, "转场视频", "转场视频", null, "无录入"),
        new(FlowStepKind.Gameplay, "游戏画面", "游戏画面", "比分控件", "半场比分预输入（不立即显示）"),
        new(FlowStepKind.PostGame, "赛后数据", "背景流", "赛后数据面板", "只展示赛果"),
        new(FlowStepKind.BoScore, "BO比分", "背景流", "BO比分面板", "只展示派生比分"),
    ];

    public static FlowStepDefinition Of(FlowStepKind kind) => All[(int)kind];
}
