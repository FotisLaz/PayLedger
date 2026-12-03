using System.Buffers.Binary;
using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;

using PayLedger.Infrastructure.Paging;

namespace PayLedger.Api.Paging;

// The cursor is opaque to clients: base64url of the last row's CreatedAt ticks (UTC) and its id.
public static class CursorCodec
{
    private const int Size = sizeof(long) + 16;

    public static string Encode(KeysetCursor cursor)
    {
        Span<byte> bytes = stackalloc byte[Size];
        BinaryPrimitives.WriteInt64BigEndian(bytes, cursor.CreatedAt.UtcTicks);
        cursor.Id.TryWriteBytes(bytes[sizeof(long)..]);
        return Base64Url.EncodeToString(bytes);
    }

    public static bool TryDecode(string? value, [NotNullWhen(true)] out KeysetCursor? cursor)
    {
        cursor = null;
        Span<byte> bytes = stackalloc byte[Size];

        // TryDecodeFromChars throws on characters outside the base64url alphabet, so validate first.
        if (string.IsNullOrEmpty(value)
            || !Base64Url.IsValid(value, out var decodedLength)
            || decodedLength != Size
            || !Base64Url.TryDecodeFromChars(value, bytes, out var written)
            || written != Size)
        {
            return false;
        }

        var ticks = BinaryPrimitives.ReadInt64BigEndian(bytes);
        if (ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks)
        {
            return false;
        }

        cursor = new KeysetCursor(new DateTimeOffset(ticks, TimeSpan.Zero), new Guid(bytes[sizeof(long)..]));
        return true;
    }
}