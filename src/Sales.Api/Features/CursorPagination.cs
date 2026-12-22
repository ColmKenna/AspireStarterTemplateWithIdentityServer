using System.Buffers;
using System.Buffers.Text;

namespace Sales.Api.Features;

/// <summary>
///     Shared cursor pagination limits, lookahead trimming, and versioned Base64Url cursor framing.
/// </summary>
internal static class CursorPagination
{
    public const int DefaultPageLimit = 50;
    public const int MaxPageLimit = 200;
    public const byte CursorVersion = 1;

    private const int StackAllocThreshold = 512;

    public static int ResolveLimit(int? limit, string paramName = "limit")
    {
        int effectiveLimit = limit ?? DefaultPageLimit;
        ArgumentOutOfRangeException.ThrowIfLessThan(effectiveLimit, 1, paramName);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(effectiveLimit, MaxPageLimit, paramName);
        return effectiveLimit;
    }

    public static bool TryDecodeVersionedPayload(
        string? cursor,
        Span<byte> buffer,
        int minPayloadLength,
        out ReadOnlySpan<byte> payload)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minPayloadLength);
        ArgumentOutOfRangeException.ThrowIfLessThan(buffer.Length, 1 + minPayloadLength);

        payload = default;
        if (string.IsNullOrEmpty(cursor))
            return false;

        int minDecodedLength = 1 + minPayloadLength;
        int maxDecodedLength = Base64Url.GetMaxDecodedLength(cursor.Length);
        if (maxDecodedLength < minDecodedLength || maxDecodedLength > buffer.Length)
            return false;

        if (Base64Url.DecodeFromChars(cursor.AsSpan(), buffer, out int charsConsumed, out int bytesWritten) != OperationStatus.Done ||
            charsConsumed != cursor.Length ||
            bytesWritten < minDecodedLength ||
            buffer[0] != CursorVersion)
            return false;

        payload = buffer.Slice(1, bytesWritten - 1);
        return true;
    }

    public static string EncodeVersionedPayload<TState>(
        int payloadLength,
        TState state,
        SpanAction<byte, TState> writePayload)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(payloadLength);
        ArgumentNullException.ThrowIfNull(writePayload);

        int totalLength = 1 + payloadLength;
        byte[]? rented = totalLength > StackAllocThreshold ? ArrayPool<byte>.Shared.Rent(totalLength) : null;
        try
        {
            Span<byte> buffer = rented is not null
                ? rented.AsSpan(0, totalLength)
                : stackalloc byte[totalLength];

            buffer[0] = CursorVersion;
            writePayload(buffer.Slice(1), state);
            return Base64Url.EncodeToString(buffer);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public static bool TrimLookahead<T>(List<T> items, int limit)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);

        if (items.Count <= limit)
            return false;

        items.RemoveAt(limit);
        return true;
    }
}
