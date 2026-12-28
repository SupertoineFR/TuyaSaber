namespace TuyaSaber;

/// <summary>
/// Picks the few colors that a slow light gets. Small changes wait, so that a hit can be sent at once, and a
/// flash between two updates is kept for the next one instead of being missed.
/// </summary>
internal sealed class SlowLightPacer(int maxRate)
{
    private const float BigChange = 0.15f;
    private const float SmallChange = 0.03f;
    private const float SmallChangeDelay = 0.6f;

    private readonly float _interval = 1f / maxRate;
    private float _sinceSent = float.MaxValue;
    private Rgb _sent;
    private Rgb _brightest;

    /// <summary>Call this on every frame. Returns the color that the light should have now.</summary>
    public Rgb Next(Rgb color, float seconds)
    {
        _sinceSent += seconds;
        if (color.Level >= _brightest.Level)
            _brightest = color;
        if (_sinceSent < _interval)
            return _sent;

        // Only a flash that stands out is worth showing late.
        var next = _brightest.Level > color.Level + BigChange ? _brightest : color;
        float change = next.DistanceTo(_sent);
        if (change >= BigChange || (change >= SmallChange && _sinceSent >= SmallChangeDelay)
            || (next.Level <= 0 && _sent.Level > 0))
        {
            _sent = next;
            _sinceSent = 0;
        }
        _brightest = color;
        return _sent;
    }

    /// <summary>Goes dark at once.</summary>
    public void Reset()
    {
        _sinceSent = float.MaxValue;
        _sent = _brightest = default;
    }
}
