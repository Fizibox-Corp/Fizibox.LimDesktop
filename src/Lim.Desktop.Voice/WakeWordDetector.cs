using System.Globalization;
using System.Text;

namespace Lim.Desktop.Voice;

public sealed record WakeWordMatch(bool Matched, string RemainderCommand);

public sealed class WakeWordDetector
{
    private static readonly string[] DefaultLimVariants =
    [
        "lim oi", "linh oi", "liem oi", "lam oi", "lien oi",
        "min oi", "nim oi", "len oi", "im oi", "dim oi", "rim oi",
        "lim hoi", "linh hoi", "liem hoi", "lam hoi", "min hoi",
        "ly moi", "li moi", "lim moi", "linh moi", "liem moi", "le moi", "min moi",
        "lim o", "linh o", "liem o", "alo lim", "a lo lim"
    ];

    private string _wakePhrase;
    private string _normalizedWake;

    public string WakePhrase
    {
        get => _wakePhrase;
        set
        {
            _wakePhrase = string.IsNullOrWhiteSpace(value) ? "lim ơi" : value.Trim();
            _normalizedWake = Normalize(_wakePhrase);
        }
    }

    public WakeWordDetector(string wakePhrase = "lim ơi")
    {
        _wakePhrase = wakePhrase;
        _normalizedWake = Normalize(wakePhrase);
    }

    public WakeWordMatch Match(string transcript)
    {
        if (string.IsNullOrWhiteSpace(transcript))
        {
            return new WakeWordMatch(false, string.Empty);
        }

        string normTranscript = Normalize(transcript);

        // 1. Exact normalized match
        int idx = normTranscript.IndexOf(_normalizedWake, StringComparison.Ordinal);
        if (idx >= 0)
        {
            string remainder = normTranscript[(idx + _normalizedWake.Length)..].Trim();
            return new WakeWordMatch(true, remainder);
        }

        // 2. Phonetic aliases when using default "lim ơi" wake phrase (Vosk small-vn model often outputs linh/liem/lam)
        if (_normalizedWake == "lim oi")
        {
            foreach (string variant in DefaultLimVariants)
            {
                int vIdx = normTranscript.IndexOf(variant, StringComparison.Ordinal);
                if (vIdx >= 0)
                {
                    string remainder = normTranscript[(vIdx + variant.Length)..].Trim();
                    return new WakeWordMatch(true, remainder);
                }
            }
        }

        // 3. Fuzzy 2-word match: "<word1> oi" where edit distance(word1, wakeFirstWord) <= 1
        string[] wakeParts = _normalizedWake.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string[] words = normTranscript.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (wakeParts.Length == 2 && words.Length >= 2)
        {
            for (int i = 0; i < words.Length - 1; i++)
            {
                if (words[i + 1] == wakeParts[1] && LevenshteinDistance(words[i], wakeParts[0]) <= 1)
                {
                    string remainder = string.Join(' ', words.Skip(i + 2));
                    return new WakeWordMatch(true, remainder);
                }
            }
        }

        return new WakeWordMatch(false, string.Empty);
    }

    private static int LevenshteinDistance(string a, string b)
    {
        int[,] dp = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) dp[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) dp[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                dp[i, j] = Math.Min(Math.Min(dp[i - 1, j] + 1, dp[i, j - 1] + 1), dp[i - 1, j - 1] + cost);
            }
        }
        return dp[a.Length, b.Length];
    }

    public static string Normalize(string text)
    {
        string decomposed = text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        StringBuilder sb = new(decomposed.Length);
        bool prevSpace = false;

        foreach (char c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            char mapped = c == 'đ' ? 'd' : c;
            if (char.IsLetterOrDigit(mapped))
            {
                sb.Append(mapped);
                prevSpace = false;
            }
            else if (char.IsWhiteSpace(mapped) && !prevSpace)
            {
                sb.Append(' ');
                prevSpace = true;
            }
        }

        return sb.ToString().Trim();
    }
}
