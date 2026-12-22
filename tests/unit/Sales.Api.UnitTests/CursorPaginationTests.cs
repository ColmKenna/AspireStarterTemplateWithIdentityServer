using System.Buffers.Text;
using Sales.Api.Features;

namespace Sales.Api.UnitTests;

public sealed class CursorPaginationTests
{
    [Fact]
    public void Should_ReturnDefaultPageLimit_When_LimitIsNull()
    {
        int resolved = CursorPagination.ResolveLimit(limit: null);

        Assert.Equal(CursorPagination.DefaultPageLimit, resolved);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(CursorPagination.DefaultPageLimit)]
    [InlineData(CursorPagination.MaxPageLimit)]
    public void Should_ReturnLimit_When_LimitIsWithinBounds(int limit)
    {
        int resolved = CursorPagination.ResolveLimit(limit);

        Assert.Equal(limit, resolved);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(CursorPagination.MaxPageLimit + 1)]
    public void Should_ThrowArgumentOutOfRangeException_When_LimitIsOutOfBounds(int limit)
    {
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => CursorPagination.ResolveLimit(limit, "pageSize"));

        Assert.Equal("pageSize", exception.ParamName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Should_ReturnFalse_When_CursorIsNullOrBlank(string? cursor)
    {
        Span<byte> buffer = stackalloc byte[32];

        bool decoded = CursorPagination.TryDecodeVersionedPayload(cursor, buffer, minPayloadLength: 1, out ReadOnlySpan<byte> payload);

        Assert.False(decoded);
        Assert.True(payload.IsEmpty);
    }

    [Theory]
    [InlineData("not-a-valid-cursor!")]
    [InlineData("AQID=")]
    [InlineData("AQID+")]
    [InlineData("AQID/")]
    [InlineData("AQID!")]
    [InlineData("AQIDA")]
    public void Should_ReturnFalse_When_CursorHasInvalidOrTrailingBase64UrlCharacters(string cursor)
    {
        Span<byte> buffer = stackalloc byte[32];

        bool decoded = CursorPagination.TryDecodeVersionedPayload(cursor, buffer, minPayloadLength: 1, out ReadOnlySpan<byte> payload);

        Assert.False(decoded);
        Assert.True(payload.IsEmpty);
    }

    [Fact]
    public void Should_ReturnFalse_When_DecodedPayloadIsShorterThanMinimumLength()
    {
        string cursor = Base64Url.EncodeToString([CursorPagination.CursorVersion, 0x41]);
        Span<byte> buffer = stackalloc byte[16];

        bool decoded = CursorPagination.TryDecodeVersionedPayload(cursor, buffer, minPayloadLength: 2, out ReadOnlySpan<byte> payload);

        Assert.False(decoded);
        Assert.True(payload.IsEmpty);
    }

    [Fact]
    public void Should_ReturnFalse_When_DecodedPayloadExceedsBufferLength()
    {
        string cursor = Base64Url.EncodeToString([CursorPagination.CursorVersion, 1, 2, 3, 4]);
        Span<byte> buffer = stackalloc byte[4];

        bool decoded = CursorPagination.TryDecodeVersionedPayload(cursor, buffer, minPayloadLength: 1, out ReadOnlySpan<byte> payload);

        Assert.False(decoded);
        Assert.True(payload.IsEmpty);
    }

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)2)]
    [InlineData((byte)255)]
    public void Should_ReturnFalse_When_CursorVersionDoesNotMatch(byte version)
    {
        string cursor = Base64Url.EncodeToString([version, 0x10, 0x20]);
        Span<byte> buffer = stackalloc byte[16];

        bool decoded = CursorPagination.TryDecodeVersionedPayload(cursor, buffer, minPayloadLength: 1, out ReadOnlySpan<byte> payload);

        Assert.False(decoded);
        Assert.True(payload.IsEmpty);
    }

    [Fact]
    public void Should_DecodePayload_When_CursorMatchesVersionAndBounds()
    {
        byte[] expected = [0x10, 0x20, 0x30, 0x40];
        string cursor = Base64Url.EncodeToString([CursorPagination.CursorVersion, .. expected]);
        Span<byte> buffer = stackalloc byte[1 + expected.Length];

        bool decoded = CursorPagination.TryDecodeVersionedPayload(
            cursor,
            buffer,
            minPayloadLength: expected.Length,
            out ReadOnlySpan<byte> payload);

        Assert.True(decoded);
        Assert.Equal(expected, payload.ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(16)]
    [InlineData(511)]
    [InlineData(512)]
    [InlineData(600)]
    public void Should_EncodeVersionedPayloadAndRoundTrip_When_UsingStackAllocAndPooledPaths(int payloadLength)
    {
        byte[] expectedPayload = new byte[payloadLength];
        for (int i = 0; i < payloadLength; i++)
            expectedPayload[i] = (byte)(i % 251);

        string encoded = CursorPagination.EncodeVersionedPayload(
            payloadLength,
            expectedPayload,
            static (destination, source) => source.CopyTo(destination));

        byte[] raw = Base64Url.DecodeFromChars(encoded);
        Assert.Equal(1 + payloadLength, raw.Length);
        Assert.Equal(CursorPagination.CursorVersion, raw[0]);
        Assert.Equal(expectedPayload, raw[1..]);

        byte[] decodeBuffer = new byte[1 + payloadLength];
        bool decoded = CursorPagination.TryDecodeVersionedPayload(
            encoded,
            decodeBuffer,
            minPayloadLength: payloadLength,
            out ReadOnlySpan<byte> payload);

        Assert.True(decoded);
        Assert.Equal(expectedPayload, payload.ToArray());
    }

    [Fact]
    public void Should_ReturnFalseAndKeepItemsUnchanged_When_CountIsUnderLimit()
    {
        List<int> items = [1, 2];

        bool hasMore = CursorPagination.TrimLookahead(items, limit: 3);

        Assert.False(hasMore);
        Assert.Equal([1, 2], items);
    }

    [Fact]
    public void Should_ReturnFalseAndKeepItemsUnchanged_When_CountEqualsLimit()
    {
        List<int> items = [1, 2, 3];

        bool hasMore = CursorPagination.TrimLookahead(items, limit: 3);

        Assert.False(hasMore);
        Assert.Equal([1, 2, 3], items);
    }

    [Fact]
    public void Should_ReturnTrueAndRemoveLookaheadItem_When_CountExceedsLimit()
    {
        List<int> items = [1, 2, 3, 4];

        bool hasMore = CursorPagination.TrimLookahead(items, limit: 3);

        Assert.True(hasMore);
        Assert.Equal([1, 2, 3], items);
    }
}
