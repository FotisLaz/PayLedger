using System.Buffers.Binary;
using System.Buffers.Text;

using PayLedger.Api.Paging;
using PayLedger.Infrastructure.Paging;

namespace PayLedger.UnitTests.Paging;

public class CursorCodecTests
{
    [Fact]
    public void Encoded_cursor_decodes_to_the_same_position()
    {
        var cursor = new KeysetCursor(new DateTimeOffset(2026, 12, 3, 10, 15, 30, TimeSpan.Zero).AddTicks(1234), Guid.CreateVersion7());

        var decoded = CursorCodec.TryDecode(CursorCodec.Encode(cursor), out var result);

        Assert.True(decoded);
        Assert.Equal(cursor, result);
    }

    [Fact]
    public void Cursor_is_url_safe()
    {
        var encoded = CursorCodec.Encode(new KeysetCursor(DateTimeOffset.UnixEpoch, Guid.CreateVersion7()));

        Assert.Equal(Uri.EscapeDataString(encoded), encoded);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a cursor!")]
    [InlineData("AAAA")]
    public void Malformed_cursor_is_rejected(string? value)
    {
        Assert.False(CursorCodec.TryDecode(value, out _));
    }

    [Fact]
    public void Cursor_with_ticks_outside_the_valid_range_is_rejected()
    {
        var bytes = new byte[sizeof(long) + 16];
        BinaryPrimitives.WriteInt64BigEndian(bytes, long.MaxValue);

        Assert.False(CursorCodec.TryDecode(Base64Url.EncodeToString(bytes), out _));
    }
}