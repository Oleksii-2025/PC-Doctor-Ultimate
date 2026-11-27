namespace PcDoctor.Core.Monitoring;

/// <summary>
/// Кольцевой буфер фиксированной ёмкости для точек графика: при заполнении самые старые точки вытесняются,
/// поэтому память не растёт, сколько бы ни длился мониторинг. Не потокобезопасен — используется из одного потока.
/// </summary>
public sealed class SampleHistory<T>
{
    private readonly T[] _items;
    private int _start;

    public SampleHistory(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 2);
        _items = new T[capacity];
    }

    public int Capacity => _items.Length;

    public int Count { get; private set; }

    public void Add(T item)
    {
        if (Count < _items.Length)
        {
            _items[(_start + Count) % _items.Length] = item;
            Count++;
        }
        else
        {
            _items[_start] = item;
            _start = (_start + 1) % _items.Length;
        }
    }

    public void Clear()
    {
        Array.Clear(_items);
        _start = 0;
        Count = 0;
    }

    /// <summary>Копия точек от самой старой к самой новой.</summary>
    public T[] ToArray()
    {
        var result = new T[Count];
        for (var i = 0; i < Count; i++)
        {
            result[i] = _items[(_start + i) % _items.Length];
        }

        return result;
    }
}
