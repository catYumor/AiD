using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace EsportsDirector.Core;

/// <summary>
/// 极小的 INotifyPropertyChanged 基类。参照 OBS 的做法：源（source）自己持有状态，
/// 界面只做单向订阅，音量/静音等属性既可以从 UI 改，也可以从热键/脚本改。
/// </summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(propertyName);
        return true;
    }
}
