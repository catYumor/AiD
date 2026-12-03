using EsportsDirector.Core;

namespace EsportsDirector.UI.Flow;

public enum FlowMoveResult
{
    Moved,
    HalfChanged,
    BoChanged,
    SeriesEnd,
    Blocked,
}

/// <summary>
/// 2.3.3：右栏流程状态机。只负责 9 状态在「半场 / BO」之间的前进/后退边界，
/// 不直接碰 LiveControl / 赛程数据，便于单测和以后替换 UI。
/// </summary>
public sealed class FlowLoop
{
    public FlowStepKind Current { get; private set; } = FlowStepKind.PreMatch;
    public int BoNumber { get; private set; } = 1;
    public MatchHalf Half { get; private set; } = MatchHalf.Upper;
    public bool IsSeriesEnd { get; private set; }
    public int BestOf { get; set; } = 3;

    public void Reset()
    {
        Current = FlowStepKind.PreMatch;
        BoNumber = 1;
        Half = MatchHalf.Upper;
        IsSeriesEnd = false;
    }

    /// <summary>按当前实际状态对齐（首次点下一步 / 跳转后使用）。</summary>
    public void SetPosition(FlowStepKind current, int boNumber, MatchHalf half)
    {
        Current = current;
        BoNumber = Math.Max(1, boNumber);
        Half = half;
        IsSeriesEnd = false;
    }

    /// <summary>下一步。PostGame 上半场结束 → 下半场 RoleBp；下半场结束 → BoScore；BoScore → 下一 BO PreMatch。</summary>
    public FlowMoveResult Next()
    {
        if (IsSeriesEnd) return FlowMoveResult.SeriesEnd;
        switch (Current)
        {
            case FlowStepKind.PreMatch:
                Current = FlowStepKind.MapBp;
                return FlowMoveResult.Moved;
            case FlowStepKind.MapBp:
                Current = FlowStepKind.RoleBp;
                return FlowMoveResult.Moved;
            case FlowStepKind.RoleBp:
                Current = FlowStepKind.Selection;
                return FlowMoveResult.Moved;
            case FlowStepKind.Selection:
                Current = FlowStepKind.Transition;
                return FlowMoveResult.Moved;
            case FlowStepKind.Transition:
                Current = FlowStepKind.TransitionVideo;
                return FlowMoveResult.Moved;
            case FlowStepKind.TransitionVideo:
                Current = FlowStepKind.Gameplay;
                return FlowMoveResult.Moved;
            case FlowStepKind.Gameplay:
                Current = FlowStepKind.PostGame;
                return FlowMoveResult.Moved;
            case FlowStepKind.PostGame:
                if (Half == MatchHalf.Upper)
                {
                    Half = MatchHalf.Lower;
                    Current = FlowStepKind.RoleBp;   // 下半场跳过赛前准备 / 地图BP
                    return FlowMoveResult.HalfChanged;
                }
                Current = FlowStepKind.BoScore;
                return FlowMoveResult.Moved;
            case FlowStepKind.BoScore:
                if (BoNumber >= Math.Max(1, BestOf))
                {
                    IsSeriesEnd = true;
                    return FlowMoveResult.SeriesEnd;
                }
                BoNumber++;
                Half = MatchHalf.Upper;
                Current = FlowStepKind.PreMatch;
                return FlowMoveResult.BoChanged;
            default:
                return FlowMoveResult.Blocked;
        }
    }

    public FlowMoveResult Previous()
    {
        if (IsSeriesEnd) return FlowMoveResult.SeriesEnd;
        if (Current == FlowStepKind.PreMatch) return FlowMoveResult.Blocked;
        switch (Current)
        {
            case FlowStepKind.MapBp:
                Current = FlowStepKind.PreMatch;
                return FlowMoveResult.Moved;
            case FlowStepKind.RoleBp:
                if (Half == MatchHalf.Lower) return FlowMoveResult.Blocked; // 下半场第一步禁止退回上半场
                Current = FlowStepKind.MapBp;
                return FlowMoveResult.Moved;
            case FlowStepKind.Selection: Current = FlowStepKind.RoleBp; return FlowMoveResult.Moved;
            case FlowStepKind.Transition: Current = FlowStepKind.Selection; return FlowMoveResult.Moved;
            case FlowStepKind.TransitionVideo: Current = FlowStepKind.Transition; return FlowMoveResult.Moved;
            case FlowStepKind.Gameplay: Current = FlowStepKind.TransitionVideo; return FlowMoveResult.Moved;
            case FlowStepKind.PostGame: Current = FlowStepKind.Gameplay; return FlowMoveResult.Moved;
            case FlowStepKind.BoScore:
                Current = FlowStepKind.PostGame;
                return FlowMoveResult.Moved;
            default:
                return FlowMoveResult.Blocked;
        }
    }

    public void MarkSeriesEnd()
    {
        IsSeriesEnd = true;
        Current = FlowStepKind.BoScore;
    }
}
