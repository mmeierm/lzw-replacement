using System;
using System.IO;
using System.Text;

internal sealed class MatchingStream : Stream
{
    private readonly byte[] expected;
    internal int PositionMatched;
    internal MatchingStream(byte[] expected) { this.expected = expected; }
    public override void WriteByte(byte value)
    {
        if (PositionMatched >= expected.Length || expected[PositionMatched] != value)
            throw new InvalidDataException("Mismatch.");
        PositionMatched++;
    }
    public override void Write(byte[] buffer, int offset, int count)
    {
        for (int i = 0; i < count; i++) WriteByte(buffer[offset + i]);
    }
    public override bool CanRead { get { return false; } }
    public override bool CanSeek { get { return false; } }
    public override bool CanWrite { get { return true; } }
    public override long Length { get { throw new NotSupportedException(); } }
    public override long Position { get { return PositionMatched; } set { throw new NotSupportedException(); } }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
    public override void SetLength(long value) { throw new NotSupportedException(); }
}

internal static class DclProbe
{
    private static int Main(string[] args)
    {
        byte[] fixture = { 0, 4, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f };
        MemoryStream output = new MemoryStream();
        new DclDecoder(new MemoryStream(fixture), output, 100).Decode();
        if (Encoding.ASCII.GetString(output.ToArray()) != "AIAIAIAIAIAIA")
            throw new Exception("DCL known-answer test failed.");
        Console.WriteLine("DCL known-answer test passed.");
        if (args.Length != 2) return 0;
        byte[] data = File.ReadAllBytes(args[0]);
        byte[] reference = File.ReadAllBytes(args[1]);
        for (int i = 0; i < data.Length - 2; i++)
        {
            if (data[i] > 1 || data[i + 1] < 4 || data[i + 1] > 6) continue;
            MatchingStream match = new MatchingStream(reference);
            try
            {
                using (MemoryStream input = new MemoryStream(data, i, data.Length - i, false))
                {
                    new DclDecoder(input, match, reference.Length).Decode();
                    if (match.PositionMatched == reference.Length)
                        Console.WriteLine("MATCH offset {0} end {1}", i, input.Position + i);
                }
            }
            catch (InvalidDataException) { }
        }
        return 0;
    }
}
