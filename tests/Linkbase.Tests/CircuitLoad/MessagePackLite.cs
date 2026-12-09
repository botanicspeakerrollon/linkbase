using System.Buffers.Binary;
using System.Text;

namespace Linkbase.Tests.CircuitLoad;

// The part of MessagePack that SignalR's hub protocol uses, so the headless circuit needs no package for it. Integers read
// back as long, maps as Dictionary<string, object?>, arrays as object?[] and bin as byte[].
internal sealed class MessagePackWriter
{
    private readonly MemoryStream _out = new();

    public void Nil() => _out.WriteByte(0xc0);

    public void Bool(bool value) => _out.WriteByte(value ? (byte)0xc3 : (byte)0xc2);

    public void Int(long value)
    {
        switch (value)
        {
            case >= 0 and < 128:
                _out.WriteByte((byte)value);
                break;
            case >= 0 and <= byte.MaxValue:
                _out.WriteByte(0xcc);
                _out.WriteByte((byte)value);
                break;
            case >= 0 and <= ushort.MaxValue:
                _out.WriteByte(0xcd);
                Big(2, (ulong)value);
                break;
            case >= 0 and <= uint.MaxValue:
                _out.WriteByte(0xce);
                Big(4, (ulong)value);
                break;
            case >= 0:
                _out.WriteByte(0xcf);
                Big(8, (ulong)value);
                break;
            case >= -32:
                _out.WriteByte((byte)(sbyte)value);
                break;
            case >= sbyte.MinValue:
                _out.WriteByte(0xd0);
                _out.WriteByte((byte)(sbyte)value);
                break;
            case >= short.MinValue:
                _out.WriteByte(0xd1);
                Big(2, (ulong)(ushort)(short)value);
                break;
            case >= int.MinValue:
                _out.WriteByte(0xd2);
                Big(4, (uint)(int)value);
                break;
            default:
                _out.WriteByte(0xd3);
                Big(8, (ulong)value);
                break;
        }
    }

    public void String(string? value)
    {
        if (value is null)
        {
            Nil();
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(value);
        if (bytes.Length < 32)
        {
            _out.WriteByte((byte)(0xa0 | bytes.Length));
        }
        else if (bytes.Length <= byte.MaxValue)
        {
            _out.WriteByte(0xd9);
            _out.WriteByte((byte)bytes.Length);
        }
        else if (bytes.Length <= ushort.MaxValue)
        {
            _out.WriteByte(0xda);
            Big(2, (ulong)bytes.Length);
        }
        else
        {
            _out.WriteByte(0xdb);
            Big(4, (ulong)bytes.Length);
        }

        _out.Write(bytes);
    }

    public void ArrayHeader(int count)
    {
        if (count < 16)
        {
            _out.WriteByte((byte)(0x90 | count));
        }
        else if (count <= ushort.MaxValue)
        {
            _out.WriteByte(0xdc);
            Big(2, (ulong)count);
        }
        else
        {
            _out.WriteByte(0xdd);
            Big(4, (ulong)count);
        }
    }

    public void MapHeader(int count)
    {
        if (count < 16)
        {
            _out.WriteByte((byte)(0x80 | count));
        }
        else
        {
            _out.WriteByte(0xde);
            Big(2, (ulong)count);
        }
    }

    public byte[] ToArray() => _out.ToArray();

    private void Big(int bytes, ulong value)
    {
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(buffer, value);
        _out.Write(buffer[(8 - bytes)..]);
    }
}

internal sealed class MessagePackReader(byte[] data, int position = 0)
{
    public int Position { get; private set; } = position;

    public object? Read()
    {
        var b = data[Position++];
        switch (b)
        {
            case <= 0x7f:
                return (long)b;
            case >= 0xe0:
                return (long)(sbyte)b;
            case >= 0xa0 and <= 0xbf:
                return Text(b & 0x1f);
            case >= 0x90 and <= 0x9f:
                return Array(b & 0x0f);
            case >= 0x80 and <= 0x8f:
                return Map(b & 0x0f);
        }

        switch (b)
        {
            case 0xc0:
                return null;
            case 0xc2:
                return false;
            case 0xc3:
                return true;
            case 0xc4:
                return Bytes(Number(1));
            case 0xc5:
                return Bytes(Number(2));
            case 0xc6:
                return Bytes(Number(4));
            case 0xca:
                return (double)BitConverter.Int32BitsToSingle((int)Number(4));
            case 0xcb:
                return BitConverter.Int64BitsToDouble((long)Number(8));
            case 0xcc:
                return (long)Number(1);
            case 0xcd:
                return (long)Number(2);
            case 0xce:
                return (long)Number(4);
            case 0xcf:
                return (long)Number(8);
            case 0xd0:
                return (long)(sbyte)Number(1);
            case 0xd1:
                return (long)(short)Number(2);
            case 0xd2:
                return (long)(int)Number(4);
            case 0xd3:
                return (long)Number(8);
            case 0xd9:
                return Text((int)Number(1));
            case 0xda:
                return Text((int)Number(2));
            case 0xdb:
                return Text((int)Number(4));
            case 0xdc:
                return Array((int)Number(2));
            case 0xdd:
                return Array((int)Number(4));
            case 0xde:
                return Map((int)Number(2));
            case 0xdf:
                return Map((int)Number(4));
            default:
                throw new InvalidDataException($"MessagePack type 0x{b:x2} isn't supported.");
        }
    }

    private ulong Number(int bytes)
    {
        ulong value = 0;
        for (var i = 0; i < bytes; i++)
        {
            value = (value << 8) | data[Position++];
        }

        return value;
    }

    private string Text(int length)
    {
        var text = Encoding.UTF8.GetString(data, Position, length);
        Position += length;
        return text;
    }

    private byte[] Bytes(ulong length)
    {
        var bytes = data.AsSpan(Position, (int)length).ToArray();
        Position += (int)length;
        return bytes;
    }

    private object?[] Array(int count)
    {
        var items = new object?[count];
        for (var i = 0; i < count; i++)
        {
            items[i] = Read();
        }

        return items;
    }

    private Dictionary<string, object?> Map(int count)
    {
        var map = new Dictionary<string, object?>(count);
        for (var i = 0; i < count; i++)
        {
            map[Read()?.ToString() ?? ""] = Read();
        }

        return map;
    }
}
