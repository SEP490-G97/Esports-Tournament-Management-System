using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ETOMS_API.Utils;

// 23/12 (bộ quét dữ liệu nhập bừa): chuỗi gửi lên có ký tự điều khiển vô hình (\u0000, \u0007, ESC...) trước đây được lưu
// nguyên vào tên, tin nhắn, mã phòng... — hiển thị thành ô vuông và \u0000 làm hỏng một số trình đọc. Mọi chuỗi JSON gửi
// lên API đi qua đây: bỏ ký tự điều khiển, chỉ giữ xuống dòng và tab. Chiều trả về (ghi JSON) giữ nguyên.
public sealed class CleanStringJsonConverter : JsonConverter<string>
{
    public override bool HandleNull => false;

    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        if (reader.TokenType != JsonTokenType.String) throw new JsonException();   // số/true thay chữ → 400 "sai định dạng" như cũ
        return Clean(reader.GetString()!);
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);

    public static string Clean(string s)
    {
        var dirty = false;
        foreach (var c in s)
            if (char.IsControl(c) && c is not ('\n' or '\r' or '\t')) { dirty = true; break; }
        if (!dirty) return s;
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            if (!char.IsControl(c) || c is '\n' or '\r' or '\t') sb.Append(c);
        return sb.ToString();
    }
}
