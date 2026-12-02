using System.Buffers.Binary;
using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;

using PayLedger.Infrastructure.Accounts;

namespace PayLedger.Api.Accounts;

// The cursor is opaque to clients: base64url of the last row's CreatedAt ticks (UTC) and its id.
public static class AccountCursorCodec
{
    private const int Size = sizeof(long) + 16;

    public static string Encode(AccountCursor cursor)
    {
        Span<byte> bytes = stackalloc byte[Size];
        BinaryPrimitives.WriteInt64BigEndian(bytes, cursor.CreatedAt.UtcTicks);
        cursor.Id.TryWriteBytes(bytes[sizeof(long)..]);
        return Base64Url.EncodeToString(bytes);
    }

    public static bool TryDecode(string? value, [NotNullWhen(true)] out AccountCursor? cursor)
    {
        cursor = null;
        Span<byte> bytes = stackalloc byte[Size];

        if (string.IsNullOrEmpty(value)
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

        cursor = new AccountCursor(new DateTimeOffset(ticks, TimeSpan.Zero), new Guid(bytes[sizeof(long)..]));
        return true;
    }
}