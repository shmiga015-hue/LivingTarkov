namespace LivingTarkov.Core;

// Match the emitter ring's sequence modulo its fixed capacity. A recent
// older emission may arrive after a newer one in a different slot; an
// older emission in an overwritten source slot can never be reused.
public sealed class ConsumedCueWindow
{
    private readonly int[] _ids;
    public ConsumedCueWindow(int capacity)
    {
        if (capacity < 1 || capacity > 32) throw new System.ArgumentOutOfRangeException(nameof(capacity));
        _ids = new int[capacity];
    }

    public bool Contains(int id)
    {
        if (id <= 0) return true;
        return _ids[id % _ids.Length] >= id;
    }

    public bool TryConsume(int id)
    {
        if (Contains(id)) return false;
        _ids[id % _ids.Length] = id;
        return true;
    }
}
