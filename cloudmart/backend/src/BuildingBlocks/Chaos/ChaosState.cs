using CloudMart.BuildingBlocks.Diagnostics;

namespace CloudMart.BuildingBlocks.Chaos;

public sealed class ChaosState
{
    private readonly object _sync = new();
    private int _latencyMs;
    private int _errorRatePercent;
    private int _failNext;
    private long _injectedCount;
    private string? _preset;
    private DateTimeOffset _updatedAt = DateTimeOffset.UtcNow;
    private DateTimeOffset? _resetAt;

    public ChaosDecision Evaluate()
    {
        lock (_sync)
        {
            ResetIfExpired();

            if (_failNext > 0)
            {
                _failNext--;
                _injectedCount++;
                CloudMartDiagnostics.ChaosInjections.Add(1,
                    new KeyValuePair<string, object?>("chaos.type", "fail-next"));
                return new ChaosDecision(true, 0, "fail-next");
            }

            if (_errorRatePercent > 0 && Random.Shared.Next(100) < _errorRatePercent)
            {
                _injectedCount++;
                CloudMartDiagnostics.ChaosInjections.Add(1,
                    new KeyValuePair<string, object?>("chaos.type", "error"));
                return new ChaosDecision(true, 0, "error");
            }

            if (_latencyMs > 0)
            {
                _injectedCount++;
                CloudMartDiagnostics.ChaosInjections.Add(1,
                    new KeyValuePair<string, object?>("chaos.type", "latency"));
                return new ChaosDecision(false, _latencyMs, "latency");
            }

            return new ChaosDecision(false, 0, null);
        }
    }

    public void Apply(ChaosRequest request)
    {
        lock (_sync)
        {
            if (request.Reset == true)
            {
                ResetCore();
                return;
            }

            if (!string.IsNullOrWhiteSpace(request.Preset))
            {
                ApplyPreset(request.Preset.Trim().ToLowerInvariant());
            }

            if (request.LatencyMs is not null)
            {
                _latencyMs = Math.Clamp(request.LatencyMs.Value, 0, 30_000);
            }

            if (request.ErrorRatePercent is not null)
            {
                _errorRatePercent = Math.Clamp(request.ErrorRatePercent.Value, 0, 100);
            }

            if (request.FailNext is not null)
            {
                _failNext = Math.Clamp(request.FailNext.Value, 0, 1_000);
            }

            _updatedAt = DateTimeOffset.UtcNow;
            _resetAt = request.DurationSeconds is > 0
                ? _updatedAt.AddSeconds(Math.Min(request.DurationSeconds.Value, 3600))
                : null;
        }
    }

    public ChaosSnapshot Snapshot()
    {
        lock (_sync)
        {
            ResetIfExpired();
            return new ChaosSnapshot(
                _latencyMs,
                _errorRatePercent,
                _failNext,
                _injectedCount,
                _preset,
                _updatedAt,
                _resetAt);
        }
    }

    private void ApplyPreset(string preset)
    {
        switch (preset)
        {
            case "off":
            case "reset":
            case "none":
                ResetCore();
                break;
            case "latency-2s":
                _latencyMs = 2_000;
                _errorRatePercent = 0;
                _failNext = 0;
                _preset = preset;
                break;
            case "latency-5s":
                _latencyMs = 5_000;
                _errorRatePercent = 0;
                _failNext = 0;
                _preset = preset;
                break;
            case "errors-100":
                _latencyMs = 0;
                _errorRatePercent = 100;
                _failNext = 0;
                _preset = preset;
                break;
            case "flaky-30":
                _latencyMs = 0;
                _errorRatePercent = 30;
                _failNext = 0;
                _preset = preset;
                break;
            case "fail-next-5":
                _latencyMs = 0;
                _errorRatePercent = 0;
                _failNext = 5;
                _preset = preset;
                break;
            default:
                throw new ArgumentException(
                    $"Unknown chaos preset '{preset}'. Use off, latency-2s, latency-5s, errors-100, flaky-30 or fail-next-5.");
        }

        _updatedAt = DateTimeOffset.UtcNow;
    }

    private void ResetIfExpired()
    {
        if (_resetAt is not null && DateTimeOffset.UtcNow >= _resetAt)
        {
            ResetCore();
        }
    }

    private void ResetCore()
    {
        _latencyMs = 0;
        _errorRatePercent = 0;
        _failNext = 0;
        _preset = null;
        _updatedAt = DateTimeOffset.UtcNow;
        _resetAt = null;
    }
}

public sealed record ChaosRequest(
    int? LatencyMs = null,
    int? ErrorRatePercent = null,
    int? FailNext = null,
    int? DurationSeconds = null,
    string? Preset = null,
    bool? Reset = null);

public sealed record ChaosDecision(bool Fail, int LatencyMs, string? Kind);

public sealed record ChaosSnapshot(
    int LatencyMs,
    int ErrorRatePercent,
    int FailNext,
    long InjectedCount,
    string? Preset,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ResetAt);
