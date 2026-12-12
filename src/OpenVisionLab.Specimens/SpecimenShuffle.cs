namespace OpenVisionLab.Specimens;

/// <summary>
/// One industry, one run. Rechecks share their first selection until the caller ends the cycle.
/// A new permutation is drawn only after every entry has been used.
/// </summary>
public sealed class SpecimenShuffle
{
    private readonly string[] _keys;
    private readonly Random _random;
    private readonly Dictionary<string, string> _assigned = new(StringComparer.Ordinal);
    private int _next;

    internal SpecimenShuffle(string[] keys, Random random)
    {
        _keys = keys;
        _random = random;
        _random.Shuffle(_keys);
    }

    public int Count => _keys.Length;

    public string ForProduct(string productId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(productId);
        if (_assigned.TryGetValue(productId, out var existing)) return existing;
        if (_next == _keys.Length)
        {
            string last = _keys[^1];
            _random.Shuffle(_keys);
            if (Count > 1 && _keys[0] == last)
            {
                int other = _random.Next(1, Count);
                (_keys[0], _keys[other]) = (_keys[other], _keys[0]);
            }
            _next = 0;
        }
        string key = _keys[_next++];
        _assigned.Add(productId, key);
        return key;
    }

    /// <summary>Release identities from the completed cycle, keeping the remaining shuffled sequence.</summary>
    public void EndCycle() => _assigned.Clear();
}
