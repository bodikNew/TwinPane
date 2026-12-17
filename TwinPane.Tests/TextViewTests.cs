using System.Text;
using Xunit;

namespace TwinPane.Tests;

/// <summary>Визначення кодування й hex-дамп текстового переглядача (шар переглядача — ручна перевірка).</summary>
public class TextViewTests
{
    public TextViewTests() => TestEnv.Init();   // реєстрація кодових сторінок (windows-1251)

    [Fact]
    public void Decode_Utf8_KeepsText()
    {
        var bytes = new UTF8Encoding(false).GetBytes("Привіт, world\nдруга строка");

        Assert.Equal("Привіт, world\nдруга строка", TextViewContent.Decode(bytes));
    }

    [Fact]
    public void Decode_Utf8WithBom_DropsTheBom()
    {
        var bytes = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes("текст")).ToArray();

        Assert.Equal("текст", TextViewContent.Decode(bytes));
    }

    [Fact]
    public void Decode_Utf16LittleEndianWithBom()
    {
        var bytes = new byte[] { 0xFF, 0xFE }.Concat(Encoding.Unicode.GetBytes("привіт")).ToArray();

        Assert.Equal("привіт", TextViewContent.Decode(bytes));
    }

    [Fact]
    public void Decode_Utf16BigEndianWithBom()
    {
        var bytes = new byte[] { 0xFE, 0xFF }.Concat(Encoding.BigEndianUnicode.GetBytes("привіт")).ToArray();

        Assert.Equal("привіт", TextViewContent.Decode(bytes));
    }

    [Fact]
    public void Decode_InvalidUtf8_FallsBackToWindows1251()
    {
        var bytes = Encoding.GetEncoding(1251).GetBytes("привіт світе");

        Assert.Equal("привіт світе", TextViewContent.Decode(bytes));
    }

    [Fact]
    public void Decode_BinaryData_BecomesHexDump()
    {
        var bytes = new byte[] { 0x41, 0x42, 0x00, 0x43 };

        var text = TextViewContent.Decode(bytes);

        Assert.StartsWith("00000000  41 42 00 43 ", text);
        Assert.Contains("AB.C", text);   // непридатні для друку байти показані крапкою
    }

    [Fact]
    public void Decode_EmptyData_IsEmptyText()
    {
        Assert.Equal("", TextViewContent.Decode(Array.Empty<byte>()));
    }

    [Fact]
    public void HexDump_UsesSixteenBytesPerLine_AndEightDigitOffsets()
    {
        var bytes = Enumerable.Range(0, 40).Select(i => (byte)i).ToArray();

        var lines = TextViewContent.HexDump(bytes).TrimEnd().Split(Environment.NewLine);

        Assert.Equal(3, lines.Length);
        Assert.StartsWith("00000000  ", lines[0]);
        Assert.StartsWith("00000010  ", lines[1]);
        Assert.StartsWith("00000020  ", lines[2]);
    }

    [Fact]
    public void HexDump_ShowsPrintableAscii()
    {
        var text = TextViewContent.HexDump(Encoding.ASCII.GetBytes("Hello, world!"));

        Assert.Contains("Hello, world!", text);
        Assert.Contains("48 65 6C 6C 6F", text);
    }
}
