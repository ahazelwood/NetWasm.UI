using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NetWasm.UI.ServerFunctions.Generator;

/// <summary>
/// Writes the JSON and MessagePack codecs of one generated file: a <c>file</c> class of static read and write methods,
/// one pair per composite type and format, and a <c>ServerCodec&lt;T&gt;</c> singleton per result type and format.
/// Only what the file's registrations use is written, so a MessagePack-only browser app carries no JSON codecs.
/// </summary>
internal sealed class CodecWriter
{
    private const string Sf = "global::NetWasm.UI.ServerFunctions.";
    private const string Sj = "global::NetWasm.UI.ServerFunctions.ServerJson.";
    private const string Tj = "global::System.Text.Json.";
    private const string Token = "global::System.Text.Json.JsonTokenType.";
    private const string Codecs = "__NwuiCodecs.";

    private readonly Dictionary<string, DtoType> byKey = new(System.StringComparer.Ordinal);
    private readonly List<DtoType> composites = new();
    private readonly Dictionary<string, string> codecs = new(System.StringComparer.Ordinal);
    private readonly StringBuilder classes = new();
    private bool dateTimeOffset;
    private bool decimals;
    private bool guids;

    public bool IsEmpty => codecs.Count == 0;

    /// <summary>The expression of the codec of <paramref name="resultType"/> in one format.</summary>
    public string Codec(string resultType, DtoType root, bool messagePack)
    {
        root = Canon(root);
        Mark(root, messagePack);
        var key = (messagePack ? "m|" : "j|") + resultType;
        if (!codecs.TryGetValue(key, out var name))
        {
            name = (messagePack ? "__NwuiMessagePackCodec" : "__NwuiJsonCodec") + codecs.Count;
            codecs.Add(key, name);
            if (messagePack)
            {
                EmitMessagePackCodec(name, resultType, root);
            }
            else
            {
                EmitJsonCodec(name, resultType, root);
            }
        }

        return name + ".Instance";
    }

    /// <summary>
    /// A new realtime event codec of <paramref name="eventType"/> in one format, for a browser app: a non-generic class, so
    /// an event type adds its reader and writer only.
    /// </summary>
    public string EventCodec(string eventType, DtoType root, bool messagePack)
    {
        root = Canon(root);
        Mark(root, messagePack);
        var key = (messagePack ? "em|" : "ej|") + eventType;
        if (!codecs.TryGetValue(key, out var name))
        {
            name = (messagePack ? "__NwuiMessagePackEventCodec" : "__NwuiJsonEventCodec") + codecs.Count;
            codecs.Add(key, name);
            var c = classes;
            c.Append("\n    file sealed class ").Append(name).Append(" : global::NetWasm.UI.Realtime.").Append(messagePack ? "MessagePackEventCodec" : "JsonEventCodec").Append("\n    {\n");
            if (messagePack)
            {
                c.Append("        protected override void Write(ref ").Append(Sf).Append("MessagePackWriter w, object o)\n        {\n");
                c.Append("            var v = (").Append(eventType).Append(")o;\n");
                c.Append("            ").Append(PackWrite(root, "v", "0")).Append('\n');
                c.Append("        }\n\n");
                c.Append("        protected override object Read(ref ").Append(Sf).Append("MessagePackReader r) => ").Append(PackRead(root)).Append(";\n");
            }
            else
            {
                c.Append("        protected override void Write(").Append(Tj).Append("Utf8JsonWriter w, object o)\n        {\n");
                c.Append("            var v = (").Append(eventType).Append(")o;\n");
                c.Append("            ").Append(JsonWrite(root, "v", "0")).Append('\n');
                c.Append("        }\n\n");
                c.Append("        protected override object Read(ref ").Append(Tj).Append("Utf8JsonReader r) => ").Append(JsonRead(root)).Append(";\n");
            }

            c.Append("    }\n");
        }

        return "new " + name + "()";
    }
    public void Write(StringBuilder b)
    {
        if (IsEmpty)
        {
            return;
        }

        // Members and elements share methods across nullability annotations; the warnings would be noise.
        b.Append("\n#nullable disable warnings\n");
        b.Append("    file static class __NwuiCodecs\n    {\n");
        b.Append("        public static global::System.InvalidOperationException Deep() =>\n");
        b.Append("            new global::System.InvalidOperationException(\"A server function result is nested more than 64 levels deep, or refers to itself.\");\n");
        if (decimals)
        {
            b.Append("\n        public static decimal UDecimal(ref ").Append(Sf).Append("MessagePackReader r) =>\n");
            b.Append("            decimal.Parse(r.ReadString() ?? throw ").Append(Sf).Append("MessagePackReader.Invalid(\"a decimal is nil\"),\n");
            b.Append("                global::System.Globalization.NumberStyles.Float, global::System.Globalization.CultureInfo.InvariantCulture);\n");
        }

        if (guids)
        {
            b.Append("\n        public static global::System.Guid UGuid(ref ").Append(Sf).Append("MessagePackReader r) =>\n");
            b.Append("            global::System.Guid.ParseExact(r.ReadString() ?? throw ").Append(Sf).Append("MessagePackReader.Invalid(\"a Guid is nil\"), \"D\");\n");
        }

        if (dateTimeOffset)
        {
            b.Append("\n        public static void PDateTimeOffset(ref ").Append(Sf).Append("MessagePackWriter w, global::System.DateTimeOffset v)\n        {\n");
            b.Append("            w.WriteArrayHeader(2);\n            w.Write(v.UtcDateTime);\n            w.Write(v.Offset.Ticks / global::System.TimeSpan.TicksPerMinute);\n        }\n");
            b.Append("\n        public static global::System.DateTimeOffset UDateTimeOffset(ref ").Append(Sf).Append("MessagePackReader r)\n        {\n");
            b.Append("            if (r.ReadArrayHeader() != 2)\n            {\n");
            b.Append("                throw ").Append(Sf).Append("MessagePackReader.Invalid(\"a DateTimeOffset is not [timestamp, offset]\");\n            }\n\n");
            b.Append("            var utc = r.ReadDateTime();\n");
            b.Append("            var offset = new global::System.TimeSpan(checked(r.ReadInt64() * global::System.TimeSpan.TicksPerMinute));\n");
            b.Append("            return new global::System.DateTimeOffset(utc.Ticks, global::System.TimeSpan.Zero).ToOffset(offset);\n        }\n");
        }

        foreach (var t in composites)
        {
            if (t.Json)
            {
                EmitJson(b, t);
            }

            if (t.MessagePack)
            {
                EmitMessagePack(b, t);
            }
        }

        b.Append("    }\n");
        b.Append(classes);
        b.Append("#nullable restore warnings\n");
    }

    // Types from different registrations are separate objects: keep one per type, so each method is written once.
    private DtoType Canon(DtoType t)
    {
        if (!t.Composite)
        {
            if (t.Element is not null)
            {
                t.Element = Canon(t.Element);
            }

            return t;
        }

        if (byKey.TryGetValue(t.Type, out var known))
        {
            return known;
        }

        byKey.Add(t.Type, t);
        t.Id = composites.Count;
        composites.Add(t);
        if (t.Element is not null)
        {
            t.Element = Canon(t.Element);
        }

        foreach (var m in t.Members)
        {
            m.Type = Canon(m.Type);
        }

        return t;
    }

    private void Mark(DtoType t, bool messagePack)
    {
        if (messagePack ? t.MessagePack : t.Json)
        {
            return;
        }

        if (messagePack)
        {
            t.MessagePack = true;
            decimals |= t.Kind == DtoKind.Decimal;
            guids |= t.Kind == DtoKind.Guid;
            dateTimeOffset |= t.Kind == DtoKind.DateTimeOffset;
        }
        else
        {
            t.Json = true;
        }

        if (t.Element is not null)
        {
            Mark(t.Element, messagePack);
        }

        foreach (var m in t.Members)
        {
            Mark(m.Type, messagePack);
        }
    }

    // JSON ---------------------------------------------------------------------------------------------------------

    private void EmitJsonCodec(string name, string resultType, DtoType root)
    {
        var c = classes;
        c.Append("\n    file sealed class ").Append(name).Append(" : ").Append(Sf).Append("JsonServerCodec<").Append(resultType).Append(">\n    {\n");
        c.Append("        public static readonly ").Append(name).Append(" Instance = new ").Append(name).Append("();\n\n");
        c.Append("        protected override void Write(").Append(Tj).Append("Utf8JsonWriter w, ").Append(resultType).Append(" v)\n        {\n");
        c.Append("            ").Append(JsonWrite(root, "v", "0")).Append('\n');
        c.Append("        }\n\n");
        c.Append("        protected override ").Append(resultType).Append(" Read(ref ").Append(Tj).Append("Utf8JsonReader r) => ").Append(JsonRead(root)).Append(";\n");
        c.Append("    }\n");
    }

    private static string JsonWrite(DtoType t, string x, string d) => t.Kind switch
    {
        DtoKind.Boolean => "w.WriteBooleanValue(" + x + ");",
        DtoKind.Signed => t.Number is "sbyte" or "short" ? "w.WriteNumberValue((int)" + x + ");" : "w.WriteNumberValue(" + x + ");",
        DtoKind.Unsigned => t.Number is "byte" or "ushort" ? "w.WriteNumberValue((uint)" + x + ");" : "w.WriteNumberValue(" + x + ");",
        DtoKind.Single or DtoKind.Double or DtoKind.Decimal => "w.WriteNumberValue(" + x + ");",
        DtoKind.String or DtoKind.Guid or DtoKind.DateTime or DtoKind.DateTimeOffset => "w.WriteStringValue(" + x + ");",
        DtoKind.Enum => "w.WriteNumberValue((" + Wide(t) + ")" + x + ");",
        DtoKind.Bytes => "if (" + x + " is null) w.WriteNullValue(); else w.WriteBase64StringValue(" + x + ");",
        DtoKind.DateOnly or DtoKind.TimeOnly or DtoKind.TimeSpan => Sj + "Write(w, " + x + ");",
        DtoKind.Nullable => "if (" + x + ".HasValue) { " + JsonWrite(t.Element!, x + ".GetValueOrDefault()", d) + " } else { w.WriteNullValue(); }",
        _ => Codecs + "W" + t.Id + "(w, " + x + ", " + d + ");",
    };

    private static string JsonRead(DtoType t) => t.Kind switch
    {
        DtoKind.Boolean => Sj + "ReadBoolean(ref r)",
        DtoKind.Signed => t.Number switch
        {
            "int" => Sj + "ReadInt32(ref r)",
            "long" => Sj + "ReadInt64(ref r)",
            _ => "(" + t.Number + ")" + Sj + "ReadInt64(ref r, " + t.Number + ".MinValue, " + t.Number + ".MaxValue)",
        },
        DtoKind.Unsigned => t.Number == "ulong" ? Sj + "ReadUInt64(ref r)" : "(" + t.Number + ")" + Sj + "ReadUInt64(ref r, " + t.Number + ".MaxValue)",
        DtoKind.Single => Sj + "ReadSingle(ref r)",
        DtoKind.Double => Sj + "ReadDouble(ref r)",
        DtoKind.Decimal => Sj + "ReadDecimal(ref r)",
        DtoKind.String => Sj + "ReadString(ref r)",
        DtoKind.Enum => Unsigned(t)
            ? "(" + t.Type + ")" + Sj + "ReadUInt64(ref r, " + t.Number + ".MaxValue)"
            : "(" + t.Type + ")" + Sj + "ReadInt64(ref r, " + t.Number + ".MinValue, " + t.Number + ".MaxValue)",
        DtoKind.Bytes => Sj + "ReadBytes(ref r)",
        DtoKind.Guid => Sj + "ReadGuid(ref r)",
        DtoKind.DateTime => Sj + "ReadDateTime(ref r)",
        DtoKind.DateTimeOffset => Sj + "ReadDateTimeOffset(ref r)",
        DtoKind.DateOnly => Sj + "ReadDateOnly(ref r)",
        DtoKind.TimeOnly => Sj + "ReadTimeOnly(ref r)",
        DtoKind.TimeSpan => Sj + "ReadTimeSpan(ref r)",
        DtoKind.Nullable => "(r.TokenType == " + Token + "Null ? default(" + t.Type + ") : " + JsonRead(t.Element!) + ")",
        _ => Codecs + "R" + t.Id + "(ref r)",
    };

    private static void EmitJson(StringBuilder b, DtoType t)
    {
        var id = t.Id;
        var type = t.Type;
        if (t.Kind == DtoKind.Object)
        {
            var readable = t.Members.Where(static m => m.Read != MemberRead.Ignore).ToList();
            b.Append("\n        private static readonly ").Append(Tj).Append("JsonEncodedText[] E").Append(id).Append(" =\n        {\n");
            foreach (var m in t.Members)
            {
                b.Append("            ").Append(Tj).Append("JsonEncodedText.Encode(").Append(Literal(m.JsonName)).Append("),\n");
            }

            b.Append("        };\n");
            b.Append("\n        private static readonly byte[][] N").Append(id).Append(" =\n        {\n");
            foreach (var m in readable)
            {
                b.Append("            global::System.Text.Encoding.UTF8.GetBytes(").Append(Literal(m.JsonName)).Append("),\n");
            }

            b.Append("        };\n");
        }

        b.Append("\n        public static void W").Append(id).Append('(').Append(Tj).Append("Utf8JsonWriter w, ").Append(type).Append(" v, int d)\n        {\n");
        if (t.Reference)
        {
            b.Append("            if (v is null)\n            {\n                w.WriteNullValue();\n                return;\n            }\n\n");
        }

        b.Append("            if (++d > 64)\n            {\n                throw Deep();\n            }\n\n");
        switch (t.Kind)
        {
            case DtoKind.Sequence:
                b.Append("            w.WriteStartArray();\n");
                AppendLoop(b, t, "e", JsonWrite(t.Element!, "e", "d"), copy: false);
                b.Append("            w.WriteEndArray();\n");
                break;
            case DtoKind.Dictionary:
                b.Append("            w.WriteStartObject();\n");
                b.Append("            foreach (var e in v)\n            {\n");
                b.Append("                w.WritePropertyName(e.Key);\n");
                b.Append("                ").Append(JsonWrite(t.Element!, "e.Value", "d")).Append('\n');
                b.Append("            }\n\n");
                b.Append("            w.WriteEndObject();\n");
                break;
            default:
                b.Append("            w.WriteStartObject();\n");
                for (var i = 0; i < t.Members.Count; i++)
                {
                    var m = t.Members[i];
                    b.Append("            w.WritePropertyName(E").Append(id).Append('[').Append(i).Append("]);\n");
                    b.Append("            ").Append(JsonWrite(m.Type, "v." + m.Name, "d")).Append('\n');
                }

                b.Append("            w.WriteEndObject();\n");
                break;
        }

        b.Append("        }\n");

        b.Append("\n        public static ").Append(type).Append(" R").Append(id).Append("(ref ").Append(Tj).Append("Utf8JsonReader r)\n        {\n");
        if (t.Reference)
        {
            b.Append("            if (r.TokenType == ").Append(Token).Append("Null)\n            {\n                return null;\n            }\n\n");
        }

        switch (t.Kind)
        {
            case DtoKind.Sequence:
                b.Append("            ").Append(Sj).Append("Expect(ref r, ").Append(Token).Append("StartArray);\n");
                b.Append("            var l = new global::System.Collections.Generic.List<").Append(t.Element!.Type).Append(">();\n");
                b.Append("            while (true)\n            {\n");
                b.Append("                ").Append(Sj).Append("Next(ref r);\n");
                b.Append("                if (r.TokenType == ").Append(Token).Append("EndArray)\n                {\n                    break;\n                }\n\n");
                b.Append("                l.Add(").Append(JsonRead(t.Element)).Append(");\n");
                b.Append("            }\n\n");
                b.Append("            return ").Append(t.ToArray ? "l.ToArray()" : "l").Append(";\n");
                break;
            case DtoKind.Dictionary:
                b.Append("            ").Append(Sj).Append("Expect(ref r, ").Append(Token).Append("StartObject);\n");
                b.Append("            var m = new global::System.Collections.Generic.Dictionary<string, ").Append(t.Element!.Type).Append(">();\n");
                b.Append("            while (true)\n            {\n");
                b.Append("                ").Append(Sj).Append("Next(ref r);\n");
                b.Append("                if (r.TokenType == ").Append(Token).Append("EndObject)\n                {\n                    break;\n                }\n\n");
                b.Append("                var k = r.GetString();\n");
                b.Append("                ").Append(Sj).Append("Next(ref r);\n");
                b.Append("                m[k] = ").Append(JsonRead(t.Element)).Append(";\n");
                b.Append("            }\n\n");
                b.Append("            return m;\n");
                break;
            default:
                var readable = t.Members.Where(static m => m.Read != MemberRead.Ignore).ToList();
                b.Append("            ").Append(Sj).Append("Expect(ref r, ").Append(Token).Append("StartObject);\n");
                AppendLocals(b, t);
                b.Append("            var next = 0;\n");
                b.Append("            while (true)\n            {\n");
                b.Append("                ").Append(Sj).Append("Next(ref r);\n");
                b.Append("                if (r.TokenType == ").Append(Token).Append("EndObject)\n                {\n                    break;\n                }\n\n");
                b.Append("                var i = ").Append(Sj).Append("Match(ref r, N").Append(id).Append(", ref next);\n");
                b.Append("                ").Append(Sj).Append("Next(ref r);\n");
                b.Append("                switch (i)\n                {\n");
                for (var i = 0; i < readable.Count; i++)
                {
                    var m = readable[i];
                    var at = t.Members.IndexOf(m);
                    AppendCase(b, i, at, m, JsonRead(m.Type));
                }

                b.Append("                    default:\n                        r.Skip();\n                        break;\n");
                b.Append("                }\n            }\n\n");
                AppendConstruct(b, t);
                break;
        }

        b.Append("        }\n");
    }

    // MessagePack ----------------------------------------------------------------------------------------------------

    private void EmitMessagePackCodec(string name, string resultType, DtoType root)
    {
        var c = classes;
        c.Append("\n    file sealed class ").Append(name).Append(" : ").Append(Sf).Append("MessagePackServerCodec<").Append(resultType).Append(">\n    {\n");
        c.Append("        public static readonly ").Append(name).Append(" Instance = new ").Append(name).Append("();\n\n");
        c.Append("        protected override void Write(ref ").Append(Sf).Append("MessagePackWriter w, ").Append(resultType).Append(" v)\n        {\n");
        c.Append("            ").Append(PackWrite(root, "v", "0")).Append('\n');
        c.Append("        }\n\n");
        c.Append("        protected override ").Append(resultType).Append(" Read(ref ").Append(Sf).Append("MessagePackReader r) => ").Append(PackRead(root)).Append(";\n");
        c.Append("    }\n");
    }

    private static string PackWrite(DtoType t, string x, string d) => t.Kind switch
    {
        DtoKind.Boolean or DtoKind.Single or DtoKind.Double or DtoKind.String or DtoKind.DateTime => "w.Write(" + x + ");",
        DtoKind.Signed => "w.Write((long)" + x + ");",
        DtoKind.Unsigned => "w.Write((ulong)" + x + ");",
        DtoKind.Enum => "w.Write((" + Wide(t) + ")" + x + ");",
        DtoKind.Decimal => "w.Write(" + x + ".ToString(global::System.Globalization.CultureInfo.InvariantCulture));",
        DtoKind.Bytes => "w.WriteBinary(" + x + ");",
        DtoKind.Guid => "w.Write(" + x + ".ToString());",
        DtoKind.DateTimeOffset => Codecs + "PDateTimeOffset(ref w, " + x + ");",
        DtoKind.DateOnly => "w.Write((long)" + x + ".DayNumber);",
        DtoKind.TimeOnly or DtoKind.TimeSpan => "w.Write(" + x + ".Ticks);",
        DtoKind.Nullable => "if (" + x + ".HasValue) { " + PackWrite(t.Element!, x + ".GetValueOrDefault()", d) + " } else { w.WriteNil(); }",
        _ => Codecs + "P" + t.Id + "(ref w, " + x + ", " + d + ");",
    };

    private static string PackRead(DtoType t) => t.Kind switch
    {
        DtoKind.Boolean => "r.ReadBoolean()",
        DtoKind.Signed => t.Number switch
        {
            "int" => "r.ReadInt32()",
            "long" => "r.ReadInt64()",
            _ => "checked((" + t.Number + ")r.ReadInt64())",
        },
        DtoKind.Unsigned => t.Number == "ulong" ? "r.ReadUInt64()" : "checked((" + t.Number + ")r.ReadUInt64())",
        DtoKind.Single => "r.ReadSingle()",
        DtoKind.Double => "r.ReadDouble()",
        DtoKind.Decimal => Codecs + "UDecimal(ref r)",
        DtoKind.String => "r.ReadString()",
        DtoKind.Enum => Unsigned(t) ? "checked((" + t.Type + ")r.ReadUInt64())" : "checked((" + t.Type + ")r.ReadInt64())",
        DtoKind.Bytes => "r.ReadBinary()",
        DtoKind.Guid => Codecs + "UGuid(ref r)",
        DtoKind.DateTime => "r.ReadDateTime()",
        DtoKind.DateTimeOffset => Codecs + "UDateTimeOffset(ref r)",
        DtoKind.DateOnly => "global::System.DateOnly.FromDayNumber(r.ReadInt32())",
        DtoKind.TimeOnly => "new global::System.TimeOnly(r.ReadInt64())",
        DtoKind.TimeSpan => "new global::System.TimeSpan(r.ReadInt64())",
        DtoKind.Nullable => "(r.TryReadNil() ? default(" + t.Type + ") : " + PackRead(t.Element!) + ")",
        _ => Codecs + "U" + t.Id + "(ref r)",
    };

    private static void EmitMessagePack(StringBuilder b, DtoType t)
    {
        var id = t.Id;
        var type = t.Type;
        b.Append("\n        public static void P").Append(id).Append("(ref ").Append(Sf).Append("MessagePackWriter w, ").Append(type).Append(" v, int d)\n        {\n");
        if (t.Reference)
        {
            b.Append("            if (v is null)\n            {\n                w.WriteNil();\n                return;\n            }\n\n");
        }

        b.Append("            if (++d > 64)\n            {\n                throw Deep();\n            }\n\n");
        switch (t.Kind)
        {
            case DtoKind.Sequence:
                if (t.Sequence == SequenceKind.Enumerable)
                {
                    b.Append("            var c = new global::System.Collections.Generic.List<").Append(t.Element!.Type).Append(">(v);\n");
                    b.Append("            w.WriteArrayHeader(c.Count);\n");
                }
                else
                {
                    b.Append("            w.WriteArrayHeader(v.").Append(t.Sequence == SequenceKind.Array ? "Length" : "Count").Append(");\n");
                }

                AppendLoop(b, t, "e", PackWrite(t.Element!, "e", "d"), copy: t.Sequence == SequenceKind.Enumerable);
                break;
            case DtoKind.Dictionary:
                b.Append("            w.WriteMapHeader(v.Count);\n");
                b.Append("            foreach (var e in v)\n            {\n");
                b.Append("                w.Write(e.Key);\n");
                b.Append("                ").Append(PackWrite(t.Element!, "e.Value", "d")).Append('\n');
                b.Append("            }\n");
                break;
            default:
                b.Append("            w.WriteArrayHeader(").Append(t.Members.Count).Append(");\n");
                foreach (var m in t.Members)
                {
                    b.Append("            ").Append(PackWrite(m.Type, "v." + m.Name, "d")).Append('\n');
                }

                break;
        }

        b.Append("        }\n");

        b.Append("\n        public static ").Append(type).Append(" U").Append(id).Append("(ref ").Append(Sf).Append("MessagePackReader r)\n        {\n");
        if (t.Reference)
        {
            b.Append("            if (r.TryReadNil())\n            {\n                return null;\n            }\n\n");
        }

        switch (t.Kind)
        {
            case DtoKind.Sequence:
                b.Append("            var n = r.ReadArrayHeader();\n            r.Enter();\n");
                if (t.ToArray)
                {
                    b.Append("            var a = new ").Append(ArrayOf(t.Element!.Type, "n")).Append(";\n");
                    b.Append("            for (var i = 0; i < n; i++)\n            {\n");
                    b.Append("                a[i] = ").Append(PackRead(t.Element)).Append(";\n            }\n\n");
                    b.Append("            r.Leave();\n            return a;\n");
                }
                else
                {
                    b.Append("            var l = new global::System.Collections.Generic.List<").Append(t.Element!.Type).Append(">(n);\n");
                    b.Append("            for (var i = 0; i < n; i++)\n            {\n");
                    b.Append("                l.Add(").Append(PackRead(t.Element)).Append(");\n            }\n\n");
                    b.Append("            r.Leave();\n            return l;\n");
                }

                break;
            case DtoKind.Dictionary:
                b.Append("            var n = r.ReadMapHeader();\n            r.Enter();\n");
                b.Append("            var m = new global::System.Collections.Generic.Dictionary<string, ").Append(t.Element!.Type).Append(">(n);\n");
                b.Append("            for (var i = 0; i < n; i++)\n            {\n");
                b.Append("                var k = r.ReadString() ?? throw ").Append(Sf).Append("MessagePackReader.Invalid(\"a map key is nil\");\n");
                b.Append("                m[k] = ").Append(PackRead(t.Element)).Append(";\n            }\n\n");
                b.Append("            r.Leave();\n            return m;\n");
                break;
            default:
                b.Append("            var n = r.ReadArrayHeader();\n            r.Enter();\n");
                AppendLocals(b, t);
                b.Append("            for (var i = 0; i < n; i++)\n            {\n");
                b.Append("                switch (i)\n                {\n");
                for (var i = 0; i < t.Members.Count; i++)
                {
                    var m = t.Members[i];
                    if (m.Read != MemberRead.Ignore)
                    {
                        AppendCase(b, i, i, m, PackRead(m.Type));
                    }
                }

                b.Append("                    default:\n                        r.Skip();\n                        break;\n");
                b.Append("                }\n            }\n\n");
                b.Append("            r.Leave();\n");
                AppendConstruct(b, t);
                break;
        }

        b.Append("        }\n");
    }

    // Shared ---------------------------------------------------------------------------------------------------------

    private static void AppendLoop(StringBuilder b, DtoType t, string e, string body, bool copy)
    {
        switch (copy ? SequenceKind.Indexed : t.Sequence)
        {
            case SequenceKind.Array:
            case SequenceKind.Indexed:
                var source = copy ? "c" : "v";
                b.Append("            for (var i = 0; i < ").Append(source).Append('.').Append(t.Sequence == SequenceKind.Array ? "Length" : "Count").Append("; i++)\n            {\n");
                b.Append("                var ").Append(e).Append(" = ").Append(source).Append("[i];\n");
                break;
            default:
                b.Append("            foreach (var ").Append(e).Append(" in v)\n            {\n");
                break;
        }

        b.Append("                ").Append(body).Append('\n');
        b.Append("            }\n\n");
    }

    // A value and, where a missing one must be told apart, whether it was read: p0/h0 for member 0.
    internal static void AppendLocals(StringBuilder b, DtoType t)
    {
        for (var i = 0; i < t.Members.Count; i++)
        {
            var m = t.Members[i];
            if (m.Read == MemberRead.Ignore)
            {
                continue;
            }

            b.Append("            ").Append(m.Type.Type).Append(" p").Append(i).Append(" = default!;\n");
            if (Tracked(m))
            {
                b.Append("            var h").Append(i).Append(" = false;\n");
            }
        }
    }

    internal static bool Tracked(DtoMember m) => m.Read == MemberRead.Setter || (m.Read == MemberRead.Constructor && m.Missing != "default");

    private static void AppendCase(StringBuilder b, int label, int member, DtoMember m, string read)
    {
        b.Append("                    case ").Append(label).Append(":\n");
        b.Append("                        p").Append(member).Append(" = ").Append(read).Append(";\n");
        if (Tracked(m))
        {
            b.Append("                        h").Append(member).Append(" = true;\n");
        }

        b.Append("                        break;\n");
    }

    internal static void AppendConstruct(StringBuilder b, DtoType t)
    {
        b.Append("            var o = new ").Append(t.Type).Append('(');
        for (var i = 0; i < t.Constructor.Count; i++)
        {
            var m = t.Constructor[i];
            var at = t.Members.IndexOf(m);
            if (i > 0)
            {
                b.Append(", ");
            }

            b.Append(Tracked(m) ? "h" + at + " ? p" + at + " : " + m.Missing : "p" + at);
        }

        b.Append(')');
        var initializers = t.Members.Where(static m => m.Read == MemberRead.Initializer).ToList();
        if (initializers.Count > 0)
        {
            b.Append("\n            {\n");
            foreach (var m in initializers)
            {
                b.Append("                ").Append(m.Name).Append(" = p").Append(t.Members.IndexOf(m)).Append(",\n");
            }

            b.Append("            }");
        }

        b.Append(";\n");
        for (var i = 0; i < t.Members.Count; i++)
        {
            if (t.Members[i].Read == MemberRead.Setter)
            {
                b.Append("            if (h").Append(i).Append(")\n            {\n");
                b.Append("                o.").Append(t.Members[i].Name).Append(" = p").Append(i).Append(";\n            }\n\n");
            }
        }

        b.Append("            return o;\n");
    }

    // new T[n] for T = int[] is new int[n][], not new int[][n].
    private static string ArrayOf(string element, string length)
    {
        var bracket = element.IndexOf('[');
        return bracket < 0 ? element + "[" + length + "]" : element.Substring(0, bracket) + "[" + length + "]" + element.Substring(bracket);
    }

    private static bool Unsigned(DtoType t) => t.Number is "byte" or "ushort" or "uint" or "ulong";

    private static string Wide(DtoType t) => Unsigned(t) ? "ulong" : "long";

    private static string Literal(string value) => Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(value, quote: true);
}
