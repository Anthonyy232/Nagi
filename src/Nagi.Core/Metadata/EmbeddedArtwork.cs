using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using ATL;
using ATL.AudioData;

namespace Nagi.Core.Metadata;

internal static class EmbeddedArtwork
{
    public static bool CanSkipPictureRead(Track track, FileStream input)
    {
        var format = track.AudioFormat.MainID;
        var audio = track.TechnicalInformation;
        if (format is not (AudioDataIOFactory.CID_MPEG or AudioDataIOFactory.CID_FLAC) ||
            audio.AudioDataOffset is < 10 or > 32768 || track.MetadataFormats.Count != 1) return false;

        var length = (int)audio.AudioDataOffset;
        var buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            if (input.Length != length + audio.AudioDataSize) return false;
            var header = buffer.AsSpan(0, length);
            input.Position = 0;
            if (input.Read(header) != length) return false;

            var tag = (MetaDataIOFactory.TagType)track.MetadataFormats[0].MainID;
            return format == AudioDataIOFactory.CID_MPEG
                ? tag == MetaDataIOFactory.TagType.ID3V2 && HasNoId3Picture(header)
                : tag == MetaDataIOFactory.TagType.NATIVE && HasNoFlacPicture(header);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static bool HasNoId3Picture(ReadOnlySpan<byte> header)
    {
        if (!header.StartsWith("ID3"u8) || header[3] is not (3 or 4) || header[4] != 0 || header[5] != 0)
            return false;

        var size = 0;
        foreach (var octet in header[6..10])
        {
            if (octet >= 128) return false;
            size = (size << 7) | octet;
        }
        return size == header.Length - 10 && header.IndexOf("APIC"u8) < 0;
    }

    private static bool HasNoFlacPicture(ReadOnlySpan<byte> header)
    {
        if (!header.StartsWith("fLaC"u8)) return false;

        var blocks = header[4..];
        while (blocks.Length >= 4)
        {
            var block = BinaryPrimitives.ReadUInt32BigEndian(blocks);
            var type = (block >> 24) & 0x7f;
            var length = (int)(block & 0xffffff);
            blocks = blocks[4..];
            if (length > blocks.Length || type is not (0 or 1 or 3 or 4)) return false;
            if (type == 4 && HasPictureComment(blocks[..length])) return false;
            blocks = blocks[length..];
            if ((block >> 31) != 0) return blocks.IsEmpty;
        }
        return false;
    }

    private static bool HasPictureComment(ReadOnlySpan<byte> comments)
    {
        while (comments.IndexOf((byte)'=') is var end && end >= 0)
        {
            var key = comments[..end];
            if (key.Length >= 7 && Ascii.EqualsIgnoreCase(key[^7..], "PICTURE"u8) ||
                key.Length >= 8 && Ascii.EqualsIgnoreCase(key[^8..], "COVERART"u8)) return true;
            comments = comments[(end + 1)..];
        }
        return false;
    }
}
