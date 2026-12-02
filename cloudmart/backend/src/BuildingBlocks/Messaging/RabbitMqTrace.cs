using System.Diagnostics;
using System.Text;

namespace CloudMart.BuildingBlocks.Messaging;

public static class RabbitMqTrace
{
    public static void Inject(Activity? activity, IDictionary<string, object?> headers)
    {
        if (activity?.Id is not { Length: > 0 } traceParent)
        {
            return;
        }

        headers["traceparent"] = traceParent;

        if (!string.IsNullOrWhiteSpace(activity.TraceStateString))
        {
            headers["tracestate"] = activity.TraceStateString;
        }

        headers["x-event-time"] = DateTimeOffset.UtcNow.ToString("O");
    }

    public static ActivityContext? Extract(IDictionary<string, object?>? headers)
    {
        var traceParent = ReadHeader(headers, "traceparent");
        if (string.IsNullOrWhiteSpace(traceParent))
        {
            return null;
        }

        var traceState = ReadHeader(headers, "tracestate");
        return ActivityContext.TryParse(traceParent, traceState, isRemote: true, out var context)
            ? context
            : null;
    }

    public static string? ReadHeader(IDictionary<string, object?>? headers, string key)
    {
        if (headers is null || !headers.TryGetValue(key, out var value) || value is null)
        {
            return null;
        }

        return value switch
        {
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            ReadOnlyMemory<byte> memory => Encoding.UTF8.GetString(memory.Span),
            _ => value.ToString()
        };
    }
}
