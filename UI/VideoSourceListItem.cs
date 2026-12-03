using System.Linq;
using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>
/// 视频流列表的一行：勾选绑定的是**当前场景项的可见性**，不是源采集开关。
/// 列表顺序也取自当前场景的 SceneItem 顺序，保证列表覆盖关系 = 合成覆盖关系。
/// </summary>
internal sealed class VideoSourceListItem
{
    private readonly MainWindow _main;

    public VideoSourceListItem(MainWindow main, VideoSource source)
    {
        _main = main;
        Source = source;
    }

    public VideoSource Source { get; }

    public string Name => Source.Name;

    public string Status => Source.Status;

    public bool HasSettings => Source.HasSettings;

    private SceneItem? SceneItem
        => _main.Project?.CurrentScene?.Items.FirstOrDefault(item => item.SourceId == Source.Id);

    public bool Visible
    {
        get => SceneItem?.Visible ?? false;
        set
        {
            SceneItem? item = SceneItem;
            if (item == null || item.Visible == value) return;
            item.Visible = value;
            _main.OnVideoSourceVisibilityChanged();
        }
    }
}
