namespace Apex.SolePOS.Application.Hardware;

/// <summary>A code read by a USB barcode scanner.</summary>
/// <param name="AverageGapMs">The average time between two characters: scanners type far faster than people.</param>
public sealed record ScannedCode(string Code, double AverageGapMs);

/// <summary>
/// Tells a USB barcode scanner from a person typing. A scanner works like a keyboard: it "types" the code very fast
/// and presses Enter. Characters closer together than <see cref="MaxGap"/>, at least <see cref="MinLength"/> of them,
/// followed by Enter, are a scan. Pure: the times come from the caller, so it is tested without a scanner.
/// </summary>
public sealed class ScanDetector
{
    public const int MinLength = 4;

    /// <summary>A longer pause starts a new burst (people rarely type two keys within 50 ms; scanners take 1–20 ms).</summary>
    public static readonly TimeSpan MaxGap = TimeSpan.FromMilliseconds(50);

    /// <summary>The average gap of a scan; a fast typist averages well over 60 ms.</summary>
    public const double MaxAverageGapMs = 30;

    private readonly System.Text.StringBuilder _burst = new();
    private TimeSpan _first;
    private TimeSpan _last;

    /// <summary>The characters of the current burst.</summary>
    public int Length => _burst.Length;

    /// <summary>
    /// Adds a typed character. Returns true when it starts a new burst (the caller may remember what the focused box
    /// held before, to put it back if the burst turns out to be a scan).
    /// </summary>
    public bool Push(char character, TimeSpan at)
    {
        var starts = _burst.Length == 0 || at - _last > MaxGap || at < _last;
        if (starts)
        {
            _burst.Clear();
            _first = at;
        }

        _burst.Append(character);
        _last = at;
        return starts;
    }

    /// <summary>Enter was pressed: the scanned code, or null when it was typed by a person.</summary>
    public ScannedCode? Enter(TimeSpan at)
    {
        try
        {
            if (_burst.Length < MinLength || at - _last > MaxGap || at < _last)
            {
                return null;
            }

            var average = (_last - _first).TotalMilliseconds / (_burst.Length - 1);
            var code = _burst.ToString().Trim();
            return average <= MaxAverageGapMs && code.Length >= MinLength ? new ScannedCode(code, Math.Round(average, 1)) : null;
        }
        finally
        {
            Reset();
        }
    }

    public void Reset() => _burst.Clear();
}
