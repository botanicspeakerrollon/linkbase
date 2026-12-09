using System.Text;

namespace Linkbase.Tests.CircuitLoad;

internal sealed record AttributeFrame(string Name, string? Value, ulong HandlerId);

// An element and the attributes drawn straight after it. Element is null for attributes with no element before them,
// which is how the server sends a changed attribute on an element the browser already has.
internal sealed record ElementRun(string? Element, IReadOnlyList<AttributeFrame> Attributes);

// Reads only what the headless circuit needs from a render batch: the elements and attributes in its reference frames, to
// find the event handler ids of the search box. The layout is the one blazor.web.js reads for a server circuit: the last
// 20 bytes hold the positions of five tables, a frame takes 20 bytes, and strings sit in a table of offsets.
internal static class RenderBatchReader
{
    private const int FrameLength = 20;
    private const int ElementFrame = 1;
    private const int AttributeFrame = 3;

    public static IReadOnlyList<ElementRun> Runs(byte[] batch)
    {
        var frames = Int(batch, batch.Length - 16);
        var count = Int(batch, frames);
        var strings = Int(batch, batch.Length - 4);
        var runs = new List<ElementRun>();
        string? element = null;
        List<AttributeFrame>? attributes = null;

        void Flush()
        {
            if (attributes is not null)
            {
                runs.Add(new ElementRun(element, attributes));
            }

            element = null;
            attributes = null;
        }

        for (var i = 0; i < count; i++)
        {
            var at = frames + 4 + (i * FrameLength);
            switch (Int(batch, at))
            {
                case ElementFrame:
                    Flush();
                    element = Text(batch, strings, Int(batch, at + 8));
                    attributes = [];
                    break;
                case AttributeFrame:
                    attributes ??= [];
                    attributes.Add(new AttributeFrame(
                        Text(batch, strings, Int(batch, at + 4)) ?? "",
                        Text(batch, strings, Int(batch, at + 8)),
                        BitConverter.ToUInt64(batch, at + 12)));
                    break;
                default:
                    Flush();
                    break;
            }
        }

        Flush();
        return runs;
    }

    private static int Int(byte[] batch, int at) => BitConverter.ToInt32(batch, at);

    private static string? Text(byte[] batch, int strings, int index)
    {
        if (index < 0)
        {
            return null;
        }

        var at = Int(batch, strings + (4 * index));
        var length = 0;
        var shift = 0;
        while (true)
        {
            var b = batch[at++];
            length |= (b & 0x7f) << shift;
            if (b < 0x80)
            {
                break;
            }

            shift += 7;
        }

        return Encoding.UTF8.GetString(batch, at, length);
    }
}
