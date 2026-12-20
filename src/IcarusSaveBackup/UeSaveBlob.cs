using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace IcarusSaveBackup;

internal sealed class UeReader
{
    public readonly byte[] Bytes;
    public int P;
    public int Length => Bytes.Length;

    public UeReader(byte[] bytes, int pos = 0)
    {
        Bytes = bytes;
        P = pos;
    }

    public int I32()
    {
        var value = BitConverter.ToInt32(Bytes, P);
        P += 4;
        return value;
    }

    public byte Byte() => Bytes[P++];

    public byte[] Take(int count)
    {
        var slice = Bytes.AsSpan(P, count).ToArray();
        P += count;
        return slice;
    }

    public string FStr()
    {
        var length = I32();
        if (length == 0)
        {
            return "";
        }

        if (length > 0)
        {
            var raw = Take(length);
            return Encoding.Latin1.GetString(raw, 0, Math.Max(0, raw.Length - 1));
        }

        var chars = -length;
        var utf = Take(chars * 2);
        return Encoding.Unicode.GetString(utf, 0, Math.Max(0, utf.Length - 2));
    }
}

internal sealed class UeWriter
{
    public readonly List<byte> Bytes = [];

    public void I32(int value) => Bytes.AddRange(BitConverter.GetBytes(value));

    public void Byte(byte value) => Bytes.Add(value);

    public void Raw(byte[] data) => Bytes.AddRange(data);

    public void FStr(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            I32(0);
            return;
        }

        var encoded = Encoding.Latin1.GetBytes(value + "\0");
        I32(encoded.Length);
        Raw(encoded);
    }

    public byte[] ToArray() => [.. Bytes];
}

internal sealed class UeProp
{
    public string Name = "";
    public string Type = "";
    public int ArrayIndex;
    public byte HasGuid;
    public byte[] Guid = [];
    public string? StructName;
    public byte[] StructGuid = [];
    public string? InnerType;
    public byte? BoolValue;
    public string? EnumName;
    public string? MapKeyType;
    public string? MapValType;
    public byte[]? Raw;
    public List<UeProp>? Children;
    public List<List<UeProp>>? Elements;
    public int? ArrCount;
    public byte[]? ArrElemTag;
    public (List<UeProp> Props, bool Terminated, byte[] Trailing)? Decoded;
    public bool Dirty;

    public UeProp Clone()
    {
        return new UeProp
        {
            Name = Name,
            Type = Type,
            ArrayIndex = ArrayIndex,
            HasGuid = HasGuid,
            Guid = Guid.ToArray(),
            StructName = StructName,
            StructGuid = StructGuid.ToArray(),
            InnerType = InnerType,
            BoolValue = BoolValue,
            EnumName = EnumName,
            MapKeyType = MapKeyType,
            MapValType = MapValType,
            Raw = Raw?.ToArray(),
            Children = Children?.Select(item => item.Clone()).ToList(),
            Elements = Elements?.Select(elem => elem.Select(item => item.Clone()).ToList()).ToList(),
            ArrCount = ArrCount,
            ArrElemTag = ArrElemTag?.ToArray()
        };
    }
}

internal static class UeSaveBlob
{
    private static readonly HashSet<string> NativeStructs = new(StringComparer.Ordinal)
    {
        "Vector", "Rotator", "Quat", "Vector2D", "LinearColor", "Color", "Guid", "IntPoint", "DateTime"
    };

    public static (List<UeProp> Props, bool Terminated, byte[] Trailing) Parse(byte[] raw)
    {
        var reader = new UeReader(raw);
        var (props, terminated) = ReadProps(reader);
        var trailing = reader.P < raw.Length ? raw[reader.P..] : [];
        return (props, terminated, trailing);
    }

    public static byte[] Serialize(List<UeProp> props, bool terminated, byte[] trailing)
    {
        var writer = new UeWriter();
        WriteProps(writer, props, terminated);
        writer.Raw(trailing);
        return writer.ToArray();
    }

    public static byte[] Inflate(byte[] compressed)
    {
        using var input = new MemoryStream(compressed);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        zlib.CopyTo(output);
        return output.ToArray();
    }

    public static byte[] Deflate(byte[] raw)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        return output.ToArray();
    }

    public static string Sha1(byte[] raw) => Convert.ToHexString(SHA1.HashData(raw)).ToLowerInvariant();

    public static JsonNode LoadJson(string path) =>
        JsonNode.Parse(File.ReadAllText(path)) ?? throw new InvalidDataException("Empty JSON.");

    public static byte[] ReadBlob(JsonNode root)
    {
        var blob = root["ProspectBlob"] ?? throw new InvalidDataException("No ProspectBlob.");
        var text = blob["BinaryBlob"]?.GetValue<string>() ?? throw new InvalidDataException("No BinaryBlob.");
        return Inflate(Convert.FromBase64String(text));
    }

    public static void WriteBlob(JsonNode root, byte[] raw)
    {
        var blob = root["ProspectBlob"] ?? throw new InvalidDataException("No ProspectBlob.");
        var compressed = Deflate(raw);
        blob["Hash"] = Sha1(raw);
        blob["UncompressedLength"] = raw.Length;
        blob["TotalLength"] = compressed.Length;
        blob["DataLength"] = compressed.Length;
        blob["BinaryBlob"] = Convert.ToBase64String(compressed);
    }

    public static void SaveJson(string path, JsonNode root)
    {
        var options = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(path, root.ToJsonString(options));
    }

    public static UeProp? Field(IEnumerable<UeProp> props, string name) =>
        props.FirstOrDefault(item => item.Name == name);

    public static string? AsName(UeProp? prop)
    {
        if (prop?.Raw is not { Length: > 4 })
        {
            return null;
        }

        var length = BitConverter.ToInt32(prop.Raw, 0);
        if (length <= 1 || 4 + length > prop.Raw.Length)
        {
            return null;
        }

        return Encoding.Latin1.GetString(prop.Raw, 4, length - 1);
    }

    public static void SetName(UeProp prop, string value)
    {
        var encoded = Encoding.Latin1.GetBytes(value + "\0");
        var raw = new byte[4 + encoded.Length];
        BitConverter.TryWriteBytes(raw, encoded.Length);
        encoded.CopyTo(raw, 4);
        prop.Raw = raw;
    }

    public static int? AsInt(UeProp? prop) =>
        prop?.Raw is { Length: >= 4 } ? BitConverter.ToInt32(prop.Raw, 0) : null;

    public static void SetInt(UeProp prop, int value) => prop.Raw = BitConverter.GetBytes(value);

    public static List<UeProp> DecodeBinary(UeProp prop)
    {
        if (prop.Decoded is { } cached)
        {
            return cached.Props;
        }

        if (prop.Raw is null || prop.Raw.Length < 4)
        {
            return [];
        }

        var body = prop.Raw[4..];
        var reader = new UeReader(body);
        var (sub, term) = ReadProps(reader);
        var trailing = reader.P < body.Length ? body[reader.P..] : [];
        prop.Decoded = (sub, term, trailing);
        return sub;
    }

    public static void FlushDecoded(List<UeProp> props)
    {
        foreach (var prop in props)
        {
            if (prop.Children is not null)
            {
                FlushDecoded(prop.Children);
            }

            if (prop.Elements is not null)
            {
                foreach (var elem in prop.Elements)
                {
                    FlushDecoded(elem);
                }
            }

            if (prop.Decoded is not { } decoded)
            {
                continue;
            }

            FlushDecoded(decoded.Props);
            if (!prop.Dirty && decoded.Props.All(item => !IsDirty(item)))
            {
                continue;
            }

            var writer = new UeWriter();
            WriteProps(writer, decoded.Props, decoded.Terminated);
            writer.Raw(decoded.Trailing);
            var body = writer.ToArray();
            var raw = new byte[4 + body.Length];
            BitConverter.TryWriteBytes(raw, body.Length);
            body.CopyTo(raw, 4);
            prop.Raw = raw;
            prop.Dirty = true;
        }
    }

    private static bool IsDirty(UeProp prop)
    {
        if (prop.Dirty)
        {
            return true;
        }

        if (prop.Children is not null && prop.Children.Any(IsDirty))
        {
            return true;
        }

        if (prop.Elements is not null && prop.Elements.Any(elem => elem.Any(IsDirty)))
        {
            return true;
        }

        return prop.Decoded is { } decoded && decoded.Props.Any(IsDirty);
    }

    private static (List<UeProp> Props, bool Terminated) ReadProps(UeReader reader, int? end = null)
    {
        var limit = end ?? reader.Length;
        var props = new List<UeProp>();
        var terminated = false;
        while (reader.P < limit)
        {
            var name = reader.FStr();
            if (name == "None")
            {
                terminated = true;
                break;
            }

            var prop = new UeProp { Name = name, Type = reader.FStr() };
            var size = reader.I32();
            prop.ArrayIndex = reader.I32();
            if (prop.Type == "StructProperty")
            {
                prop.StructName = reader.FStr();
                prop.StructGuid = reader.Take(16);
            }
            else if (prop.Type == "ArrayProperty")
            {
                prop.InnerType = reader.FStr();
            }
            else if (prop.Type == "BoolProperty")
            {
                prop.BoolValue = reader.Byte();
            }
            else if (prop.Type is "ByteProperty" or "EnumProperty")
            {
                prop.EnumName = reader.FStr();
            }
            else if (prop.Type == "MapProperty")
            {
                prop.MapKeyType = reader.FStr();
                prop.MapValType = reader.FStr();
            }

            prop.HasGuid = reader.Byte();
            if (prop.HasGuid != 0)
            {
                prop.Guid = reader.Take(16);
            }

            ReadBody(reader, prop, size);
            props.Add(prop);
        }

        return (props, terminated);
    }

    private static void ReadBody(UeReader reader, UeProp prop, int size)
    {
        if (prop.Type == "BoolProperty")
        {
            prop.Raw = [];
            return;
        }

        if (prop.Type == "StructProperty" &&
            prop.StructName is not null &&
            !NativeStructs.Contains(prop.StructName))
        {
            var (children, _) = ReadProps(reader, reader.P + size);
            prop.Children = children;
            return;
        }

        if (prop.Type == "ArrayProperty" && prop.InnerType == "StructProperty")
        {
            var end = reader.P + size;
            prop.ArrCount = reader.I32();
            var tagStart = reader.P;
            reader.FStr();
            reader.FStr();
            reader.I32();
            reader.I32();
            reader.FStr();
            reader.P += 16;
            reader.Byte();
            prop.ArrElemTag = reader.Bytes[tagStart..reader.P];
            prop.Elements = [];
            for (var i = 0; i < prop.ArrCount; i++)
            {
                var (elem, _) = ReadProps(reader, end);
                prop.Elements.Add(elem);
            }

            reader.P = end;
            return;
        }

        prop.Raw = reader.Take(size);
    }

    private static void WriteProps(UeWriter writer, List<UeProp> props, bool terminated)
    {
        foreach (var prop in props)
        {
            writer.FStr(prop.Name);
            writer.FStr(prop.Type);
            var sizeAt = writer.Bytes.Count;
            writer.I32(0);
            writer.I32(prop.ArrayIndex);
            if (prop.Type == "StructProperty")
            {
                writer.FStr(prop.StructName ?? "");
                writer.Raw(prop.StructGuid);
            }
            else if (prop.Type == "ArrayProperty")
            {
                writer.FStr(prop.InnerType ?? "");
            }
            else if (prop.Type == "BoolProperty")
            {
                writer.Byte(prop.BoolValue ?? 0);
            }
            else if (prop.Type is "ByteProperty" or "EnumProperty")
            {
                writer.FStr(prop.EnumName ?? "");
            }
            else if (prop.Type == "MapProperty")
            {
                writer.FStr(prop.MapKeyType ?? "");
                writer.FStr(prop.MapValType ?? "");
            }

            writer.Byte(prop.HasGuid);
            if (prop.HasGuid != 0)
            {
                writer.Raw(prop.Guid);
            }

            var bodyAt = writer.Bytes.Count;
            WriteBody(writer, prop);
            var size = writer.Bytes.Count - bodyAt;
            var sizeBytes = BitConverter.GetBytes(size);
            for (var i = 0; i < 4; i++)
            {
                writer.Bytes[sizeAt + i] = sizeBytes[i];
            }
        }

        if (terminated)
        {
            writer.FStr("None");
        }
    }

    private static void WriteBody(UeWriter writer, UeProp prop)
    {
        if (prop.Type == "BoolProperty")
        {
            return;
        }

        if (prop.Type == "StructProperty" && prop.Children is not null)
        {
            WriteProps(writer, prop.Children, terminated: true);
            return;
        }

        if (prop.Type == "ArrayProperty" && prop.Elements is not null)
        {
            writer.I32(prop.ArrCount ?? prop.Elements.Count);
            var tagAt = writer.Bytes.Count;
            if (prop.ArrElemTag is not null)
            {
                writer.Raw(prop.ArrElemTag);
            }

            var elemAt = writer.Bytes.Count;
            foreach (var elem in prop.Elements)
            {
                WriteProps(writer, elem, terminated: true);
            }

            if (prop.ArrElemTag is not null)
            {
                PatchArrElemTagSize(writer.Bytes, tagAt, writer.Bytes.Count - elemAt);
            }

            return;
        }

        if (prop.Raw is not null)
        {
            writer.Raw(prop.Raw);
        }
    }

    private static void PatchArrElemTagSize(List<byte> bytes, int tagAt, int elemSize)
    {
        var p = SkipFStr(bytes, tagAt);
        p = SkipFStr(bytes, p);
        var sizeBytes = BitConverter.GetBytes(elemSize);
        for (var i = 0; i < 4; i++)
        {
            bytes[p + i] = sizeBytes[i];
        }
    }

    private static int SkipFStr(List<byte> bytes, int p)
    {
        var span = CollectionsMarshal.AsSpan(bytes);
        var length = BitConverter.ToInt32(span.Slice(p, 4));
        p += 4;
        if (length > 0)
        {
            p += length;
        }
        else if (length < 0)
        {
            p += (-length) * 2;
        }

        return p;
    }
}
