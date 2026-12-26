using System.Text.Json;
using Lim.Desktop.Core.Security;

namespace Lim.Desktop.Voice;

public sealed class VoiceprintStore
{
    private const string SecretKey = "voice.owner.embedding.v1";
    private readonly ISecretStore _secrets;

    public VoiceprintStore(ISecretStore secrets)
    {
        _secrets = secrets;
    }

    public bool IsEnrolled => !string.IsNullOrWhiteSpace(_secrets.Get(SecretKey));

    public void SaveEmbedding(float[] embedding)
    {
        if (embedding is null || embedding.Length == 0)
        {
            throw new ArgumentException("Embedding vector must not be empty.", nameof(embedding));
        }

        _secrets.Set(SecretKey, JsonSerializer.Serialize(embedding));
    }

    public float[]? LoadEmbedding()
    {
        string? raw = _secrets.Get(SecretKey);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<float[]>(raw);
        }
        catch
        {
            return null;
        }
    }

    public void Clear() => _secrets.Remove(SecretKey);

    public (bool Verified, double Similarity) Verify(float[] candidate, double threshold = 0.60)
    {
        float[]? enrolled = LoadEmbedding();
        if (enrolled is null || enrolled.Length == 0 || candidate.Length != enrolled.Length)
        {
            return (false, 0.0);
        }

        double sim = CosineSimilarity(enrolled, candidate);
        return (sim >= threshold, sim);
    }

    public static double CosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length || a.Length == 0)
        {
            return 0.0;
        }

        double dot = 0, normA = 0, normB = 0;
        for (int i = 0; i < a.Length; i++)
        {
            dot += a[i] * (double)b[i];
            normA += a[i] * (double)a[i];
            normB += b[i] * (double)b[i];
        }

        double denom = Math.Sqrt(normA) * Math.Sqrt(normB);
        return denom <= 1e-12 ? 0.0 : dot / denom;
    }
}
