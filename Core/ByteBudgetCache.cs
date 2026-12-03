using System;
using System.Collections.Generic;

namespace EsportsDirector.Core;

/// <summary>
/// **按字节预算淘汰的 LRU 缓存**（2.1.7 内存优化用）。
///
/// <para>用途：解码后的图片（<c>ImageSource</c> / <c>OverlayBitmap</c>）常驻内存很可观 ——
/// 一张 810×1080 的全身立绘解码后就是 3.34 MiB，一个 BO 系列看下来能堆到上百 MiB。
/// 这里给缓存一个**字节上限**：插入时按「最近最少使用」淘汰，保证总量不随播放时长单调增长。</para>
///
/// <para>口径：<see cref="Bytes"/> 是"解码后像素占用的估算值"，不是托管堆精确值
/// （WPF/位图对象还有额外开销），用于预算控制足够。</para>
///
/// <para>线程：所有方法都在内部 <see cref="Gate"/> 上串行；缓存值要求已 Freeze。</para>
/// </summary>
internal sealed class ByteBudgetCache<TValue> where TValue : class
{
    private sealed class Entry
    {
        public string Key = string.Empty;
        public TValue? Value;
        public long Bytes;
    }

    private readonly object Gate = new();

    /// <summary>键 → 链表节点（键大小写不敏感：图片路径在 Windows 上就这规矩）。</summary>
    private readonly Dictionary<string, LinkedListNode<Entry>> Map = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>队首 = 最近使用，队尾 = 最久未用。</summary>
    private readonly LinkedList<Entry> Order = new();

    private long _budgetBytes;
    private long _bytes;

    public ByteBudgetCache(long budgetBytes)
    {
        _budgetBytes = Math.Max(0, budgetBytes);
    }

    /// <summary>当前预算（字节）。自检会临时调小它验证淘汰。</summary>
    public long BudgetBytes
    {
        get { lock (Gate) return _budgetBytes; }
        set
        {
            lock (Gate)
            {
                _budgetBytes = Math.Max(0, value);
                TrimLocked();
            }
        }
    }

    public long Bytes
    {
        get { lock (Gate) return _bytes; }
    }

    public int Count
    {
        get { lock (Gate) return Map.Count; }
    }

    /// <summary>累计淘汰过的条数（诊断 / 自检用）。</summary>
    public long Evictions { get; private set; }

    /// <summary>取一个缓存项并把它提到队首（最近使用）。</summary>
    public bool TryGet(string key, out TValue? value)
    {
        lock (Gate)
        {
            if (!Map.TryGetValue(key, out var node))
            {
                value = null;
                return false;
            }

            if (node != Order.First)
            {
                Order.Remove(node);
                Order.AddFirst(node);
            }

            value = node.Value.Value;
            return true;
        }
    }

    /// <summary>写入缓存项；<paramref name="value"/> 允许为 null（表示"这张图确实加载不出来"，避免反复读盘）。</summary>
    public void Set(string key, TValue? value, long bytes)
    {
        lock (Gate)
        {
            if (Map.TryGetValue(key, out var existing))
            {
                _bytes -= existing.Value.Bytes;
                Order.Remove(existing);
                Map.Remove(key);
            }

            var node = new Entry { Key = key, Value = value, Bytes = Math.Max(0, bytes) };
            var linked = Order.AddFirst(node);
            Map[key] = linked;
            _bytes += node.Bytes;
            TrimLocked();
        }
    }

    /// <summary>超过预算时从队尾淘汰（至少保留最近写入的 1 条，避免"刚放进去就被踢"）。</summary>
    private void TrimLocked()
    {
        while (_bytes > _budgetBytes && Order.Count > 1)
        {
            LinkedListNode<Entry> last = Order.Last!;
            Order.RemoveLast();
            Map.Remove(last.Value.Key);
            _bytes -= last.Value.Bytes;
            Evictions++;
        }
    }

    /// <summary>把当前内容压缩到预算内（返回本次淘汰条数）——切流程 / 阶段变化后可以主动调。</summary>
    public int TrimToBudget()
    {
        lock (Gate)
        {
            int before = Order.Count;
            TrimLocked();
            return before - Order.Count;
        }
    }

    public void Clear()
    {
        lock (Gate)
        {
            Map.Clear();
            Order.Clear();
            _bytes = 0;
        }
    }
}
